using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Poc.Application.Authorization;
using Poc.Application.Projection;

namespace Poc.IntegrationTests.Api;

/// <summary>The scenarios of the <c>team-object-registration</c> spec, through the service routes only.</summary>
public sealed class TeamObjectTests : PlatformApiTestBase
{
    private const string Objects = "/platform/v1/objects";
    private const string Parts = "shipping/part";

    /// <summary>A second team type that sits under a parcel, to prove a parent cannot be removed from under it.</summary>
    protected override string ExtraSchema => """

        definition shipping/part {
            relation parent: shipping/parcel
            permission view = parent->view
            permission manage_access = parent->admin
        }
        """;

    private static object Registration(string id, string parentId = "acme", string type = Parcel, string parentType = "customer") =>
        new { type, id, parentType, parentId };

    private static string Named(string id, string type = Parcel) => $"{Objects}?type={Uri.EscapeDataString(type)}&id={id}";

    private static string Grants(string id) => $"/api/access/grants?type={Uri.EscapeDataString(Parcel)}&id={id}";

    private async Task<string[]> TuplesOfAsync(string id, string type = Parcel) =>
        (await Host.Services.GetRequiredService<IRelationshipStore>().ReadAsync(new RelationshipFilter(type, id), Ct))
        .Select(r => $"{r.Relation}@{r.Subject}").Order(StringComparer.Ordinal).ToArray();

    private static async Task RegisterAsync(HttpClient service, string id, string parentId = "acme") =>
        await (await service.PutJsonAsync(Objects, Registration(id, parentId))).ExpectAsync(HttpStatusCode.OK);

    private static async Task<bool> CanViewAsync(HttpClient service, string user, string id) =>
        (await CheckAsync(service, user, Parcel, id, "view")).GetProperty("view").GetBoolean();

    [Fact]
    public async Task A_registered_object_inherits_its_customers_administrators_and_offers_its_roles()
    {
        var service = await AsServiceAsync();

        await RegisterAsync(service, "n1");

        Assert.True(await CanViewAsync(service, "alice", "n1"));
        Assert.False(await CanViewAsync(service, "grace", "n1"));
        var grants = await (await (await AsAsync("alice")).GetAsync(Grants("n1"))).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal(["courier"], grants.GetProperty("grantableRelations").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public async Task Registering_the_same_object_again_changes_nothing()
    {
        var service = await AsServiceAsync();
        await RegisterAsync(service, "n1");

        await RegisterAsync(service, "n1");

        Assert.Equal(["parent@customer:acme"], await TuplesOfAsync("n1"));
    }

    [Fact]
    public async Task A_parent_that_does_not_exist_is_refused_and_nothing_is_written()
    {
        var service = await AsServiceAsync();

        await (await service.PutJsonAsync(Objects, Registration("n1", "nobody"))).ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, code: "unknown_parent");

        Assert.Empty(await TuplesOfAsync("n1"));
    }

    [Fact]
    public async Task A_second_parent_is_refused_and_the_first_is_kept()
    {
        var service = await AsServiceAsync();
        await RegisterAsync(service, "n1");

        await (await service.PutJsonAsync(Objects, Registration("n1", "globex"))).ExpectProblemAsync(HttpStatusCode.Conflict, code: "parent_mismatch");

        Assert.Equal(["parent@customer:acme"], await TuplesOfAsync("n1"));
    }

    [Fact]
    public async Task Two_registrations_at_once_under_different_customers_leave_one_parent()
    {
        var service = await AsServiceAsync();

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var id = $"race-{attempt}";
            var answers = await Task.WhenAll(
                service.PutJsonAsync(Objects, Registration(id, "acme")), service.PutJsonAsync(Objects, Registration(id, "globex")));

            Assert.Single(await TuplesOfAsync(id));
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.StatusCode).Order());
        }
    }

    [Theory]
    [InlineData("commerce/domain", "acme-uk")]
    [InlineData("customer", "acme")]
    public async Task Another_teams_objects_cannot_be_registered_or_removed(string type, string id)
    {
        var service = await AsServiceAsync();
        var before = await TuplesOfAsync(id, type);

        await (await service.PutJsonAsync(Objects, Registration(id, "globex", type))).ExpectProblemAsync(HttpStatusCode.Forbidden, code: "out_of_scope");
        await (await service.DeleteAsync(Named(id, type))).ExpectProblemAsync(HttpStatusCode.Forbidden, code: "out_of_scope");

        Assert.NotEmpty(before);
        Assert.Equal(before, await TuplesOfAsync(id, type));
    }

    [Fact]
    public async Task A_parent_of_a_type_the_schema_does_not_allow_is_refused()
    {
        var service = await AsServiceAsync();

        await (await service.PutJsonAsync(Objects, Registration("n1", "main", parentType: "platform")))
            .ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, code: "invalid_parent");
        await (await service.PutJsonAsync(Objects, Registration("n1", "acme-uk", parentType: "commerce/domain")))
            .ExpectProblemAsync(HttpStatusCode.Forbidden, code: "out_of_scope");
    }

    [Fact]
    public async Task A_removed_objects_grants_do_not_come_back_with_its_id()
    {
        var service = await AsServiceAsync();
        await RegisterAsync(service, "n1");
        await (await (await AsAsync("alice")).PutJsonAsync(Grants("n1"), new { relation = "courier", subject = new { type = "user", id = "frank" } }))
            .ExpectAsync(HttpStatusCode.OK);
        Assert.True(await CanViewAsync(service, "frank", "n1"));

        await (await service.DeleteAsync(Named("n1"))).ExpectAsync(HttpStatusCode.NoContent);
        Assert.Empty(await TuplesOfAsync("n1"));
        await RegisterAsync(service, "n1");

        Assert.False(await CanViewAsync(service, "frank", "n1"));
    }

    [Fact]
    public async Task Deleting_a_group_takes_its_access_to_another_teams_object()
    {
        var service = await AsServiceAsync();
        var alice = await AsAsync("alice");
        await RegisterAsync(service, "n1");
        var group = (await (await alice.PostJsonAsync("/api/customers/acme/groups", new { name = "Couriers" }))
            .ExpectAsync(HttpStatusCode.Created)).GetProperty("id").GetString()!;
        await (await alice.PutJsonAsync($"/api/groups/{group}/members", new { type = "user", id = "frank" })).ExpectAsync(HttpStatusCode.OK);
        await (await alice.PutJsonAsync(Grants("n1"), new { relation = "courier", subject = new { type = "group", id = group } })).ExpectAsync(HttpStatusCode.OK);
        Assert.True(await CanViewAsync(service, "frank", "n1"));

        await (await alice.DeleteAsync($"/api/groups/{group}")).ExpectAsync(HttpStatusCode.NoContent);

        Assert.False(await CanViewAsync(service, "frank", "n1"));
        Assert.Equal(["parent@customer:acme"], await TuplesOfAsync("n1"));
    }

    [Fact]
    public async Task A_write_the_engine_fails_is_pending_and_applied_without_being_asked_again()
    {
        var service = await AsServiceAsync();
        Host.Faults.WritesDown = true;

        await (await service.PutJsonAsync(Objects, Registration("n1"))).ExpectAsync(HttpStatusCode.Accepted);
        Assert.False(await CanViewAsync(service, "alice", "n1"));

        Host.Faults.WritesDown = false;
        await EventuallyAsync(() => CanViewAsync(service, "alice", "n1"), "the pending registration was never applied");
    }

    [Fact]
    public async Task Registered_then_removed_while_the_engine_is_down_leaves_nothing()
    {
        var service = await AsServiceAsync();
        Host.Faults.WritesDown = true;
        await (await service.PutJsonAsync(Objects, Registration("n1"))).ExpectAsync(HttpStatusCode.Accepted);
        await (await service.DeleteAsync(Named("n1"))).ExpectAsync(HttpStatusCode.Accepted);

        Host.Faults.WritesDown = false;
        var outcome = await Host.Services.GetRequiredService<IAuthorizationProjector>().FlushAsync(Ct);

        Assert.True(outcome.FullyApplied);
        Assert.Empty(await TuplesOfAsync("n1"));
    }

    [Fact]
    public async Task An_object_with_children_cannot_be_removed()
    {
        var service = await AsServiceAsync();
        await RegisterAsync(service, "n1");
        await (await service.PutJsonAsync(Objects, Registration("bolt", "n1", Parts, Parcel))).ExpectAsync(HttpStatusCode.OK);

        await (await service.DeleteAsync(Named("n1"))).ExpectProblemAsync(HttpStatusCode.Conflict, code: "has_children");
        Assert.Equal(["parent@customer:acme"], await TuplesOfAsync("n1"));
        Assert.Equal(["parent@shipping/parcel:n1"], await TuplesOfAsync("bolt", Parts));

        await (await service.DeleteAsync(Named("bolt", Parts))).ExpectAsync(HttpStatusCode.NoContent);
        await (await service.DeleteAsync(Named("n1"))).ExpectAsync(HttpStatusCode.NoContent);
    }

    // ---- Deleting a customer that only another team's objects sit under ---------------------------------------------

    private async Task<(HttpClient Priya, string Customer)> EmptyCustomerAsync()
    {
        var priya = await AsAsync("priya");
        var created = await (await priya.PostJsonAsync("/api/customers", new { name = "Initech" })).ExpectAsync(HttpStatusCode.Created);
        return (priya, created.GetProperty("id").GetString()!);
    }

    [Fact]
    public async Task A_customer_with_only_parcels_cannot_be_deleted_until_they_are_removed()
    {
        var service = await AsServiceAsync();
        var (priya, customer) = await EmptyCustomerAsync();
        await RegisterAsync(service, "n1", customer);

        await (await priya.DeleteAsync($"/api/customers/{customer}")).ExpectProblemAsync(HttpStatusCode.Conflict);

        Assert.Equal([$"parent@customer:{customer}"], await TuplesOfAsync("n1"));
        await (await priya.GetAsync($"/api/customers/{customer}")).ExpectAsync(HttpStatusCode.OK);

        await (await service.DeleteAsync(Named("n1"))).ExpectAsync(HttpStatusCode.NoContent);
        await (await priya.DeleteAsync($"/api/customers/{customer}")).ExpectAsync(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_registration_still_waiting_also_holds_its_customer()
    {
        var service = await AsServiceAsync();
        var (priya, customer) = await EmptyCustomerAsync();
        Host.Faults.WritesDown = true;
        await (await service.PutJsonAsync(Objects, Registration("n1", customer))).ExpectAsync(HttpStatusCode.Accepted);

        await (await priya.DeleteAsync($"/api/customers/{customer}")).ExpectProblemAsync(HttpStatusCode.Conflict);

        Host.Faults.WritesDown = false;
    }
}
