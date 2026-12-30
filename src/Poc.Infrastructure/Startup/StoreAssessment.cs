using Microsoft.EntityFrameworkCore;
using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.Infrastructure.Persistence;

namespace Poc.Infrastructure.Startup;

public enum StoreState
{
    /// <summary>The schema is usable and both stores hold data.</summary>
    Serve,

    /// <summary>SpiceDB holds no schema.</summary>
    SchemaMissing,

    /// <summary>SpiceDB holds a schema that lacks something this application uses.</summary>
    SchemaIncomplete,

    /// <summary>Both stores are empty.</summary>
    NotBootstrapped,

    /// <summary>The database holds data and SpiceDB holds none.</summary>
    EngineEmpty,

    /// <summary>SpiceDB holds data and the database holds none.</summary>
    DatabaseEmpty,
}

/// <param name="State">What was found.</param>
/// <param name="Reason">Why the system may not serve, safe to show to anyone; <c>null</c> when it may.</param>
public sealed record StoreFinding(StoreState State, string? Reason);

/// <summary>
/// Decides whether the two stores may be served in preserve mode. Start-up, the watchdog, repair and bootstrap all ask here.
/// It only reads. "Holds data" means any row in any table, or any tuple on a type this application uses: tuples on another
/// team's types say nothing about this application's data. It finds a store that lost everything, not one that lost a part.
/// </summary>
public sealed class StoreAssessment(ISchemaStore schema, IRelationshipReader tuples, IDbContextFactory<PocDbContext> factory)
{
    private const int GapsNamed = 5;

    public async Task<StoreFinding> RunAsync(CancellationToken ct)
    {
        var model = AccessModel.FromSchema(await schema.ReflectAsync(ct).ConfigureAwait(false));
        if (!model.IsLoaded)
            return new StoreFinding(StoreState.SchemaMissing, "SpiceDB has no schema. Deploy the schema; the system never writes it in this mode.");

        var gaps = SchemaRequirements.MissingFrom(model);
        if (gaps.Count > 0)
        {
            var more = gaps.Count > GapsNamed ? $" and {gaps.Count - GapsNamed} more" : "";
            return new StoreFinding(StoreState.SchemaIncomplete, $"The schema in SpiceDB lacks {string.Join(", ", gaps.Take(GapsNamed))}{more}.");
        }

        return (await DatabaseHasDataAsync(ct).ConfigureAwait(false), await EngineHasDataAsync(ct).ConfigureAwait(false)) switch
        {
            (true, true) => new StoreFinding(StoreState.Serve, null),
            (false, false) => new StoreFinding(StoreState.NotBootstrapped, "The system is empty. Run the bootstrap-admin command to create its first administrator."),
            (true, false) => new StoreFinding(StoreState.EngineEmpty,
                "SpiceDB is empty but the database holds data. Nothing has been changed. Restore SpiceDB, or run bootstrap-admin again if it was interrupted."),
            (false, true) => new StoreFinding(StoreState.DatabaseEmpty,
                "The database is empty but SpiceDB holds data. Nothing has been changed. Restore the database."),
        };
    }

    private async Task<bool> EngineHasDataAsync(CancellationToken ct)
    {
        foreach (var type in SchemaRequirements.TypesWithRelations)
        {
            if (await tuples.AnyAsync(new RelationshipFilter(type), ct).ConfigureAwait(false)) return true;
        }

        return false;
    }

    private async Task<bool> DatabaseHasDataAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Users.AnyAsync(ct).ConfigureAwait(false)
            || await db.Customers.AnyAsync(ct).ConfigureAwait(false)
            || await db.Domains.AnyAsync(ct).ConfigureAwait(false)
            || await db.Wallets.AnyAsync(ct).ConfigureAwait(false)
            || await db.Subscriptions.AnyAsync(ct).ConfigureAwait(false)
            || await db.Groups.AnyAsync(ct).ConfigureAwait(false)
            || await db.GrantAudit.AnyAsync(ct).ConfigureAwait(false)
            || await db.OutboxMessages.AnyAsync(ct).ConfigureAwait(false);
    }
}
