using System.Net;
using System.Text.Json;
using Poc.Application.Authorization;
using Poc.IntegrationTests.Api;
using Poc.IntegrationTests.Platform;

namespace Poc.IntegrationTests.Preserve;

/// <summary>One real SpiceDB and one database file per test, with the schema deployed unless the test says otherwise.</summary>
public abstract class PreserveTestBase : IAsyncLifetime
{
    protected static CancellationToken Ct => CancellationToken.None;

    protected PreservedSystem Stores { get; private set; } = null!;

    protected virtual bool DeploySchema => true;

    public async Task InitializeAsync() => Stores = await PreservedSystem.StartAsync(DeploySchema);

    public async Task DisposeAsync() => await Stores.DisposeAsync();

    protected static Relationship Tuple(string text) => ValidationYaml.ParseTuple(text);

    protected async Task BootstrapAsync()
    {
        var result = await Stores.BootstrapAsync();
        Assert.True(result.ExitCode == 0, result.Error);
    }

    protected static async Task EventuallyAsync(Func<Task<bool>> condition, string failure)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(50);
        }

        Assert.Fail(failure);
    }

    protected static async Task<JsonElement> HealthAsync(ApiHost api, HttpStatusCode expected)
    {
        using var anonymous = api.ClientWithToken(null);
        return await (await anonymous.GetAsync("/health")).ExpectAsync(expected);
    }

    /// <summary>Waits until the API is unready for a reason containing <paramref name="fragment"/>, and returns the whole reason.</summary>
    protected static async Task<string> WaitForReasonAsync(ApiHost api, string fragment)
    {
        string? reason = null;
        using var anonymous = api.ClientWithToken(null);
        await EventuallyAsync(async () =>
        {
            reason = (await (await anonymous.GetAsync("/health")).JsonAsync()).GetProperty("reason").GetString();
            return reason?.Contains(fragment, StringComparison.Ordinal) == true;
        }, $"the API never gave a reason containing '{fragment}'");
        return reason!;
    }

    protected static async Task<string> CreateAsync(HttpClient client, string url, string name) =>
        (await (await client.PostJsonAsync(url, new { name })).ExpectAsync(HttpStatusCode.Created)).GetProperty("id").GetString()!;
}
