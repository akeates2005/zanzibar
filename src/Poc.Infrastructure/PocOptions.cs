using System.Text.RegularExpressions;
using Poc.Infrastructure.SpiceDb;

namespace Poc.Infrastructure;

/// <summary>What start-up may do to the data it finds.</summary>
public enum StartupMode
{
    /// <summary>Wipe both stores, write the schema and load the demo scenario, on every start (the PRD's behaviour).</summary>
    Demo,

    /// <summary>Keep what is there: never wipe, seed or write the schema, and serve only when both stores hold data.</summary>
    Preserve,
}

public sealed class TeamOptions
{
    /// <summary>The client id the team's service token carries.</summary>
    public string ClientId { get; set; } = "";
}

public sealed class PocOptions
{
    private static readonly Regex TeamNamespace = new(@"^[a-z][a-z0-9_]{2,62}\z", RegexOptions.CultureInvariant);

    /// <summary>Whether start-up rebuilds the demo scenario (the default) or keeps existing data.</summary>
    public StartupMode StartupMode { get; set; } = StartupMode.Demo;

    /// <summary>
    /// Absolute path of the SQLite file that holds the application database in preserve mode. Not allowed in demo mode, so
    /// losing the mode setting on a system with real data stops the API instead of wiping it.
    /// </summary>
    public string? DatabasePath { get; set; }

    /// <summary>
    /// Name of the shared in-memory SQLite database. The default matches the PRD's
    /// <c>Data Source=poc;Mode=Memory;Cache=Shared</c>; tests use unique names so hosts in one process never collide.
    /// </summary>
    public string SqliteDatabaseName { get; set; } = "poc";

    public SpiceDbOptions SpiceDb { get; set; } = new();

    /// <summary>
    /// The teams whose services may call <c>/platform/v1</c>, keyed by the namespace their types carry. It stands in for
    /// the <c>authz/*</c> ownership registry, which is designed but not built (NEXT-STEPS step 7).
    /// </summary>
    public Dictionary<string, TeamOptions> Teams { get; } = new(StringComparer.Ordinal);

    /// <summary>Path to <c>authz/schema.zed</c>, written to the engine at start-up.</summary>
    public string SchemaPath { get; set; } = Path.Combine("authz", "schema.zed");

    public TimeSpan OutboxFlushInterval { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan ReconciliationInterval { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How often the watchdog checks that SpiceDB still holds its schema.</summary>
    public TimeSpan SchemaCheckInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long to wait before trying again when start-up, or recovery after a loss, did not make the system ready.</summary>
    public TimeSpan RecoveryRetryInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>A message that fails this many times (for reasons a retry will not fix) is left unprocessed with its error.</summary>
    public int MaxOutboxAttempts { get; set; } = 5;

    /// <summary>How long start-up waits for SpiceDB before giving up.</summary>
    public TimeSpan EngineStartupTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Throws, naming the setting at fault, when the mode and the database location contradict each other.</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(StartupMode))
            throw new InvalidOperationException($"Poc:StartupMode '{StartupMode}' is not valid. Use {nameof(StartupMode.Demo)} or {nameof(StartupMode.Preserve)}.");

        // One prefix level, as SpiceDB accepts it (DECISIONS.md, "Team-prefixed object types").
        foreach (var (name, team) in Teams)
        {
            if (!TeamNamespace.IsMatch(name))
                throw new InvalidOperationException($"Poc:Teams:{name} is not a valid namespace: at least 3 lowercase letters, digits or underscores, starting with a letter.");
            if (string.IsNullOrWhiteSpace(team.ClientId))
                throw new InvalidOperationException($"Poc:Teams:{name}:ClientId is not configured.");
        }

        if (Teams.Values.Select(t => t.ClientId).Distinct(StringComparer.Ordinal).Count() != Teams.Count)
            throw new InvalidOperationException("Two teams in Poc:Teams share a ClientId, so a caller could not be told apart.");

        if (StartupMode == StartupMode.Demo)
        {
            if (!string.IsNullOrWhiteSpace(DatabasePath))
                throw new InvalidOperationException(
                    "Poc:DatabasePath is set but Poc:StartupMode is Demo, which wipes all data on every start. Set Poc:StartupMode to Preserve, or remove Poc:DatabasePath.");
            return;
        }

        if (string.IsNullOrWhiteSpace(DatabasePath))
            throw new InvalidOperationException("Poc:DatabasePath is not configured. Preserve mode needs a database file that survives a restart.");
        // A relative path would mean a different file for every working directory, so the bootstrap command and the API could disagree.
        if (!Path.IsPathFullyQualified(DatabasePath))
            throw new InvalidOperationException("Poc:DatabasePath must be an absolute path.");
    }
}
