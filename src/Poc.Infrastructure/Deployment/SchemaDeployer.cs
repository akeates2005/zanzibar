using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.Infrastructure.SpiceDb;

namespace Poc.Infrastructure.Deployment;

public enum DeployOutcome
{
    NothingToDeploy,

    /// <summary>A check found that the schema could be deployed as asked.</summary>
    Deployable,
    Deployed,

    /// <summary>Nothing was written, because the changes need the approval code in the result.</summary>
    ApprovalNeeded,
}

/// <param name="Outcome">What happened.</param>
/// <param name="ApprovalCode">For <see cref="DeployOutcome.ApprovalNeeded"/>, the code that approves exactly these changes.</param>
public sealed record DeployResult(DeployOutcome Outcome, string? ApprovalCode = null);

/// <summary>
/// Checks a schema, compares it with the deployed one, and writes it when every change is safe or has been approved. A schema
/// write replaces everything and takes no precondition, so the deployed schema is read again just before the write and compared
/// again after it. Two writes in the same moment can still overwrite each other: only one person should deploy at a time.
/// </summary>
public sealed class SchemaDeployer(ISchemaStore schema, ISchemaWriter writer, ZedSchemaValidator validator, SpiceDbOptions engine)
{
    private const int CompareAttempts = 3;

    /// <param name="schemaPath">The compiled schema, in the folder that also holds its source files and every team's entry.</param>
    /// <param name="approval">The code from an earlier run, or <c>null</c>.</param>
    /// <param name="checkOnly">Never write.</param>
    /// <param name="announce">Called with every change before anything is written.</param>
    /// <param name="ct">Cancels the run.</param>
    /// <exception cref="SchemaRefusedException">Nothing was written, or the result could not be confirmed; the message says which.</exception>
    public async Task<DeployResult> RunAsync(
        string schemaPath, string? approval, bool checkOnly, Func<IReadOnlyList<SchemaChange>, Task> announce, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(announce);
        // Read once: these bytes are what is validated, compared, approved and written.
        var folder = await SchemaFolder.ReadAsync(schemaPath, ct).ConfigureAwait(false);
        await validator.ValidateAsync(folder, ct).ConfigureAwait(false);
        var parsed = folder.Parse();
        var violations = TeamSchemaRules.Violations(parsed.Schema, parsed.Ownership, parsed.Sources);
        if (violations.Count > 0)
            throw new SchemaRefusedException($"The schema breaks the rules between teams. Approval cannot override this.{string.Concat(violations.Select(v => $"{Environment.NewLine}  {v}"))}");
        var text = folder.Text;

        var (live, plan) = await CompareAsync(text, ct).ConfigureAwait(false);
        if (plan.Missing.Count > 0)
            throw new SchemaRefusedException($"The new schema lacks {string.Join(", ", plan.Missing)}, which this application uses. Approval cannot override this.");
        if (plan.Changes.Count == 0) return new DeployResult(DeployOutcome.NothingToDeploy);

        await announce(plan.Changes).ConfigureAwait(false);

        var code = SchemaApproval.CodeFor(engine.Endpoint, live, folder.Schema);
        // A code that does not match was given for something else, so it is refused even when these changes would need none.
        if (approval is null ? plan.NeedsApproval : approval != code) return new DeployResult(DeployOutcome.ApprovalNeeded, code);
        if (checkOnly) return new DeployResult(DeployOutcome.Deployable);

        if (await schema.ReadAsync(ct).ConfigureAwait(false) != live)
            throw new SchemaRefusedException("The live schema changed during this run. Nothing was written. Run the command again.");

        await WriteAsync(text, ct).ConfigureAwait(false);
        return new DeployResult(DeployOutcome.Deployed);
    }

    /// <summary>Compares against one state of the deployed schema: its text must be the same before and after.</summary>
    private async Task<(string? Live, SchemaChangePlan Plan)> CompareAsync(string text, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= CompareAttempts; attempt++)
        {
            var live = await schema.ReadAsync(ct).ConfigureAwait(false);
            var differences = await schema.CompareAsync(text, ct).ConfigureAwait(false);
            var definitions = await schema.ReflectAsync(ct).ConfigureAwait(false);
            var traced = new List<SchemaDifference>();
            foreach (var difference in differences)
                traced.Add(difference with { AffectsElsewhere = await AffectedElsewhereAsync(difference, definitions, ct).ConfigureAwait(false) });
            if (await schema.ReadAsync(ct).ConfigureAwait(false) == live)
                return (live, SchemaChangePlan.Create(live, definitions, traced));
        }

        throw new SchemaRefusedException("The live schema keeps changing. Nothing was written. Run the command again when nobody else is deploying.");
    }

    /// <summary>
    /// The permissions under another prefix that are computed from what this difference changes or removes. Nothing is computed yet
    /// from something new; whether a rule already names it is the plan's own check.
    /// </summary>
    private async Task<IReadOnlyList<string>> AffectedElsewhereAsync(
        SchemaDifference difference, IReadOnlyList<ReflectedDefinition> live, CancellationToken ct)
    {
        IEnumerable<string> members = difference.Kind switch
        {
            SchemaDifferenceKind.TypeRemoved => live.Where(d => d.Name == difference.Owner).SelectMany(d => d.Relations.Select(r => r.Name).Concat(d.Permissions)),
            SchemaDifferenceKind.RelationRemoved or SchemaDifferenceKind.PermissionRemoved or SchemaDifferenceKind.Other => difference.Member is { } member ? [member] : [],
            _ => [],
        };

        var affected = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in members)
        {
            var dependents = await schema.DependentsAsync(new SchemaMember(difference.Owner, name), ct).ConfigureAwait(false);
            affected.UnionWith(dependents.Where(d => SchemaNames.PrefixOf(d.Type) != SchemaNames.PrefixOf(difference.Owner)).Select(d => d.ToString()));
        }

        return affected.ToList();
    }

    private async Task WriteAsync(string text, CancellationToken ct)
    {
        AuthorizationUnavailableException? unanswered = null;
        try
        {
            await writer.WriteAsync(text, ct).ConfigureAwait(false);
        }
        catch (AuthorizationUnavailableException ex) when (ex.IsTransient)
        {
            unanswered = ex; // it may have been applied; the comparison below tells
        }
        catch (AuthorizationUnavailableException ex)
        {
            throw new SchemaRefusedException($"SpiceDB refused the schema, so nothing was written: {ex.Message}", ex);
        }

        IReadOnlyList<SchemaDifference> remaining;
        try
        {
            remaining = await schema.CompareAsync(text, ct).ConfigureAwait(false);
        }
        catch (AuthorizationUnavailableException ex)
        {
            throw new SchemaRefusedException($"The schema was sent, but SpiceDB could not be read afterwards, so the result is unknown: {ex.Message} Run the command again.", ex);
        }

        if (remaining.Count == 0) return;
        throw unanswered is null
            ? new SchemaRefusedException("The live schema is not the one this command wrote. Someone else may have deployed at the same moment. Run the command again to see the differences.")
            : new SchemaRefusedException($"SpiceDB did not confirm the write, and the live schema is not the new one: {unanswered.Message} Run the command again.", unanswered);
    }
}
