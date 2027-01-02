using Microsoft.EntityFrameworkCore;
using Poc.Application.Authorization;
using Poc.AuthzClient;
using Poc.Shipping.Schema;

namespace Poc.Shipping;

/// <summary>
/// Tells the platform about parcels, in the order the changes were made. One flush runs at a time. While the platform gives no
/// answer, or one that can change without this service doing anything, the flush stops and is tried again. Any other refusal is
/// final: it is recorded on the change, and a parcel that was never registered is dropped, because nobody could ever see it.
/// </summary>
public sealed partial class ParcelOutbox(
    IDbContextFactory<ShippingDbContext> factory, IRelationshipStore platform, ILogger<ParcelOutbox> logger) : IDisposable
{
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
                    await SendAsync(change, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is AuthorizationUnavailableException
                    or AuthzRefusedException { Code: AuthzRefusedException.ChangedMeanwhile or AuthzRefusedException.OutOfScope })
                {
                    // Out of scope means that this service is not in the registry, which `sync-registry` puts right.
                    LogPaused(change.Sequence, ex);
                    return;
                }
                catch (AuthzRefusedException ex)
                {
                    change.RefusedCode = ex.Code;
                    LogRefused(change.Sequence, ex.Code, ex);
                    if (change.Kind == ParcelChangeKind.Register
                        && await db.Parcels.SingleOrDefaultAsync(p => p.Id == change.ParcelId, ct).ConfigureAwait(false) is { } parcel)
                        db.Parcels.Remove(parcel);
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

    /// <summary>Sending a change again is harmless, so a lost reply costs nothing.</summary>
    private async Task SendAsync(ParcelChange change, CancellationToken ct)
    {
        if (change.Kind == ParcelChangeKind.Remove)
        {
            await platform.DeleteAsync(new RelationshipFilter(ParcelSchema.Type, change.ParcelId), ct).ConfigureAwait(false);
            return;
        }

        var parent = new Relationship(
            new ResourceRef(ParcelSchema.Type, change.ParcelId), ParcelSchema.Relations.Parent, new SubjectRef(CustomerSchema.Type, change.CustomerId));
        await platform.WriteAsync([RelationshipUpdate.Touch(parent)], ct).ConfigureAwait(false);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Parcel change {Sequence} is waiting: the platform did not take it")]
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
