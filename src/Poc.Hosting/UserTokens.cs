namespace Poc.Hosting;

/// <summary>What marks a token as a person's.</summary>
public static class UserTokens
{
    /// <summary>The internal user id, the only identity of a person that the engine sees (PRD: Token contents).</summary>
    public const string UserIdClaim = "extension_userId";
}
