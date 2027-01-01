using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;

namespace Poc.Application.Registry;

/// <summary>The names in <c>authz/core/registry.zed</c>.</summary>
public static class RegistryNames
{
    public const string Client = "authz/client";
    public const string Team = "authz/team";
    public const string Namespace = "authz/namespace";
    public const string Export = "authz/export";

    /// <summary>The namespace of the types that have no prefix.</summary>
    public const string Shared = "_shared";

    public const string Read = "read";
    public const string Write = "write";

    public const string OwnerRelation = "owner";
    public const string ClientRelation = "client";
    public const string DeployerRelation = "deployer";
    public const string ReaderRelation = "reader";

    public static ResourceRef NamespaceOf(string type)
    {
        var prefix = SchemaNames.PrefixOf(type);
        return new ResourceRef(Namespace, prefix.Length == 0 ? Shared : prefix);
    }

    /// <summary>The object for one exported permission. The engine allows <c>|</c> in an id, and no type or permission name holds one.</summary>
    public static ResourceRef ExportOf(string type, string permission) => new(Export, $"{type}|{permission}");
}

/// <summary>
/// The ownership registry as tuples. The teams' <c>team.yaml</c> files are the source; SpiceDB holds a copy so that the platform
/// service can check it together with everything else, and see a change at once.
/// </summary>
public static class OwnershipRegistry
{
    /// <summary>Every type that holds registry tuples.</summary>
    public static IReadOnlyList<string> Types { get; } = [RegistryNames.Team, RegistryNames.Namespace, RegistryNames.Export];

    public static IReadOnlySet<Relationship> TuplesFor(SchemaOwnership ownership)
    {
        ArgumentNullException.ThrowIfNull(ownership);
        var tuples = new HashSet<Relationship>();
        foreach (var team in ownership.Teams)
        {
            var resource = new ResourceRef(RegistryNames.Team, team.Id);
            var subject = new SubjectRef(RegistryNames.Team, team.Id);
            foreach (var owner in team.Owners) tuples.Add(new(resource, RegistryNames.OwnerRelation, SubjectRef.User(owner)));
            foreach (var client in team.Clients) tuples.Add(new(resource, RegistryNames.ClientRelation, new(RegistryNames.Client, client)));
            foreach (var deployer in team.Deployers) tuples.Add(new(resource, RegistryNames.DeployerRelation, new(RegistryNames.Client, deployer)));

            tuples.Add(new(new(RegistryNames.Namespace, team.Prefix), RegistryNames.OwnerRelation, subject));
            tuples.Add(new(new(RegistryNames.Namespace, RegistryNames.Shared), RegistryNames.ReaderRelation, subject));
            foreach (var used in team.Uses)
            {
                foreach (var permission in ownership.Teams.Where(t => t.Exports.ContainsKey(used)).SelectMany(t => t.Exports[used]))
                    tuples.Add(new(RegistryNames.ExportOf(used, permission), RegistryNames.ReaderRelation, subject));
            }
        }

        return tuples;
    }

    /// <summary>Every team id that the tuples name, on either side.</summary>
    public static IReadOnlySet<string> TeamsIn(IEnumerable<Relationship> tuples)
    {
        ArgumentNullException.ThrowIfNull(tuples);
        return tuples.SelectMany(t => new[] { (t.Resource.Type, t.Resource.Id), (t.Subject.Type, t.Subject.Id) })
            .Where(o => o.Type == RegistryNames.Team).Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
    }
}
