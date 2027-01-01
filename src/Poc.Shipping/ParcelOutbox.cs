using Microsoft.EntityFrameworkCore;
using Poc.Platform.Client;

namespace Poc.Shipping;

/// <summary>
/// Tells the platform about parcels, in the order the changes were made. One flush runs at a time. While the platform gives
/// no answer the flush stops and is tried again; a refusal is final and recorded on the change.
/// </summary>
public sealed partial class ParcelOutbox(
    IDbContextFactory<ShippingDbContext> factory, PlatformClient platform, ILogger<ParcelOutbox> logger) : IDisposable
{
    public const string ParcelType = "shipping/parcel";

    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    public async Task FlushAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var waiting = await db.Changes.Where(c => !c.Delivered).OrderBy(c => c.Sequence).ToListAsync(ct).ConfigureAwait(false);
            foreach (var change in waiting)
            {
                try
                {
                    var outcome = change.Kind == ParcelChangeKind.Register
                        ? await platform.RegisterAsync(ParcelType, change.ParcelId, "customer", change.CustomerId, ct).ConfigureAwait(false)
                        : await platform.RemoveAsync(ParcelType, change.ParcelId, ct).ConfigureAwait(false);
                    change.Applied = outcome == PlatformChange.Applied;
                }
                catch (PlatformUnavailableException ex)
                {
                    LogPaused(change.Sequence, ex);
                    return;
                }
                catch (PlatformRefusedException ex)
                {
                    change.RefusedCode = ex.Code ?? ((int)ex.Status).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    LogRefused(change.Sequence, change.RefusedCode, ex);
                }

                change.Delivered = true;
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Parcel change {Sequence} is waiting: the platform gave no answer")]
    private partial void LogPaused(long sequence, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Parcel change {Sequence} was refused by the platform with {Code}")]
    private partial void LogRefused(long sequence, string code, Exception exception);
}

public sealed partial class ParcelOutboxWorker(ParcelOutbox outbox, IConfiguration configuration, ILogger<ParcelOutboxWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(configuration.GetValue("Shipping:FlushInterval", TimeSpan.FromSeconds(2)));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await outbox.FlushAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogFailed(ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Background parcel flush failed")]
    private partial void LogFailed(Exception exception);
}
