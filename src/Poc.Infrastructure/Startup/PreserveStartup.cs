using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Projection;
using Poc.Infrastructure.Persistence;

namespace Poc.Infrastructure.Startup;

/// <summary>
/// Start-up in preserve mode: open the database, check that both stores may be served, apply the structural changes still
/// waiting in the outbox, and serve. It has no way to wipe, seed or write a schema; its only route to a tuple is the
/// projector (an architecture test keeps it so). When the stores may not be served it says why and changes nothing.
/// </summary>
public sealed partial class PreserveStartup(
    PocDatabase database,
    IDbContextFactory<PocDbContext> factory,
    StoreAssessment assessment,
    AccessModelSource accessModel,
    IAuthorizationProjector projector,
    RuntimeState state,
    ILogger<PreserveStartup> logger) : IStoreStartup, IDisposable
{
    private readonly SemaphoreSlim _running = new(1, 1);
    private string? _lastLogged;

    public void Dispose() => _running.Dispose();

    public async Task<bool> RunAsync(CancellationToken ct)
    {
        await _running.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (state.IsReady) state.MarkNotReady(RuntimeState.Starting);

            await database.EnsureCreatedAsync(factory, ct).ConfigureAwait(false);
            var finding = await assessment.RunAsync(ct).ConfigureAwait(false);
            if (finding.Reason is { } reason) return Wait(reason);

            await accessModel.LoadAsync(ct).ConfigureAwait(false);
            // A message that has failed for good stays visible on the System screen and its object stays denied. It must not
            // keep everything else down, so only an engine that cannot be reached stops start-up here.
            var outcome = await projector.FlushAsync(ct).ConfigureAwait(false);
            if (outcome.EngineUnavailable) return Wait(RuntimeState.EngineUnavailable);

            state.MarkReady();
            _lastLogged = null;
            LogReady(state.StartupCount, outcome.Remaining);
            return true;
        }
        catch (AuthorizationUnavailableException ex)
        {
            return Wait(RuntimeState.EngineUnavailable, ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            state.MarkNotReady(RuntimeState.Failed);
            throw;
        }
        finally
        {
            _running.Release();
        }
    }

    /// <summary>Start-up is retried every few seconds, so each reason is logged once, when it first applies.</summary>
    private bool Wait(string reason, Exception? cause = null)
    {
        state.MarkNotReady(reason);
        if (_lastLogged != reason) LogWaiting(cause, reason);
        _lastLogged = reason;
        return false;
    }

    [LoggerMessage(EventId = 33, Level = LogLevel.Warning, Message = "Not serving: {Reason}")]
    private partial void LogWaiting(Exception? exception, string reason);

    [LoggerMessage(EventId = 34, Level = LogLevel.Information, Message = "Existing data kept (run {Run}); the system is ready. Structural messages still unprocessed: {Remaining}")]
    private partial void LogReady(int run, int remaining);
}
