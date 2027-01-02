using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.Application.Registry;
using Poc.AuthzClient;
using Poc.AuthzService;
using Poc.DevIssuer;
using Poc.Infrastructure.SpiceDb;
using Poc.IntegrationTests.Adapter;
using Poc.IntegrationTests.Api;
using Poc.IntegrationTests.Fixtures;

namespace Poc.IntegrationTests.Service;

/// <summary>A clock that a test moves. Only durations follow it: token lifetimes stay on the real clock.</summary>
public sealed class MovableClock : TimeProvider
{
    private long _added;

    public override long GetTimestamp() => System.GetTimestamp() + Interlocked.Read(ref _added);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _added, (long)(by.TotalSeconds * TimestampFrequency));
}

/// <summary>
/// The platform service on a real port with a real SpiceDB and the stub issuer. Two teams are registered: <c>billing</c>, which
/// exports <c>spend</c> on its wallets, and <c>shipping</c>, which uses it; and <c>other</c>, which uses nothing.
/// </summary>
public sealed class AuthzServiceHost : IAsyncLifetime
{
    public const string Billing = "billing-api";
    public const string ShippingApi = "shipping-api";
    public const string Other = "other-api";

    private readonly Dictionary<string, HttpClient> _callers = [];
    private WebApplication? _issuer;
    private WebApplication? _service;
    private SpiceDbConnection? _connection;
    private Uri _issuerUrl = null!;

    public NativeSpiceDbHost Engine { get; private set; } = null!;

    /// <summary>The engine itself, past the service.</summary>
    public IRelationshipStore Tuples { get; private set; } = null!;

    public FaultInjectingRelationshipStore Faults { get; private set; } = null!;

    public MovableClock Clock { get; } = new();

    public TokenFactory Tokens { get; private set; } = null!;

    public static string SchemaText => SeveralTeamsFixture.SchemaText + "\n\n" + File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "authz", "core", "registry.zed"));

    public static SchemaOwnership Ownership { get; } = new(
        new Dictionary<string, IReadOnlyList<string>>(),
        [
            new("team-b", "billing", [], [Billing], [], new Dictionary<string, IReadOnlyList<string>> { ["billing/wallet"] = ["spend"] }, []),
            new("team-s", "shipping", [], [ShippingApi], [], new Dictionary<string, IReadOnlyList<string>>(), ["billing/wallet"]),
            new("team-o", "other", [], [Other], [], new Dictionary<string, IReadOnlyList<string>>(), []),
        ],
        []);

    public async Task InitializeAsync()
    {
        try
        {
            Engine = await NativeSpiceDbHost.StartAsync();
            _connection = SpiceDbFixture.NewConnection(Engine);
            await WriteSchemaAsync(SchemaText);
            Tuples = new SpiceDbRelationshipStore(_connection);
            await Tuples.WriteAsync([.. OwnershipRegistry.TuplesFor(Ownership).Select(RelationshipUpdate.Touch)], CancellationToken.None);

            (_issuer, Tokens, var issuerUrl) = await ApiHost.StartIssuerAsync(null, NativeSpiceDbHost.FreePort,
                [.. new[] { Billing, ShippingApi, Other, "stranger" }.Select(c => $"--Issuer:Clients:{c}={SecretOf(c)}")]);
            _issuerUrl = new Uri(issuerUrl);

            (_service, Faults) = await StartServiceAsync(Engine, issuerUrl, Clock);
        }
        catch
        {
            await DisposeAsync(); // xunit does not, when this method throws
            throw;
        }
    }

    /// <summary>The platform service on a real port, over an engine and an issuer that are already running.</summary>
    internal static async Task<(WebApplication Service, FaultInjectingRelationshipStore Faults)> StartServiceAsync(
        NativeSpiceDbHost engine, string issuerUrl, TimeProvider clock)
    {
        var service = AuthzServiceApp.Build(
            [
                "--environment=Production", "--urls=http://127.0.0.1:0", "--Logging:LogLevel:Default=Warning",
                $"--Authentication:Authority={issuerUrl}", "--Authentication:Audience=poc-authz", "--Authentication:ClientIdClaim=client_id",
                "--Authentication:RequireHttpsMetadata=false", $"--Poc:SpiceDb:Endpoint={engine.Endpoint}", $"--Poc:SpiceDb:PresharedKey={engine.PresharedKey}",
                "--Poc:SpiceDb:AllowInsecureTransport=true", "--Poc:SpiceDb:Deadline=00:00:02",
            ],
            builder =>
            {
                builder.Logging.ClearProviders();
                builder.Services.Replace(ServiceDescriptor.Singleton(clock));
                builder.Services.Replace(ServiceDescriptor.Singleton<IConditionalRelationshipStore>(sp =>
                    new FaultInjectingRelationshipStore(new SpiceDbRelationshipStore(sp.GetRequiredService<SpiceDbConnection>()))));
            });
        try
        {
            await service.StartAsync();
            return (service, (FaultInjectingRelationshipStore)service.Services.GetRequiredService<IConditionalRelationshipStore>());
        }
        catch
        {
            await service.DisposeAsync();
            throw;
        }
    }

    public Task WriteSchemaAsync(string schema) => new SpiceDbSchemaStore(_connection!).WriteAsync(schema, CancellationToken.None);

    private static string SecretOf(string client) => $"secret-of-{client}";

    /// <summary>What a program does: signs in to the issuer with its own id and secret.</summary>
    public async Task<HttpResponseMessage> SignInAsync(string client, string? secret = null)
    {
        using var http = new HttpClient { BaseAddress = _issuerUrl };
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = client,
            ["client_secret"] = secret ?? SecretOf(client),
        });
        return await http.PostAsync(new Uri("/connect/token", UriKind.Relative), form);
    }

    public async Task<HttpClient> AsAsync(string client)
    {
        if (_callers.TryGetValue(client, out var known)) return known;
        using var response = await SignInAsync(client);
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString();
        return _callers[client] = WithToken(token);
    }

    public HttpClient WithToken(string? token)
    {
        var http = new HttpClient { BaseAddress = new Uri(_service!.Urls.Single()) };
        if (token is not null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    /// <summary>A program that uses the client library: what it registers, with this host's addresses.</summary>
    public ServiceProvider Program(string client, Action<AuthzClientOptions>? configure = null)
    {
        var options = new AuthzClientOptions
        {
            ServiceUrl = new Uri(_service!.Urls.Single()),
            TokenUrl = new Uri(_issuerUrl, "/connect/token"),
            ClientId = client,
            ClientSecret = SecretOf(client),
            AllowInsecureTransport = true,
        };
        configure?.Invoke(options);
        return new ServiceCollection().AddAuthzClient(options)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    public async Task DisposeAsync()
    {
        foreach (var caller in _callers.Values) caller.Dispose();
        if (_service is not null) await _service.DisposeAsync();
        if (_issuer is not null) await _issuer.DisposeAsync();
        Tokens?.Dispose();
        _connection?.Dispose();
        if (Engine is not null) await Engine.DisposeAsync();
    }
}
