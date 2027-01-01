namespace Poc.Application.Authorization;

/// <summary>Reads the authorisation schema. Used by start-up, the health probe and the deploy command.</summary>
public interface ISchemaStore
{
    /// <summary>The stored schema text, or <c>null</c> if the engine holds no schema (for example after a restart).</summary>
    Task<string?> ReadAsync(CancellationToken ct);

    /// <summary>The deployed schema's definitions, read fully consistent; empty if the engine holds no schema.</summary>
    Task<IReadOnlyList<ReflectedDefinition>> ReflectAsync(CancellationToken ct);

    /// <summary>What would change if <paramref name="schemaText"/> replaced the deployed schema. Writes nothing.</summary>
    Task<IReadOnlyList<SchemaDifference>> CompareAsync(string schemaText, CancellationToken ct);

    /// <summary>Every permission of the deployed schema that is computed from a relation or permission, directly or through others.</summary>
    Task<IReadOnlyList<SchemaMember>> DependentsAsync(SchemaMember member, CancellationToken ct);
}

/// <summary>
/// Replaces the whole authorisation schema. Separate from <see cref="ISchemaStore"/> so that an architecture test can list
/// everything able to write one: demo start-up and the deploy command.
/// </summary>
public interface ISchemaWriter
{
    Task WriteAsync(string schemaText, CancellationToken ct);
}
