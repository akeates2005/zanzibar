using Poc.Application.Authorization;
using Poc.Application.Registry;

namespace Poc.Infrastructure.Deployment;

/// <summary>
/// Makes the ownership registry in SpiceDB equal to the teams' entries in the schema folder. What the entries do not say is
/// deleted, so a tuple written by hand lasts until the next run. That is how an emergency works: delete the client's tuple at
/// once, then take the client out of <c>team.yaml</c>, or the next run puts it back.
/// </summary>
public sealed class RegistrySync(SchemaGate gate, ISchemaStore schema, IRelationshipStore tuples)
{
    /// <summary>The engine's default limit for one write (<c>--write-relationships-max-updates-per-call</c>).</summary>
    private const int UpdatesPerWrite = 1000;

    /// <returns>The changes, deletions first; they have been applied unless <paramref name="checkOnly"/>.</returns>
    /// <exception cref="SchemaRefusedException">Nothing was written; the message says why.</exception>
    public async Task<IReadOnlyList<RelationshipUpdate>> RunAsync(
        string schemaPath, bool checkOnly, Func<IReadOnlyList<RelationshipUpdate>, Task> announce, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(announce);
        var (folder, ownership) = await gate.CheckAsync(schemaPath, ct).ConfigureAwait(false);
        // The entries name types and permissions of the folder's schema, so they mean nothing on an engine with another one.
        if (await schema.ReadAsync(ct).ConfigureAwait(false) is null || (await schema.CompareAsync(folder.Text, ct).ConfigureAwait(false)).Count > 0)
            throw new SchemaRefusedException("The live schema is not the one in this folder. Nothing was written. Run deploy-schema first.");

        var wanted = OwnershipRegistry.TuplesFor(ownership);
        var held = new HashSet<Relationship>();
        foreach (var type in OwnershipRegistry.Types)
            held.UnionWith(await tuples.ReadAsync(new RelationshipFilter(type), ct).ConfigureAwait(false));

        var forgotten = OwnershipRegistry.TeamsIn(held).Except(ownership.Teams.Select(t => t.Id)).Except(ownership.RetiredTeams).Order(StringComparer.Ordinal).ToList();
        if (forgotten.Count > 0)
            throw new SchemaRefusedException(
                $"The registry holds '{string.Join("', '", forgotten)}', which has no folder and is not in '{SchemaFolder.RetiredFile}'. Add it there, so that the id is never used again. Nothing was written.");

        var updates = held.Except(wanted).OrderBy(t => t.ToString(), StringComparer.Ordinal).Select(RelationshipUpdate.Delete)
            .Concat(wanted.Except(held).OrderBy(t => t.ToString(), StringComparer.Ordinal).Select(RelationshipUpdate.Touch)).ToList();
        await announce(updates).ConfigureAwait(false);
        if (!checkOnly)
        {
            // One write in practice. In a larger one access is taken away before any is given.
            foreach (var part in updates.Chunk(UpdatesPerWrite)) await tuples.WriteAsync(part, ct).ConfigureAwait(false);
        }

        return updates;
    }
}
