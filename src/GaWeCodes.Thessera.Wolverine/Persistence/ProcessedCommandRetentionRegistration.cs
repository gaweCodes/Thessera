using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wolverine.Runtime;

namespace GaWeCodes.Thessera.Wolverine.Persistence;

/// <summary>
/// Registers the background service that deletes a store's processed-command marks once no
/// dead letter that could resend their commands is left.
/// </summary>
public static class ProcessedCommandRetentionRegistration
{
    /// <summary>
    /// Adds a store's <see cref="IProcessedCommandLog"/> to the purge.
    /// </summary>
    /// <param name="services">The service collection being built.</param>
    /// <param name="storeKey">
    /// The service key the store registered its log under, or <see langword="null"/> if it is unkeyed.
    /// </param>
    /// <remarks>
    /// A mark is kept as long as Wolverine keeps dead letters, plus a day for the retries before one
    /// is dead-lettered. With dead-letter expiry turned off, marks are kept for good.
    /// </remarks>
    public static void Register(IServiceCollection services, string? storeKey)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(ProcessedCommandStores))
                ?.ImplementationInstance is not ProcessedCommandStores stores)
        {
            stores = new ProcessedCommandStores();
            services.AddSingleton(stores);
            services.AddHostedService(provider => new ProcessedCommandPurger(
                provider,
                stores,
                provider.GetRequiredService<IClock>(),
                provider.GetRequiredService<ILogger<ProcessedCommandPurger>>()));
        }

        stores.Add(storeKey);
    }
}

internal sealed class ProcessedCommandStores
{
    private readonly HashSet<string?> _keys = [];

    public IReadOnlyCollection<string?> Keys => _keys;

    public void Add(string? storeKey) => _keys.Add(storeKey);
}

internal sealed partial class ProcessedCommandPurger(
    IServiceProvider serviceProvider,
    ProcessedCommandStores stores,
    IClock clock,
    ILogger<ProcessedCommandPurger> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public static readonly TimeSpan RetryAllowance = TimeSpan.FromDays(1);

    public async Task PurgeOnceAsync(CancellationToken cancellationToken)
    {
        var durability = serviceProvider.GetRequiredService<IWolverineRuntime>().Options.Durability;

        if (!durability.DeadLetterQueueExpirationEnabled)
        {
            return;
        }

        var processedBefore = clock.Now - durability.DeadLetterQueueExpiration - RetryAllowance;

        foreach (var storeKey in stores.Keys)
        {
            var scope = serviceProvider.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var log = storeKey is null
                    ? scope.ServiceProvider.GetService<IProcessedCommandLog>()
                    : scope.ServiceProvider.GetKeyedService<IProcessedCommandLog>(storeKey);

                if (log is not null)
                {
                    await log.PurgeAsync(processedBefore, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await WaitForStartedHostAsync(stoppingToken).ConfigureAwait(false))
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval);

        do
        {
            try
            {
                await PurgeOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogPurgeFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task<bool> WaitForStartedHostAsync(CancellationToken stoppingToken)
    {
        var lifetime = serviceProvider.GetService<IHostApplicationLifetime>();

        if (lifetime is null || lifetime.ApplicationStarted.IsCancellationRequested)
        {
            return true;
        }

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));

        try
        {
            await started.Task.ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "Deleting expired processed-command marks failed; the next run tries again.")]
    private static partial void LogPurgeFailed(ILogger logger, Exception exception);
}
