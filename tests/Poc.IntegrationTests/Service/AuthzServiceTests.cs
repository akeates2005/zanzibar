using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Poc.Application.Authorization;
using Poc.AuthzClient;
using Poc.IntegrationTests.Fixtures;
using static Poc.IntegrationTests.Service.AuthzServiceHost;

namespace Poc.IntegrationTests.Service;

/// <summary>
/// The platform service as a team's program meets it: over HTTP, with a token from the issuer, in front of a real SpiceDB. Each
/// test has customers and objects of its own.
/// </summary>
public sealed class AuthzServiceTests(AuthzServiceHost host) : IClassFixture<AuthzServiceHost>, IAsyncLifetime
{
    private static readonly ResourceRef Main = new("platform", "main");

    private readonly string _u = SpiceDbFixture.Unique();

    private static CancellationToken Ct => CancellationToken.None;

    private ResourceRef C1 => new("customer", $"c1-{_u}");

    private ResourceRef C2 => new("customer", $"c2-{_u}");

    private SubjectRef Ann => SubjectRef.User($"ann-{_u}");

    public async Task InitializeAsync()
    {
        await StoreAsync(C1, "parent", Main);
        await StoreAsync(C2, "parent", Main);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private ResourceRef Wallet(string id) => new("billing/wallet", $"{id}-{_u}");

    private ResourceRef Parcel(string id) => new("shipping/parcel", $"{id}-{_u}");

    private ResourceRef Depot(string id) => new("shipping/depot", $"{id}-{_u}");

    private static Relationship Tuple(ResourceRef from, string relation, ResourceRef to) => new(from, relation, new SubjectRef(to.Type, to.Id));

    private static Relationship ClientTuple(string team, string client) => new(new("authz/team", team), "client", new("authz/client", client));

    /// <summary>Writes straight to the engine, to set up what is already there.</summary>
    private Task<string> StoreAsync(ResourceRef from, string relation, ResourceRef to) => StoreAsync(Tuple(from, relation, to));

    private Task<string> StoreAsync(Relationship tuple) => host.Tuples.WriteAsync([RelationshipUpdate.Touch(tuple)], Ct);

    private Task<string> UnstoreAsync(Relationship tuple) => host.Tuples.WriteAsync([RelationshipUpdate.Delete(tuple)], Ct);

    private async Task<string[]> HeldAsync(ResourceRef resource) =>
        [.. (await host.Tuples.ReadAsync(new RelationshipFilter(resource.Type, resource.Id), Ct)).Select(t => $"{t.Relation}@{t.Subject}").Order(StringComparer.Ordinal)];

    private static string[] Names(params string[] names) => names;

    private static object Dto(ResourceRef r) => new { type = r.Type, id = r.Id };

    private static object Dto(SubjectRef s) => new { type = s.Type, id = s.Id, relation = s.Relation };

    private static object Dto(Relationship t) => new { resource = Dto(t.Resource), relation = t.Relation, subject = Dto(t.Subject) };

    private async Task<HttpResponseMessage> PostAsync(string client, string path, object body) =>
        await (await host.AsAsync(client)).PostAsJsonAsync(new Uri("/v1/" + path, UriKind.Relative), body);

    private async Task<T> OkAsync<T>(string client, string path, object body)
    {
        using var response = await PostAsync(client, path, body);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task RefusedAsync(HttpStatusCode status, string? code, string client, string path, object body)
    {
        using var response = await PostAsync(client, path, body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"{(int)response.StatusCode}: {text}");
        var problem = JsonDocument.Parse(text).RootElement;
        Assert.Equal(code, problem.TryGetProperty("code", out var c) ? c.GetString() : null);
    }

    private Task OutOfScopeAsync(string client, string path, object body) => RefusedAsync(HttpStatusCode.Forbidden, "out_of_scope", client, path, body);

    private Task RuleAsync(string code, string client, string path, object body) => RefusedAsync(HttpStatusCode.UnprocessableEntity, code, client, path, body);

    private static object Question(SubjectRef subject, ResourceRef resource, string permission, string? zedToken = null) =>
        new { subject = Dto(subject), resource = Dto(resource), permissions = new[] { permission }, zedToken };

    private async Task<bool> MayAsync(string client, SubjectRef subject, ResourceRef resource, string permission, string? zedToken = null) =>
        (await OkAsync<CheckResponse>(client, "check", Question(subject, resource, permission, zedToken))).Permissions[permission];

    private Task<WriteResponse> WriteAsync(string client, ResourceRef from, string relation, ResourceRef to) =>
        OkAsync<WriteResponse>(client, "relationships/write", Dto(Tuple(from, relation, to)));

    // ---- Who is calling -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Only_a_program_that_signed_in_as_itself_gets_in()
    {
        async Task<HttpStatusCode> StatusAsync(string? token)
        {
            using var http = host.WithToken(token);
            using var response = await http.PostAsJsonAsync(new Uri("/v1/check", UriKind.Relative), Question(Ann, C1, "view"));
            return response.StatusCode;
        }

        string Token(Dictionary<string, object> claims, string audience = "poc-authz") => host.Tokens.Issue(claims, TimeSpan.FromMinutes(5), audience).Token;

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(Token(new() { ["client_id"] = Billing })));

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(null));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(Token(new() { ["client_id"] = Billing }, "poc-api")));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(Token(new() { ["sub"] = Billing })));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(Token(new() { ["client_id"] = "a b" })));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(Token(new() { ["client_id"] = new[] { Billing, ShippingApi } })));
        // A person signed in through the program: the token names both.
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(Token(new() { ["client_id"] = Billing, ["extension_userId"] = "alice" })));
    }

    [Fact]
    public async Task The_issuer_signs_in_only_a_program_it_knows_with_the_right_secret()
    {
        using var wrong = await host.SignInAsync(Billing, "guess");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        using var unknown = await host.SignInAsync("nobody");
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
    }

    [Fact]
    public async Task A_program_that_no_team_lists_can_ask_nothing()
    {
        await OutOfScopeAsync("stranger", "check", Question(Ann, C1, "view"));
        await OutOfScopeAsync("stranger", "check", Question(Ann, Wallet("w"), "spend"));
        await OutOfScopeAsync("stranger", "relationships/write", Dto(Tuple(Wallet("w"), "parent", C1)));
    }

    // ---- Questions ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_program_may_check_its_own_types_the_shared_types_and_what_another_team_exports_to_it()
    {
        await StoreAsync(Wallet("w"), "parent", C1);
        await StoreAsync(new(Wallet("w"), "spender", Ann));
        await StoreAsync(new(C2, "administrator", Ann));

        Assert.True(await MayAsync(Billing, Ann, Wallet("w"), "spend"));
        Assert.False(await MayAsync(Billing, Ann, Wallet("w"), "manage_access"));
        Assert.True(await MayAsync(ShippingApi, Ann, C2, "admin"));
        Assert.False(await MayAsync(ShippingApi, Ann, C1, "admin"));
        Assert.True(await MayAsync(ShippingApi, Ann, Wallet("w"), "spend"));
    }

    [Fact]
    public async Task Everything_else_is_out_of_scope_whether_or_not_it_exists()
    {
        await OutOfScopeAsync(ShippingApi, "check", Question(Ann, Wallet("w"), "view")); // exported: spend only
        await OutOfScopeAsync(ShippingApi, "check", Question(Ann, new("billing/tariff", "t"), "view"));
        await OutOfScopeAsync(Billing, "check", Question(Ann, Parcel("p"), "view"));
        await OutOfScopeAsync(Other, "check", Question(Ann, Wallet("w"), "spend")); // does not use it
        await OutOfScopeAsync(ShippingApi, "check", Question(Ann, new("nowhere/thing", "t"), "view"));
        await OutOfScopeAsync(ShippingApi, "check", Question(Ann, new("bad prefix/thing", "t"), "view"));
        await OutOfScopeAsync(Billing, "check", Question(new("authz/client", Billing), new("authz/namespace", "billing"), "write"));
        // One permission out of scope refuses the whole question.
        await OutOfScopeAsync(ShippingApi, "check", new { subject = Dto(Ann), resource = Dto(Wallet("w")), permissions = Names("spend", "view") });
    }

    [Fact]
    public async Task A_question_may_be_about_people_and_the_programs_own_objects_but_not_another_teams()
    {
        await OutOfScopeAsync(ShippingApi, "check", Question(new(Wallet("w").Type, Wallet("w").Id), Parcel("p"), "view"));
        await OutOfScopeAsync(Billing, "lookup-subjects", new { resource = Dto(Wallet("w")), permission = "view", subjectType = "authz/client" });
        await OutOfScopeAsync(Billing, "lookup-resources", new { subject = Dto(new SubjectRef("authz/client", Billing)), resourceType = "billing/wallet", permission = "view" });
    }

    [Fact]
    public async Task What_cannot_be_asked_of_a_type_in_scope_is_named()
    {
        await RuleAsync("unknown_permission", Billing, "check", Question(Ann, Wallet("w"), "fly"));
        await RuleAsync("unknown_permission", Billing, "check", Question(Ann, Wallet("w"), "spender")); // a relation
        await RuleAsync("invalid_object", Billing, "check", Question(Ann, new("billing/wallet", "a b"), "view"));
        await RuleAsync("invalid_subject", Billing, "check", Question(SubjectRef.User("*"), Wallet("w"), "view"));
        await RuleAsync("invalid_subject", Billing, "check", Question(new("user", "ann", "friend"), Wallet("w"), "view"));
        await RuleAsync("invalid_subject", Billing, "lookup-subjects", new { resource = Dto(Wallet("w")), permission = "view", subjectType = "billing/nothing" });
        await RefusedAsync(HttpStatusCode.BadRequest, null, Billing, "check", new { subject = Dto(Ann), resource = Dto(Wallet("w")), permissions = Array.Empty<string>() });
        await RefusedAsync(HttpStatusCode.BadRequest, null, Billing, "check", new { subject = Dto(Ann), permissions = Names("view") });
    }

    [Fact]
    public async Task Lookups_follow_the_same_scope()
    {
        await StoreAsync(Wallet("w1"), "parent", C1);
        await StoreAsync(Wallet("w2"), "parent", C1);
        await StoreAsync(new(Wallet("w1"), "spender", Ann));

        object Resources(string permission) => new { subject = Dto(Ann), resourceType = "billing/wallet", permission };
        object Subjects(string permission) => new { resource = Dto(Wallet("w1")), permission, subjectType = "user" };
        foreach (var client in new[] { Billing, ShippingApi })
        {
            Assert.Equal([Wallet("w1").Id], (await OkAsync<LookupResourcesResponse>(client, "lookup-resources", Resources("spend"))).Ids);
            Assert.Equal([Ann.Id], (await OkAsync<LookupSubjectsResponse>(client, "lookup-subjects", Subjects("spend"))).Ids);
        }

        await OutOfScopeAsync(ShippingApi, "lookup-resources", Resources("view"));
        await OutOfScopeAsync(ShippingApi, "lookup-subjects", Subjects("view"));
    }

    [Fact]
    public async Task Tuples_may_be_read_for_the_programs_own_types_only()
    {
        await StoreAsync(Wallet("w"), "parent", C1);
        await StoreAsync(new(Wallet("w"), "spender", Ann));

        object Filter(string type, string? relation = null) => new { resourceType = type, resourceId = type == "customer" ? C1.Id : Wallet("w").Id, relation };
        var all = await OkAsync<ReadRelationshipsResponse>(Billing, "relationships/read", Filter("billing/wallet"));
        Assert.Equal(["parent", "spender"], all.Relationships.Select(r => r.Relation!).Order(StringComparer.Ordinal));
        var spenders = await OkAsync<ReadRelationshipsResponse>(Billing, "relationships/read", Filter("billing/wallet", "spender"));
        Assert.Equal(Ann.Id, Assert.Single(spenders.Relationships).Subject!.Id);

        await OutOfScopeAsync(ShippingApi, "relationships/read", Filter("billing/wallet"));
        await OutOfScopeAsync(Billing, "relationships/read", Filter("customer"));
        await OutOfScopeAsync(Billing, "relationships/read", new { resourceType = "authz/team" });
        await RuleAsync("invalid_object", Billing, "relationships/read", Filter("billing/wallet", "nothing"));
    }

    [Fact]
    public async Task A_ZedToken_from_a_write_reaches_the_engine_with_the_next_question()
    {
        var written = await WriteAsync(Billing, Wallet("w"), "parent", C1);
        await StoreAsync(new(C1, "administrator", Ann));
        Assert.False(string.IsNullOrEmpty(written.ZedToken));

        Assert.False(await MayAsync(Billing, SubjectRef.User("nobody"), Wallet("w"), "view", written.ZedToken));
        await RuleAsync("invalid_zed_token", Billing, "check", Question(Ann, Wallet("w"), "view", "not-a-token"));
    }

    // ---- Writes ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_program_creates_moves_and_links_its_own_objects()
    {
        await StoreAsync(Wallet("w"), "parent", C1);
        await WriteAsync(ShippingApi, Depot("d"), "parent", C1);
        await WriteAsync(ShippingApi, Parcel("p"), "parent", C1);
        await WriteAsync(ShippingApi, Parcel("p"), "payer", Wallet("w"));
        Assert.Equal([$"parent@{C1}", $"payer@{Wallet("w")}"], await HeldAsync(Parcel("p")));

        // The new parent replaces the old one: two would put the object in two places at once.
        await WriteAsync(ShippingApi, Parcel("p"), "parent", Depot("d"));
        Assert.Equal([$"parent@{Depot("d")}", $"payer@{Wallet("w")}"], await HeldAsync(Parcel("p")));

        await WriteAsync(ShippingApi, Parcel("p"), "parent", Depot("d")); // a replay
        await OkAsync<WriteResponse>(ShippingApi, "relationships/delete", Dto(Tuple(Parcel("p"), "payer", Wallet("w"))));
        await OkAsync<WriteResponse>(ShippingApi, "relationships/delete", Dto(Tuple(Parcel("p"), "payer", Wallet("w"))));
        Assert.Equal([$"parent@{Depot("d")}"], await HeldAsync(Parcel("p")));
    }

    [Theory]
    [InlineData("relationships/write")]
    [InlineData("relationships/delete")]
    public async Task What_no_team_may_write_is_refused_before_ownership_is_asked(string path)
    {
        await RuleAsync("platform_type", Billing, path, Dto(ClientTuple("team-b", "friend")));
        await RuleAsync("role_grant", Billing, path, Dto(new Relationship(Wallet("w"), "spender", Ann)));
        await RuleAsync("role_grant", ShippingApi, path, Dto(new Relationship(Wallet("w"), "spender", Ann)));
        await RuleAsync("unknown_type", Billing, path, Dto(Tuple(new("billing/nothing", "n"), "parent", C1)));
        await RuleAsync("unknown_type", Billing, path, Dto(Tuple(new("user", "ann"), "parent", C1)));
        await RuleAsync("unknown_relation", Billing, path, Dto(Tuple(Wallet("w"), "cousin", C1)));
    }

    [Fact]
    public async Task Another_teams_types_and_the_shared_types_cannot_be_written()
    {
        await StoreAsync(Wallet("w"), "parent", C1);
        await OutOfScopeAsync(ShippingApi, "relationships/write", Dto(Tuple(Wallet("new"), "parent", C1)));
        await OutOfScopeAsync(ShippingApi, "relationships/delete", Dto(Tuple(Wallet("w"), "backup", Wallet("w"))));
        await OutOfScopeAsync(ShippingApi, "objects/delete", Dto(Wallet("w")));
        await OutOfScopeAsync(Billing, "relationships/write", Dto(Tuple(new("customer", $"new-{_u}"), "parent", Main)));
        await OutOfScopeAsync(Billing, "objects/delete", Dto(C1));
        Assert.Equal([$"parent@{C1}"], await HeldAsync(Wallet("w")));
    }

    [Fact]
    public async Task The_same_customer_rules_are_enforced()
    {
        await StoreAsync(Wallet("w"), "parent", C1);
        await WriteAsync(ShippingApi, Parcel("p"), "parent", C2);

        await RuleAsync("cross_customer_reference", ShippingApi, "relationships/write", Dto(Tuple(Parcel("p"), "payer", Wallet("w"))));
        await RuleAsync("cross_customer_move", ShippingApi, "relationships/write", Dto(Tuple(Parcel("p"), "parent", C1)));
        await RuleAsync("subject_not_accepted", ShippingApi, "relationships/write", Dto(Tuple(Parcel("p"), "parent", Wallet("w"))));
        await RuleAsync("parent_required", ShippingApi, "relationships/delete", Dto(Tuple(Parcel("p"), "parent", C2)));
        Assert.Equal([$"parent@{C2}"], await HeldAsync(Parcel("p")));
    }

    [Fact]
    public async Task Deleting_an_object_takes_everything_it_holds_once_nothing_is_under_it()
    {
        await WriteAsync(ShippingApi, Depot("d"), "parent", C1);
        await WriteAsync(ShippingApi, Parcel("p"), "parent", Depot("d"));
        await RuleAsync("has_children", ShippingApi, "objects/delete", Dto(Depot("d")));
        Assert.Equal([$"parent@{C1}"], await HeldAsync(Depot("d")));

        await OkAsync<WriteResponse>(ShippingApi, "objects/delete", Dto(Parcel("p")));
        Assert.NotNull((await OkAsync<WriteResponse>(ShippingApi, "objects/delete", Dto(Depot("d")))).ZedToken);
        Assert.Empty(await HeldAsync(Depot("d")));
        Assert.Null((await OkAsync<WriteResponse>(ShippingApi, "objects/delete", Dto(Depot("d")))).ZedToken);
    }

    [Fact]
    public async Task An_object_with_more_roles_than_one_write_may_hold_is_deleted_whole()
    {
        await StoreAsync(Wallet("w"), "parent", C1);
        foreach (var part in Enumerable.Range(0, 1100).Chunk(1000))
            await host.Tuples.WriteAsync([.. part.Select(i => RelationshipUpdate.Touch(new(Wallet("w"), "spender", SubjectRef.User($"u{i}-{_u}"))))], Ct);

        await OkAsync<WriteResponse>(Billing, "objects/delete", Dto(Wallet("w")));
        Assert.Empty(await HeldAsync(Wallet("w")));
    }

    // ---- What changes between the decision and the write ----------------------------------------------------------

    private async Task ChangedMeanwhileAsync(Func<Task> change, string client, string path, object body)
    {
        host.Faults.BeforeNextWrite = change;
        await RefusedAsync(HttpStatusCode.Conflict, "changed_meanwhile", client, path, body);
        Assert.Null(host.Faults.BeforeNextWrite);
    }

    [Fact]
    public async Task A_program_cut_off_before_its_write_arrives_is_refused()
    {
        var body = Dto(Tuple(Wallet("w"), "parent", C1));
        var client = ClientTuple("team-b", Billing);
        try
        {
            await ChangedMeanwhileAsync(() => UnstoreAsync(client), Billing, "relationships/write", body);
            Assert.Empty(await HeldAsync(Wallet("w")));
            await OutOfScopeAsync(Billing, "relationships/write", body);
        }
        finally
        {
            await StoreAsync(client);
        }
    }

    [Fact]
    public async Task A_type_that_passed_to_another_team_before_the_write_arrives_is_refused()
    {
        var owner = new Relationship(new("authz/namespace", "billing"), "owner", new("authz/team", "team-b"));
        try
        {
            await ChangedMeanwhileAsync(() => UnstoreAsync(owner), Billing, "relationships/write", Dto(Tuple(Wallet("w"), "parent", C1)));
            Assert.Empty(await HeldAsync(Wallet("w")));
        }
        finally
        {
            await StoreAsync(owner);
        }
    }

    [Fact]
    public async Task A_place_or_an_id_that_changed_before_the_write_arrives_is_refused()
    {
        await StoreAsync(Wallet("w"), "parent", C1);
        await StoreAsync(Depot("d"), "parent", C1);
        await StoreAsync(Parcel("old"), "parent", C1);

        // The parent has gone.
        await ChangedMeanwhileAsync(() => UnstoreAsync(Tuple(Depot("d"), "parent", C1)), ShippingApi, "relationships/write", Dto(Tuple(Parcel("p1"), "parent", Depot("d"))));
        // Somebody else has used the id, as an object and as the target of a reference.
        await ChangedMeanwhileAsync(() => StoreAsync(Parcel("p2"), "parent", C2), ShippingApi, "relationships/write", Dto(Tuple(Parcel("p2"), "parent", C1)));
        await ChangedMeanwhileAsync(() => StoreAsync(Parcel("old"), "payer", Wallet("new")), Billing, "relationships/write", Dto(Tuple(Wallet("new"), "parent", C2)));
        // The object at the other end has gone.
        await ChangedMeanwhileAsync(() => UnstoreAsync(Tuple(Wallet("w"), "parent", C1)), ShippingApi, "relationships/write", Dto(Tuple(Parcel("old"), "payer", Wallet("w"))));
        // A child has arrived.
        await StoreAsync(Depot("d2"), "parent", C1);
        await ChangedMeanwhileAsync(() => StoreAsync(Parcel("p3"), "parent", Depot("d2")), ShippingApi, "objects/delete", Dto(Depot("d2")));
        Assert.Equal([$"parent@{C1}"], await HeldAsync(Depot("d2")));
    }

    [Fact]
    public async Task Two_moves_that_would_put_each_object_inside_the_other_cannot_both_happen()
    {
        await StoreAsync(Depot("a"), "parent", C1);
        await StoreAsync(Depot("b"), "parent", C1);

        await ChangedMeanwhileAsync(
            () => host.Tuples.WriteAsync([RelationshipUpdate.Delete(Tuple(Depot("b"), "parent", C1)), RelationshipUpdate.Touch(Tuple(Depot("b"), "parent", Depot("a")))], Ct),
            ShippingApi, "relationships/write", Dto(Tuple(Depot("a"), "parent", Depot("b"))));
        Assert.Equal([$"parent@{C1}"], await HeldAsync(Depot("a")));
    }
}

/// <summary>What the service remembers, and what it does when the engine changes or goes. These change what every test would see.</summary>
public sealed class AuthzServiceChangeTests : IAsyncLifetime
{
    private static readonly Uri CheckPath = new("/v1/check", UriKind.Relative);
    private static readonly Relationship BillingClient = new(new("authz/team", "team-b"), "client", new("authz/client", Billing));

    private readonly AuthzServiceHost _host = new();

    private static CancellationToken Ct => CancellationToken.None;

    public Task InitializeAsync() => _host.InitializeAsync();

    public Task DisposeAsync() => _host.DisposeAsync();

    private async Task<HttpStatusCode> CheckAsync(string client, string type, string permission)
    {
        using var response = await (await _host.AsAsync(client)).PostAsJsonAsync(
            CheckPath, new { subject = new { type = "user", id = "ann" }, resource = new { type, id = "x" }, permissions = new[] { permission } });
        return response.StatusCode;
    }

    [Fact]
    public async Task A_program_that_is_cut_off_can_read_for_five_more_seconds_and_no_longer()
    {
        Assert.Equal(HttpStatusCode.OK, await CheckAsync(Billing, "billing/wallet", "spend"));
        await _host.Tuples.WriteAsync([RelationshipUpdate.Delete(BillingClient)], Ct);

        _host.Clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(HttpStatusCode.OK, await CheckAsync(Billing, "billing/wallet", "spend"));
        _host.Clock.Advance(TimeSpan.FromSeconds(2.1)); // a use in between does not extend it
        Assert.Equal(HttpStatusCode.Forbidden, await CheckAsync(Billing, "billing/wallet", "spend"));

        // A refusal is not remembered.
        await _host.Tuples.WriteAsync([RelationshipUpdate.Touch(BillingClient)], Ct);
        Assert.Equal(HttpStatusCode.OK, await CheckAsync(Billing, "billing/wallet", "spend"));
    }

    [Fact]
    public async Task A_schema_deployed_while_the_service_runs_is_noticed()
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await CheckAsync(Billing, "billing/invoice", "view"));
        await _host.WriteSchemaAsync(SchemaText + "\n\ndefinition billing/invoice {\n    relation parent: customer\n    permission view = parent->admin\n    permission manage_access = parent->admin\n}\n");

        _host.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.OK, await CheckAsync(Billing, "billing/invoice", "view"));
    }

    [Fact]
    public async Task When_the_engine_is_down_every_question_is_refused_even_from_a_program_just_allowed()
    {
        Assert.Equal(HttpStatusCode.OK, await CheckAsync(Billing, "billing/wallet", "spend"));
        using var anyone = _host.WithToken(null);
        using (var healthy = await anyone.GetAsync(new Uri("/health", UriKind.Relative))) Assert.Equal(HttpStatusCode.OK, healthy.StatusCode);

        await _host.Engine.DisposeAsync();
        _host.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, await CheckAsync(Billing, "billing/wallet", "spend"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await CheckAsync(ShippingApi, "billing/wallet", "spend"));
        _host.Clock.Advance(TimeSpan.FromSeconds(5));
        using var ill = await anyone.GetAsync(new Uri("/health", UriKind.Relative));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ill.StatusCode);
    }
}
