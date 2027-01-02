namespace Poc.Application.Authorization.Schema;

/// <summary>What the schema does not say about the platform: there is one. The rest is generated (<c>Shared.g.cs</c>).</summary>
public static partial class PlatformSchema
{
    /// <summary>The single platform object.</summary>
    public const string MainId = "main";

    public static ResourceRef Main => new(Type, MainId);
}
