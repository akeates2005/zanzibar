namespace Poc.Infrastructure.Startup;

/// <summary>
/// Brings the system to the point where it may serve. The start-up mode decides which implementation is registered, so in
/// preserve mode the one that wipes is not in the container at all.
/// </summary>
public interface IStoreStartup
{
    /// <summary>
    /// Runs once. <c>true</c> when the system is ready; <c>false</c> when it must wait for something outside it, with the
    /// reason in <see cref="RuntimeState.NotReadyReason"/>. Throws on a failure. Call again to retry.
    /// </summary>
    Task<bool> RunAsync(CancellationToken ct);
}
