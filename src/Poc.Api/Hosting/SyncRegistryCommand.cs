using Poc.Application.Authorization;
using Poc.Infrastructure.Deployment;

namespace Poc.Api.Hosting;

/// <summary>
/// <c>Poc.Api sync-registry --schema &lt;path&gt; [--check]</c>: writes who owns which types, from every <c>team.yaml</c> in the schema's
/// folder, into SpiceDB. Run it after <c>deploy-schema</c>.
/// </summary>
public static class SyncRegistryCommand
{
    public const string Verb = "sync-registry";

    private const string Usage = $"Usage: {Verb} --schema <path> [--check]";

    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments, IConfiguration configuration, TextWriter output, TextWriter error,
        Action<IServiceCollection>? configure = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var checkOnly = arguments.Count == 3 && arguments[2] == "--check";
        if (arguments.Count != (checkOnly ? 3 : 2) || arguments[0] != "--schema" || arguments[1].Length == 0)
        {
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return EngineCommand.BadUsage;
        }

        return await EngineCommand.RunAsync(configuration, output, error, configure, async services =>
        {
            var updates = await services.GetRequiredService<RegistrySync>().RunAsync(arguments[1], checkOnly, async changes =>
            {
                if (changes.Count > 0) await output.WriteLineAsync("Changes to the registry:").ConfigureAwait(false);
                foreach (var change in changes)
                    await output.WriteLineAsync($"  {(change.Operation == RelationshipOperation.Delete ? "-" : "+")} {change.Relationship}").ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
            await output.WriteLineAsync(
                updates.Count == 0 ? "The registry already matches the teams' entries."
                : checkOnly ? "Checked only: nothing was written."
                : "The registry now matches the teams' entries.").ConfigureAwait(false);
            return EngineCommand.Succeeded;
        }).ConfigureAwait(false);
    }
}
