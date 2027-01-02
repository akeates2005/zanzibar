using Poc.Application.Authorization.Schema;

namespace Poc.Infrastructure.Deployment;

/// <summary>Everything that can be checked about a schema folder without the engine it is for.</summary>
public sealed class SchemaGate(ZedSchemaValidator validator)
{
    /// <exception cref="SchemaRefusedException">The folder may not be deployed from; the message says why.</exception>
    public async Task<(SchemaFolder Folder, SchemaOwnership Ownership)> CheckAsync(string schemaPath, CancellationToken ct)
    {
        var folder = await SchemaFolder.ReadAsync(schemaPath, ct).ConfigureAwait(false);
        await validator.ValidateAsync(folder, ct).ConfigureAwait(false);
        var (schema, ownership, sources) = folder.Parse();
        var violations = TeamSchemaRules.Violations(schema, ownership, sources);
        return violations.Count == 0
            ? (folder, ownership)
            : throw new SchemaRefusedException($"The schema breaks the rules between teams. Approval cannot override this.{string.Concat(violations.Select(v => $"{Environment.NewLine}  {v}"))}");
    }
}
