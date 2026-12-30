using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Poc.Application.Authorization;
using Poc.Application.Projection;
using Poc.Infrastructure.Startup;
using Poc.IntegrationTests.Api;

namespace Poc.IntegrationTests.Preserve;

/// <summary>Start-up in preserve mode keeps what it finds, serves only when both stores hold data, and says why when it waits.</summary>
public sealed class PreserveStartupTests : PreserveTestBase
{
    [Fact]
    public async Task A_restart_keeps_a_group_a_grant_and_the_audit()
    {
        await BootstrapAsync();
        string customer;
        await using (var first = await Stores.StartApiAsync())
        {
            var priya = await first.ClientAsync("priya");
            customer = await CreateAsync(priya, "/api/customers", "Kept Ltd");
            await CreateAsync(priya, $"/api/customers/{customer}/groups", "Kept group");
            await (await priya.PutJsonAsync($"/api/access/grants?type=customer&id={customer}", new { relation = "viewer", subject = new { type = "user", id = "priya" } }))
                .ExpectAsync(HttpStatusCode.OK);
        }

        var before = await Stores.SnapshotAsync();
        Assert.Contains($"customer:{customer}#viewer@user:priya", before, StringComparison.Ordinal);
        Assert.Contains("Kept group", before, StringComparison.Ordinal);

        await using var second = await Stores.StartApiAsync();

        Assert.Equal(before, await Stores.SnapshotAsync()); // rows, audit and tuples, to the last value
        await (await (await second.ClientAsync("priya")).GetAsync($"/api/customers/{customer}")).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await HealthAsync(second, HttpStatusCode.OK)).GetProperty("reason").ValueKind);
    }

    [Fact]
    public async Task The_deployed_schema_is_left_alone_even_when_it_holds_types_this_application_does_not_know()
    {
        await Stores.DeploySchemaAsync(PreservedSystem.SchemaText + "\ndefinition billing/invoice {\n    relation parent: customer\n}\n");
        await BootstrapAsync();
        var before = await Stores.DeployedSchemaAsync();
        Assert.Contains("billing/invoice", before, StringComparison.Ordinal);

        await using var api = await Stores.StartApiAsync();

        Assert.Equal(before, await Stores.DeployedSchemaAsync());
    }

    [Fact]
    public async Task An_empty_system_waits_and_adds_nothing()
    {
        await using var api = await Stores.StartApiAsync(waitUntilReady: false);

        await WaitForReasonAsync(api, "bootstrap-admin");

        Assert.Equal("", await Stores.SnapshotAsync());
    }

    [Fact]
    public async Task With_SpiceDB_empty_it_waits_changes_nothing_and_serves_once_SpiceDB_is_restored()
    {
        await BootstrapAsync();
        var backup = await Stores.TuplesAsync();
        await Stores.DeleteTuplesAsync(new RelationshipFilter("platform"));
        var before = await Stores.SnapshotAsync();

        await using var api = await Stores.StartApiAsync(waitUntilReady: false);
        await WaitForReasonAsync(api, "SpiceDB is empty");
        Assert.Equal(before, await Stores.SnapshotAsync());

        await Stores.WriteTuplesAsync(backup);
        await api.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task With_the_database_empty_it_waits_and_changes_nothing()
    {
        await BootstrapAsync();
        await Stores.LoseDatabaseRowsAsync();
        var before = await Stores.SnapshotAsync();
        Assert.Equal("platform:main#administrator@user:priya", before);

        await using var api = await Stores.StartApiAsync(waitUntilReady: false);
        await WaitForReasonAsync(api, "The database is empty");

        Assert.Equal(before, await Stores.SnapshotAsync());
    }

    [Fact]
    public async Task Smaller_drift_is_served_and_reported()
    {
        await BootstrapAsync();
        string customer;
        await using (var first = await Stores.StartApiAsync())
            customer = await CreateAsync(await first.ClientAsync("priya"), "/api/customers", "Drifting Ltd");
        await Stores.DeleteTuplesAsync(new RelationshipFilter("customer", customer, "parent"));

        await using var second = await Stores.StartApiAsync();

        var report = await (await (await second.ClientAsync("priya")).PostJsonAsync("/api/system/reconcile")).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal([$"customer:{customer}#parent@platform:main"], report.GetProperty("missing").EnumerateArray().Select(m => m.GetString()!));
    }

    [Fact]
    public async Task A_change_waiting_from_before_the_restart_is_applied_before_it_is_ready()
    {
        await BootstrapAsync();
        await using (var first = await Stores.StartApiAsync())
        {
            first.Faults.WritesDown = true;
            await (await (await first.ClientAsync("priya")).PostJsonAsync("/api/customers", new { name = "Waiting Ltd" })).ExpectAsync(HttpStatusCode.Accepted);
        }

        Assert.DoesNotContain(await Stores.TuplesAsync(), t => t.Resource.Type == "customer");

        await using var host = await Stores.CreateHostAsync(); // no background worker, so only start-up can apply it
        Assert.True(await host.Get<IStoreStartup>().RunAsync(Ct));

        Assert.Single(await Stores.TuplesAsync(), t => t.Resource.Type == "customer" && t.Relation == "parent");
    }

    [Fact]
    public async Task It_is_not_ready_while_a_waiting_change_cannot_reach_the_engine()
    {
        await BootstrapAsync();
        await using (var first = await Stores.StartApiAsync())
        {
            first.Faults.WritesDown = true;
            await (await (await first.ClientAsync("priya")).PostJsonAsync("/api/customers", new { name = "Waiting Ltd" })).ExpectAsync(HttpStatusCode.Accepted);
        }

        await using var host = await Stores.CreateHostAsync();
        host.Faults.WritesDown = true;
        Assert.False(await host.Get<IStoreStartup>().RunAsync(Ct));
        Assert.Equal(RuntimeState.EngineUnavailable, host.Get<RuntimeState>().NotReadyReason);

        host.Faults.WritesDown = false;
        Assert.True(await host.Get<IStoreStartup>().RunAsync(Ct));
    }

    [Fact]
    public async Task It_is_not_ready_while_the_engine_cannot_be_reached()
    {
        await BootstrapAsync();
        await using var host = await Stores.CreateHostAsync();
        host.Faults.Down = true;

        Assert.False(await host.Get<IStoreStartup>().RunAsync(Ct));

        Assert.False(host.Get<RuntimeState>().IsReady);
        Assert.Equal(RuntimeState.EngineUnavailable, host.Get<RuntimeState>().NotReadyReason);
    }

    [Fact]
    public async Task A_change_that_has_failed_for_good_does_not_stop_a_restart_and_stays_visible()
    {
        await BootstrapAsync();
        await using (var first = await Stores.StartApiAsync())
        {
            first.Faults.PoisonWrite = updates => updates.Any(u => u.Relationship.Resource.Type == "customer");
            await (await (await first.ClientAsync("priya")).PostJsonAsync("/api/customers", new { name = "Poisoned Ltd" })).ExpectAsync(HttpStatusCode.Accepted);
            await EventuallyAsync(async () => (await first.Services.GetRequiredService<IOutboxInspector>().GetStatusAsync(Ct)).Failed == 1, "the change never failed for good");
        }

        await using var second = await Stores.StartApiAsync();

        var outbox = (await (await (await second.ClientAsync("priya")).GetAsync("/api/system/outbox")).ExpectAsync(HttpStatusCode.OK)).GetProperty("outbox");
        Assert.Equal("CustomerCreated", Assert.Single(outbox.GetProperty("failures").EnumerateArray()).GetProperty("type").GetString());
    }
}

/// <summary>Preserve start-up against a SpiceDB that nobody has given a schema.</summary>
public sealed class PreserveStartupWithoutSchemaTests : PreserveTestBase
{
    protected override bool DeploySchema => false;

    [Fact]
    public async Task It_waits_writes_no_schema_and_serves_once_one_is_deployed()
    {
        // A system that holds data, then loses its engine and gets the tuples back only together with the schema.
        await Stores.DeploySchemaAsync();
        await BootstrapAsync();
        var backup = await Stores.TuplesAsync();
        await Stores.LoseEngineAsync();

        await using var api = await Stores.StartApiAsync(waitUntilReady: false);
        await WaitForReasonAsync(api, "SpiceDB has no schema");
        Assert.Equal("schema-missing", (await HealthAsync(api, HttpStatusCode.ServiceUnavailable)).GetProperty("engine").GetString());
        Assert.Null(await Stores.DeployedSchemaAsync());

        await Stores.DeploySchemaAsync();
        await Stores.WriteTuplesAsync(backup);
        await api.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task It_waits_and_names_what_an_incomplete_schema_lacks()
    {
        await Stores.DeploySchemaAsync(PreservedSystem.SchemaText.Replace("permission create_wallet = admin", "", StringComparison.Ordinal));
        await using var api = await Stores.StartApiAsync(waitUntilReady: false);
        await WaitForReasonAsync(api, "permission 'create_wallet' on 'commerce/domain'");
    }
}
