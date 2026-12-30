using System.Net;
using Poc.Application.Authorization;
using Poc.IntegrationTests.Api;

namespace Poc.IntegrationTests.Preserve;

/// <summary>A running API in preserve mode: losing a store, the reasons it gives, and what it refuses.</summary>
public sealed class PreserveApiTests : PreserveTestBase
{
    /// <summary>With the watchdog off, only a health probe or the operation under test can notice a loss.</summary>
    private static void WithoutWatchdog(Dictionary<string, string?> settings) => settings["Poc:SchemaCheckInterval"] = "01:00:00";

    [Fact]
    public async Task Losing_the_engine_while_serving_stops_service_and_keeps_every_row()
    {
        await BootstrapAsync();
        await using var api = await Stores.StartApiAsync();
        var priya = await api.ClientAsync("priya");
        await CreateAsync(priya, "/api/customers", "Kept Ltd");
        var rows = await Stores.RowsAsync();

        await Stores.LoseEngineAsync();
        await WaitForReasonAsync(api, "SpiceDB has no schema");

        await (await priya.GetAsync("/api/tree")).ExpectProblemAsync(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(rows, await Stores.RowsAsync());
        Assert.Null(await Stores.DeployedSchemaAsync()); // and nothing was rebuilt
    }

    [Fact]
    public async Task Losing_the_engine_and_putting_only_the_schema_back_is_noticed_and_a_restore_brings_it_back()
    {
        await BootstrapAsync();
        await using var api = await Stores.StartApiAsync(configure: WithoutWatchdog);
        var backup = await Stores.TuplesAsync();
        var rows = await Stores.RowsAsync();

        await Stores.LoseEngineAsync();
        await Stores.DeploySchemaAsync(); // before anything has checked
        await WaitForReasonAsync(api, "SpiceDB is empty");

        Assert.Empty(await Stores.TuplesAsync());
        Assert.Equal(rows, await Stores.RowsAsync());

        await Stores.WriteTuplesAsync(backup);
        await api.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));
        await (await (await api.ClientAsync("priya")).GetAsync("/api/system/outbox")).ExpectAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Health_and_refused_requests_give_the_same_reason_and_it_names_no_object_user_or_key()
    {
        await BootstrapAsync();
        await Stores.DeleteTuplesAsync(new RelationshipFilter("platform"));
        await using var api = await Stores.StartApiAsync(waitUntilReady: false);

        var reason = await WaitForReasonAsync(api, "SpiceDB is empty");
        var problem = await (await (await api.ClientAsync("priya")).GetAsync("/api/tree")).ExpectProblemAsync(HttpStatusCode.ServiceUnavailable);

        Assert.Equal(reason, problem.GetProperty("detail").GetString());
        foreach (var secret in new[] { "priya", "Priya", PreservedSystem.AdminEmail, Stores.Engine.PresharedKey, Stores.DatabasePath })
            Assert.DoesNotContain(secret, reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_is_refused_with_a_code_and_changes_nothing()
    {
        await BootstrapAsync();
        await using var api = await Stores.StartApiAsync();
        var before = await Stores.SnapshotAsync();

        await (await (await api.ClientAsync("priya")).PostJsonAsync("/api/system/reset")).ExpectProblemAsync(HttpStatusCode.Conflict, code: "reset_disabled");

        Assert.Equal(before, await Stores.SnapshotAsync());
        var status = await (await (await api.ClientAsync("priya")).GetAsync("/api/system/outbox")).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("Preserve", status.GetProperty("startupMode").GetString());
        Assert.True(status.GetProperty("ready").GetBoolean());
    }

    [Fact]
    public async Task Repair_is_refused_and_every_relationship_kept_when_the_database_has_lost_its_data()
    {
        await BootstrapAsync();
        await using var api = await Stores.StartApiAsync(configure: WithoutWatchdog);
        var priya = await api.ClientAsync("priya");
        await CreateAsync(priya, "/api/customers", "Kept Ltd");
        var tuples = await Stores.TuplesAsync();
        Assert.Contains(tuples, t => t.Relation == "parent"); // what an unguarded repair would delete
        await Stores.LoseDatabaseRowsAsync();

        await (await priya.PostJsonAsync("/api/system/reconcile?repair=true")).ExpectProblemAsync(HttpStatusCode.Conflict, code: "store_empty");

        Assert.Equal(tuples, await Stores.TuplesAsync());
    }

    [Fact]
    public async Task Repair_restores_a_missing_parent_but_not_a_missing_grant()
    {
        await BootstrapAsync();
        await using var api = await Stores.StartApiAsync();
        var priya = await api.ClientAsync("priya");
        var customer = await CreateAsync(priya, "/api/customers", "Drifting Ltd");
        await (await priya.PutJsonAsync($"/api/access/grants?type=customer&id={customer}", new { relation = "viewer", subject = new { type = "user", id = "priya" } }))
            .ExpectAsync(HttpStatusCode.OK);
        await Stores.DeleteTuplesAsync(new RelationshipFilter("customer", customer));

        var report = await (await priya.PostJsonAsync("/api/system/reconcile?repair=true")).ExpectAsync(HttpStatusCode.OK);

        Assert.True(report.GetProperty("inSync").GetBoolean());
        Assert.Equal([Tuple($"customer:{customer}#parent@platform:main")], (await Stores.TuplesAsync()).Where(t => t.Resource.Type == "customer"));
    }
}

/// <summary>Settings that contradict each other stop the API before it reads or changes either store.</summary>
public sealed class StartupModeSettingTests : PreserveTestBase
{
    [Fact]
    public async Task Demo_mode_with_a_database_file_refuses_to_start_and_wipes_nothing()
    {
        await BootstrapAsync();
        var before = await Stores.SnapshotAsync();

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Stores.StartApiAsync(configure: s => s["Poc:StartupMode"] = null)); // the setting was lost

        Assert.Contains("Poc:DatabasePath is set but Poc:StartupMode is Demo", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, await Stores.SnapshotAsync());
    }

    [Fact]
    public async Task Preserve_mode_without_a_database_file_refuses_to_start()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Stores.StartApiAsync(configure: s => s["Poc:DatabasePath"] = null));
        Assert.Contains("Poc:DatabasePath is not configured", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Keep")]
    [InlineData("7")]
    public async Task An_unknown_mode_refuses_to_start_and_names_the_setting(string mode)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Stores.StartApiAsync(configure: s => s["Poc:StartupMode"] = mode));
        Assert.Contains("Poc:StartupMode", error.ToString(), StringComparison.Ordinal);
    }
}
