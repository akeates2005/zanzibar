using Poc.Application.Access;
using Poc.Application.Authorization;
using Poc.Application.Common;
using Poc.Infrastructure.SpiceDb;
using Poc.IntegrationTests.Fixtures;

namespace Poc.IntegrationTests.Adapter;

/// <summary>A private engine holding three teams' types, which the shared engine's schema does not have.</summary>
public sealed class SeveralTeamsFixture : IAsyncLifetime
{
    internal const string SchemaText = """
        definition user {}

        definition platform {
            relation administrator: user
            permission view = administrator
            permission manage_access = administrator
        }

        definition customer {
            relation parent: platform
            relation administrator: user
            permission admin = administrator + parent->manage_access
            permission view = admin
            permission manage_access = admin
        }

        definition billing/wallet {
            relation parent: customer
            relation spender: user
            relation backup: billing/wallet
            permission spend = spender + parent->admin
            permission view = spend
            permission manage_access = parent->admin
        }

        definition billing/tariff {
            relation parent: platform
            relation funded_by: shipping/depot
            permission view = parent->manage_access
            permission manage_access = parent->manage_access
        }

        definition shipping/depot {
            relation parent: customer | shipping/depot
            permission admin = parent->admin
            permission view = admin
            permission manage_access = admin
        }

        definition shipping/parcel {
            relation parent: customer | shipping/depot
            relation payer: billing/wallet
            relation tariff: billing/tariff
            relation recipient: customer
            permission view = parent->admin + payer->spend
            permission manage_access = parent->admin
        }
        """;

    private NativeSpiceDbHost? _host;
    private SpiceDbConnection? _connection;

    public IRelationshipStore Tuples { get; private set; } = null!;

    public IAuthorizer Authorizer { get; private set; } = null!;

    public StructuralRules Rules { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _host = await NativeSpiceDbHost.StartAsync();
        _connection = SpiceDbFixture.NewConnection(_host);
        var schema = new SpiceDbSchemaStore(_connection);
        await schema.WriteAsync(SchemaText, CancellationToken.None);
        var model = new AccessModelSource(schema);
        await model.LoadAsync(CancellationToken.None);
        Tuples = new SpiceDbRelationshipStore(_connection);
        Authorizer = new SpiceDbAuthorizer(_connection, Microsoft.Extensions.Logging.Abstractions.NullLogger<SpiceDbAuthorizer>.Instance);
        Rules = new StructuralRules(Tuples, new ObjectHierarchy(Tuples, model), model);
    }

    public async Task DisposeAsync()
    {
        _connection?.Dispose();
        if (_host is not null) await _host.DisposeAsync();
    }
}

/// <summary>
/// The same-customer rules against a real engine (NEXT-STEPS step 5). Each test has customers <c>c1</c> and <c>c2</c> of its
/// own. <see cref="WriteAsync"/> writes without asking the rules, to set up what is already in the engine.
/// </summary>
public sealed class StructuralRulesTests(SeveralTeamsFixture teams) : IClassFixture<SeveralTeamsFixture>, IAsyncLifetime
{
    private readonly string _u = SpiceDbFixture.Unique();

    private static CancellationToken Ct => CancellationToken.None;

    private ResourceRef C1 => new("customer", $"c1-{_u}");

    private ResourceRef C2 => new("customer", $"c2-{_u}");

    private static ResourceRef Main => new("platform", "main");

    public async Task InitializeAsync()
    {
        await WriteAsync(C1, "parent", Main);
        await WriteAsync(C2, "parent", Main);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private ResourceRef Wallet(string id) => new("billing/wallet", $"{id}-{_u}");

    private ResourceRef Tariff(string id) => new("billing/tariff", $"{id}-{_u}");

    private ResourceRef Depot(string id) => new("shipping/depot", $"{id}-{_u}");

    private ResourceRef Parcel(string id) => new("shipping/parcel", $"{id}-{_u}");

    private static Relationship Tuple(ResourceRef from, string relation, ResourceRef to) => new(from, relation, new SubjectRef(to.Type, to.Id));

    private Task<string> WriteAsync(ResourceRef from, string relation, ResourceRef to) =>
        teams.Tuples.WriteAsync([RelationshipUpdate.Touch(Tuple(from, relation, to))], Ct);

    private Task<string> DeleteAsync(ResourceRef from, string relation, ResourceRef to) =>
        teams.Tuples.WriteAsync([RelationshipUpdate.Delete(Tuple(from, relation, to))], Ct);

    private Task<StructuralPlan> AllowedAsync(ResourceRef from, string relation, ResourceRef to) =>
        teams.Rules.PlanAsync(Tuple(from, relation, to), Ct);

    private async Task RefusedAsync(string code, ResourceRef from, string relation, ResourceRef to) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<RuleViolationException>(() => AllowedAsync(from, relation, to))).Code);

    // ---- References -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_reference_to_another_teams_object_under_the_same_customer_is_allowed_however_deep_it_sits()
    {
        await WriteAsync(Wallet("w"), "parent", C2);
        await WriteAsync(Depot("d"), "parent", C2);
        await WriteAsync(Parcel("p"), "parent", Depot("d"));

        await AllowedAsync(Parcel("p"), "payer", Wallet("w"));
    }

    [Fact]
    public async Task The_reference_that_shows_one_customers_parcel_to_anothers_administrator_is_refused()
    {
        var c1Admin = SubjectRef.User($"c1-admin-{_u}");
        await teams.Tuples.WriteAsync([RelationshipUpdate.Touch(new Relationship(C1, "administrator", c1Admin))], Ct);
        await WriteAsync(Wallet("w"), "parent", C1);
        await WriteAsync(Parcel("p"), "parent", C2);

        await RefusedAsync(StructuralRules.Codes.CrossCustomerReference, Parcel("p"), "payer", Wallet("w"));

        // Why it matters: the engine itself accepts the tuple, and it gives the access.
        Assert.False(await teams.Authorizer.CheckAsync(c1Admin, "view", Parcel("p"), Ct));
        await WriteAsync(Parcel("p"), "payer", Wallet("w"));
        Assert.True(await teams.Authorizer.CheckAsync(c1Admin, "view", Parcel("p"), Ct));
    }

    [Fact]
    public async Task A_customer_is_its_own_root_so_an_object_may_reference_only_its_own_customer()
    {
        await WriteAsync(Parcel("p"), "parent", C2);

        await AllowedAsync(Parcel("p"), "recipient", C2);
        await RefusedAsync(StructuralRules.Codes.CrossCustomerReference, Parcel("p"), "recipient", C1);
    }

    [Fact]
    public async Task A_platform_level_object_takes_no_part_in_references_between_teams_in_either_direction()
    {
        await WriteAsync(Tariff("t"), "parent", Main);
        await WriteAsync(Parcel("p"), "parent", C2);
        await WriteAsync(Depot("d"), "parent", C2);

        await RefusedAsync(StructuralRules.Codes.PlatformLevelReference, Parcel("p"), "tariff", Tariff("t"));
        await RefusedAsync(StructuralRules.Codes.PlatformLevelReference, Tariff("t"), "funded_by", Depot("d"));
    }

    [Fact]
    public async Task Inside_one_teams_types_references_are_that_teams_business()
    {
        await WriteAsync(Wallet("w1"), "parent", C1);
        await WriteAsync(Wallet("w2"), "parent", C2);

        await AllowedAsync(Wallet("w1"), "backup", Wallet("w2"));
    }

    [Fact]
    public async Task A_reference_from_or_to_an_object_that_does_not_exist_is_refused()
    {
        await WriteAsync(Wallet("w"), "parent", C2);
        await WriteAsync(Parcel("p"), "parent", C2);

        await RefusedAsync(StructuralRules.Codes.UnknownObject, Parcel("p"), "payer", Wallet("missing"));
        await RefusedAsync(StructuralRules.Codes.UnknownObject, Parcel("missing"), "payer", Wallet("w"));
    }

    [Fact]
    public async Task A_broken_parent_chain_is_refused_and_not_taken_for_a_platform_level_object_or_a_real_customer()
    {
        await WriteAsync(Wallet("w"), "parent", C2);
        await WriteAsync(Parcel("under-missing-depot"), "parent", Depot("missing"));
        var missingCustomer = new ResourceRef("customer", $"missing-{_u}");
        await WriteAsync(Parcel("under-missing-customer"), "parent", missingCustomer);
        await WriteAsync(Wallet("under-missing-customer"), "parent", missingCustomer);

        await RefusedAsync(StructuralRules.Codes.BrokenParentChain, Parcel("under-missing-depot"), "payer", Wallet("w"));
        // Both name the same customer, so comparing customers alone would let this through.
        await RefusedAsync(StructuralRules.Codes.BrokenParentChain, Parcel("under-missing-customer"), "payer", Wallet("under-missing-customer"));
    }

    // ---- Moves ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_object_may_move_under_the_same_customer_but_never_to_another()
    {
        await WriteAsync(Depot("here"), "parent", C2);
        await WriteAsync(Depot("there"), "parent", C2);
        await WriteAsync(Depot("other"), "parent", C1);
        await WriteAsync(Parcel("p"), "parent", Depot("here"));

        await AllowedAsync(Parcel("p"), "parent", Depot("there"));
        await AllowedAsync(Parcel("p"), "parent", C2);
        await RefusedAsync(StructuralRules.Codes.CrossCustomerMove, Parcel("p"), "parent", Depot("other"));
        await RefusedAsync(StructuralRules.Codes.CrossCustomerMove, Parcel("p"), "parent", C1);
    }

    [Fact]
    public async Task Writing_the_parent_an_object_already_has_is_allowed_so_a_replay_is_harmless()
    {
        await WriteAsync(Wallet("w"), "parent", C2);
        await WriteAsync(Parcel("p"), "parent", C2);
        await WriteAsync(Parcel("p"), "payer", Wallet("w"));

        await AllowedAsync(Wallet("w"), "parent", C2);
        await AllowedAsync(C2, "parent", Main);
    }

    [Fact]
    public async Task An_object_cannot_move_inside_itself_which_would_cut_its_subtree_off_from_the_customer()
    {
        await WriteAsync(Depot("outer"), "parent", C2);
        await WriteAsync(Depot("inner"), "parent", Depot("outer"));

        await RefusedAsync(StructuralRules.Codes.ParentCycle, Depot("outer"), "parent", Depot("inner"));
        await RefusedAsync(StructuralRules.Codes.ParentCycle, Depot("outer"), "parent", Depot("outer"));
    }

    // ---- Creating objects ----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_new_object_is_allowed_under_a_customer_or_the_platform_but_not_under_a_parent_that_does_not_exist()
    {
        await AllowedAsync(Wallet("new"), "parent", C2);
        await AllowedAsync(Tariff("new"), "parent", Main);
        await RefusedAsync(StructuralRules.Codes.UnknownObject, Parcel("new"), "parent", Depot("missing"));
    }

    [Fact]
    public async Task An_id_that_another_object_still_references_cannot_be_created_again()
    {
        await WriteAsync(Wallet("w"), "parent", C2);
        await WriteAsync(Parcel("p"), "parent", C2);
        await WriteAsync(Parcel("p"), "payer", Wallet("w"));
        await DeleteAsync(Wallet("w"), "parent", C2);

        await RefusedAsync(StructuralRules.Codes.IdAlreadyUsed, Wallet("w"), "parent", C1);

        await DeleteAsync(Parcel("p"), "payer", Wallet("w"));
        await AllowedAsync(Wallet("w"), "parent", C1);
    }

    [Fact]
    public async Task An_id_that_still_carries_a_role_or_reference_of_its_own_cannot_be_created_again()
    {
        await WriteAsync(Wallet("w"), "parent", C2);
        await WriteAsync(Parcel("p"), "payer", Wallet("w")); // left behind when the parcel's parent tuple was deleted

        await RefusedAsync(StructuralRules.Codes.IdAlreadyUsed, Parcel("p"), "parent", C1);
    }
}
