using System.Text.RegularExpressions;
using Poc.Application.Access;

namespace Poc.Application.Authorization.Schema;

/// <summary>One difference, and whether someone has to look at it before it is deployed.</summary>
public sealed record SchemaChange(string Description, bool NeedsApproval);

/// <summary>
/// What deploying a schema would do: each change, whether it needs approval, and what the result would lack that this
/// application uses. Only additions are safe, because the engine reports that a rule changed but not whether it now gives
/// more or less access. A kind of difference nobody has thought about needs approval.
/// </summary>
public sealed class SchemaChangePlan
{
    private SchemaChangePlan(IReadOnlyList<SchemaChange> changes, IReadOnlyList<string> missing)
    {
        Changes = changes;
        Missing = missing;
    }

    public IReadOnlyList<SchemaChange> Changes { get; }

    /// <summary>What this application uses and the new schema would not hold, one phrase per gap.</summary>
    public IReadOnlyList<string> Missing { get; }

    public bool NeedsApproval => Changes.Any(c => c.NeedsApproval);

    /// <param name="liveText">The deployed schema as the engine returns it; <c>null</c> when it holds none.</param>
    /// <param name="live">The same schema's definitions.</param>
    /// <param name="differences">What the engine says would change.</param>
    public static SchemaChangePlan Create(
        string? liveText, IReadOnlyList<ReflectedDefinition> live, IReadOnlyList<SchemaDifference> differences)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(differences);
        return new SchemaChangePlan(
            differences.Select(d => new SchemaChange(Describe(d), !IsSafe(d, liveText ?? ""))).ToList(),
            SchemaRequirements.MissingFrom(AccessModel.FromSchema(Apply(live, differences))));
    }

    private static string Describe(SchemaDifference difference) => difference.AffectsElsewhere.Count == 0
        ? difference.Description
        : $"{difference.Description}; outside its own types this changes {string.Join(", ", difference.AffectsElsewhere)}";

    private static bool IsSafe(SchemaDifference difference, string liveText) => difference.Kind switch
    {
        SchemaDifferenceKind.TypeAdded or SchemaDifferenceKind.CaveatAdded => true,
        SchemaDifferenceKind.RelationAdded or SchemaDifferenceKind.PermissionAdded => !IsFollowed(difference.Member, liveText),
        _ => false,
    };

    /// <summary>
    /// Whether an arrow in the deployed schema already follows this name. With <c>manage = owner->assist</c>, adding
    /// <c>assist</c> to a type an owner may be makes the arrow work for that type, so the addition alone gives people access.
    /// Compares names only: it may ask without need, and does not miss an arrow.
    /// </summary>
    private static bool IsFollowed(string? name, string liveText) =>
        name is null || Regex.IsMatch(
            liveText, $@"(?:->|\.\s*(?:any|all)\s*\()\s*{Regex.Escape(name)}(?![A-Za-z0-9_])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    /// <summary>The definitions the engine would hold afterwards. Names are enough here, so changed rules are ignored.</summary>
    private static IEnumerable<ReflectedDefinition> Apply(IReadOnlyList<ReflectedDefinition> live, IReadOnlyList<SchemaDifference> differences)
    {
        HashSet<(string, string?)> Of(SchemaDifferenceKind kind) =>
            differences.Where(d => d.Kind == kind).Select(d => (d.Owner, d.Member)).ToHashSet();

        var (typesRemoved, relationsRemoved, permissionsRemoved) =
            (Of(SchemaDifferenceKind.TypeRemoved), Of(SchemaDifferenceKind.RelationRemoved), Of(SchemaDifferenceKind.PermissionRemoved));
        var (relationsAdded, permissionsAdded) = (Of(SchemaDifferenceKind.RelationAdded), Of(SchemaDifferenceKind.PermissionAdded));

        return live.Where(d => !typesRemoved.Contains((d.Name, null)))
            .Select(d => new ReflectedDefinition(
                d.Name,
                d.Relations.Where(r => !relationsRemoved.Contains((d.Name, r.Name)))
                    .Concat(relationsAdded.Where(a => a.Item1 == d.Name).Select(a => new ReflectedRelation(a.Item2!, []))).ToList(),
                d.Permissions.Where(p => !permissionsRemoved.Contains((d.Name, p)))
                    .Concat(permissionsAdded.Where(a => a.Item1 == d.Name).Select(a => a.Item2!)).ToList()))
            .Concat(differences.Select(d => d.Added).OfType<ReflectedDefinition>());
    }
}
