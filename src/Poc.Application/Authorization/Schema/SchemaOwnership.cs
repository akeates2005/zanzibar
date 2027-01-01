namespace Poc.Application.Authorization.Schema;

/// <summary>A team's <c>team.yaml</c>.</summary>
/// <param name="Id">The team's name in the ownership registry. It never changes and is never used for another team.</param>
/// <param name="Prefix">What every one of its types starts with, before the <c>/</c>.</param>
/// <param name="Owners">The people who may change the entry.</param>
/// <param name="Clients">The client ids of the team's programs, as the token issuer names them.</param>
/// <param name="Deployers">The client ids that may deploy the team's schema.</param>
/// <param name="Exports">Type to permissions: what other teams may build on.</param>
/// <param name="Uses">Other teams' types that this team's programs may check.</param>
public sealed record TeamEntry(
    string Id,
    string Prefix,
    IReadOnlyList<string> Owners,
    IReadOnlyList<string> Clients,
    IReadOnlyList<string> Deployers,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Exports,
    IReadOnlyList<string> Uses);

/// <summary>Who owns which part of the schema.</summary>
/// <param name="Contract">What any team may build on in the shared types.</param>
/// <param name="Teams">Every team that has a folder.</param>
/// <param name="RetiredTeams">The ids of teams that are gone.</param>
public sealed record SchemaOwnership(
    IReadOnlyDictionary<string, IReadOnlyList<string>> Contract, IReadOnlyList<TeamEntry> Teams, IReadOnlyList<string> RetiredTeams);

/// <summary>One source file. <paramref name="Team"/> is the prefix of the team whose folder it is in, or <c>null</c> for the platform's.</summary>
public sealed record SchemaSource(string Path, string? Team, IReadOnlyList<string> Declares);

/// <summary>The naming convention: <c>team/type</c> for a team's type, no prefix for a shared one, <c>authz/</c> for the platform's own records.</summary>
public static class SchemaNames
{
    /// <summary>The platform's prefix for the ownership registry. No team may have it, or point at a type under it.</summary>
    public const string PlatformPrefix = "authz";

    /// <summary>The part before the <c>/</c>; empty for a shared type.</summary>
    public static string PrefixOf(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var slash = type.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? "" : type[..slash];
    }

    public static bool IsPlatformOwned(string type) => PrefixOf(type) is "" or PlatformPrefix;
}
