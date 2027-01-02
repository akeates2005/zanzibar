using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Poc.Api.Hosting;
using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.Infrastructure.SpiceDb;
using Poc.IntegrationTests.Api;
using Poc.IntegrationTests.Fixtures;
using Poc.IntegrationTests.Platform;
using Poc.IntegrationTests.Preserve;

namespace Poc.IntegrationTests.Deployment;

/// <summary>The one-off command that deploys a schema, against a real SpiceDB and the real <c>zed</c>.</summary>
public sealed partial class DeploySchemaCommandTests : IAsyncLifetime
{
    private const string Spend = "permission spend = spender + admin";
    private const string AuditPermission = Spend + "\n    permission audit = admin";
    private const string Parcel = "\ndefinition logistics/parcel {\n    relation handler: user\n}\n";

    private readonly string _files = Directory.CreateTempSubdirectory("poc-deploy-").FullName;
    private NativeSpiceDbHost _host = null!;
    private SpiceDbConnection _connection = null!;
    private SpiceDbSchemaStore _schema = null!;

    private static CancellationToken Ct => CancellationToken.None;

    private static string Current => SpiceDbFixture.SchemaText;

    private static string Widened => Edit(Spend, Spend + " + viewer");

    private string SchemaPath => Path.Combine(_files, "schema.zed");

    public async Task InitializeAsync()
    {
        _host = await NativeSpiceDbHost.StartAsync();
        _connection = SpiceDbFixture.NewConnection(_host);
        _schema = new SpiceDbSchemaStore(_connection);
    }

    public async Task DisposeAsync()
    {
        _connection.Dispose();
        await _host.DisposeAsync();
        Directory.Delete(_files, recursive: true);
    }

    [GeneratedRegex(@"^Approval code: ([0-9a-f]{16})\r?$", RegexOptions.Multiline)]
    private static partial Regex CodeLine();

    private static string Edit(string from, string to)
    {
        Assert.Contains(from, Current, StringComparison.Ordinal);
        return Current.Replace(from, to, StringComparison.Ordinal);
    }

    private static string CodeIn(CommandResult result) => CodeLine().Match(result.Output) is { Success: true } m
        ? m.Groups[1].Value
        : throw new InvalidOperationException("No approval code in: " + result.Output + result.Error);

    private async Task<CommandResult> RunAsync(
        string[] arguments, Action<FaultInjectingSchemaStore>? faults = null, Action<Dictionary<string, string?>>? configure = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Poc:SpiceDb:Endpoint"] = _host.Endpoint,
            ["Poc:SpiceDb:PresharedKey"] = _host.PresharedKey,
            ["Poc:SpiceDb:AllowInsecureTransport"] = "true",
        };
        configure?.Invoke(settings);
        using var logs = new CapturingLoggerProvider();
        await using var output = new StringWriter(CultureInfo.InvariantCulture);
        await using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await DeploySchemaCommand.RunAsync(arguments, new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), output, error, services =>
        {
            services.AddLogging(l => l.AddProvider(logs).AddFilter<CapturingLoggerProvider>(null, LogLevel.Trace));
            if (faults is null) return;
            var store = new FaultInjectingSchemaStore(_schema);
            faults(store);
            services.Replace(ServiceDescriptor.Singleton<ISchemaStore>(store));
            services.Replace(ServiceDescriptor.Singleton<ISchemaWriter>(store));
        });
        var result = new CommandResult(exit, output.ToString(), error.ToString(), logs.Entries);
        foreach (var text in result.Logs.Select(l => l.Message + l.Exception).Append(result.Output).Append(result.Error))
            Assert.DoesNotContain(_host.PresharedKey, text, StringComparison.Ordinal);
        return result;
    }

    /// <summary>
    /// Deploys the schema from a folder made of its parts. Unless a test copies the real ones, the validation files there assert
    /// nothing about roles, so that a schema the real ones would refuse can be deployed.
    /// </summary>
    private async Task<CommandResult> DeployAsync(string schema, string? code = null, bool check = false, Action<FaultInjectingSchemaStore>? faults = null)
    {
        await SchemaFolderFiles.WriteAsync(_files, schema);
        var result = await RunAsync(["--schema", SchemaPath, .. code is null ? Array.Empty<string>() : ["--approve", code], .. check ? ["--check"] : Array.Empty<string>()], faults);
        Assert.Contains(_host.Endpoint, result.Output, StringComparison.Ordinal);
        return result;
    }

    /// <summary>Runs something that must leave the deployed schema as it is.</summary>
    private async Task<CommandResult> UnchangedAsync(int exit, Func<Task<CommandResult>> run)
    {
        var before = await _schema.ReadAsync(Ct);
        var result = await run();
        Assert.True(exit == result.ExitCode, $"exit {result.ExitCode}: {result.Output}{result.Error}");
        Assert.Equal(before, await _schema.ReadAsync(Ct));
        return result;
    }

    private static void Succeeded(CommandResult result) => Assert.True(result.ExitCode == 0, result.Output + result.Error);

    private async Task AssertLiveIsAsync(string schema) => Assert.Empty(await _schema.CompareAsync(schema, Ct));

    // ---- Safe changes ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_first_deployment_needs_no_approval_and_a_second_has_nothing_to_do()
    {
        SchemaFolderFiles.CopyAllTo(_files);

        Succeeded(await RunAsync(["--schema", SchemaPath])); // the files that ship, as they are
        await AssertLiveIsAsync(Current);

        FaultInjectingSchemaStore? store = null;
        var again = await DeployAsync(Current, faults: f => store = f);
        Succeeded(again);
        Assert.Contains("nothing to deploy", again.Output, StringComparison.Ordinal);
        Assert.Equal(0, store!.Writes);
    }

    [Fact]
    public async Task A_new_permission_is_listed_and_deployed_and_a_check_only_lists_it()
    {
        await _schema.WriteAsync(Current, Ct);
        var candidate = Edit(Spend, AuditPermission);

        var check = await UnchangedAsync(0, () => DeployAsync(candidate, check: true));
        Assert.Contains("[safe] new permission 'audit' on 'commerce/wallet'", check.Output, StringComparison.Ordinal);

        Succeeded(await DeployAsync(candidate));
        await AssertLiveIsAsync(candidate);
    }

    // ---- Approval -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_changed_rule_is_listed_with_a_code_and_deployed_only_with_that_code()
    {
        await _schema.WriteAsync(Current, Ct);
        var candidate = Widened.Replace("permission top_up = admin", "permission top_up = admin\n    permission audit = admin", StringComparison.Ordinal);

        var refused = await UnchangedAsync(3, () => DeployAsync(candidate));
        Assert.Contains("[needs approval] changed rule of permission 'spend' on 'commerce/wallet'", refused.Output, StringComparison.Ordinal);
        Assert.Contains("[safe] new permission 'audit' on 'commerce/wallet'", refused.Output, StringComparison.Ordinal);
        Assert.Equal(CodeIn(refused), CodeIn(await UnchangedAsync(3, () => DeployAsync(candidate, check: true))));
        await UnchangedAsync(0, () => DeployAsync(candidate, CodeIn(refused), check: true));

        Succeeded(await DeployAsync(candidate, CodeIn(refused)));
        await AssertLiveIsAsync(candidate);
    }

    [Fact]
    public async Task Letting_everyone_hold_a_role_needs_approval()
    {
        await _schema.WriteAsync(Current, Ct);
        var refused = await UnchangedAsync(3, () => DeployAsync(Edit("relation support: user", "relation support: user:* | user")));
        Assert.Contains("[needs approval] 'user:*' may now hold relation 'support' on 'platform'", refused.Output, StringComparison.Ordinal);
        Assert.Contains("commerce/domain#support_view", refused.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("customer#support_view", refused.Output, StringComparison.Ordinal); // the platform's own type
    }

    [Fact]
    public async Task Letting_everyone_hold_a_role_on_a_teams_type_is_refused_outright()
    {
        await _schema.WriteAsync(Current, Ct);
        var refused = await UnchangedAsync(1, () => DeployAsync(Edit("relation spender: user", "relation spender: user:* | user")));
        Assert.Contains("'commerce/wallet#spender' is held by people", refused.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_teams_empty_type_is_not_dropped_without_approval()
    {
        await _schema.WriteAsync(Current + Parcel, Ct);
        var refused = await UnchangedAsync(3, () => DeployAsync(Current));
        Assert.Contains("[needs approval] removed type 'logistics/parcel'", refused.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_code_stops_working_when_the_file_changes_even_to_a_safe_change()
    {
        await _schema.WriteAsync(Current, Ct);
        var code = CodeIn(await DeployAsync(Widened));

        var edited = await UnchangedAsync(3, () => DeployAsync(Widened.Replace(Spend, AuditPermission, StringComparison.Ordinal), code));
        Assert.NotEqual(code, CodeIn(edited));
        await UnchangedAsync(3, () => DeployAsync(Edit(Spend, AuditPermission), code));
    }

    [Fact]
    public async Task A_code_stops_working_when_someone_else_changes_the_live_schema()
    {
        await _schema.WriteAsync(Current, Ct);
        var code = CodeIn(await DeployAsync(Widened));
        await _schema.WriteAsync(Current + Parcel, Ct);

        var refused = await UnchangedAsync(3, () => DeployAsync(Widened, code));

        Assert.Contains("removed type 'logistics/parcel'", refused.Output, StringComparison.Ordinal);
        Assert.NotEqual(code, CodeIn(refused));
    }

    [Fact]
    public async Task A_code_for_another_address_is_refused()
    {
        await _schema.WriteAsync(Current, Ct);
        await SchemaFolderFiles.WriteAsync(_files, Widened);
        // The same engine under another name, so the address is the only thing that differs.
        var elsewhere = await RunAsync(["--schema", SchemaPath], configure: s => s["Poc:SpiceDb:Endpoint"] = _host.Endpoint.Replace("127.0.0.1", "localhost", StringComparison.Ordinal));

        await UnchangedAsync(3, () => DeployAsync(Widened, CodeIn(elsewhere)));
    }

    // ---- Refusals that approval cannot override -------------------------------------------------------------------

    [Fact]
    public async Task A_failing_assertion_is_refused_and_shown()
    {
        await _schema.WriteAsync(Current, Ct);
        SchemaFolderFiles.CopyTo(_files, SchemaFolderFiles.CommerceRules);

        var refused = await UnchangedAsync(1, () => DeployAsync(Widened));

        Assert.Contains("commerce/wallet:probe#spend@user:wallet-viewer", refused.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_schema_without_something_the_application_uses_is_refused_with_or_without_a_code()
    {
        await _schema.WriteAsync(Current, Ct);
        var candidate = Edit("permission top_up = admin\n", "");
        var live = await _schema.ReadAsync(Ct);
        await SchemaFolderFiles.WriteAsync(_files, candidate);
        var code = SchemaApproval.CodeFor(_host.Endpoint, live, await File.ReadAllBytesAsync(SchemaPath));

        foreach (var given in new[] { null, code })
        {
            var refused = await UnchangedAsync(1, () => DeployAsync(candidate, given));
            Assert.Contains("lacks permission 'top_up' on 'commerce/wallet'", refused.Error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_approved_removal_of_a_type_that_holds_data_fails_with_the_engines_reason_and_keeps_the_data()
    {
        await _schema.WriteAsync(Current + Parcel, Ct);
        var tuples = new SpiceDbRelationshipStore(_connection);
        await tuples.WriteAsync([RelationshipUpdate.Touch(ValidationYaml.ParseTuple("logistics/parcel:p1#handler@user:bob"))], Ct);
        var code = CodeIn(await DeployAsync(Current));

        var refused = await UnchangedAsync(1, () => DeployAsync(Current, code));

        Assert.Contains("SpiceDB refused the schema", refused.Error, StringComparison.Ordinal);
        Assert.Contains("logistics/parcel", refused.Error, StringComparison.Ordinal);
        Assert.Single(await tuples.ReadAsync(new RelationshipFilter("logistics/parcel"), Ct));
    }

    // ---- Between teams --------------------------------------------------------------------------------------------

    /// <summary>A second team whose rule follows an arrow into commerce.</summary>
    private const string PaidParcel = """

        definition logistics/parcel {
            relation parent: customer
            relation payer: commerce/wallet
            relation handler: user | group#member

            permission admin = parent->admin
            permission view = handler + admin + payer->spend
            permission manage_access = admin
        }

        """;

    private async Task ExportSpendAsync()
    {
        await SchemaFolderFiles.WriteAsync(_files, Current + PaidParcel);
        await File.WriteAllTextAsync(Path.Combine(_files, "teams", "commerce", "team.yaml"), "id: team-commerce\nprefix: commerce\nexports:\n  commerce/wallet: [spend]\n");
    }

    [Fact]
    public async Task A_rule_that_reaches_into_another_team_is_refused_until_that_team_exports_it()
    {
        await _schema.WriteAsync(Current, Ct);

        var refused = await UnchangedAsync(1, () => DeployAsync(Current + PaidParcel));
        Assert.Contains("'logistics/parcel#view' depends on 'spend' of 'commerce/wallet', which team 'commerce' does not export.", refused.Error, StringComparison.Ordinal);

        await ExportSpendAsync();
        Succeeded(await DeployAsync(Current + PaidParcel));
        await AssertLiveIsAsync(Current + PaidParcel);
    }

    [Fact]
    public async Task A_change_that_reaches_another_teams_permissions_names_them_and_needs_approval()
    {
        await _schema.WriteAsync(Current + PaidParcel, Ct);
        await ExportSpendAsync();

        var refused = await UnchangedAsync(3, () => DeployAsync(Widened + PaidParcel));
        Assert.Contains(
            "[needs approval] changed rule of permission 'spend' on 'commerce/wallet'; outside its own types this changes logistics/parcel#view",
            refused.Output, StringComparison.Ordinal);

        // The same through a role that `spend` is computed from, two steps away.
        var role = await UnchangedAsync(3, () => DeployAsync(Edit("relation spender: user | group#member", "relation spender: user") + PaidParcel));
        Assert.Contains("hold relation 'spender' on 'commerce/wallet'; outside its own types this changes logistics/parcel#view", role.Output, StringComparison.Ordinal);

        // A change that reaches nobody else says so by naming nobody.
        var own = await UnchangedAsync(3, () => DeployAsync(Edit("permission top_up = admin", "permission top_up = spend") + PaidParcel));
        Assert.Contains("changed rule of permission 'top_up' on 'commerce/wallet'", own.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("outside its own types", own.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_removed_type_names_the_other_teams_permissions_that_were_computed_from_it()
    {
        const string Purse = "\ndefinition billing/purse {\n    relation parent: customer\n    relation payer: user\n    permission spend = payer\n}\n";
        await _schema.WriteAsync(Current + Purse + PaidParcel.Replace("commerce/wallet", "billing/purse", StringComparison.Ordinal), Ct);

        var refused = await UnchangedAsync(3, () => DeployAsync(Current));

        Assert.Contains("removed type 'billing/purse'; outside its own types this changes logistics/parcel#view", refused.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_permission_another_team_depends_on_cannot_be_renamed_away_even_with_a_code()
    {
        // Observed 2026-11-29: the engine accepts this and silently takes the parcel's viewers away.
        await _schema.WriteAsync(Current + PaidParcel, Ct);
        await ExportSpendAsync();
        var renamed = (Current + "\n").Replace("permission spend = spender + admin", "permission pay_out = spender + admin", StringComparison.Ordinal)
            .Replace("viewer + spend +", "viewer + pay_out +", StringComparison.Ordinal).Replace("create_subscription = spend", "create_subscription = pay_out", StringComparison.Ordinal);

        var refused = await UnchangedAsync(1, () => DeployAsync(renamed + PaidParcel, "0123456789abcdef"));

        Assert.Contains("failed validation", refused.Error, StringComparison.Ordinal);
    }

    // ---- Things that go wrong during a run ------------------------------------------------------------------------

    [Fact]
    public async Task A_live_schema_that_changes_after_the_comparison_is_not_overwritten()
    {
        FaultInjectingSchemaStore? store = null;
        await _schema.WriteAsync(Current, Ct);
        var result = await DeployAsync(Edit(Spend, AuditPermission), faults: f =>
        {
            store = f;
            // Reads 1 and 2 surround the comparison; read 3 is the one just before the write.
            f.BeforeRead = n => n == 3 ? _schema.WriteAsync(Current + Parcel, Ct) : Task.CompletedTask;
        });

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("live schema changed during this run", result.Error, StringComparison.Ordinal);
        Assert.Equal(0, store!.Writes);
        await AssertLiveIsAsync(Current + Parcel);
    }

    [Fact]
    public async Task A_comparison_disturbed_once_is_repeated_and_one_disturbed_every_time_is_given_up()
    {
        await _schema.WriteAsync(Current, Ct);
        var disturbed = await DeployAsync(Edit(Spend, AuditPermission), faults: f =>
            f.BeforeRead = n => n == 2 ? _schema.WriteAsync(Current + Parcel, Ct) : Task.CompletedTask);
        Assert.Equal(3, disturbed.ExitCode); // compared again, and now it would remove a type
        Assert.Contains("removed type 'logistics/parcel'", disturbed.Output, StringComparison.Ordinal);

        var constantly = await DeployAsync(Edit(Spend, AuditPermission), faults: f =>
            f.BeforeRead = n => _schema.WriteAsync(n % 2 == 0 ? Current : Current + Parcel, Ct));
        Assert.Equal(1, constantly.ExitCode);
        Assert.Contains("keeps changing", constantly.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_schema_overwritten_right_after_the_write_is_reported()
    {
        var result = await DeployAsync(Current, faults: f => f.AfterWrite = () => _schema.WriteAsync(Current + Parcel, Ct));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("not the one this command wrote", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_write_whose_answer_is_lost_succeeds_when_the_live_schema_matches()
    {
        Succeeded(await DeployAsync(Current, faults: f => f.LoseAnswerToWrite = true));
        await AssertLiveIsAsync(Current);
    }

    [Fact]
    public async Task A_write_that_never_arrives_is_reported()
    {
        var result = await UnchangedAsync(1, () => DeployAsync(Current, faults: f => f.DropWrite = true));
        Assert.Contains("did not confirm the write", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_engine_that_cannot_be_read_after_the_write_leaves_the_result_unknown()
    {
        var result = await DeployAsync(Current, faults: f => f.DownAfterWrite = true);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("the result is unknown", result.Error, StringComparison.Ordinal);
        Assert.Contains("Run the command again", result.Error, StringComparison.Ordinal);
    }

    // ---- Usage and settings ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Wrong_usage_says_how_to_call_it()
    {
        foreach (var arguments in new string[][] { [], ["--check"], ["--schema"], ["--schema", "a", "--schema", "b"], ["--schema", "a", "--approve"], ["--schema", "a", "--force"] })
        {
            var result = await RunAsync(arguments);
            Assert.Equal(2, result.ExitCode);
            Assert.Contains("Usage: deploy-schema", result.Error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_missing_file_an_engine_that_is_down_and_a_missing_key_are_refused_without_the_key()
    {
        Assert.Equal(1, (await RunAsync(["--schema", Path.Combine(_files, "absent.zed")])).ExitCode);

        await SchemaFolderFiles.WriteAsync(_files, Current);
        var down = await RunAsync(["--schema", SchemaPath], configure: s => s["Poc:SpiceDb:Endpoint"] = $"http://127.0.0.1:{NativeSpiceDbHost.FreePort()}");
        Assert.Equal(1, down.ExitCode);
        Assert.Contains("SpiceDB could not complete the request", down.Error, StringComparison.Ordinal);

        var keyless = await RunAsync(["--schema", SchemaPath], configure: s => s["Poc:SpiceDb:PresharedKey"] = null);
        Assert.Equal(1, keyless.ExitCode);
        Assert.Contains("preshared key is required", keyless.Error, StringComparison.Ordinal);
    }
}
