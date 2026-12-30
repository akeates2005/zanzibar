using System.Reflection;
using Poc.Application.Access;

namespace Poc.Application.Authorization.Schema;

/// <summary>
/// What this application needs the deployed schema to contain: every type, relation and permission its constants name.
/// Read from the constants themselves, so the two cannot drift apart. The deployed schema may hold more (other teams' types).
/// </summary>
public static class SchemaRequirements
{
    private static readonly Requirement[] All = new[]
        {
            typeof(UserSchema), typeof(PlatformSchema), typeof(GroupSchema), typeof(CustomerSchema),
            typeof(DomainSchema), typeof(WalletSchema), typeof(SubscriptionSchema),
        }
        .Select(t => new Requirement(ConstantsOf(t).Single(c => c.Field == "Type").Value, NestedConstants(t, "Relations"), NestedConstants(t, "Permissions")))
        .ToArray();

    /// <summary>Every type this application uses.</summary>
    public static IReadOnlyList<string> Types { get; } = All.Select(r => r.Type).ToArray();

    /// <summary>The types this application uses that can hold tuples as a resource.</summary>
    public static IReadOnlyList<string> TypesWithRelations { get; } = All.Where(r => r.Relations.Length > 0).Select(r => r.Type).ToArray();

    /// <summary>What the model lacks, one phrase per gap; a missing type is one gap. Empty when the schema is usable.</summary>
    public static IReadOnlyList<string> MissingFrom(AccessModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var missing = new List<string>();
        foreach (var required in All)
        {
            if (!model.HasType(required.Type))
            {
                missing.Add($"type '{required.Type}'");
                continue;
            }

            missing.AddRange(required.Relations.Where(r => !model.HasRelation(required.Type, r)).Select(r => $"relation '{r}' on '{required.Type}'"));
            missing.AddRange(required.Permissions.Where(p => !model.HasPermission(required.Type, p)).Select(p => $"permission '{p}' on '{required.Type}'"));
        }

        return missing;
    }

    private static string[] NestedConstants(Type schemaClass, string nested) =>
        ConstantsOf(schemaClass.GetNestedType(nested, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{schemaClass.Name} has no nested class '{nested}'.")).Select(c => c.Value).ToArray();

    private static IEnumerable<(string Field, string Value)> ConstantsOf(Type holder) =>
        holder.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (f.Name, (string)f.GetRawConstantValue()!));

    private sealed record Requirement(string Type, string[] Relations, string[] Permissions);
}
