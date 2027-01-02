namespace Poc.AuthzClient;

/// <summary>
/// The platform service understood the request and refused it. Nothing was written. Sending the same request again helps only
/// for <see cref="ChangedMeanwhile"/>.
/// </summary>
/// <param name="code">A stable code, such as <see cref="OutOfScope"/> or one of the service's rules.</param>
/// <param name="message">What was wrong, in words.</param>
public sealed class AuthzRefusedException(string code, string message) : Exception(message)
{
    /// <summary>The team does not own the type, and nobody exports what was asked to it. It does not say whether the type exists.</summary>
    public const string OutOfScope = "out_of_scope";

    /// <summary>Something the write relied on changed before it arrived.</summary>
    public const string ChangedMeanwhile = "changed_meanwhile";

    public string Code { get; } = code;
}
