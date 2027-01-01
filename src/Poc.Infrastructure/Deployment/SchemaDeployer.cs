using System.Text;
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

    /// <param name="schemaPath">The schema file, with its validation files beside it or in folders below it.</param>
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
        var bytes = await File.ReadAllBytesAsync(schemaPath, ct).ConfigureAwait(false);
        await validator.ValidateAsync(schemaPath, bytes, ct).ConfigureAwait(false);
        var text = Encoding.UTF8.GetString(bytes);

        var (live, plan) = await CompareAsync(text, ct).ConfigureAwait(false);
        if (plan.Missing.Count > 0)
            throw new SchemaRefusedException($"The new schema lacks {string.Join(", ", plan.Missing)}, which this application uses. Approval cannot override this.");
        if (plan.Changes.Count == 0) return new DeployResult(DeployOutcome.NothingToDeploy);

        await announce(plan.Changes).ConfigureAwait(false);

        var code = SchemaApproval.CodeFor(engine.Endpoint, live, bytes);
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
            if (await schema.ReadAsync(ct).ConfigureAwait(false) == live)
                return (live, SchemaChangePlan.Create(live, definitions, differences));
        }

        throw new SchemaRefusedException("The live schema keeps changing. Nothing was written. Run the command again when nobody else is deploying.");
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
