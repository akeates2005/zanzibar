using Poc.Infrastructure;
using Poc.Infrastructure.Startup;

namespace Poc.Api.Hosting;

/// <summary>
/// Runs the start-up sequence once the host is up, retrying until it succeeds, so the API can come up before SpiceDB
/// does and, in preserve mode, waits for an operator to deploy the schema, bootstrap or restore a store. Until it completes
/// <c>/health</c> reports not ready and <c>/api</c> answers 503, both with the reason.
/// </summary>
public sealed partial class StartupHostedService(IStoreStartup startup, PocOptions options, ILogger<StartupHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await startup.RunAsync(stoppingToken).ConfigureAwait(false)) return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogStartupFailed(ex);
            }

            await Task.Delay(options.RecoveryRetryInterval, stoppingToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 70, Level = LogLevel.Error, Message = "Start-up sequence failed; will retry shortly")]
    private partial void LogStartupFailed(Exception exception);
}
