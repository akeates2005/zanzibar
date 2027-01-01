using System.Net;

namespace Poc.Platform.Client;

/// <summary>
/// The platform gave no answer: unreachable, too slow, failing, not ready, or not accepting this service's token. The
/// caller must treat it as "deny". Retrying later can succeed.
/// </summary>
public sealed class PlatformUnavailableException : Exception
{
    public PlatformUnavailableException(string message) : base(message) { }

    public PlatformUnavailableException(string message, Exception innerException) : base(message, innerException) { }

    public PlatformUnavailableException() { }
}

/// <summary>The platform answered and refused the request. Retrying the same request will not help.</summary>
public sealed class PlatformRefusedException : Exception
{
    public PlatformRefusedException(HttpStatusCode status, string? code, string message)
        : base(message)
    {
        Status = status;
        Code = code;
    }

    public PlatformRefusedException(string message) : base(message) { }

    public PlatformRefusedException(string message, Exception innerException) : base(message, innerException) { }

    public PlatformRefusedException() { }

    public HttpStatusCode Status { get; }

    /// <summary>The platform's stable code, such as <c>unknown_parent</c>, where it gave one.</summary>
    public string? Code { get; }
}
