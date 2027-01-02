using System.Net;
using System.Text;
using Poc.Application.Authorization;
using Poc.AuthzClient;

namespace Poc.UnitTests.Authorization;

/// <summary>The client library against a service and an issuer that misbehave. The integration tests use the real ones.</summary>
public sealed class AuthzClientTests
{
    private static readonly ResourceRef Wallet = new("billing/wallet", "w");
    private static readonly ResourceRef Customer = new("customer", "c");
    private static readonly string[] TwoPermissions = ["spend", "view"];
    private static readonly string[] FirstThenSecond = ["token-1", "token-2"];

    private static CancellationToken Ct => CancellationToken.None;

    private static SubjectRef Ann => SubjectRef.User("ann");

    private static HttpResponseMessage Answer(HttpStatusCode status, string body, string type = "application/json") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, type) };

    private static HttpResponseMessage Yes() => Answer(HttpStatusCode.OK, """{"permissions":{"spend":true}}""");

    private static AuthzClientOptions Options() => new()
    {
        ServiceUrl = new Uri("https://authz.test/base/"),
        TokenUrl = new Uri("https://issuer.test/token"),
        ClientId = "billing-api",
        ClientSecret = "s3cret",
    };

    private static Relationship Parent(string wallet, string customer) => new(new("billing/wallet", wallet), "parent", new("customer", customer));

    // ---- Signing in -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Calls_share_one_sign_in_until_shortly_before_the_token_ends()
    {
        var net = new FakeNetwork { LivesFor = 600 };
        var clock = new Clock();
        using var connection = new ServiceConnection(Options(), clock, net);
        var authorizer = new ServiceAuthorizer(connection);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => authorizer.CheckAsync(Ann, "spend", Wallet, Ct)));
        Assert.Equal(1, net.SignIns);

        clock.Advance(TimeSpan.FromSeconds(539));
        await authorizer.CheckAsync(Ann, "spend", Wallet, Ct);
        Assert.Equal(1, net.SignIns);
        clock.Advance(TimeSpan.FromSeconds(2)); // less than a minute is left
        await authorizer.CheckAsync(Ann, "spend", Wallet, Ct);
        Assert.Equal(2, net.SignIns);
        Assert.Equal("token-2", net.TokensSent[^1]);
    }

    [Fact]
    public async Task A_token_with_a_short_life_is_still_used_more_than_once()
    {
        var net = new FakeNetwork { LivesFor = 30 };
        var clock = new Clock();
        using var connection = new ServiceConnection(Options(), clock, net);
        var authorizer = new ServiceAuthorizer(connection);

        await authorizer.CheckAsync(Ann, "spend", Wallet, Ct);
        clock.Advance(TimeSpan.FromSeconds(20));
        await authorizer.CheckAsync(Ann, "spend", Wallet, Ct);
        Assert.Equal(1, net.SignIns);
    }

    [Fact]
    public async Task A_refused_token_is_replaced_once_and_then_it_is_a_failure()
    {
        var net = new FakeNetwork();
        using var connection = new ServiceConnection(Options(), new Clock(), net);
        var authorizer = new ServiceAuthorizer(connection);

        net.Service = request => request.Headers.Authorization!.Parameter == "token-1" ? new(HttpStatusCode.Unauthorized) : Yes();
        Assert.True(await authorizer.CheckAsync(Ann, "spend", Wallet, Ct));
        Assert.Equal(FirstThenSecond, net.TokensSent);

        net.Service = _ => new(HttpStatusCode.Unauthorized);
        var failure = await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => authorizer.CheckAsync(Ann, "spend", Wallet, Ct));
        Assert.False(failure.IsTransient);
        Assert.Equal(4, net.TokensSent.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""", false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", true)]
    [InlineData(HttpStatusCode.OK, "{}", false)]
    [InlineData(HttpStatusCode.OK, """{"access_token":"t"}""", false)] // no lifetime, so it could not be known when it ends
    [InlineData(HttpStatusCode.OK, "<html>", false)]
    public async Task An_issuer_that_gives_no_token_is_a_failure_that_does_not_show_the_secret(HttpStatusCode status, string body, bool transient)
    {
        var net = new FakeNetwork { Issuer = () => Answer(status, body) };
        using var connection = new ServiceConnection(Options(), new Clock(), net);

        var failure = await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => new ServiceAuthorizer(connection).CheckAsync(Ann, "spend", Wallet, Ct));
        Assert.Equal(transient, failure.IsTransient);
        Assert.DoesNotContain("s3cret", failure.ToString(), StringComparison.Ordinal);
        Assert.Empty(net.TokensSent);
    }

    // ---- Answers and failures -------------------------------------------------------------------------------------

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "", true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"detail":"down"}""", true)]
    [InlineData(HttpStatusCode.TooManyRequests, "", true)]
    [InlineData(HttpStatusCode.RequestTimeout, "", true)]
    [InlineData(HttpStatusCode.BadRequest, """{"detail":"'permissions' must name"}""", false)]
    [InlineData(HttpStatusCode.NotFound, "", false)]
    [InlineData(HttpStatusCode.Redirect, "", false)]
    [InlineData(HttpStatusCode.Forbidden, "<html>a proxy</html>", false)]                       // not the service's refusal
    [InlineData(HttpStatusCode.Forbidden, """{"detail":"no code"}""", false)]
    [InlineData(HttpStatusCode.OK, "", false)]
    [InlineData(HttpStatusCode.OK, "null", false)]
    [InlineData(HttpStatusCode.OK, "{}", false)]
    [InlineData(HttpStatusCode.OK, """{"permissions":{"spend":true}}""", false)]                // says nothing about "view"
    public async Task Anything_but_a_full_answer_is_a_failure_and_never_a_yes_or_a_no(HttpStatusCode status, string body, bool transient)
    {
        var net = new FakeNetwork { Service = _ => Answer(status, body) };
        using var connection = new ServiceConnection(Options(), new Clock(), net);

        var failure = await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => new ServiceAuthorizer(connection).CheckManyAsync(Ann, Wallet, TwoPermissions, Ct));
        Assert.Equal(transient, failure.IsTransient);
    }

    [Fact]
    public async Task Lists_that_are_missing_are_failures_not_empty_lists()
    {
        var net = new FakeNetwork { Service = _ => Answer(HttpStatusCode.OK, "{}") };
        using var connection = new ServiceConnection(Options(), new Clock(), net);
        var (authorizer, store) = (new ServiceAuthorizer(connection), new ServiceRelationshipStore(connection));

        await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => authorizer.LookupResourcesAsync(Ann, "billing/wallet", "spend", Ct));
        await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => authorizer.LookupSubjectsAsync(Wallet, "spend", "user", Ct));
        await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => store.ReadAsync(new RelationshipFilter("billing/wallet"), Ct));
        await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => store.WriteAsync([RelationshipUpdate.Touch(Parent("w", "c"))], Ct)); // no ZedToken

        net.Service = _ => Answer(HttpStatusCode.OK, """{"relationships":[{"resource":{"type":"billing/wallet"},"relation":"parent","subject":{"type":"customer","id":"c"}}]}""");
        await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => store.ReadAsync(new RelationshipFilter("billing/wallet"), Ct));
    }

    [Fact]
    public async Task A_slow_service_is_given_up_on_and_a_caller_that_stops_waiting_is_not_a_failure()
    {
        var options = Options();
        options.Deadline = TimeSpan.FromMilliseconds(100);
        using var connection = new ServiceConnection(options, new Clock(), new FakeNetwork { Hangs = true });
        var authorizer = new ServiceAuthorizer(connection);

        Assert.True((await Assert.ThrowsAsync<AuthorizationUnavailableException>(() => authorizer.CheckAsync(Ann, "spend", Wallet, Ct))).IsTransient);
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => authorizer.CheckAsync(Ann, "spend", Wallet, stopped.Token));
    }

    [Fact]
    public async Task The_services_address_may_have_a_path()
    {
        var net = new FakeNetwork();
        using var connection = new ServiceConnection(Options(), new Clock(), net);
        await new ServiceAuthorizer(connection).CheckAsync(Ann, "spend", Wallet, Ct);
        Assert.Equal("https://authz.test/base/v1/check", net.LastUrl);
    }

    // ---- Writes the service has no request for --------------------------------------------------------------------

    public static TheoryData<string> UnsupportedWrites => ["none", "two adds", "two removes", "another object's parent", "not a parent"];

    [Theory]
    [MemberData(nameof(UnsupportedWrites))]
    public async Task A_write_that_would_take_more_than_one_request_is_refused_before_anything_is_sent(string which)
    {
        Func<Relationship, RelationshipUpdate> touch = RelationshipUpdate.Touch, delete = RelationshipUpdate.Delete;
        RelationshipUpdate[] updates = which switch
        {
            "none" => [],
            "two adds" => [touch(Parent("w1", "c")), touch(Parent("w2", "c"))],
            "two removes" => [delete(Parent("w1", "c")), delete(Parent("w1", "d"))],
            "another object's parent" => [delete(Parent("w1", "c")), touch(Parent("w2", "c"))],
            _ => [delete(new(Wallet, "backup", new("billing/wallet", "a"))), touch(new(Wallet, "backup", new("billing/wallet", "b")))],
        };
        var net = new FakeNetwork();
        using var connection = new ServiceConnection(Options(), new Clock(), net);

        await Assert.ThrowsAsync<NotSupportedException>(() => new ServiceRelationshipStore(connection).WriteAsync(updates, Ct));
        Assert.Equal(0, net.SignIns);
    }

    public static TheoryData<RelationshipFilter> UnsupportedDeletes =>
    [
        new RelationshipFilter("billing/wallet"),
        new RelationshipFilter("billing/wallet", Relation: "parent"),
        new RelationshipFilter("billing/wallet", "w", "backup"),
        new RelationshipFilter("billing/wallet", "w", "backup", new SubjectFilter("billing/wallet")),
        new RelationshipFilter("billing/wallet", "w", "backup", new SubjectFilter("billing/wallet", "b")), // with any relation, so not one tuple
        new RelationshipFilter("billing/wallet", Subject: new SubjectFilter("customer", "c", "")),
        new RelationshipFilter("billing/wallet", "w", Subject: new SubjectFilter("customer", "c", "")),
    ];

    [Theory]
    [MemberData(nameof(UnsupportedDeletes))]
    public async Task A_delete_wider_than_an_object_or_a_tuple_is_refused_before_anything_is_sent(RelationshipFilter filter)
    {
        var net = new FakeNetwork();
        using var connection = new ServiceConnection(Options(), new Clock(), net);
        await Assert.ThrowsAsync<NotSupportedException>(() => new ServiceRelationshipStore(connection).DeleteAsync(filter, Ct));
        Assert.Equal(0, net.SignIns);
    }

    // ---- Settings -------------------------------------------------------------------------------------------------

    public static TheoryData<string> BadSettings => ["no service", "http service", "http issuer", "relative", "no id", "no secret", "no time"];

    [Theory]
    [MemberData(nameof(BadSettings))]
    public void Settings_that_cannot_work_or_would_show_the_secret_are_refused_at_once(string which)
    {
        var options = Options();
        _ = which switch
        {
            "no service" => options.ServiceUrl = null,
            "http service" => options.ServiceUrl = new Uri("http://authz.test"),
            "http issuer" => options.TokenUrl = new Uri("http://issuer.test/token"),
            "relative" => options.ServiceUrl = new Uri("/authz", UriKind.Relative),
            "no id" => options.ClientId = " ",
            "no secret" => options.ClientSecret = "",
            _ => (object)(options.Deadline = TimeSpan.Zero),
        };
        Assert.Throws<InvalidOperationException>(() => new ServiceConnection(options, new Clock()));
    }

    private sealed class Clock : TimeProvider
    {
        private long _added;

        public override long GetTimestamp() => _added;

        public void Advance(TimeSpan by) => _added += (long)(by.TotalSeconds * TimestampFrequency);
    }

    private sealed class FakeNetwork : HttpMessageHandler
    {
        private readonly object _gate = new();

        public int LivesFor { get; init; } = 3600;

        public bool Hangs { get; init; }

        public Func<HttpResponseMessage>? Issuer { get; init; }

        public Func<HttpRequestMessage, HttpResponseMessage> Service { get; set; } = _ => Yes();

        public int SignIns { get; private set; }

        public List<string> TokensSent { get; } = [];

        public string? LastUrl { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Hangs ? Timeout.Infinite : 1, cancellationToken);
            lock (_gate)
            {
                if (request.RequestUri!.Host == "issuer.test")
                {
                    SignIns++;
                    return Issuer?.Invoke() ?? Answer(HttpStatusCode.OK, $$"""{"access_token":"token-{{SignIns}}","token_type":"Bearer","expires_in":{{LivesFor}}}""");
                }

                TokensSent.Add(request.Headers.Authorization!.Parameter!);
                LastUrl = request.RequestUri.AbsoluteUri;
                return Service(request);
            }
        }
    }
}
