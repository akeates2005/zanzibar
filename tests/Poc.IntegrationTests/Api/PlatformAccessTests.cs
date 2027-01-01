using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Poc.Api.Security;
using Poc.Application.Authorization;

namespace Poc.IntegrationTests.Api;

/// <summary>The scenarios of the <c>platform-service-access</c> spec: who may call, and what they may ask.</summary>
public sealed class PlatformAccessTests : PlatformApiTestBase
{
    private const string CheckRoute = "/platform/v1/check";
    private const string LookupRoute = "/platform/v1/lookup";

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await Host.Services.GetRequiredService<IRelationshipStore>().WriteAsync(
        [
            Touch("p1", "parent", new SubjectRef("customer", "acme")),
            Touch("p2", "parent", new SubjectRef("customer", "globex")),
        ], Ct);
    }

    private static RelationshipUpdate Touch(string id, string relation, SubjectRef subject) =>
        RelationshipUpdate.Touch(new Relationship(new ResourceRef(Parcel, id), relation, subject));

    private static object ViewOf(string type, string id) =>
        new { userId = "alice", resourceType = type, resourceId = id, permissions = new[] { "view" } };

    [Fact]
    public async Task A_registered_service_is_answered()
    {
        var held = await CheckAsync(await AsServiceAsync(), "alice", Parcel, "p1", "view", "delete");

        Assert.True(held.GetProperty("view").GetBoolean());
        Assert.True(held.GetProperty("delete").GetBoolean());
    }

    [Fact]
    public async Task A_users_token_is_refused_on_a_service_route()
    {
        var response = await (await AsAsync("priya")).PostJsonAsync(CheckRoute, ViewOf(Parcel, "p1"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_service_token_is_refused_on_a_user_route()
    {
        var response = await (await AsServiceAsync()).GetAsync("/api/tree");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_service_the_platform_has_not_registered_is_refused()
    {
        var response = await (await AsServiceAsync("unregistered-service")).PostJsonAsync(CheckRoute, ViewOf(Parcel, "p1"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task No_token_is_refused()
    {
        var response = await Host.ClientWithToken(null).PostJsonAsync(CheckRoute, ViewOf(Parcel, "p1"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("commerce/wallet", "uk-ops")]
    [InlineData("commerce/domain", "acme-uk")]
    public async Task Another_teams_type_cannot_be_asked_about(string type, string id)
    {
        var service = await AsServiceAsync();

        var check = await (await service.PostJsonAsync(CheckRoute, ViewOf(type, id))).ExpectProblemAsync(HttpStatusCode.Forbidden, code: "out_of_scope");

        Assert.False(check.TryGetProperty("permissions", out _));
        await (await service.PostJsonAsync(LookupRoute, new { userId = "alice", resourceType = type, permission = "view" }))
            .ExpectProblemAsync(HttpStatusCode.Forbidden, code: "out_of_scope");
    }

    [Fact]
    public async Task A_shared_type_can_be_checked_but_not_listed()
    {
        var service = await AsServiceAsync();

        Assert.True((await CheckAsync(service, "alice", "customer", "acme", "create_child")).GetProperty("create_child").GetBoolean());
        Assert.False((await CheckAsync(service, "erin", "customer", "acme", "create_child")).GetProperty("create_child").GetBoolean());
        await (await service.PostJsonAsync(LookupRoute, new { userId = "alice", resourceType = "customer", permission = "view" }))
            .ExpectProblemAsync(HttpStatusCode.Forbidden, code: "out_of_scope");
    }

    [Fact]
    public async Task Lookup_returns_only_what_the_user_holds()
    {
        var service = await AsServiceAsync();

        Assert.Equal(["p1"], await LookupAsync(service, "alice"));
        Assert.Equal(["p2"], await LookupAsync(service, "grace"));
        Assert.Equal(["p1", "p2"], await LookupAsync(service, "priya"));
    }

    [Fact]
    public async Task A_grant_and_its_revocation_show_in_the_next_answer()
    {
        var alice = await AsAsync("alice");
        var service = await AsServiceAsync();
        var grants = $"/api/access/grants?type={Uri.EscapeDataString(Parcel)}&id=p1";
        Assert.False((await CheckAsync(service, "frank", Parcel, "p1", "view")).GetProperty("view").GetBoolean());

        await (await alice.PutJsonAsync(grants, new { relation = "courier", subject = new { type = "user", id = "frank" } })).ExpectAsync(HttpStatusCode.OK);
        Assert.True((await CheckAsync(service, "frank", Parcel, "p1", "view")).GetProperty("view").GetBoolean());

        await (await alice.DeleteAsync($"{grants}&relation=courier&subjectType=user&subjectId=frank")).ExpectAsync(HttpStatusCode.OK);
        Assert.False((await CheckAsync(service, "frank", Parcel, "p1", "view")).GetProperty("view").GetBoolean());
    }

    [Theory]
    [InlineData("shipping/nothing", "view", "p1", "alice", "unknown_type")]
    [InlineData("shipping/parcel", "fly", "p1", "alice", "unknown_permission")]
    [InlineData("shipping/parcel", "view", "a:b", "alice", "invalid_id")]
    [InlineData("shipping/parcel", "view", "p1", "*", "invalid_id")]
    public async Task A_name_the_engine_would_reject_is_refused_as_a_bad_request_not_an_outage(
        string type, string permission, string id, string user, string code)
    {
        var response = await (await AsServiceAsync()).PostJsonAsync(
            CheckRoute, new { userId = user, resourceType = type, resourceId = id, permissions = new[] { permission } });

        await response.ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, code: code);
    }

    [Fact]
    public async Task An_engine_that_cannot_answer_gives_503_and_no_permissions()
    {
        var service = await AsServiceAsync();
        Host.Engine.Pause();
        try
        {
            var problem = await (await service.PostJsonAsync(CheckRoute, ViewOf(Parcel, "p1"))).ExpectProblemAsync(HttpStatusCode.ServiceUnavailable);
            Assert.False(problem.TryGetProperty("permissions", out _));
        }
        finally
        {
            Host.Engine.Resume();
        }
    }

    [Fact]
    public void Every_platform_route_is_for_services_and_demands_authentication()
    {
        var routes = Host.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().ToList();
        var platform = routes.Where(r => r.RoutePattern.RawText!.StartsWith("/platform", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(platform);
        Assert.All(platform, r =>
        {
            Assert.IsType<AccessRequirement.ServiceCaller>(r.Metadata.GetMetadata<AccessRequirement>());
            Assert.Contains(r.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.AuthorizationPolicy>(),
                p => p.AuthenticationSchemes.SequenceEqual([ServiceAuthentication.Scheme]));
        });
        Assert.All(routes.Except(platform), r => Assert.IsNotType<AccessRequirement.ServiceCaller>(r.Metadata.GetMetadata<AccessRequirement>()));
    }

    private static async Task<string[]> LookupAsync(HttpClient service, string user)
    {
        var response = await service.PostJsonAsync(LookupRoute, new { userId = user, resourceType = Parcel, permission = "view" });
        JsonElement body = await response.ExpectAsync(HttpStatusCode.OK);
        return body.GetProperty("ids").EnumerateArray().Select(i => i.GetString()!).Order(StringComparer.Ordinal).ToArray();
    }
}

/// <summary>A platform that is not ready answers no service, as it answers no user.</summary>
public sealed class PlatformNotReadyTests
{
    [Fact]
    public async Task Service_routes_answer_503_until_the_platform_is_ready()
    {
        var database = Path.Combine(Path.GetTempPath(), $"poc-unready-{Guid.NewGuid():N}.db");
        try
        {
            // Preserve mode over an empty engine and database never becomes ready.
            await using var host = await ApiHost.StartAsync(settings =>
            {
                settings["Poc:StartupMode"] = "Preserve";
                settings["Poc:DatabasePath"] = database;
                settings.Remove("Poc:SqliteDatabaseName");
                settings["Poc:Teams:shipping:ClientId"] = "shipping-service";
            }, waitUntilReady: false);
            var service = host.ClientWithToken(await host.ServiceTokenAsync("shipping-service"));

            var response = await service.PostJsonAsync("/platform/v1/check", new { });

            await response.ExpectProblemAsync(HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            File.Delete(database);
        }
    }
}
