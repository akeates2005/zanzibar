using System.Text.RegularExpressions;
using Poc.Application.Access;

namespace Poc.Application.Authorization.Schema;

/// <summary>
/// What one team's schema may not do to another's. SpiceDB knows nothing of teams: it accepts any name and any arrow.
/// <list type="bullet">
/// <item>Each file declares only names that belong to its folder, and together the files declare the whole schema.</item>
/// <item>Each team's type has one <c>parent</c>, the permissions the access layer needs, and roles that only people hold.</item>
/// <item>A rule reaches into the shared types only through the platform's contract, and into another team's types only through
/// that team's exports. So a team may change whatever it does not export without breaking anyone.</item>
/// </list>
/// </summary>
public static partial class TeamSchemaRules
{
    /// <summary>Every broken rule, one sentence each; empty when the schema may be deployed.</summary>
    public static IReadOnlyList<string> Violations(SchemaText schema, SchemaOwnership ownership, IReadOnlyList<SchemaSource> sources)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(sources);
        var types = schema.Definitions.ToDictionary(d => d.Name, StringComparer.Ordinal);
        return
        [
            .. Entries(ownership, types),
            .. Names(schema, ownership, sources),
            .. schema.Definitions.Where(d => SchemaNames.IsPlatformOwned(d.Name)).SelectMany(PlatformType),
            .. schema.Definitions.Where(d => !SchemaNames.IsPlatformOwned(d.Name)).SelectMany(TeamType),
            .. schema.Definitions.Where(d => !SchemaNames.IsPlatformOwned(d.Name)).SelectMany(d => Reaches(d, ownership)),
        ];
    }

    private static IEnumerable<string> Entries(SchemaOwnership ownership, Dictionary<string, DefinitionRules> types)
    {
        foreach (var duplicate in ownership.Teams.GroupBy(t => t.Prefix, StringComparer.Ordinal).Where(g => g.Count() > 1))
            yield return $"More than one team has the prefix '{duplicate.Key}'.";
        foreach (var duplicate in ownership.Teams.GroupBy(t => t.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
            yield return $"More than one team has the id '{duplicate.Key}'.";
        foreach (var retired in ownership.Teams.Select(t => t.Id).Intersect(ownership.RetiredTeams))
            yield return $"The id '{retired}' belonged to a team that is gone, and can never be used again.";
        // A program acts for one team. One in two teams could tie their objects together without either team seeing it.
        foreach (var shared in ownership.Teams.SelectMany(t => t.Clients.Distinct()).GroupBy(c => c, StringComparer.Ordinal).Where(g => g.Count() > 1))
            yield return $"More than one team lists the client '{shared.Key}'.";

        foreach (var problem in Permissions("The platform's contract", ownership.Contract, types, type => SchemaNames.PrefixOf(type).Length == 0))
            yield return problem;

        foreach (var team in ownership.Teams)
        {
            if (!PrefixPattern().IsMatch(team.Prefix) || team.Prefix == SchemaNames.PlatformPrefix)
                yield return $"'{team.Prefix}' cannot be a team's prefix.";
            foreach (var id in team.Owners.Concat(team.Clients).Concat(team.Deployers).Prepend(team.Id).Where(i => !EngineObjectId.IsValid(i)))
                yield return $"Team '{team.Prefix}' has '{id}' in its entry, which SpiceDB cannot store as an id.";

            foreach (var problem in Permissions($"Team '{team.Prefix}'", team.Exports, types, type => SchemaNames.PrefixOf(type) == team.Prefix))
                yield return problem;

            foreach (var used in team.Uses)
            {
                var owner = ownership.Teams.FirstOrDefault(t => t.Prefix == SchemaNames.PrefixOf(used));
                if (owner is null || owner.Prefix == team.Prefix || !owner.Exports.ContainsKey(used))
                    yield return $"Team '{team.Prefix}' lists '{used}' under uses, but no other team exports it.";
            }
        }
    }

    private static IEnumerable<string> Permissions(
        string who, IReadOnlyDictionary<string, IReadOnlyList<string>> offered, Dictionary<string, DefinitionRules> types, Func<string, bool> mayOffer)
    {
        foreach (var (type, permissions) in offered)
        {
            if (!mayOffer(type) || !types.TryGetValue(type, out var definition))
            {
                yield return $"{who} offers '{type}', which is not one of its types.";
                continue;
            }

            foreach (var permission in permissions.Where(p => definition.Permissions.All(d => d.Name != p)))
                yield return $"{who} offers '{permission}' on '{type}', which has no such permission.";
        }
    }

    private static IEnumerable<string> Names(SchemaText schema, SchemaOwnership ownership, IReadOnlyList<SchemaSource> sources)
    {
        foreach (var source in sources)
        {
            if (source.Team is not null && ownership.Teams.All(t => t.Prefix != source.Team))
                yield return $"'{source.Path}' is in the folder of '{source.Team}', which is not a team.";
            foreach (var name in source.Declares)
            {
                if (source.Team is null ? !SchemaNames.IsPlatformOwned(name) : SchemaNames.PrefixOf(name) != source.Team)
                    yield return $"'{source.Path}' declares '{name}', which does not belong in that folder.";
                if (name.Count(c => c == '/') > 1)
                    yield return $"'{name}' has more than one prefix.";
            }
        }

        // The compiled schema is what is deployed, so nothing in it may be unaccounted for.
        var declared = sources.SelectMany(s => s.Declares).ToHashSet(StringComparer.Ordinal);
        var compiled = schema.Definitions.Select(d => d.Name).Concat(schema.Caveats).ToHashSet(StringComparer.Ordinal);
        foreach (var name in compiled.Except(declared)) yield return $"No source file declares '{name}'.";
        foreach (var name in declared.Except(compiled)) yield return $"'{name}' is declared in a source file but missing from the compiled schema.";
    }

    /// <summary>The platform's types come first and depend on no team, so that a team can be removed.</summary>
    private static IEnumerable<string> PlatformType(DefinitionRules definition) =>
        from relation in definition.Relations
        from subject in relation.AllowedSubjects
        where !SchemaNames.IsPlatformOwned(subject.Type)
        select $"'{definition.Name}#{relation.Name}' points at '{subject.Type}', but a platform type may not depend on a team's.";

    private static IEnumerable<string> TeamType(DefinitionRules definition)
    {
        var name = definition.Name;
        var parent = definition.Relations.FirstOrDefault(r => r.Name == AccessModel.ParentRelation);
        if (parent is null)
            yield return $"'{name}' has no '{AccessModel.ParentRelation}' relation.";
        else if (!parent.AllowedSubjects.All(s => s is { Relation: null, IsWildcard: false, Caveat: null }
            && (s.Type == CustomerSchema.Type || SchemaNames.PrefixOf(s.Type) == SchemaNames.PrefixOf(name))))
            yield return $"The parent of '{name}' may only be a '{CustomerSchema.Type}' or one of the team's own types.";

        foreach (var permission in new[] { AccessModel.ViewPermission, AccessModel.ManageAccessPermission })
        {
            if (definition.Permissions.All(p => p.Name != permission)) yield return $"'{name}' has no '{permission}' permission.";
        }

        // A relation is a role, which people hold, or it points at an object. One that mixes them, or that everyone holds, or that
        // holds only sometimes, would be left out of the roles that Access Management can list and remove.
        foreach (var relation in definition.Relations)
        {
            var people = relation.AllowedSubjects.Count(s => s.Type is UserSchema.Type or GroupSchema.Type);
            if (people > 0 && !relation.AllowedSubjects.All(AccessModel.IsPerson))
                yield return $"'{name}#{relation.Name}' is held by people, so it may accept only '{UserSchema.Type}' and '{GroupSchema.Type}#{GroupSchema.Relations.Member}', without a wildcard or condition.";
        }
    }

    private static IEnumerable<string> Reaches(DefinitionRules definition, SchemaOwnership ownership)
    {
        var own = SchemaNames.PrefixOf(definition.Name);
        foreach (var relation in definition.Relations)
        {
            foreach (var subject in relation.AllowedSubjects)
            {
                if (SchemaNames.PrefixOf(subject.Type) == SchemaNames.PlatformPrefix)
                    yield return $"'{definition.Name}#{relation.Name}' points at '{subject.Type}', which is the platform's own record.";
                // `customer#admin` as a subject follows a permission just as an arrow does. `group#member` is how every role is held.
                else if (subject.Relation is { } member && !AccessModel.IsPerson(subject) && !MayReach(own, subject.Type, member, ownership))
                    yield return Refusal($"'{definition.Name}#{relation.Name}'", member, subject.Type);
            }
        }

        foreach (var permission in definition.Permissions)
        {
            foreach (var arrow in permission.Arrows)
            {
                var where = $"'{definition.Name}#{permission.Name}'";
                if (definition.Relations.FirstOrDefault(r => r.Name == arrow.Relation) is not { } followed)
                {
                    yield return $"{where} follows '{arrow.Relation}', which is not a relation of '{definition.Name}'.";
                    continue;
                }

                foreach (var type in followed.AllowedSubjects.Select(s => s.Type).Distinct().Where(t => !MayReach(own, t, arrow.Target, ownership)))
                    yield return Refusal(where, arrow.Target, type);
            }
        }
    }

    private static string Refusal(string where, string permission, string type) => SchemaNames.IsPlatformOwned(type)
        ? $"{where} depends on '{permission}' of '{type}', which is not in the platform's contract."
        : $"{where} depends on '{permission}' of '{type}', which team '{SchemaNames.PrefixOf(type)}' does not export.";

    private static bool MayReach(string own, string type, string permission, SchemaOwnership ownership)
    {
        var prefix = SchemaNames.PrefixOf(type);
        if (prefix == own) return true;
        var offered = prefix.Length == 0 ? ownership.Contract : ownership.Teams.FirstOrDefault(t => t.Prefix == prefix)?.Exports;
        return offered is not null && offered.TryGetValue(type, out var permissions) && permissions.Contains(permission);
    }

    // The engine's own rule for the part before the slash (ARCHITECTURE.md 3.2).
    [GeneratedRegex(@"\A[a-z][a-z0-9_]{1,62}[a-z0-9]\z", RegexOptions.CultureInvariant)]
    private static partial Regex PrefixPattern();
}
