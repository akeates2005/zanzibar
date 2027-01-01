namespace Poc.Application.Authorization;

/// <summary>What kind of difference the engine reported, as far as deciding about it needs. Everything else is <see cref="Other"/>.</summary>
public enum SchemaDifferenceKind
{
    /// <summary>A change to something that exists, or a kind this version does not know.</summary>
    Other,
    TypeAdded,
    TypeRemoved,
    RelationAdded,
    RelationRemoved,
    PermissionAdded,
    PermissionRemoved,
    CaveatAdded,

    /// <summary>A comment on something that exists. It changes nobody's access, but is still looked at.</summary>
    CommentChanged,
}

/// <summary>One difference between the deployed schema and another one.</summary>
/// <param name="Kind">The kind of difference.</param>
/// <param name="Owner">The type or caveat concerned.</param>
/// <param name="Member">The relation or permission concerned, if it is one.</param>
/// <param name="Description">The difference in words, naming the type and the relation, permission or caveat.</param>
/// <param name="Added">For <see cref="SchemaDifferenceKind.TypeAdded"/>, the new type.</param>
public sealed record SchemaDifference(
    SchemaDifferenceKind Kind, string Owner, string? Member, string Description, ReflectedDefinition? Added = null)
{
    /// <summary>
    /// The permissions under another prefix that the deployed schema computes from what changed, as <c>type#permission</c>. Those
    /// teams did not write this change, and it changes who passes their checks.
    /// </summary>
    public IReadOnlyList<string> AffectsElsewhere { get; init; } = [];
}

/// <summary>A relation or permission of a type.</summary>
public sealed record SchemaMember(string Type, string Name)
{
    public override string ToString() => $"{Type}#{Name}";
}
