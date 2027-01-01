using System.Net.Http.Json;
using System.Text.Json;

namespace Poc.IntegrationTests.Api;

/// <summary>
/// A platform whose deployed schema is the platform's own followed by the shipping team's file, with that team registered:
/// what <c>scripts/compose-schema.sh</c> produces.
/// </summary>
public abstract class PlatformApiTestBase : ApiTestBase
{
    protected const string Parcel = "shipping/parcel";

    private string? _schemaPath;

    public static string ComposedSchema(params string[] extra) => string.Concat(
        new[]
        {
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "authz", "schema.zed")),
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "authz", "teams", "shipping", "shipping.zed")),
        }.Concat(extra));

    /// <summary>Definitions a test needs on top, such as a second type of the team's.</summary>
    protected virtual string ExtraSchema => "";

    public override async Task InitializeAsync()
    {
        _schemaPath = Path.Combine(Path.GetTempPath(), $"poc-schema-{Guid.NewGuid():N}.zed");
        await File.WriteAllTextAsync(_schemaPath, ComposedSchema(ExtraSchema));
        Host = await ApiHost.StartAsync(settings =>
        {
            settings["Poc:SchemaPath"] = _schemaPath;
            settings["Poc:Teams:shipping:ClientId"] = "shipping-service";
        });
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        if (_schemaPath is not null) File.Delete(_schemaPath);
    }

    protected async Task<HttpClient> AsServiceAsync(string clientId = "shipping-service") =>
        Host.ClientWithToken(await Host.ServiceTokenAsync(clientId));

    protected static async Task<JsonElement> CheckAsync(HttpClient service, string user, string type, string id, params string[] permissions)
    {
        var response = await service.PostAsJsonAsync("/platform/v1/check", new { userId = user, resourceType = type, resourceId = id, permissions });
        return (await response.ExpectAsync(System.Net.HttpStatusCode.OK)).GetProperty("permissions");
    }
}
