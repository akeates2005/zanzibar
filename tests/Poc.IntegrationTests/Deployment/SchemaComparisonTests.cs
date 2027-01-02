using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.Infrastructure.SpiceDb;
using Poc.IntegrationTests.Fixtures;
using Poc.UnitTests.Authorization;

namespace Poc.IntegrationTests.Deployment;

/// <summary>What the real engine reports for each kind of difference, and how it is classified.</summary>
public sealed class SchemaComparisonTests : IAsyncLifetime
{
    private const string Spender = "relation spender: user | group#member";
    private const string Spend = "permission spend = spender + admin";
    private const string Weekdays = "caveat on_weekdays(weekday int) {\n    weekday < 6\n}\n";

    private NativeSpiceDbHost _host = null!;
    private SpiceDbConnection _connection = null!;
    private SpiceDbSchemaStore _schema = null!;

    private static CancellationToken Ct => CancellationToken.None;

    private static string Live => SpiceDbFixture.SchemaText;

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
    }

    private static string Edit(string text, string from, string to)
    {
        Assert.Contains(from, text, StringComparison.Ordinal);
        return text.Replace(from, to, StringComparison.Ordinal);
    }

    private async Task<SchemaChangePlan> PlanAsync(string candidate) =>
        SchemaChangePlan.Create(await _schema.ReadAsync(Ct), await _schema.ReflectAsync(Ct), await _schema.CompareAsync(candidate, Ct));

    [Fact]
    public async Task Against_an_empty_engine_every_type_is_new_and_nothing_the_application_uses_is_missing()
    {
        var plan = await PlanAsync(Live);

        Assert.False(plan.NeedsApproval);
        Assert.Empty(plan.Missing);
        Assert.Equal(SchemaModel.Load().Types.Keys.Select(t => $"new type '{t}'").Order(), plan.Changes.Select(c => c.Description).Order());
    }

    [Fact]
    public async Task A_permission_in_use_that_is_left_out_is_missing_on_an_empty_engine_and_on_a_current_one()
    {
        var candidate = Edit(Live, "permission top_up = admin\n", "");
        Assert.Equal(["permission 'top_up' on 'commerce/wallet'"], (await PlanAsync(candidate)).Missing);

        await _schema.WriteAsync(Live, Ct);
        Assert.Equal(["permission 'top_up' on 'commerce/wallet'"], (await PlanAsync(candidate)).Missing);
    }

    [Fact]
    public async Task The_same_schema_has_no_differences_whether_from_the_file_or_read_back()
    {
        await _schema.WriteAsync(Live, Ct);

        Assert.Empty(await _schema.CompareAsync(Live, Ct));
        Assert.Empty(await _schema.CompareAsync((await _schema.ReadAsync(Ct))!, Ct));
    }

    public static TheoryData<string, string, string, bool> Edits => new()
    {
        { Spender, Spender + "\n    relation auditor: user", "new relation 'auditor' on 'commerce/wallet'", false },
        { Spend, Spend + "\n    permission audit = admin", "new permission 'audit' on 'commerce/wallet'", false },
        { Spend, Spend + " + viewer", "changed rule of permission 'spend' on 'commerce/wallet'", true },
        { Spend, "permission spend = admin + spender", "changed rule of permission 'spend' on 'commerce/wallet'", true },
        { "permission top_up = admin\n", "", "removed permission 'top_up' on 'commerce/wallet'", true },
        { Spender, Spender + " | user:*", "'user:*' may now hold relation 'spender' on 'commerce/wallet'", true },
        { Spender, "relation spender: user","'group#member' may no longer hold relation 'spender' on 'commerce/wallet'", true },
        { Spender, "// Pays.\n    " + Spender, "changed comment on relation 'spender' on 'commerce/wallet'", true },
    };

    [Theory]
    [MemberData(nameof(Edits))]
    public async Task Each_edit_is_described_and_classified(string from, string to, string description, bool needsApproval)
    {
        await _schema.WriteAsync(Live, Ct);

        var change = Assert.Single((await PlanAsync(Edit(Live, from, to))).Changes);

        Assert.Equal(new SchemaChange(description, needsApproval), change);
    }

    [Fact]
    public async Task Removed_types_and_relations_need_approval()
    {
        await _schema.WriteAsync(Live + "\ndefinition logistics/parcel {\n    relation handler: user\n    relation packer: user\n}\n", Ct);

        Assert.Equal([new SchemaChange("removed type 'logistics/parcel'", true)], (await PlanAsync(Live)).Changes);
        Assert.Equal(
            [new SchemaChange("removed relation 'packer' on 'logistics/parcel'", true)],
            (await PlanAsync(Live + "\ndefinition logistics/parcel {\n    relation handler: user\n}\n")).Changes);
    }

    [Fact]
    public async Task Caveats_and_expiry_are_reported()
    {
        await _schema.WriteAsync(Live, Ct);
        var withCaveat = Weekdays + Edit(Live, Spender, Spender + " | user with on_weekdays");
        Assert.Equal(
            [new SchemaChange("'user with on_weekdays' may now hold relation 'spender' on 'commerce/wallet'", true), new SchemaChange("new caveat 'on_weekdays'", false)],
            (await PlanAsync(withCaveat)).Changes.OrderBy(c => c.Description, StringComparer.Ordinal));

        var expiring = "use expiration\n" + Edit(Live, Spender, Spender + " | user with expiration");
        Assert.True((await PlanAsync(expiring)).NeedsApproval);

        await _schema.WriteAsync(withCaveat, Ct);
        Assert.Equal(
            [new SchemaChange("changed rule of caveat 'on_weekdays'", true)],
            (await PlanAsync(Edit(withCaveat, "weekday < 6", "weekday < 8"))).Changes);
    }

    [Theory]
    [InlineData("owner->assist")]
    [InlineData("owner.any(assist)")]
    [InlineData("owner.all(assist)")]
    public async Task An_addition_that_brings_a_live_arrow_to_life_needs_approval(string rule)
    {
        const string Unrelated = "definition user {}\ndefinition area {\n    relation support: user\n}\ndefinition firm {\n    relation helper: user\n    permission assist = helper\n}\n";
        var live = Unrelated + $"definition crew {{\n    relation owner: firm | area\n    permission manage = {rule}\n}}\n";
        await _schema.WriteAsync(live, Ct);

        var plan = await PlanAsync(Edit(live, "    relation support: user\n", "    relation support: user\n    permission assist = support\n"));

        Assert.Equal([new SchemaChange("new permission 'assist' on 'area'", true)], plan.Changes);
    }
}
