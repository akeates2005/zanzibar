using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Poc.Application.Authorization;
using Poc.AuthzClient;
using Poc.IntegrationTests.Fixtures;
using static Poc.IntegrationTests.Service.AuthzServiceHost;

namespace Poc.IntegrationTests.Service;

/// <summary>
/// The client library as a team's program uses it: the same ports as over the engine, through the real service and issuer. Each
/// test has customers and objects of its own.
/// </summary>
public sealed class AuthzClientTests(AuthzServiceHost host) : IClassFixture<AuthzServiceHost>, IAsyncLifetime
{
    private readonly string _u = SpiceDbFixture.Unique();
    private ServiceProvider _billing = null!;
    private ServiceProvider _shipping = null!;

    private static CancellationToken Ct => CancellationToken.None;

    private ResourceRef C1 => new("customer", $"c1-{_u}");

    private SubjectRef Ann => SubjectRef.User($"ann-{_u}");

    private SubjectRef Bob => SubjectRef.User($"bob-{_u}");

    private IAuthorizer Authorizer => _billing.GetRequiredService<IAuthorizer>();

    private IRelationshipStore Store => _billing.GetRequiredService<IRelationshipStore>();

    public async Task InitializeAsync()
    {
        _billing = host.Program(Billing);
        _shipping = host.Program(ShippingApi);
        await host.Tuples.WriteAsync(
        [
            RelationshipUpdate.Touch(Tuple(C1, "parent", new("platform", "main"))),
            RelationshipUpdate.Touch(new(C1, "administrator", Ann)),
        ], Ct);
    }

    public async Task DisposeAsync()
    {
        await _billing.DisposeAsync();
        await _shipping.DisposeAsync();
    }

    private ResourceRef Wallet(string id) => new("billing/wallet", $"{id}-{_u}");

    private ResourceRef Parcel(string id) => new("shipping/parcel", $"{id}-{_u}");

    private ResourceRef Depot(string id) => new("shipping/depot", $"{id}-{_u}");

    private static Relationship Tuple(ResourceRef from, string relation, ResourceRef to) => new(from, relation, new SubjectRef(to.Type, to.Id));

    private static RelationshipUpdate[] Add(ResourceRef from, string relation, ResourceRef to) => [RelationshipUpdate.Touch(Tuple(from, relation, to))];

    private static RelationshipUpdate[] Remove(ResourceRef from, string relation, ResourceRef to) => [RelationshipUpdate.Delete(Tuple(from, relation, to))];

    private async Task<string[]> HeldAsync(ResourceRef resource) =>
        [.. (await host.Tuples.ReadAsync(new RelationshipFilter(resource.Type, resource.Id), Ct)).Select(t => $"{t.Relation}@{t.Subject}").Order(StringComparer.Ordinal)];

    private static async Task RefusedAsync(string code, Func<Task> action) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<AuthzRefusedException>(action)).Code);

    private static string[] Names(params string[] names) => names;

    [Fact]
    public async Task Questions_get_the_engines_answers()
    {
        await Store.WriteAsync(Add(Wallet("w1"), "parent", C1), Ct);
        await Store.WriteAsync(Add(Wallet("w2"), "parent", C1), Ct);
        await host.Tuples.WriteAsync([RelationshipUpdate.Touch(new(Wallet("w1"), "spender", Bob))], Ct);

        Assert.True(await Authorizer.CheckAsync(Ann, "spend", Wallet("w1"), Ct));
        Assert.True(await Authorizer.CheckAsync(Bob, "spend", Wallet("w1"), Ct));
        Assert.False(await Authorizer.CheckAsync(Bob, "spend", Wallet("w2"), Ct));

        var held = await Authorizer.CheckManyAsync(Bob, Wallet("w1"), ["spend", "manage_access", "spend"], Ct);
        Assert.Equal(new Dictionary<string, bool> { ["spend"] = true, ["manage_access"] = false }, held);
        Assert.Empty(await Authorizer.CheckManyAsync(Bob, Wallet("w1"), [], Ct));

        Assert.Equal(Names(Wallet("w1").Id, Wallet("w2").Id), (await Authorizer.LookupResourcesAsync(Ann, "billing/wallet", "spend", Ct)).Order(StringComparer.Ordinal));
        var spenders = await Authorizer.LookupSubjectsAsync(Wallet("w1"), "spend", "user", Ct);
        Assert.Contains(Ann, spenders);
        Assert.Contains(Bob, spenders);
    }

    [Fact]
    public async Task The_changes_a_projector_makes_arrive_and_may_be_replayed()
    {
        var store = _shipping.GetRequiredService<IRelationshipStore>();
        await store.WriteAsync(Add(Depot("d1"), "parent", C1), Ct);
        await store.WriteAsync(Add(Depot("d2"), "parent", C1), Ct);
        await Store.WriteAsync(Add(Wallet("w"), "parent", C1), Ct);

        // Create, and create again: an outbox message may be handled twice.
        for (var i = 0; i < 2; i++) Assert.NotEmpty(await store.WriteAsync(Add(Parcel("p"), "parent", Depot("d1")), Ct));
        await store.WriteAsync(Add(Parcel("p"), "payer", Wallet("w")), Ct);
        Assert.Equal(Names($"parent@{Depot("d1")}", $"payer@{Wallet("w")}"), await HeldAsync(Parcel("p")));

        // Move, written as EventTupleMapper writes one, and the other way round.
        for (var i = 0; i < 2; i++) await store.WriteAsync([.. Remove(Parcel("p"), "parent", Depot("d1")), .. Add(Parcel("p"), "parent", Depot("d2"))], Ct);
        Assert.Equal(Names($"parent@{Depot("d2")}", $"payer@{Wallet("w")}"), await HeldAsync(Parcel("p")));
        await store.WriteAsync([.. Add(Parcel("p"), "parent", Depot("d1")), .. Remove(Parcel("p"), "parent", Depot("d2"))], Ct);
        Assert.Equal(Names($"parent@{Depot("d1")}", $"payer@{Wallet("w")}"), await HeldAsync(Parcel("p")));

        // What is read is what is stored.
        var read = await store.ReadAsync(new RelationshipFilter("shipping/parcel", Parcel("p").Id, "payer"), Ct);
        Assert.Equal([Tuple(Parcel("p"), "payer", Wallet("w"))], read);
        Assert.True(await store.AnyAsync(new RelationshipFilter("shipping/parcel", Parcel("p").Id), Ct));

        // A reference can go as a tuple or as the filter that names it exactly.
        await store.WriteAsync(Remove(Parcel("p"), "payer", Wallet("w")), Ct);
        await store.WriteAsync(Add(Parcel("p"), "payer", Wallet("w")), Ct);
        Assert.NotNull(await store.DeleteAsync(new RelationshipFilter("shipping/parcel", Parcel("p").Id, "payer", new SubjectFilter("billing/wallet", Wallet("w").Id, "")), Ct));
        Assert.Equal(Names($"parent@{Depot("d1")}"), await HeldAsync(Parcel("p")));

        // The object goes with everything it holds. Nothing is left to delete the second time, so there is no token.
        Assert.NotNull(await store.DeleteAsync(new RelationshipFilter("shipping/parcel", Parcel("p").Id), Ct));
        Assert.Null(await store.DeleteAsync(new RelationshipFilter("shipping/parcel", Parcel("p").Id), Ct));
        Assert.False(await store.AnyAsync(new RelationshipFilter("shipping/parcel", Parcel("p").Id), Ct));
    }

    [Fact]
    public async Task An_answer_can_be_asked_for_at_least_as_fresh_as_a_write()
    {
        var token = await Store.WriteAsync(Add(Wallet("w"), "parent", C1), Ct);
        var fresh = _billing.GetRequiredService<IAuthorizerAtRevision>();

        Assert.True(await fresh.AtLeastAsFreshAs(token).CheckAsync(Ann, "spend", Wallet("w"), Ct));
        Assert.Equal(Names(Wallet("w").Id), await fresh.AtLeastAsFreshAs(token).LookupResourcesAsync(Ann, "billing/wallet", "spend", Ct));
        Assert.Contains(Ann, await fresh.AtLeastAsFreshAs(token).LookupSubjectsAsync(Wallet("w"), "spend", "user", Ct));
        // The token really is sent, with every kind of question.
        var nonsense = fresh.AtLeastAsFreshAs("not a token");
        await RefusedAsync("invalid_zed_token", () => nonsense.CheckAsync(Ann, "spend", Wallet("w"), Ct));
        await RefusedAsync("invalid_zed_token", () => nonsense.LookupResourcesAsync(Ann, "billing/wallet", "spend", Ct));
        await RefusedAsync("invalid_zed_token", () => nonsense.LookupSubjectsAsync(Wallet("w"), "spend", "user", Ct));
    }

    [Fact]
    public async Task A_refusal_is_an_exception_with_the_services_code()
    {
        await RefusedAsync(AuthzRefusedException.OutOfScope, () => Authorizer.CheckAsync(Ann, "view", Parcel("p"), Ct));
        await RefusedAsync(AuthzRefusedException.OutOfScope, () => Store.WriteAsync(Add(Parcel("p"), "parent", C1), Ct));
        await RefusedAsync(AuthzRefusedException.OutOfScope, () => Store.ReadAsync(new RelationshipFilter("shipping/parcel"), Ct));
        await RefusedAsync("role_grant", () => Store.WriteAsync([RelationshipUpdate.Touch(new(Wallet("w"), "spender", Bob))], Ct));

        // Somebody else takes the id between the service's look and its write.
        host.Faults.BeforeNextWrite = () => host.Tuples.WriteAsync(Add(Wallet("raced"), "parent", C1), Ct);
        await RefusedAsync(AuthzRefusedException.ChangedMeanwhile, () => Store.WriteAsync(Add(Wallet("raced"), "parent", C1), Ct));
        await Store.WriteAsync(Add(Wallet("raced"), "parent", C1), Ct); // and asking again settles it
    }

    [Fact]
    public async Task While_the_engine_is_down_every_question_and_write_fails_as_worth_retrying()
    {
        await Store.WriteAsync(Add(Wallet("w"), "parent", C1), Ct);
        host.Faults.Down = true;
        try
        {
            var filter = new RelationshipFilter("billing/wallet", Wallet("w").Id);
            foreach (var call in new Func<Task>[] { () => Store.ReadAsync(filter, Ct), () => Store.AnyAsync(filter, Ct), () => Store.DeleteAsync(filter, Ct), () => Store.WriteAsync(Add(Wallet("w"), "parent", C1), Ct) })
                Assert.True((await Assert.ThrowsAsync<AuthorizationUnavailableException>(call)).IsTransient);
        }
        finally
        {
            host.Faults.Down = false;
        }
    }

    [Fact]
    public async Task A_service_or_an_issuer_that_cannot_be_reached_is_worth_retrying_and_a_wrong_secret_is_not()
    {
        var nowhere = new Uri($"http://127.0.0.1:{NativeSpiceDbHost.FreePort()}");

        async Task<bool> TransientAsync(Action<AuthzClientOptions> configure)
        {
            await using var program = host.Program(Billing, configure);
            return (await Assert.ThrowsAsync<AuthorizationUnavailableException>(
                () => program.GetRequiredService<IAuthorizer>().CheckAsync(Ann, "view", C1, Ct))).IsTransient;
        }

        Assert.True(await TransientAsync(o => o.ServiceUrl = nowhere));
        Assert.True(await TransientAsync(o => o.TokenUrl = nowhere));
        Assert.False(await TransientAsync(o => o.ClientSecret = "wrong"));
    }

    [Fact]
    public async Task A_redirect_is_not_followed_so_the_secret_and_the_token_go_nowhere_else()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var elsewhere = builder.Build();
        var visits = 0;
        elsewhere.MapPost("/moved/{**path}", () => Results.Redirect("/trap", permanent: true, preserveMethod: true));
        elsewhere.MapPost("/trap", () =>
        {
            Interlocked.Increment(ref visits);
            return Results.Ok();
        });
        await elsewhere.StartAsync();
        var moved = new Uri(elsewhere.Urls.Single() + "/moved");

        foreach (var configure in new Action<AuthzClientOptions>[] { o => o.ServiceUrl = moved, o => o.TokenUrl = moved })
        {
            await using var program = host.Program(Billing, configure);
            await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => program.GetRequiredService<IAuthorizer>().CheckAsync(Ann, "view", C1, Ct));
        }

        Assert.Equal(0, visits);
    }
}
