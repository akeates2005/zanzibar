using System.Globalization;
using Microsoft.Extensions.Configuration;
using Poc.Api.Hosting;
using Poc.Application.Authorization;
using Poc.Infrastructure.SpiceDb;
using Poc.IntegrationTests.Fixtures;
using Poc.IntegrationTests.Platform;

namespace Poc.IntegrationTests.Deployment;

/// <summary>The command that writes the teams' entries into SpiceDB, against a real one and the real <c>zed</c>.</summary>
public sealed class SyncRegistryCommandTests : IAsyncLifetime
{
    private const string Logistics = """

        definition logistics/parcel {
            relation parent: customer
            relation handler: user

            permission admin = parent->admin
            permission view = handler + admin
            permission manage_access = admin
        }

        """;

    private const string Commerce = """
        id: team-c
        prefix: commerce
        owners: [ann]
        clients: [c-api]
        deployers: [c-ci]
        exports:
          commerce/wallet: [spend]
          commerce/subscription: [view]
        """;

    private const string UsesWallet = "id: team-s\nprefix: logistics\nclients: [s-api]\nuses: [commerce/wallet]\n";

    private static readonly string[] Everything =
    [
        "authz/export:commerce/wallet|spend#reader@authz/team:team-s",
        "authz/namespace:_shared#reader@authz/team:team-c",
        "authz/namespace:_shared#reader@authz/team:team-s",
        "authz/namespace:commerce#owner@authz/team:team-c",
        "authz/namespace:logistics#owner@authz/team:team-s",
        "authz/team:team-c#client@authz/client:c-api",
        "authz/team:team-c#deployer@authz/client:c-ci",
        "authz/team:team-c#owner@user:ann",
        "authz/team:team-s#client@authz/client:s-api",
    ];

    private static readonly string WithCommerceOnly = SchemaFolderFiles.WithOnlyTeam(SpiceDbFixture.SchemaText, "commerce");

    private readonly string _files = Directory.CreateTempSubdirectory("poc-registry-").FullName;
    private NativeSpiceDbHost _host = null!;
    private SpiceDbConnection _connection = null!;
    private SpiceDbRelationshipStore _tuples = null!;

    private static CancellationToken Ct => CancellationToken.None;

    public async Task InitializeAsync()
    {
        _host = await NativeSpiceDbHost.StartAsync();
        _connection = SpiceDbFixture.NewConnection(_host);
        _tuples = new SpiceDbRelationshipStore(_connection);
        await WriteEntryAsync("commerce", Commerce);
        await WriteEntryAsync("logistics", UsesWallet);
        await UseSchemaAsync(WithCommerceOnly + Logistics);
    }

    public async Task DisposeAsync()
    {
        _connection.Dispose();
        await _host.DisposeAsync();
        Directory.Delete(_files, recursive: true);
    }

    private async Task UseSchemaAsync(string schema)
    {
        await SchemaFolderFiles.WriteAsync(_files, schema);
        await new SpiceDbSchemaStore(_connection).WriteAsync(await File.ReadAllTextAsync(Path.Combine(_files, "schema.zed")), Ct);
    }

    private async Task WriteEntryAsync(string team, string entry)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_files, "teams", team)).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "team.yaml"), entry);
    }

    private async Task<(int Exit, string Output, string Error)> RunAsync(params string[] arguments)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Poc:SpiceDb:Endpoint"] = _host.Endpoint,
            ["Poc:SpiceDb:PresharedKey"] = _host.PresharedKey,
            ["Poc:SpiceDb:AllowInsecureTransport"] = "true",
        };
        await using var output = new StringWriter(CultureInfo.InvariantCulture);
        await using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await SyncRegistryCommand.RunAsync(
            arguments, new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), output, error);
        return (exit, output.ToString(), error.ToString());
    }

    private Task<(int Exit, string Output, string Error)> SyncAsync(params string[] more) =>
        RunAsync(["--schema", Path.Combine(_files, "schema.zed"), .. more]);

    private async Task<string> SucceedsAsync(params string[] more)
    {
        var (exit, output, error) = await SyncAsync(more);
        Assert.True(exit == 0, output + error);
        return output;
    }

    private async Task<string> RefusedAsync()
    {
        var before = await HeldAsync();
        var (exit, _, error) = await SyncAsync();
        Assert.Equal(1, exit);
        Assert.Equal(before, await HeldAsync());
        return error;
    }

    private async Task<string[]> HeldAsync()
    {
        var held = new List<string>();
        foreach (var type in new[] { "authz/team", "authz/namespace", "authz/export" })
            held.AddRange((await _tuples.ReadAsync(new RelationshipFilter(type), Ct)).Select(t => t.ToString()));
        return [.. held.Order(StringComparer.Ordinal)];
    }

    private static string[] Changes(string output) =>
        [.. output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("  ", StringComparison.Ordinal)).Select(l => l.Trim())];

    [Fact]
    public async Task The_entries_become_tuples_and_a_second_run_changes_nothing()
    {
        Assert.Equal(Everything.Select(t => "+ " + t), Changes(await SucceedsAsync()));
        Assert.Equal(Everything, await HeldAsync());

        Assert.Contains("already matches", await SucceedsAsync(), StringComparison.Ordinal);
        Assert.Equal(Everything, await HeldAsync());
    }

    [Fact]
    public async Task Check_lists_the_changes_and_writes_nothing()
    {
        var output = await SucceedsAsync("--check");

        Assert.Equal(Everything.Select(t => "+ " + t), Changes(output));
        Assert.Contains("nothing was written", output, StringComparison.Ordinal);
        Assert.Empty(await HeldAsync());
    }

    [Fact]
    public async Task What_the_entries_no_longer_say_is_taken_away()
    {
        await SucceedsAsync();
        await WriteEntryAsync("logistics", "id: team-s\nprefix: logistics\nclients: [s-new]\n");

        Assert.Equal(
            [
                "- authz/export:commerce/wallet|spend#reader@authz/team:team-s",
                "- authz/team:team-s#client@authz/client:s-api",
                "+ authz/team:team-s#client@authz/client:s-new",
            ],
            Changes(await SucceedsAsync()));
        Assert.DoesNotContain("authz/team:team-s#client@authz/client:s-api", await HeldAsync());
    }

    [Fact]
    public async Task A_tuple_changed_by_hand_lasts_until_the_next_run()
    {
        await SucceedsAsync();
        await _tuples.WriteAsync(
            [
                RelationshipUpdate.Touch(new(new("authz/team", "team-c"), "client", new("authz/client", "stranger"))),
                RelationshipUpdate.Delete(new(new("authz/team", "team-s"), "client", new("authz/client", "s-api"))),
            ], Ct);

        Assert.Equal(
            ["- authz/team:team-c#client@authz/client:stranger", "+ authz/team:team-s#client@authz/client:s-api"],
            Changes(await SucceedsAsync()));
        Assert.Equal(Everything, await HeldAsync());
    }

    [Fact]
    public async Task A_team_is_removed_only_once_its_id_is_retired_and_nobody_gets_that_id_again()
    {
        await SucceedsAsync();
        Directory.Delete(Path.Combine(_files, "teams", "logistics"), recursive: true);
        await UseSchemaAsync(WithCommerceOnly);
        Assert.Contains("'team-s', which has no folder", await RefusedAsync(), StringComparison.Ordinal);

        await File.WriteAllTextAsync(Path.Combine(_files, "core", "retired-teams.yaml"), "teams: [team-s]\n");
        await SucceedsAsync();
        Assert.Equal(Everything.Where(t => !t.Contains("team-s", StringComparison.Ordinal)), await HeldAsync());

        await WriteEntryAsync("logistics", "id: team-s\nprefix: logistics\n");
        await UseSchemaAsync(WithCommerceOnly + Logistics);
        Assert.Contains("'team-s' belonged to a team that is gone", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Application_tuples_are_left_alone()
    {
        var grant = new Relationship(new("customer", "acme"), "viewer", SubjectRef.User("ann"));
        await _tuples.WriteAsync([RelationshipUpdate.Touch(grant)], Ct);

        await SucceedsAsync();

        Assert.Equal([grant], await _tuples.ReadAsync(new RelationshipFilter("customer"), Ct));
    }

    [Fact]
    public async Task A_folder_whose_schema_is_not_live_is_refused()
    {
        await SchemaFolderFiles.WriteAsync(_files, WithCommerceOnly + Logistics.Replace("handler", "carrier", StringComparison.Ordinal));
        Assert.Contains("Run deploy-schema first", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Entries_that_break_a_rule_are_refused()
    {
        await WriteEntryAsync("logistics", "id: team-s\nprefix: logistics\nclients: [c-api]\n");
        Assert.Contains("More than one team lists the client 'c-api'", await RefusedAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task More_changes_than_one_write_may_hold_are_all_applied()
    {
        var clients = Enumerable.Range(0, 1100).Select(i => $"s-{i}").ToList();
        await WriteEntryAsync("logistics", $"id: team-s\nprefix: logistics\nclients: [{string.Join(", ", clients)}]\n");
        await SucceedsAsync();

        var held = await _tuples.ReadAsync(new RelationshipFilter("authz/team", "team-s"), Ct);
        Assert.Equal(clients.Order(StringComparer.Ordinal), held.Select(t => t.Subject.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Wrong_usage_says_how_to_call_it()
    {
        foreach (var arguments in new string[][] { [], ["--check"], ["--schema"], ["--schema", ""], ["--schema", "a", "--force"], ["--schema", "a", "--check", "b"] })
        {
            var (exit, _, error) = await RunAsync(arguments);
            Assert.Equal(2, exit);
            Assert.Contains("Usage: sync-registry", error, StringComparison.Ordinal);
        }
    }
}
