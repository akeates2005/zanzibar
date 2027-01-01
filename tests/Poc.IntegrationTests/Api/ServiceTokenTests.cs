using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Poc.IntegrationTests.Api;

/// <summary>The stub issuer's tokens for a service acting as itself.</summary>
public sealed class ServiceTokenTests
{
    [Fact]
    public async Task A_configured_client_gets_a_token_with_the_service_audience_its_id_and_no_user()
    {
        var (issuer, _, url) = await ApiHost.StartIssuerAsync(null, Fixtures.NativeSpiceDbHost.FreePort);
        await using var app = issuer;
        using var http = new HttpClient { BaseAddress = new Uri(url) };

        var response = await http.PostAsJsonAsync("/dev/service-token", new { clientId = "shipping-service" });
        response.EnsureSuccessStatusCode();
        var token = new JsonWebToken((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());

        Assert.Equal(["poc-platform"], token.Audiences);
        Assert.Equal("shipping-service", token.GetClaim("client_id").Value);
        Assert.False(token.TryGetClaim("extension_userId", out _));
    }

    [Theory]
    [InlineData("someone-else", HttpStatusCode.NotFound)]
    [InlineData("SHIPPING-SERVICE", HttpStatusCode.NotFound)]
    [InlineData("", HttpStatusCode.BadRequest)]
    public async Task Anything_else_gets_no_token(string clientId, HttpStatusCode expected)
    {
        var (issuer, _, url) = await ApiHost.StartIssuerAsync(null, Fixtures.NativeSpiceDbHost.FreePort);
        await using var app = issuer;
        using var http = new HttpClient { BaseAddress = new Uri(url) };

        var response = await http.PostAsJsonAsync("/dev/service-token", new { clientId });

        Assert.Equal(expected, response.StatusCode);
    }
}
