using Poc.Application.Authorization.Schema;

namespace Poc.UnitTests.Authorization;

/// <summary>Two teams beside the platform. Each test breaks one rule and expects exactly that sentence.</summary>
public sealed class TeamSchemaRulesTests
{
    private const string Core = """
        definition user {}

        definition platform {
            relation administrator: user | group#member
            permission admin = administrator
        }

        definition group {
            relation owner: customer | platform
            relation member: user | group#member
            permission manage = owner->admin
        }

        definition customer {
            relation parent: platform
            relation administrator: user | group#member
            permission admin = administrator + parent->admin
            permission view = admin
            permission edit = admin
        }
        """;

    private const string Billing = """
        definition billing/wallet {
            relation parent: customer
            relation spender: user | group#member
            permission admin = parent->admin
            permission spend = spender + admin
            permission view = spend
            permission manage_access = admin
        }
        """;

    private const string Shipping = """
        definition shipping/parcel {
            relation parent: customer | shipping/parcel
            relation payer: billing/wallet
            relation handler: user | group#member
            permission admin = parent->admin
            permission view = handler + payer->spend
            permission manage_access = admin
        }
        """;

    private static readonly Dictionary<string, IReadOnlyList<string>> Contract = Offer("customer", "admin");
    private static readonly TeamEntry BillingTeam = Team("billing", Offer("billing/wallet", "spend"));
    private static readonly TeamEntry ShippingTeam = Team("shipping", []);

    private static Dictionary<string, IReadOnlyList<string>> Offer(string type, params string[] permissions) => new() { [type] = permissions };

    private static TeamEntry Team(string prefix, Dictionary<string, IReadOnlyList<string>> exports, params string[] uses) =>
        new("team-" + prefix.Trim(), prefix, [], [], [], exports, uses);

    private static IReadOnlyList<string> Violations(
        string core = Core, string billing = Billing, string shipping = Shipping,
        TeamEntry? billingTeam = null, TeamEntry? shippingTeam = null, Dictionary<string, IReadOnlyList<string>>? contract = null, params string[] retired) =>
        TeamSchemaRules.Violations(
            SchemaText.Parse(string.Join("\n", core, billing, shipping)),
            new SchemaOwnership(contract ?? Contract, [billingTeam ?? BillingTeam, shippingTeam ?? ShippingTeam], retired),
            [
                new("core/core.zed", null, SchemaText.DeclaredNames(core)),
                new("teams/billing/billing.zed", "billing", SchemaText.DeclaredNames(billing)),
                new("teams/shipping/shipping.zed", "shipping", SchemaText.DeclaredNames(shipping)),
            ]);

    private static string Edit(string text, string from, string to)
    {
        Assert.Contains(from, text, StringComparison.Ordinal);
        return text.Replace(from, to, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_teams_that_keep_to_the_contract_and_the_exports_pass() => Assert.Empty(Violations());

    // ---- names and folders ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("definition billing/extra {\n    relation parent: customer\n    permission view = parent->admin\n    permission manage_access = parent->admin\n}", "billing/extra")]
    [InlineData("definition extra {}", "extra")]
    [InlineData("caveat billing/rule(a int) {\n    a > 1\n}", "billing/rule")]
    public void A_team_may_not_declare_a_name_outside_its_prefix(string added, string name) =>
        Assert.Equal([$"'teams/shipping/shipping.zed' declares '{name}', which does not belong in that folder."], Violations(shipping: Shipping + "\n" + added));

    [Fact]
    public void The_platforms_folder_may_not_hold_a_teams_type() =>
        Assert.Equal(["'core/core.zed' declares 'billing/wallet', which does not belong in that folder."], Violations(core: Core + "\n" + Billing, billing: ""));

    [Fact]
    public void The_platform_may_declare_its_own_records() => Assert.Empty(Violations(core: Core + "\ndefinition authz/team {\n    relation owner: user\n}"));

    [Fact]
    public void A_second_prefix_is_refused() =>
        Assert.Contains("'shipping/sub/parcel' has more than one prefix.",
            Violations(shipping: Shipping.Replace("shipping/parcel", "shipping/sub/parcel", StringComparison.Ordinal)));

    [Fact]
    public void Every_name_in_the_compiled_schema_must_come_from_a_source_file_and_the_reverse()
    {
        var schema = SchemaText.Parse(Core + "\ndefinition stray {}");
        var ownership = new SchemaOwnership(Contract, [], []);
        Assert.Equal(["No source file declares 'stray'."],
            TeamSchemaRules.Violations(schema, ownership, [new("core/core.zed", null, SchemaText.DeclaredNames(Core))]));
        Assert.Equal(["'lost' is declared in a source file but missing from the compiled schema."],
            TeamSchemaRules.Violations(schema, ownership, [new("core/core.zed", null, [.. SchemaText.DeclaredNames(Core), "stray", "lost"])]));
    }

    [Theory]
    [InlineData("authz")]
    [InlineData("ab")]
    [InlineData("Billing")]
    [InlineData("billing\n")]
    public void A_prefix_the_engine_refuses_or_the_platform_keeps_is_not_a_teams(string prefix) =>
        Assert.Contains($"'{prefix}' cannot be a team's prefix.", Violations(shippingTeam: Team(prefix, [])));

    [Fact]
    public void Two_teams_may_not_share_a_prefix() =>
        Assert.Contains("More than one team has the prefix 'billing'.", Violations(shippingTeam: BillingTeam));

    [Fact]
    public void A_teams_id_is_its_own_for_ever()
    {
        Assert.Equal(["More than one team has the id 'team-billing'."], Violations(shippingTeam: ShippingTeam with { Id = "team-billing" }));
        Assert.Equal(["The id 'team-shipping' belonged to a team that is gone, and can never be used again."], Violations(retired: ["team-gone", "team-shipping"]));
    }

    [Fact]
    public void A_program_acts_for_one_team()
    {
        Assert.Equal(["More than one team lists the client 'shared-api'."],
            Violations(billingTeam: BillingTeam with { Clients = ["shared-api"] }, shippingTeam: ShippingTeam with { Clients = ["own-api", "shared-api"] }));
        // One pipeline may deploy for several teams.
        Assert.Empty(Violations(billingTeam: BillingTeam with { Deployers = ["ci"] }, shippingTeam: ShippingTeam with { Deployers = ["ci"] }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("*")]
    [InlineData("user:bob")]
    public void An_id_that_the_engine_cannot_store_is_refused(string id)
    {
        string[] expected = [$"Team 'shipping' has '{id}' in its entry, which SpiceDB cannot store as an id."];
        Assert.Equal(expected, Violations(shippingTeam: ShippingTeam with { Id = id }));
        Assert.Equal(expected, Violations(shippingTeam: ShippingTeam with { Owners = [id] }));
        Assert.Equal(expected, Violations(shippingTeam: ShippingTeam with { Clients = [id] }));
        Assert.Equal(expected, Violations(shippingTeam: ShippingTeam with { Deployers = [id] }));
    }

    // ---- what an entry offers and uses ----------------------------------------------------------------------------

    [Fact]
    public void The_contract_and_exports_offer_only_permissions_that_exist_on_the_owners_types()
    {
        Assert.Contains("The platform's contract offers 'billing/wallet', which is not one of its types.",
            Violations(contract: new() { ["customer"] = ["admin"], ["billing/wallet"] = ["spend"] }));
        // `administrator` is a relation. Offering it would promise who holds a role, not what it allows.
        Assert.Equal(["The platform's contract offers 'administrator' on 'customer', which has no such permission."],
            Violations(contract: Offer("customer", "admin", "administrator")));
        Assert.Contains("Team 'shipping' offers 'billing/wallet', which is not one of its types.", Violations(shippingTeam: Team("shipping", Offer("billing/wallet", "spend"))));
        Assert.Contains("Team 'shipping' offers 'shipping/gone', which is not one of its types.", Violations(shippingTeam: Team("shipping", Offer("shipping/gone", "view"))));
    }

    [Fact]
    public void A_team_may_use_only_what_another_team_exports()
    {
        Assert.Empty(Violations(shippingTeam: Team("shipping", [], "billing/wallet")));
        Assert.Equal(["Team 'billing' lists 'shipping/parcel' under uses, but no other team exports it."],
            Violations(billingTeam: Team("billing", Offer("billing/wallet", "spend"), "shipping/parcel")));
        foreach (var own in new[] { "shipping/parcel", "customer", "authz/team", "nobody/thing" })
            Assert.Contains($"Team 'shipping' lists '{own}' under uses, but no other team exports it.", Violations(shippingTeam: Team("shipping", Offer("shipping/parcel", "view"), own)));
    }

    // ---- the contract for a team's type ---------------------------------------------------------------------------

    [Fact]
    public void A_teams_type_needs_a_parent_view_and_manage_access()
    {
        Assert.Contains("'billing/wallet' has no 'parent' relation.", Violations(billing: Edit(Billing, "relation parent: customer", "relation upper: customer")));
        Assert.Equal(["'billing/wallet' has no 'view' permission."], Violations(billing: Edit(Billing, "permission view", "permission see")));
        Assert.Equal(["'billing/wallet' has no 'manage_access' permission."], Violations(billing: Edit(Billing, "permission manage_access", "permission share")));
    }

    [Theory]
    [InlineData("platform")]
    [InlineData("shipping/parcel")]
    [InlineData("customer | group")]
    [InlineData("customer with billing/rule")]
    [InlineData("customer:*")]
    public void A_parent_is_a_customer_or_the_teams_own_type(string parent) =>
        Assert.Contains("The parent of 'billing/wallet' may only be a 'customer' or one of the team's own types.",
            Violations(billing: Edit(Billing, "parent: customer", "parent: " + parent)));

    [Theory]
    [InlineData("user:*")]
    [InlineData("user | customer")]
    [InlineData("user with billing/rule")]
    [InlineData("user with expiration")]
    [InlineData("group")]
    [InlineData("group#owner")]
    public void A_role_is_held_by_people_only_and_always(string subjects) =>
        Assert.Contains("'billing/wallet#spender' is held by people, so it may accept only 'user' and 'group#member', without a wildcard or condition.",
            Violations(billing: Edit(Billing, "spender: user | group#member", "spender: " + subjects)));

    // ---- reaching into other types --------------------------------------------------------------------------------

    [Theory]
    [InlineData("parent->edit")]
    [InlineData("parent.any(edit)")]
    [InlineData("parent.all(edit)")]
    public void A_shared_type_is_reached_only_through_the_contract(string arrow) =>
        Assert.Equal(["'billing/wallet#view' depends on 'edit' of 'customer', which is not in the platform's contract."],
            Violations(billing: Edit(Billing, "view = spend", "view = spend + " + arrow)));

    [Fact]
    public void Another_teams_type_is_reached_only_through_its_exports()
    {
        string[] expected = ["'shipping/parcel#view' depends on 'spend' of 'billing/wallet', which team 'billing' does not export."];
        Assert.Equal(expected, Violations(billingTeam: Team("billing", [])));
        Assert.Equal(expected, Violations(billingTeam: Team("billing", Offer("billing/wallet", "view"))));
    }

    [Fact]
    public void An_arrow_that_may_end_at_several_types_is_checked_for_each() =>
        Assert.Equal(["'shipping/parcel#view' depends on 'spend' of 'customer', which is not in the platform's contract."],
            Violations(shipping: Edit(Shipping, "payer: billing/wallet", "payer: billing/wallet | customer")));

    [Fact]
    public void A_permission_as_a_subject_counts_as_reaching_it()
    {
        Assert.Empty(Violations(shipping: Edit(Shipping, "payer: billing/wallet", "payer: billing/wallet | billing/wallet#spend")));
        Assert.Equal(["'shipping/parcel#payer' depends on 'view' of 'billing/wallet', which team 'billing' does not export."],
            Violations(shipping: Edit(Shipping, "payer: billing/wallet", "payer: billing/wallet | billing/wallet#view")));
    }

    [Fact]
    public void An_arrow_must_start_at_a_relation() =>
        Assert.Equal(["'shipping/parcel#view' follows 'admin', which is not a relation of 'shipping/parcel'."],
            Violations(shipping: Edit(Shipping, "payer->spend", "admin->spend")));

    [Fact]
    public void Nobody_points_at_the_platforms_records_and_the_platform_points_at_no_team()
    {
        const string Registry = "\ndefinition authz/team {\n    relation owner: user\n}";
        Assert.Equal(["'shipping/parcel#payer' points at 'authz/team', which is the platform's own record."],
            Violations(core: Core + Registry, shipping: Edit(Edit(Shipping, "payer: billing/wallet", "payer: authz/team"), " + payer->spend", "")));
        Assert.Equal(["'group#owner' points at 'billing/wallet', but a platform type may not depend on a team's."],
            Violations(core: Edit(Core, "owner: customer | platform", "owner: customer | platform | billing/wallet")));
    }
}
