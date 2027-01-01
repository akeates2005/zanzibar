using Poc.Application.Authorization.Schema;
using Poc.Application.Common;

namespace Poc.Application.Platform;

/// <summary>What one team's service may name: its own types, and for questions the types the platform shares.</summary>
public sealed record TeamScope(string Namespace)
{
    private static readonly string[] SharedTypes = [PlatformSchema.Type, CustomerSchema.Type, GroupSchema.Type];

    public bool Owns(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.StartsWith(Namespace + "/", StringComparison.Ordinal);
    }

    public void RequireOwn(string type)
    {
        if (!Owns(type)) throw new OutOfScopeException(Namespace, type);
    }

    public void RequireReadable(string type)
    {
        if (!Owns(type) && !SharedTypes.Contains(type, StringComparer.Ordinal)) throw new OutOfScopeException(Namespace, type);
    }
}
