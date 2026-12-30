using Poc.Application.Authorization;
using Poc.Infrastructure.Deployment;
using Poc.Infrastructure.SpiceDb;

namespace Poc.Api.Hosting;

/// <summary>
/// <c>Poc.Api deploy-schema --schema &lt;path&gt; [--approve &lt;code&gt;] [--check]</c>: validates a schema, lists what it would change in
/// SpiceDB, and writes it when the changes are safe or approved. It reads only the SpiceDB settings, so it needs no database
/// and no start-up mode. The preshared key is never printed or logged.
/// </summary>
public static class DeploySchemaCommand
{
    public const string Verb = "deploy-schema";

    public const int Succeeded = 0;
    public const int Refused = 1;
    public const int BadUsage = 2;
    public const int ApprovalNeeded = 3;

    private const string Usage = $"Usage: {Verb} --schema <path> [--approve <code>] [--check]";

    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments, IConfiguration configuration, TextWriter output, TextWriter error,
        Action<IServiceCollection>? configure = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (Parse(arguments) is not { } request)
        {
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return BadUsage;
        }

        try
        {
            var engine = new SpiceDbOptions();
            configuration.GetSection("Poc:SpiceDb").Bind(engine);
            await output.WriteLineAsync($"SpiceDB: {engine.Endpoint}").ConfigureAwait(false);

            var services = new ServiceCollection();
            // Log lines go to standard error, so standard output holds only the result.
            services.AddLogging(logging => logging.AddConfiguration(configuration.GetSection("Logging"))
                .AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace));
            services.AddSingleton(engine);
            services.AddSpiceDbAuthorization(engine);
            services.AddSingleton(new ZedSchemaValidator());
            services.AddSingleton<SchemaDeployer>();
            configure?.Invoke(services);

            await using var provider = services.BuildServiceProvider();
            var result = await provider.GetRequiredService<SchemaDeployer>().RunAsync(request.Schema, request.Approval, request.CheckOnly, async changes =>
            {
                await output.WriteLineAsync("Changes to the live schema:").ConfigureAwait(false);
                foreach (var change in changes)
                    await output.WriteLineAsync($"  {(change.NeedsApproval ? "[needs approval]" : "[safe]")} {change.Description}").ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
            return await ReportAsync(result, output, error).ConfigureAwait(false);
        }
        catch (AuthorizationUnavailableException ex)
        {
            await error.WriteLineAsync($"SpiceDB could not complete the request, and nothing was written: {ex.Message}").ConfigureAwait(false);
            return Refused;
        }
        catch (Exception ex) when (ex is SchemaRefusedException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return Refused;
        }
    }

    private static async Task<int> ReportAsync(DeployResult result, TextWriter output, TextWriter error)
    {
        switch (result.Outcome)
        {
            case DeployOutcome.ApprovalNeeded:
                await output.WriteLineAsync($"Approval code: {result.ApprovalCode}").ConfigureAwait(false);
                await error.WriteLineAsync(
                    "Nothing was written: these changes need approval, or the code given was for other changes. " +
                    "Read the list, then run the command again with --approve and the code above.").ConfigureAwait(false);
                return ApprovalNeeded;
            case DeployOutcome.NothingToDeploy:
                await output.WriteLineAsync("The live schema is already this one. There is nothing to deploy.").ConfigureAwait(false);
                return Succeeded;
            case DeployOutcome.Deployable:
                await output.WriteLineAsync("Checked only: nothing was written. This schema can be deployed.").ConfigureAwait(false);
                return Succeeded;
            default:
                await output.WriteLineAsync("Deployed, and the live schema was read back to confirm it.").ConfigureAwait(false);
                return Succeeded;
        }
    }

    /// <summary>Each option at most once and nothing else, with a schema path; otherwise <c>null</c>.</summary>
    private static (string Schema, string? Approval, bool CheckOnly)? Parse(IReadOnlyList<string> arguments)
    {
        string? schema = null, approval = null;
        var checkOnly = false;
        for (var i = 0; i < arguments.Count; i++)
        {
            var value = i + 1 < arguments.Count && arguments[i + 1].Length > 0 ? arguments[i + 1] : null;
            switch (arguments[i])
            {
                case "--check" when !checkOnly:
                    checkOnly = true;
                    break;
                case "--schema" when schema is null && value is not null:
                    schema = value;
                    i++;
                    break;
                case "--approve" when approval is null && value is not null:
                    approval = value;
                    i++;
                    break;
                default:
                    return null;
            }
        }

        return schema is null ? null : (schema, approval, checkOnly);
    }
}
