using Poc.Application.Authorization;
using Poc.Infrastructure.Deployment;
using Poc.Infrastructure.SpiceDb;

namespace Poc.Api.Hosting;

/// <summary>
/// What the commands that act on SpiceDB alone have in common: they read only its settings, so they need no database and no
/// start-up mode; they name the engine first; and every refusal is a message and an exit code. The preshared key is never
/// printed or logged.
/// </summary>
internal static class EngineCommand
{
    public const int Succeeded = 0;
    public const int Refused = 1;
    public const int BadUsage = 2;

    public static async Task<int> RunAsync(
        IConfiguration configuration, TextWriter output, TextWriter error, Action<IServiceCollection>? configure,
        Func<IServiceProvider, Task<int>> run)
    {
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
            services.AddSingleton<SchemaGate>();
            services.AddSingleton<SchemaDeployer>();
            services.AddSingleton<RegistrySync>();
            configure?.Invoke(services);

            await using var provider = services.BuildServiceProvider();
            return await run(provider).ConfigureAwait(false);
        }
        catch (AuthorizationUnavailableException ex)
        {
            await error.WriteLineAsync($"SpiceDB could not complete the request: {ex.Message} Run the command again.").ConfigureAwait(false);
            return Refused;
        }
        catch (Exception ex) when (ex is SchemaRefusedException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return Refused;
        }
    }
}
