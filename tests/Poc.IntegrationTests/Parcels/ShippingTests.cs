using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Poc.Application.Authorization;
using Poc.Application.Registry;
using Poc.Infrastructure.Deployment;
using Poc.IntegrationTests.Api;
using Poc.IntegrationTests.Fixtures;
using Poc.IntegrationTests.Service;
using Poc.Shipping;

namespace Poc.IntegrationTests.Parcels;

/// <summary>
/// The scenarios of the <c>shipping-parcels</c> and <c>object-deletion</c> specs, with everything real: the API, the platform
/// service, shipping, the stub issuer and SpiceDB, and the registry as the repository's <c>team.yaml</c> files state it.
/// Shipping reaches the platform only over HTTP; the tests reach past it only to break something or to look.
/// </summary>
public sealed class ShippingTests : ApiTestBase
{
    private const string Parcel = "shipping/parcel";
    private const string Client = "shipping-service";

    private WebApplication? _platform;
    private WebApplication? _shipping;
    private FaultInjectingRelationshipStore _platformFaults = null!;
    private LossyStore _link = null!;

    /// <summary>Shipping's writes to the platform, which can fail before they leave or lose the reply after the platform has acted.</summary>
    private sealed class LossyStore(IRelationshipStore inner) : IRelationshipStore
    {
        public bool FailRegistrations { get; set; }

        public bool LoseRegistrationReplies { get; set; }

        public async Task<string> WriteAsync(IReadOnlyCollection<RelationshipUpdate> updates, CancellationToken ct)
        {
            if (FailRegistrations) throw new AuthorizationUnavailableException("write", "injected: not sent", isTransient: true);
            var token = await inner.WriteAsync(updates, ct);
            return LoseRegistrationReplies ? throw new AuthorizationUnavailableException("write", "injected: the reply was lost", isTransient: true) : token;
        }

        public Task<string?> DeleteAsync(RelationshipFilter filter, CancellationToken ct) => inner.DeleteAsync(filter, ct);

        public Task<IReadOnlyList<Relationship>> ReadAsync(RelationshipFilter filter, CancellationToken ct) => inner.ReadAsync(filter, ct);

        public Task<bool> AnyAsync(RelationshipFilter filter, CancellationToken ct) => inner.AnyAsync(filter, ct);
    }

    private IRelationshipStore Engine => Host.Services.GetRequiredService<IRelationshipStore>();

    public override async Task InitializeAsync()
    {
        Host = await ApiHost.StartAsync(issuerSettings: $"--Issuer:Clients:{Client}=a-test-secret");
        try
        {
            var folder = await SchemaFolder.ReadAsync(Path.Combine(AppContext.BaseDirectory, "authz", "schema.zed"), Ct);
            await Engine.WriteAsync([.. OwnershipRegistry.TuplesFor(folder.Parse().Ownership).Select(RelationshipUpdate.Touch)], Ct);

            (_platform, _platformFaults) = await AuthzServiceHost.StartServiceAsync(Host.Engine, Host.IssuerUrl, TimeProvider.System);
            _shipping = await ShippingApp.BuildAsync(
                [
                    "--environment=Development",
                    $"--Authentication:Authority={Host.IssuerUrl}", "--Authentication:RequireHttpsMetadata=false",
                    $"--Platform:ServiceUrl={_platform.Urls.Single()}", $"--Platform:TokenUrl={Host.IssuerUrl}/connect/token",
                    $"--Platform:ClientId={Client}", "--Platform:ClientSecret=a-test-secret", "--Platform:AllowInsecureTransport=true",
                    "--Shipping:FlushInterval=00:00:00.100", "--Logging:LogLevel:Default=None",
                ],
                builder =>
                {
                    builder.WebHost.UseTestServer();
                    var real = builder.Services.Single(s => s.ServiceType == typeof(IRelationshipStore));
                    builder.Services.Replace(ServiceDescriptor.Singleton<IRelationshipStore>(sp =>
                        new LossyStore((IRelationshipStore)ActivatorUtilities.CreateInstance(sp, real.ImplementationType!))));
                });
            _link = (LossyStore)_shipping.Services.GetRequiredService<IRelationshipStore>();
            await _shipping.StartAsync();
        }
        catch
        {
            await DisposeAsync(); // xunit does not, when this method throws
            throw;
        }
    }

    public override async Task DisposeAsync()
    {
        if (_shipping is not null) await _shipping.DisposeAsync();
        if (_platform is not null) await _platform.DisposeAsync();
        await base.DisposeAsync();
    }

    private async Task<HttpClient> UserAsync(string user)
    {
        var client = _shipping!.GetTestClient();
        var platformClient = await AsAsync(user);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", platformClient.DefaultRequestHeaders.Authorization!.Parameter);
        return client;
    }

    private static Task<HttpResponseMessage> CreateAsync(HttpClient user, string customer = "acme", string description = "a box") =>
        user.PostJsonAsync("/parcels", new { customerId = customer, description });

    private static async Task<string> CreatedAsync(HttpClient user, string customer = "acme") =>
        (await (await CreateAsync(user, customer)).ExpectAsync(HttpStatusCode.Created)).GetProperty("id").GetString()!;

    private static async Task<string> PendingAsync(HttpClient user, string customer = "acme") =>
        (await (await CreateAsync(user, customer)).ExpectAsync(HttpStatusCode.Accepted)).GetProperty("id").GetString()!;

    private static async Task<string[]> ListAsync(HttpClient user)
    {
        JsonElement list = await (await user.GetAsync("/parcels")).ExpectAsync(HttpStatusCode.OK);
        return list.EnumerateArray().Select(p => p.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray();
    }

    private static string Grants(string parcel) => $"/api/access/grants?type={Uri.EscapeDataString(Parcel)}&id={parcel}";

    private async Task GrantCourierAsync(string parcel, string type, string id) =>
        await (await (await AsAsync("alice")).PutJsonAsync(Grants(parcel), new { relation = "courier", subject = new { type, id } })).ExpectAsync(HttpStatusCode.OK);

    private async Task<string[]> TuplesOfAsync(string parcel) =>
        (await Engine.ReadAsync(new RelationshipFilter(Parcel, parcel), Ct)).Select(r => $"{r.Relation}@{r.Subject}").Order(StringComparer.Ordinal).ToArray();

    private async Task<int> StoredParcelsAsync()
    {
        await using var db = await _shipping!.Services.GetRequiredService<IDbContextFactory<ShippingDbContext>>().CreateDbContextAsync();
        return await db.Parcels.CountAsync();
    }

    private async Task<(HttpClient Priya, string Customer)> EmptyCustomerAsync()
    {
        var priya = await AsAsync("priya");
        var created = await (await priya.PostJsonAsync("/api/customers", new { name = "Initech" })).ExpectAsync(HttpStatusCode.Created);
        return (priya, created.GetProperty("id").GetString()!);
    }

    // ---- Creating -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_customers_administrator_creates_a_parcel_registered_under_that_customer()
    {
        var id = await CreatedAsync(await UserAsync("alice"));

        Assert.Equal(["parent@customer:acme"], await TuplesOfAsync(id));
        Assert.Equal([id], await ListAsync(await UserAsync("alice")));
        // The Access tab works on it with no code of this application's for the type.
        var grants = await (await (await AsAsync("alice")).GetAsync(Grants(id))).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal(["courier"], grants.GetProperty("grantableRelations").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public async Task A_viewer_of_the_customer_is_forbidden_and_nothing_is_stored()
    {
        var response = await CreateAsync(await UserAsync("erin"));

        await response.ExpectProblemAsync(HttpStatusCode.Forbidden, permission: "create_child");
        Assert.Equal(0, await StoredParcelsAsync());
    }

    [Theory]
    [InlineData("grace", "acme")]
    [InlineData("alice", "globex")]
    [InlineData("alice", "nobody")]
    [InlineData("alice", "not:an:id")]
    public async Task A_customer_the_user_cannot_see_is_not_found_and_nothing_is_stored(string user, string customer)
    {
        var response = await CreateAsync(await UserAsync(user), customer);

        await response.ExpectProblemAsync(HttpStatusCode.NotFound);
        Assert.Equal(0, await StoredParcelsAsync());
    }

    // ---- Seeing ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_courier_lists_and_opens_only_the_parcel_they_carry()
    {
        var alice = await UserAsync("alice");
        var mine = await CreatedAsync(alice);
        var other = await CreatedAsync(alice);
        await GrantCourierAsync(mine, "user", "frank");
        var frank = await UserAsync("frank");

        Assert.Equal([mine], await ListAsync(frank));
        await (await frank.GetAsync($"/parcels/{mine}")).ExpectAsync(HttpStatusCode.OK);

        var hidden = await (await frank.GetAsync($"/parcels/{other}")).ExpectProblemAsync(HttpStatusCode.NotFound);
        var missing = await (await frank.GetAsync("/parcels/nosuch")).ExpectProblemAsync(HttpStatusCode.NotFound);
        Assert.Equal(missing.GetProperty("title").GetString(), hidden.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Without_a_users_token_nothing_is_answered()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _shipping!.GetTestClient().GetAsync("/parcels")).StatusCode);

        // Shipping's own token, which opens the platform service, opens nothing here.
        var program = _shipping!.GetTestClient();
        program.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Host.Tokens.IssueForClient(Client, "poc-authz").Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await program.GetAsync("/parcels")).StatusCode);
    }

    [Fact]
    public async Task Deleting_a_group_takes_its_access_to_a_parcel()
    {
        var id = await CreatedAsync(await UserAsync("alice"));
        var alice = await AsAsync("alice");
        var group = (await (await alice.PostJsonAsync("/api/customers/acme/groups", new { name = "Couriers" }))
            .ExpectAsync(HttpStatusCode.Created)).GetProperty("id").GetString()!;
        await (await alice.PutJsonAsync($"/api/groups/{group}/members", new { type = "user", id = "frank" })).ExpectAsync(HttpStatusCode.OK);
        await GrantCourierAsync(id, "group", group);
        var frank = await UserAsync("frank");
        Assert.Equal([id], await ListAsync(frank));

        await (await alice.DeleteAsync($"/api/groups/{group}")).ExpectAsync(HttpStatusCode.NoContent);

        Assert.Empty(await ListAsync(frank));
        Assert.Equal(["parent@customer:acme"], await TuplesOfAsync(id));
    }

    // ---- Deleting -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_courier_cannot_delete_and_the_platforms_administrator_can()
    {
        var alice = await UserAsync("alice");
        var id = await CreatedAsync(alice);
        await GrantCourierAsync(id, "user", "frank");
        var frank = await UserAsync("frank");

        await (await frank.DeleteAsync($"/parcels/{id}")).ExpectProblemAsync(HttpStatusCode.Forbidden, permission: "delete");

        await (await alice.DeleteAsync($"/parcels/{id}")).ExpectAsync(HttpStatusCode.NoContent);
        Assert.Empty(await ListAsync(alice));
        Assert.Empty(await ListAsync(frank));
        Assert.Empty(await TuplesOfAsync(id));
        await (await frank.GetAsync($"/parcels/{id}")).ExpectProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_customer_with_only_parcels_cannot_be_deleted_until_they_are_gone()
    {
        var (priya, customer) = await EmptyCustomerAsync();
        var shipping = await UserAsync("priya");
        var id = await CreatedAsync(shipping, customer);

        await (await priya.DeleteAsync($"/api/customers/{customer}")).ExpectProblemAsync(HttpStatusCode.Conflict);

        Assert.Equal([$"parent@customer:{customer}"], await TuplesOfAsync(id));
        await (await priya.GetAsync($"/api/customers/{customer}")).ExpectAsync(HttpStatusCode.OK);

        await (await shipping.DeleteAsync($"/parcels/{id}")).ExpectAsync(HttpStatusCode.NoContent);
        await (await priya.DeleteAsync($"/api/customers/{customer}")).ExpectAsync(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_customer_deleted_just_before_the_registration_arrives_gets_no_parcel()
    {
        var (priya, customer) = await EmptyCustomerAsync();
        _platformFaults.BeforeNextWrite = async () =>
            await (await priya.DeleteAsync($"/api/customers/{customer}")).ExpectAsync(HttpStatusCode.NoContent);

        // The engine refuses the write because the customer's place has changed, and the next try finds no customer. The user is told
        // "pending" or "refused", depending on whether the background worker makes that try before the request is answered.
        var answer = await CreateAsync(await UserAsync("priya"), customer);
        Assert.True(answer.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Conflict, $"answered {answer.StatusCode}");

        await EventuallyAsync(async () => await StoredParcelsAsync() == 0, "a parcel nobody can see was kept");
        Assert.Empty(await Engine.ReadAsync(new RelationshipFilter(Parcel, Subject: new SubjectFilter("customer", customer)), Ct));
    }

    // ---- Outages --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_parcel_created_while_the_engine_cannot_be_written_is_pending_and_appears_later()
    {
        var alice = await UserAsync("alice");
        _platformFaults.WritesDown = true;

        var id = await PendingAsync(alice);
        Assert.Empty(await ListAsync(alice));

        _platformFaults.WritesDown = false;
        await EventuallyAsync(async () => (await ListAsync(alice)).SequenceEqual([id]), "the pending parcel never appeared");
        Assert.Equal(1, await StoredParcelsAsync());
    }

    [Fact]
    public async Task A_pending_parcel_cannot_be_deleted_and_is_still_registered_later()
    {
        var alice = await UserAsync("alice");
        _link.FailRegistrations = true;
        var id = await PendingAsync(alice);
        Assert.Empty(await TuplesOfAsync(id));

        await (await alice.DeleteAsync($"/parcels/{id}")).ExpectProblemAsync(HttpStatusCode.NotFound);

        _link.FailRegistrations = false;
        await EventuallyAsync(async () => (await ListAsync(alice)).SequenceEqual([id]), "the pending parcel was lost");
    }

    [Fact]
    public async Task A_parcel_deleted_before_the_reply_to_its_registration_arrived_leaves_nothing_behind()
    {
        var alice = await UserAsync("alice");
        _link.LoseRegistrationReplies = true;
        var id = await PendingAsync(alice);
        Assert.Equal(["parent@customer:acme"], await TuplesOfAsync(id)); // the platform did take it

        // The removal queues behind the registration shipping still believes is unsent.
        await (await alice.DeleteAsync($"/parcels/{id}")).ExpectAsync(HttpStatusCode.Accepted);
        _link.LoseRegistrationReplies = false;

        await EventuallyAsync(async () => (await TuplesOfAsync(id)).Length == 0, "the removal never reached the platform");
        Assert.Empty(await ListAsync(alice));
    }

    [Fact]
    public async Task A_parcel_waits_while_shipping_is_missing_from_the_registry()
    {
        var alice = await UserAsync("alice");
        await CreatedAsync(alice); // so that the platform remembers, for some seconds, that shipping may ask
        var client = Assert.Single(await Engine.ReadAsync(new RelationshipFilter(RegistryNames.Team, Relation: RegistryNames.ClientRelation), Ct));
        await Engine.WriteAsync([RelationshipUpdate.Delete(client)], Ct);

        var id = await PendingAsync(alice);

        await Engine.WriteAsync([RelationshipUpdate.Touch(client)], Ct);
        await EventuallyAsync(async () => (await TuplesOfAsync(id)).SequenceEqual(["parent@customer:acme"]), "the parcel was dropped");
    }

    [Fact]
    public async Task A_parcel_waits_when_something_changes_just_before_its_registration_is_written()
    {
        var alice = await UserAsync("alice");
        var client = Assert.Single(await Engine.ReadAsync(new RelationshipFilter(RegistryNames.Team, Relation: RegistryNames.ClientRelation), Ct));
        // The first try is refused as changed in between. Every later one is out of scope until the entry is back.
        _platformFaults.BeforeNextWrite = () => Engine.WriteAsync([RelationshipUpdate.Delete(client)], Ct);

        var id = await PendingAsync(alice);

        await Engine.WriteAsync([RelationshipUpdate.Touch(client)], Ct);
        await EventuallyAsync(async () => (await TuplesOfAsync(id)).SequenceEqual(["parent@customer:acme"]), "the parcel was dropped");
    }

    [Fact]
    public async Task An_unreachable_platform_refuses_every_request_and_returns_no_data()
    {
        var alice = await UserAsync("alice");
        var id = await CreatedAsync(alice);
        await _platform!.StopAsync();

        foreach (var response in new[]
                 {
                     await alice.GetAsync($"/parcels/{id}"), await alice.GetAsync("/parcels"), await alice.GetAsync("/parcels/nosuch"),
                     await CreateAsync(alice), await alice.DeleteAsync($"/parcels/{id}"),
                 })
        {
            var problem = await response.ExpectProblemAsync(HttpStatusCode.ServiceUnavailable);
            Assert.False(problem.TryGetProperty("id", out _));
        }

        Assert.Equal(1, await StoredParcelsAsync());
    }

    [Fact]
    public async Task An_engine_that_is_down_denies_through_both_services()
    {
        var alice = await UserAsync("alice");
        var id = await CreatedAsync(alice);
        Host.Engine.Pause();
        try
        {
            await (await alice.GetAsync($"/parcels/{id}")).ExpectProblemAsync(HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            Host.Engine.Resume();
        }
    }
}
