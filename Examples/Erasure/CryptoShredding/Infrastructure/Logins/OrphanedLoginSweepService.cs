using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CryptoShredding;

/// <summary>
/// Runs <see cref="OrphanedLoginSweep"/> once per interval, first after one interval has passed.
/// </summary>
public sealed class OrphanedLoginSweepService(
    OrphanedLoginSweep sweep,
    TimeSpan interval,
    ILogger<OrphanedLoginSweepService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                var removed = await sweep.RunAsync(stoppingToken).ConfigureAwait(false);
                logger.LogInformation("Removed {Count} orphaned logins.", removed);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Sweeping orphaned logins failed; the next run tries again.");
            }
        }
    }
}
