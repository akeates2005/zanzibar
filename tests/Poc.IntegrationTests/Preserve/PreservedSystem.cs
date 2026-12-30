using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Poc.Api.Hosting;
using Poc.Application.Authorization;
using Poc.Application.Authorization.Schema;
using Poc.Infrastructure;
using Poc.Infrastructure.SpiceDb;
using Poc.IntegrationTests.Api;
using Poc.IntegrationTests.Fixtures;
using Poc.IntegrationTests.Platform;

namespace Poc.IntegrationTests.Preserve;

public sealed record CommandResult(int ExitCode, string Output, string Error, IReadOnlyList<LogEntry> Logs);

/// <summary>
/// The two stores of a system that keeps its data: a real SpiceDB and a database file, both outliving the API hosts and
/// commands a test runs against them. Snapshots are read straight from the stores, never through the application.
/// </summary>
public sealed class PreservedSystem : IAsyncDisposable
{
    public const string AdminEmail = "priya.private@zanzibar.example";

    private static readonly string[] Tables = ["Users", "Customers", "Domains", "Wallets", "Subscriptions", "Groups", "GrantAudit", "OutboxMessages"];

    private readonly string _directory = Directory.CreateTempSubdirectory("poc-preserve-").FullName;

    private PreservedSystem(NativeSpiceDbHost engine) => Engine = engine;

    public static string SchemaText { get; } = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "authz", "schema.zed"));

    public NativeSpiceDbHost Engine { get; private set; }

    public string DatabasePath => Path.Combine(_directory, "poc.db");

    private static CancellationToken Ct => CancellationToken.None;

    private SpiceDbOptions EngineOptions => new() { Endpoint = Engine.Endpoint, PresharedKey = Engine.PresharedKey, AllowInsecureTransport = true };

    public static async Task<PreservedSystem> StartAsync(bool deploySchema = true)
    {
        var system = new PreservedSystem(await NativeSpiceDbHost.StartAsync());
        try
        {
            if (deploySchema) await system.DeploySchemaAsync();
            return system;
        }
        catch
        {
            await system.DisposeAsync();
            throw;
        }
    }

    // ---- What an operator does ------------------------------------------------------------------------------------

    public async Task DeploySchemaAsync(string? text = null)
    {
        using var connection = new SpiceDbConnection(EngineOptions);
        await new SpiceDbSchemaStore(connection).WriteAsync(text ?? SchemaText, Ct);
    }

    public async Task<string?> DeployedSchemaAsync()
    {
        using var connection = new SpiceDbConnection(EngineOptions);
        return await new SpiceDbSchemaStore(connection).ReadAsync(Ct);
    }

    /// <summary>Restarts SpiceDB on the same address. Its memory datastore loses the schema and every tuple.</summary>
    public async Task LoseEngineAsync()
    {
        var port = new Uri(Engine.Endpoint).Port;
        var key = Engine.PresharedKey;
        await Engine.DisposeAsync();
        Engine = await NativeSpiceDbHost.StartAsync(port, key);
    }

    public async Task WriteTuplesAsync(IEnumerable<Relationship> relationships)
    {
        using var connection = new SpiceDbConnection(EngineOptions);
        await new SpiceDbRelationshipStore(connection).WriteAsync(relationships.Select(RelationshipUpdate.Touch).ToList(), Ct);
    }

    public async Task DeleteTuplesAsync(RelationshipFilter filter)
    {
        using var connection = new SpiceDbConnection(EngineOptions);
        await new SpiceDbRelationshipStore(connection).DeleteAsync(filter, Ct);
    }

    public Task LoseDatabaseRowsAsync() => ExecuteAsync("PRAGMA foreign_keys=OFF;" + string.Concat(Tables.Select(t => $"DELETE FROM \"{t}\";")));

    public async Task<CommandResult> BootstrapAsync(
        string id = "priya", string name = "Priya Patel", string email = AdminEmail,
        Action<Dictionary<string, string?>>? configure = null, Action<FaultInjectingRelationshipStore>? faults = null) =>
        await BootstrapAsync(["--id", id, "--name", name, "--email", email], configure, faults);

    public async Task<CommandResult> BootstrapAsync(
        string[] arguments, Action<Dictionary<string, string?>>? configure = null, Action<FaultInjectingRelationshipStore>? faults = null)
    {
        var settings = Settings();
        configure?.Invoke(settings);
        using var logs = new CapturingLoggerProvider();
        await using var output = new StringWriter(CultureInfo.InvariantCulture);
        await using var error = new StringWriter(CultureInfo.InvariantCulture);

        var exit = await BootstrapCommand.RunAsync(arguments, new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), output, error, services =>
        {
            services.AddLogging(l => l.AddProvider(logs).AddFilter<CapturingLoggerProvider>(null, LogLevel.Trace));
            if (faults is null) return;
            services.Replace(ServiceDescriptor.Singleton<IRelationshipStore>(sp =>
            {
                var store = new FaultInjectingRelationshipStore(new SpiceDbRelationshipStore(sp.GetRequiredService<SpiceDbConnection>()));
                faults(store);
                return store;
            }));
        });
        return new CommandResult(exit, output.ToString(), error.ToString(), logs.Entries);
    }

    // ---- The application against these stores ---------------------------------------------------------------------

    public Task<ApiHost> StartApiAsync(bool waitUntilReady = true, Action<Dictionary<string, string?>>? configure = null) =>
        ApiHost.StartAsync(settings =>
        {
            foreach (var (key, value) in Settings()) settings[key] = value;
            configure?.Invoke(settings);
        }, existingEngine: Engine, waitUntilReady: waitUntilReady);

    /// <summary>The container without a web server or background workers, for tests that drive start-up step by step.</summary>
    public Task<PocHost> CreateHostAsync() => PocHost.CreateAsync(runStartup: false, options =>
    {
        options.StartupMode = StartupMode.Preserve;
        options.DatabasePath = DatabasePath;
    }, Engine);

    private Dictionary<string, string?> Settings() => new()
    {
        ["Poc:StartupMode"] = "Preserve",
        ["Poc:DatabasePath"] = DatabasePath,
        ["Poc:SpiceDb:Endpoint"] = Engine.Endpoint,
        ["Poc:SpiceDb:PresharedKey"] = Engine.PresharedKey,
        ["Poc:SpiceDb:AllowInsecureTransport"] = "true",
        ["Poc:SpiceDb:Deadline"] = "00:00:02",
    };

    // ---- Snapshots ------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<Relationship>> TuplesAsync()
    {
        using var connection = new SpiceDbConnection(EngineOptions);
        var store = new SpiceDbRelationshipStore(connection);
        var all = new List<Relationship>();
        foreach (var type in SchemaRequirements.TypesWithRelations)
            all.AddRange(await store.ReadAsync(new RelationshipFilter(type), Ct));
        return all.OrderBy(r => r.ToString(), StringComparer.Ordinal).ToList();
    }

    /// <summary>Every value of every row, as text, by table. Empty when the file does not exist.</summary>
    public async Task<IReadOnlyList<string>> RowsAsync(params string[] tables)
    {
        if (!File.Exists(DatabasePath)) return [];
        var rows = new List<string>();
        await using var connection = await OpenAsync();
        foreach (var table in tables.Length > 0 ? tables : Tables)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table}\" ORDER BY 1";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                rows.Add(table + ": " + string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
        }

        return rows;
    }

    /// <summary>Both stores as text, to assert that nothing at all changed.</summary>
    public async Task<string> SnapshotAsync() =>
        string.Join("\n", (await RowsAsync()).Concat((await TuplesAsync()).Select(t => t.ToString())));

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }
}
