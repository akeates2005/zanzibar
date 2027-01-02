using Poc.AccessManagement;
using Poc.Application.Authorization;
using Poc.Domain.Common;
using Poc.Infrastructure;
using Poc.Infrastructure.Startup;

namespace Poc.Api.Hosting;

/// <summary>
/// <c>Poc.Api bootstrap-admin --id &lt;id&gt; --name &lt;name&gt; --email &lt;address&gt;</c>: creates the first platform administrator of an
/// empty system in preserve mode. It uses the API's configuration but starts no web server and no background worker.
/// The email address is never printed or logged.
/// </summary>
public static class BootstrapCommand
{
    public const string Verb = "bootstrap-admin";

    public const int Succeeded = 0;
    public const int Refused = 1;
    public const int BadUsage = 2;

    private const string Usage = $"Usage: {Verb} --id <id> --name <display name> --email <address>";

    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments, IConfiguration configuration, TextWriter output, TextWriter error,
        Action<IServiceCollection>? configure = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (Parse(arguments) is not { } user)
        {
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return BadUsage;
        }

        try
        {
            var options = PocConfiguration.Load(configuration);
            if (options.StartupMode != StartupMode.Preserve)
                throw new BootstrapRefusedException("Bootstrap needs preserve mode. Set Poc:StartupMode to Preserve and Poc:DatabasePath to the database file.");

            var services = new ServiceCollection();
            // Log lines go to standard error, so standard output holds only the result.
            services.AddLogging(logging => logging.AddConfiguration(configuration.GetSection("Logging"))
                .AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace));
            services.AddPocInfrastructure(options);
            services.AddAccessManagement();
            configure?.Invoke(services);

            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var resumed = await scope.ServiceProvider.GetRequiredService<AdminBootstrap>().RunAsync(user.Id, user.Name, user.Email, ct).ConfigureAwait(false);
            await output.WriteLineAsync(resumed
                ? $"Finished an interrupted run: '{user.Id}' is now a platform administrator. The name and email address stored by that run were kept."
                : $"'{user.Id}' is now a platform administrator.").ConfigureAwait(false);
            return Succeeded;
        }
        catch (AuthorizationUnavailableException ex)
        {
            await error.WriteLineAsync($"SpiceDB could not complete the request: {ex.Message} Run the same command again when it is available.").ConfigureAwait(false);
            return Refused;
        }
        catch (System.Data.Common.DbException ex)
        {
            await error.WriteLineAsync($"The application database could not be used: {ex.Message}").ConfigureAwait(false);
            return Refused;
        }
        catch (Exception ex) when (ex is BootstrapRefusedException or DomainRuleException or InvalidOperationException)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return Refused;
        }
    }

    /// <summary>Every option exactly once and nothing else, or <c>null</c>.</summary>
    private static (string Id, string Name, string Email)? Parse(IReadOnlyList<string> arguments)
    {
        if (arguments.Count != 6) return null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < arguments.Count; i += 2)
        {
            if (!values.TryAdd(arguments[i], arguments[i + 1])) return null;
        }

        return values.TryGetValue("--id", out var id) && values.TryGetValue("--name", out var name) && values.TryGetValue("--email", out var email)
            ? (id, name, email)
            : null;
    }
}
