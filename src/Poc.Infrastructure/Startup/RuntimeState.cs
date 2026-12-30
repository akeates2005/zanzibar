namespace Poc.Infrastructure.Startup;

/// <summary>Whether the start-up sequence has completed. Background workers and the readiness probe read it.</summary>
public sealed class RuntimeState
{
    public const string Rebuilding = "The system is rebuilding its data and is not ready yet.";
    public const string Starting = "The system is starting.";
    public const string EngineUnavailable = "SpiceDB cannot be reached, or refused the connection.";
    public const string Failed = "Start-up failed and will be tried again. The log has the cause.";

    private volatile string? _notReadyReason = Starting;

    public bool IsReady => _notReadyReason is null;

    /// <summary>Why the system is not ready, safe to show to anyone (no object, user or secret); <c>null</c> when it is ready.</summary>
    public string? NotReadyReason => _notReadyReason;

    public int StartupCount { get; private set; }

    public void MarkNotReady(string reason = Rebuilding) => _notReadyReason = reason;

    public void MarkReady()
    {
        StartupCount++;
        _notReadyReason = null;
    }
}
