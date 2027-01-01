using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Poc.Application.Authorization;
using Poc.IntegrationTests.Api;
using Poc.Shipping;

namespace Poc.IntegrationTests.Shipping;

/// <summary>
/// The scenarios of the <c>shipping-parcels</c> spec: both services running, the real stub issuer and a real SpiceDB.
/// Shipping reaches the platform only over HTTP; the tests reach the platform's internals only to break it or to look.
/// </summary>
public sealed class ShippingTests : PlatformApiTestBase, IDisposable
{
    private WebApplication _shipping = null!;
    private Relay _relay = null!;

    /// <summary>Carries shipping's calls to the platform, and can lose the reply after the platform has acted.</summary>
    private sealed class Relay(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public bool FailRegistrations { get; set; }

        public bool LoseRegistrationReplies { get; set; }

        public bool Unreachable { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Unreachable || (FailRegistrations && request.Method == HttpMethod.Put))
                throw new HttpRequestException("injected: platform unreachable");
            var response = await base.SendAsync(request, cancellationToken);
            if (LoseRegistrationReplies && request.Method == HttpMethod.Put)
            {
                response.Dispose();
                throw new HttpRequestException("injected: the reply was lost");
            }

            return response;
        }
    }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _relay = new Relay(Host.CreateHandler());
        _shipping = await ShippingApp.BuildAsync(
            [
                "--environment=Development",
                $"--Authentication:Authority={Host.IssuerUrl}", "--Authentication:RequireHttpsMetadata=false",
                "--Platform:BaseUrl=http://localhost", $"--Platform:TokenUrl={Host.IssuerUrl}", "--Platform:ClientId=shipping-service",
                "--Platform:AllowInsecureTransport=true", "--Shipping:FlushInterval=00:00:00.100", "--Logging:LogLevel:Default=None",
            ],
            builder => builder.WebHost.UseTestServer(), _relay);
        await _shipping.StartAsync();
    }

    public override async Task DisposeAsync()
    {
        await _shipping.DisposeAsync();
        await base.DisposeAsync();
    }

    public void Dispose()
    {
        _relay?.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<HttpClient> UserAsync(string user)
    {
        var client = _shipping.GetTestClient();
        var platformClient = await AsAsync(user);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", platformClient.DefaultRequestHeaders.Authorization!.Parameter);
        return client;
    }

    private static Task<HttpResponseMessage> CreateAsync(HttpClient user, string customer = "acme", string description = "a box") =>
        user.PostJsonAsync("/parcels", new { customerId = customer, description });

    private static async Task<string> CreatedAsync(HttpClient user, string customer = "acme") =>
        (await (await CreateAsync(user, customer)).ExpectAsync(HttpStatusCode.Created)).GetProperty("id").GetString()!;

    private static async Task<string[]> ListAsync(HttpClient user)
    {
        JsonElement list = await (await user.GetAsync("/parcels")).ExpectAsync(HttpStatusCode.OK);
        return list.EnumerateArray().Select(p => p.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray();
    }

    private async Task GrantCourierAsync(string parcel, string user) =>
        await (await (await AsAsync("alice")).PutJsonAsync(
            $"/api/access/grants?type={Uri.EscapeDataString(Parcel)}&id={parcel}", new { relation = "courier", subject = new { type = "user", id = user } }))
            .ExpectAsync(HttpStatusCode.OK);

    private async Task<string[]> TuplesOfAsync(string parcel) =>
        (await Host.Services.GetRequiredService<IRelationshipStore>().ReadAsync(new RelationshipFilter(Parcel, parcel), Ct))
        .Select(r => $"{r.Relation}@{r.Subject}").Order(StringComparer.Ordinal).ToArray();

    private async Task<int> StoredParcelsAsync()
    {
        var factory = _shipping.Services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<ShippingDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        return db.Parcels.Count();
    }

    // ---- Creating -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_customers_administrator_creates_a_parcel_registered_under_that_customer()
    {
        var id = await CreatedAsync(await UserAsync("alice"));

        Assert.Equal(["parent@customer:acme"], await TuplesOfAsync(id));
        Assert.Equal([id], await ListAsync(await UserAsync("alice")));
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
        await GrantCourierAsync(mine, "frank");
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
        Assert.Equal(HttpStatusCode.Unauthorized, (await _shipping.GetTestClient().GetAsync("/parcels")).StatusCode);

        var service = _shipping.GetTestClient();
        service.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await Host.ServiceTokenAsync("shipping-service"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await service.GetAsync("/parcels")).StatusCode);
    }

    // ---- Deleting -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_courier_cannot_delete_and_an_administrator_can()
    {
        var alice = await UserAsync("alice");
        var id = await CreatedAsync(alice);
        await GrantCourierAsync(id, "frank");
        var frank = await UserAsync("frank");

        await (await frank.DeleteAsync($"/parcels/{id}")).ExpectProblemAsync(HttpStatusCode.Forbidden, permission: "delete");

        await (await alice.DeleteAsync($"/parcels/{id}")).ExpectAsync(HttpStatusCode.NoContent);
        Assert.Empty(await ListAsync(alice));
        Assert.Empty(await ListAsync(frank));
        Assert.Empty(await TuplesOfAsync(id));
        await (await frank.GetAsync($"/parcels/{id}")).ExpectProblemAsync(HttpStatusCode.NotFound);
    }

    // ---- Outages --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_parcel_created_while_the_engine_cannot_be_written_is_pending_and_appears_later()
    {
        var alice = await UserAsync("alice");
        Host.Faults.WritesDown = true;

        var id = (await (await CreateAsync(alice)).ExpectAsync(HttpStatusCode.Accepted)).GetProperty("id").GetString()!;
        Assert.Empty(await ListAsync(alice));

        Host.Faults.WritesDown = false;
        await EventuallyAsync(async () => (await ListAsync(alice)).SequenceEqual([id]), "the pending parcel never appeared");
        Assert.Equal(1, await StoredParcelsAsync());
    }

    [Fact]
    public async Task A_platform_lost_between_the_check_and_the_registration_leaves_the_parcel_pending_until_it_returns()
    {
        var alice = await UserAsync("alice");
        _relay.FailRegistrations = true;

        var id = (await (await CreateAsync(alice)).ExpectAsync(HttpStatusCode.Accepted)).GetProperty("id").GetString()!;
        Assert.Empty(await TuplesOfAsync(id));
        Assert.Empty(await ListAsync(alice));

        _relay.FailRegistrations = false;
        await EventuallyAsync(async () => (await ListAsync(alice)).SequenceEqual([id]), "the registration was never resent");
        Assert.Equal(1, await StoredParcelsAsync());
    }

    [Fact]
    public async Task A_pending_parcel_cannot_be_deleted_and_is_still_registered_later()
    {
        var alice = await UserAsync("alice");
        Host.Faults.WritesDown = true;
        var id = (await (await CreateAsync(alice)).ExpectAsync(HttpStatusCode.Accepted)).GetProperty("id").GetString()!;

        await (await alice.DeleteAsync($"/parcels/{id}")).ExpectProblemAsync(HttpStatusCode.NotFound);

        Host.Faults.WritesDown = false;
        await EventuallyAsync(async () => (await ListAsync(alice)).SequenceEqual([id]), "the pending parcel was lost");
    }

    [Fact]
    public async Task A_parcel_deleted_before_the_reply_to_its_registration_arrived_leaves_nothing_behind()
    {
        var alice = await UserAsync("alice");
        _relay.LoseRegistrationReplies = true;
        var id = (await (await CreateAsync(alice)).ExpectAsync(HttpStatusCode.Accepted)).GetProperty("id").GetString()!;
        Assert.Equal(["parent@customer:acme"], await TuplesOfAsync(id)); // the platform did take it

        // The removal queues behind the registration shipping still believes is unsent.
        await (await alice.DeleteAsync($"/parcels/{id}")).ExpectAsync(HttpStatusCode.Accepted);
        _relay.LoseRegistrationReplies = false;

        await EventuallyAsync(async () => (await TuplesOfAsync(id)).Length == 0, "the removal never reached the platform");
        Assert.Empty(await ListAsync(alice));
    }

    [Fact]
    public async Task An_unreachable_platform_refuses_every_request_and_returns_no_data()
    {
        var alice = await UserAsync("alice");
        var id = await CreatedAsync(alice);
        _relay.Unreachable = true;

        foreach (var response in new[]
                 {
                     await alice.GetAsync($"/parcels/{id}"), await alice.GetAsync("/parcels"), await alice.GetAsync("/parcels/nosuch"),
                     await CreateAsync(alice), await alice.DeleteAsync($"/parcels/{id}"),
                 })
        {
            var problem = await response.ExpectProblemAsync(HttpStatusCode.ServiceUnavailable);
            Assert.False(problem.TryGetProperty("id", out _));
        }

        _relay.Unreachable = false;
        Assert.Equal([id], await ListAsync(alice));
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
