using System.Net;
using System.Text;
using Poc.Platform.Client;

namespace Poc.UnitTests.Platform;

/// <summary>A platform that cannot answer is never read as permission.</summary>
public sealed class PlatformClientTests
{
    private sealed class Handler(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(cancellationToken);
    }

    private sealed class Tokens : IServiceTokenSource
    {
        public int Invalidations { get; private set; }

        public Task<string> GetTokenAsync(CancellationToken ct) => Task.FromResult("token");

        public void Invalidate() => Invalidations++;
    }

    private static readonly string[] View = ["view"];

    private static PlatformClient Client(Func<CancellationToken, Task<HttpResponseMessage>> respond, Tokens? tokens = null) =>
        new(new HttpClient(new Handler(respond)) { BaseAddress = new Uri("http://platform/"), Timeout = TimeSpan.FromMilliseconds(200) },
            tokens ?? new Tokens());

    private static PlatformClient Answering(HttpStatusCode status, string body, Tokens? tokens = null) => Client(
        _ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }), tokens);

    private static Task<IReadOnlyDictionary<string, bool>> Check(PlatformClient client) =>
        client.CheckAsync("alice", "shipping/parcel", "p1", View, CancellationToken.None);

    [Fact]
    public async Task An_answer_is_passed_on()
    {
        var held = await Check(Answering(HttpStatusCode.OK, """{"permissions":{"view":true}}"""));

        Assert.True(held["view"]);
    }

    [Fact]
    public async Task An_unreachable_platform_is_no_answer() =>
        await Assert.ThrowsAsync<PlatformUnavailableException>(() => Check(Client(_ => throw new HttpRequestException("refused"))));

    [Fact]
    public async Task A_platform_that_is_too_slow_is_no_answer() =>
        await Assert.ThrowsAsync<PlatformUnavailableException>(() => Check(Client(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        })));

    [Fact]
    public async Task A_caller_who_gives_up_is_a_cancellation_not_an_outage()
    {
        using var cancelled = new CancellationTokenSource();
        var client = Client(async ct =>
        {
            await cancelled.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CheckAsync("alice", "shipping/parcel", "p1", View, cancelled.Token));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.BadGateway, "<html>")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}")]
    [InlineData(HttpStatusCode.TooManyRequests, "{}")]
    [InlineData(HttpStatusCode.Redirect, "")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, """{"permissions":{"delete":true}}""")]
    [InlineData(HttpStatusCode.NoContent, "")]
    public async Task Anything_but_a_complete_answer_is_no_answer(HttpStatusCode status, string body) =>
        await Assert.ThrowsAsync<PlatformUnavailableException>(() => Check(Answering(status, body)));

    [Fact]
    public async Task A_refused_token_is_forgotten_and_is_no_answer()
    {
        var tokens = new Tokens();

        await Assert.ThrowsAsync<PlatformUnavailableException>(() => Check(Answering(HttpStatusCode.Unauthorized, "", tokens)));

        Assert.Equal(1, tokens.Invalidations);
    }

    [Fact]
    public async Task A_refusal_carries_the_platforms_code()
    {
        var client = Answering(HttpStatusCode.Conflict, """{"code":"parent_mismatch","detail":"no"}""");

        var refused = await Assert.ThrowsAsync<PlatformRefusedException>(
            () => client.RegisterAsync("shipping/parcel", "p1", "customer", "acme", CancellationToken.None));

        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal("parent_mismatch", refused.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, PlatformChange.Applied)]
    [InlineData(HttpStatusCode.Accepted, PlatformChange.Pending)]
    public async Task A_change_says_whether_the_engine_has_it(HttpStatusCode status, PlatformChange expected) =>
        Assert.Equal(expected, await Answering(status, "").RemoveAsync("shipping/parcel", "p1", CancellationToken.None));
}
