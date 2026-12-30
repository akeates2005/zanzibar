using Poc.Application.Common;
using Poc.Domain.Directory;
using Poc.Application.Persistence;
using Poc.Infrastructure;
using Poc.Infrastructure.Startup;
using Poc.IntegrationTests.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Poc.IntegrationTests.Preserve;

/// <summary>What the assessment finds in each combination of schema, database and SpiceDB.</summary>
public sealed class StoreAssessmentTests : PreserveTestBase
{
    private const string AdminTuple = "platform:main#administrator@user:priya";

    protected override bool DeploySchema => false;

    private async Task<PocHost> HostAsync()
    {
        var host = await Stores.CreateHostAsync();
        await host.EnsureDatabaseAsync();
        return host;
    }

    private static Task<StoreFinding> AssessAsync(PocHost host) => host.Get<StoreAssessment>().RunAsync(Ct);

    private static async Task AddUserAsync(PocHost host)
    {
        await using var scope = host.Scope();
        scope.ServiceProvider.GetRequiredService<IRepository<User>>().Add(User.Create("priya", "Priya Patel", "priya@zanzibar.example"));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task No_schema()
    {
        await using var host = await HostAsync();
        await AddUserAsync(host);

        var finding = await AssessAsync(host);

        Assert.Equal(StoreState.SchemaMissing, finding.State);
        Assert.Contains("no schema", finding.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_schema_that_lacks_a_permission_the_application_uses()
    {
        await Stores.DeploySchemaAsync(PreservedSystem.SchemaText.Replace("permission create_wallet = admin", "", StringComparison.Ordinal));
        await using var host = await HostAsync();

        var finding = await AssessAsync(host);

        Assert.Equal(StoreState.SchemaIncomplete, finding.State);
        Assert.Contains("permission 'create_wallet' on 'commerce/domain'", finding.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Both_stores_empty()
    {
        await Stores.DeploySchemaAsync();
        await using var host = await HostAsync();
        Assert.Equal(StoreState.NotBootstrapped, (await AssessAsync(host)).State);
    }

    [Fact]
    public async Task Only_the_database_holds_data()
    {
        await Stores.DeploySchemaAsync();
        await using var host = await HostAsync();
        await AddUserAsync(host);

        var finding = await AssessAsync(host);

        Assert.Equal(StoreState.EngineEmpty, finding.State);
        Assert.StartsWith("SpiceDB is empty", finding.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AdminTuple)]
    [InlineData("commerce/subscription:s1#parent@commerce/wallet:w1")] // the last type looked at
    public async Task Only_SpiceDB_holds_data(string tuple)
    {
        await Stores.DeploySchemaAsync();
        await Stores.WriteTuplesAsync([Tuple(tuple)]);
        await using var host = await HostAsync();

        var finding = await AssessAsync(host);

        Assert.Equal(StoreState.DatabaseEmpty, finding.State);
        Assert.StartsWith("The database is empty", finding.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Both_stores_hold_data()
    {
        await Stores.DeploySchemaAsync();
        await Stores.WriteTuplesAsync([Tuple(AdminTuple)]);
        await using var host = await HostAsync();
        await AddUserAsync(host);
        Assert.Equal(new StoreFinding(StoreState.Serve, null), await AssessAsync(host));
    }

    [Fact]
    public async Task Another_teams_tuples_do_not_count_as_this_applications_data()
    {
        await Stores.DeploySchemaAsync(PreservedSystem.SchemaText + "\ndefinition billing/invoice {\n    relation parent: customer\n}\n");
        await Stores.WriteTuplesAsync([Tuple("billing/invoice:i1#parent@customer:c1")]);
        await using var host = await HostAsync();
        await AddUserAsync(host);
        Assert.Equal(StoreState.EngineEmpty, (await AssessAsync(host)).State);
    }

    [Fact]
    public async Task Repair_is_refused_and_changes_nothing_while_SpiceDB_is_empty()
    {
        await Stores.DeploySchemaAsync();
        await using var host = await HostAsync();
        await AddUserAsync(host);
        var before = await Stores.SnapshotAsync();

        var refusal = await Assert.ThrowsAsync<ConflictException>(() => host.Get<ReconciliationRunner>().RunAsync(repair: true, Ct));

        Assert.Equal(ReconciliationRunner.StoreEmptyCode, refusal.Code);
        Assert.Equal(before, await Stores.SnapshotAsync());
    }
}
