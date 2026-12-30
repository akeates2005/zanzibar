using System.Net;
using Poc.Application.Authorization;
using Poc.IntegrationTests.Api;

namespace Poc.IntegrationTests.Preserve;

/// <summary>The one-off command that gives an empty system its first platform administrator.</summary>
public sealed class BootstrapCommandTests : PreserveTestBase
{
    private const string AdminTuple = "platform:main#administrator@user:priya";

    private async Task<CommandResult> RefusedAsync(Task<CommandResult> running, string because, string before)
    {
        var result = await running;
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(because, result.Error, StringComparison.Ordinal);
        Assert.Equal("", result.Output);
        Assert.Equal(before, await Stores.SnapshotAsync());
        return result;
    }

    [Fact]
    public async Task It_creates_one_user_and_one_audited_administrator_grant_and_nothing_else()
    {
        var result = await Stores.BootstrapAsync();

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal([Tuple(AdminTuple)], await Stores.TuplesAsync());
        Assert.StartsWith("Users: ", Assert.Single(await Stores.RowsAsync("Users", "Customers", "Domains", "Wallets", "Subscriptions", "Groups", "OutboxMessages")), StringComparison.Ordinal);
        var audit = Assert.Single(await Stores.RowsAsync("GrantAudit"));
        foreach (var part in new[] { "Grant", "platform", "main", "administrator", "priya", "system", "Applied" })
            Assert.Contains($"|{part}|", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_waiting_API_becomes_ready_and_the_new_administrator_can_use_it()
    {
        await using var api = await Stores.StartApiAsync(waitUntilReady: false);
        await WaitForReasonAsync(api, "bootstrap-admin");

        await BootstrapAsync();

        await api.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));
        await CreateAsync(await api.ClientAsync("priya"), "/api/customers", "First Ltd");
    }

    [Fact]
    public async Task The_email_address_is_in_neither_the_output_nor_the_logs()
    {
        var result = await Stores.BootstrapAsync();

        Assert.Contains("'priya'", result.Output, StringComparison.Ordinal);
        Assert.NotEmpty(result.Logs); // the capture works, at every level
        foreach (var text in result.Logs.Select(l => l.Message + l.Exception).Append(result.Output).Append(result.Error))
            Assert.DoesNotContain(PreservedSystem.AdminEmail, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("priya")]
    [InlineData("sam")]
    public async Task It_refuses_a_system_that_already_has_an_administrator(string id)
    {
        await BootstrapAsync();
        await RefusedAsync(Stores.BootstrapAsync(id: id), "already holds data", await Stores.SnapshotAsync());
    }

    [Fact]
    public async Task It_refuses_when_only_SpiceDB_holds_data()
    {
        await Stores.WriteTuplesAsync([Tuple("customer:c1#parent@platform:main")]);
        await RefusedAsync(Stores.BootstrapAsync(), "SpiceDB already holds data", await Stores.SnapshotAsync());
    }

    [Fact]
    public async Task It_refuses_when_SpiceDB_has_lost_the_data_of_a_system_in_use()
    {
        await BootstrapAsync();
        await using (var api = await Stores.StartApiAsync())
            await CreateAsync(await api.ClientAsync("priya"), "/api/customers", "In use Ltd");
        await Stores.DeleteTuplesAsync(new RelationshipFilter("platform"));
        await Stores.DeleteTuplesAsync(new RelationshipFilter("customer"));

        await RefusedAsync(Stores.BootstrapAsync(), "database already holds data", await Stores.SnapshotAsync());
    }

    [Fact]
    public async Task An_interrupted_run_can_be_finished_for_the_same_user_only()
    {
        var interrupted = await Stores.BootstrapAsync(faults: f => f.WritesDown = true);
        Assert.NotEqual(0, interrupted.ExitCode);
        Assert.Contains("Run the same command again", interrupted.Error, StringComparison.Ordinal);
        Assert.Single(await Stores.RowsAsync("Users"));
        Assert.Empty(await Stores.TuplesAsync());

        await RefusedAsync(Stores.BootstrapAsync(id: "sam"), "database already holds data", await Stores.SnapshotAsync());

        var resumed = await Stores.BootstrapAsync();
        Assert.True(resumed.ExitCode == 0, resumed.Error);
        Assert.Equal([Tuple(AdminTuple)], await Stores.TuplesAsync());
        Assert.Single(await Stores.RowsAsync("Users"));
    }

    [Fact]
    public async Task An_administrator_who_revoked_themselves_before_anything_else_existed_can_be_restored()
    {
        await BootstrapAsync();
        await using (var api = await Stores.StartApiAsync())
            await (await (await api.ClientAsync("priya")).DeleteAsync("/api/access/grants?type=platform&id=main&relation=administrator&subjectType=user&subjectId=priya"))
                .ExpectAsync(HttpStatusCode.OK);
        Assert.Empty(await Stores.TuplesAsync());

        await BootstrapAsync();

        Assert.Equal([Tuple(AdminTuple)], await Stores.TuplesAsync());
    }

    [Fact]
    public async Task It_refuses_demo_mode() =>
        await RefusedAsync(Stores.BootstrapAsync(configure: s =>
        {
            s["Poc:StartupMode"] = "Demo";
            s["Poc:DatabasePath"] = null;
        }), "needs preserve mode", "");

    [Theory]
    [InlineData("Not An Id", "Priya Patel", "priya@zanzibar.example", "user id")]
    [InlineData("system", "The System", "system@zanzibar.example", "reserved")]
    [InlineData("priya", " ", "priya@zanzibar.example", "display name")]
    [InlineData("priya", "Priya Patel", "nonsense", "email address")]
    public async Task It_refuses_invalid_details(string id, string name, string email, string because) =>
        await RefusedAsync(Stores.BootstrapAsync(id, name, email), because, "");

    [Fact]
    public async Task It_refuses_wrong_usage_and_says_how_to_call_it()
    {
        foreach (var arguments in new string[][] { [], ["--id", "priya"], ["--id", "a", "--id", "b", "--name", "n"], ["--id", "a", "--name", "n", "--mail", "e@x"] })
            await RefusedAsync(Stores.BootstrapAsync(arguments), "Usage: bootstrap-admin", "");
    }

    [Fact]
    public async Task It_fails_and_creates_no_user_when_SpiceDB_cannot_be_reached() =>
        await RefusedAsync(Stores.BootstrapAsync(faults: f => f.Down = true), "SpiceDB could not complete the request", "");
}

/// <summary>Bootstrap against a SpiceDB that nobody has given a schema.</summary>
public sealed class BootstrapWithoutSchemaTests : PreserveTestBase
{
    protected override bool DeploySchema => false;

    [Fact]
    public async Task It_says_the_schema_is_missing_and_creates_no_user()
    {
        var result = await Stores.BootstrapAsync();

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("SpiceDB has no schema", result.Error, StringComparison.Ordinal);
        Assert.Empty(await Stores.RowsAsync());
        Assert.Null(await Stores.DeployedSchemaAsync());
    }
}
