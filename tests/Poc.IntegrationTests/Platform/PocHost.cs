using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Poc.AccessManagement;
using Poc.Application.Authorization;
using Poc.Infrastructure;
using Poc.Infrastructure.Persistence;
using Poc.Infrastructure.SpiceDb;
using Poc.Infrastructure.Startup;
using Poc.IntegrationTests.Fixtures;

namespace Poc.IntegrationTests.Platform;

/// <summary>
/// The whole Phase 3 system in a test process: a real SpiceDB, the in-memory SQLite database, and the real container
/// (validated on build, so a singleton capturing a scoped service fails here). Background workers are registered but
/// not started unless a test starts them.
/// </summary>
public sealed class PocHost : IAsyncDisposable
{
    private readonly NativeSpiceDbHost _engine;

    private readonly bool _ownsEngine;

    private PocHost(NativeSpiceDbHost engine, bool ownsEngine, ServiceProvider services, FaultInjectingRelationshipStore faults, PocOptions options)
    {
        _engine = engine;
        _ownsEngine = ownsEngine;
        Services = services;
        Faults = faults;
        Options = options;
    }

    public ServiceProvider Services { get; }

    public FaultInjectingRelationshipStore Faults { get; }

    public PocOptions Options { get; }

    /// <param name="existingEngine">An engine that outlives this host, to see what a restart finds; <c>null</c> for one of its own.</param>
    public static async Task<PocHost> CreateAsync(bool runStartup, Action<PocOptions>? configure = null, NativeSpiceDbHost? existingEngine = null)
    {
        var engine = existingEngine ?? await NativeSpiceDbHost.StartAsync();
        var options = new PocOptions
        {
            SqliteDatabaseName = $"poc-{Guid.NewGuid():N}",
            SchemaPath = Path.Combine(AppContext.BaseDirectory, "authz", "schema.zed"),
            OutboxFlushInterval = TimeSpan.FromMilliseconds(100),
            ReconciliationInterval = TimeSpan.FromMilliseconds(200),
            EngineStartupTimeout = TimeSpan.FromSeconds(10),
            SpiceDb = { Endpoint = engine.Endpoint, PresharedKey = engine.PresharedKey, AllowInsecureTransport = true },
        };
        configure?.Invoke(options);

        FaultInjectingRelationshipStore? faults = null;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPocInfrastructure(options);
        services.AddAccessManagement();
        services.Replace(ServiceDescriptor.Singleton<IRelationshipStore>(sp =>
            faults = new FaultInjectingRelationshipStore(new SpiceDbRelationshipStore(sp.GetRequiredService<SpiceDbConnection>()))));

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var host = new PocHost(engine, existingEngine is null, provider, provider.GetRequiredService<IRelationshipStore>() as FaultInjectingRelationshipStore ?? faults!, options);
        if (!runStartup) return host;
        try
        {
            await host.ResetAsync();
            return host;
        }
        catch
        {
            await host.DisposeAsync(); // xunit does not dispose a host whose InitializeAsync threw
            throw;
        }
    }

    /// <summary>Creates the tables and opens the keep-alive connection without seeding, for persistence-only tests.</summary>
    public Task EnsureDatabaseAsync() =>
        Get<PocDatabase>().EnsureCreatedAsync(Get<IDbContextFactory<PocDbContext>>(), CancellationToken.None);

    public T Get<T>()
        where T : notnull => Services.GetRequiredService<T>();

    public AsyncServiceScope Scope() => Services.CreateAsyncScope();

    /// <summary>Runs the full start-up sequence: a complete reset of both stores to the seed scenario.</summary>
    public Task ResetAsync() => Get<StartupSequence>().RunAsync(CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        if (_ownsEngine) await _engine.DisposeAsync();
    }
}
