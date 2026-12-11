using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
    /// Adds the <see cref="IProcessedCommandLog"/> of the store being registered to the purge, as long
    /// as the host registers a domain-event policy.
    /// </summary>
    /// <param name="context">The registration of the store, whose log is keyed by its store id unless it is the main store.</param>
    /// <remarks>
    /// A mark is kept as long as Wolverine keeps dead letters, plus a day for the retries before one
    /// is dead-lettered. With dead-letter expiry turned off, marks are kept for good.
    /// </remarks>
    public static void Register(PersistenceRegistrationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Services.AddSingleton(new ProcessedCommandStore(context));
        context.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ProcessedCommandPurger>(
            static provider => new ProcessedCommandPurger(
                provider,
                provider.GetServices<ProcessedCommandStore>(),
                provider.GetRequiredService<IWiringSnapshot>(),
                provider.GetRequiredService<IClock>(),
                provider.GetRequiredService<ILogger<ProcessedCommandPurger>>())));
    }
}

internal sealed class ProcessedCommandStore(PersistenceRegistrationContext context)
{
    public string? Key => context.ClaimedAggregates.Count == 0 ? null : context.StoreId;

    public bool KeepsMarks => context.RegistersDomainEventPolicies;
}

internal sealed partial class ProcessedCommandPurger(
    IServiceProvider serviceProvider,
    IEnumerable<ProcessedCommandStore> stores,
    IWiringSnapshot wiring,
    IClock clock,
    ILogger<ProcessedCommandPurger> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public static readonly TimeSpan RetryAllowance = TimeSpan.FromDays(1);

    private readonly IReadOnlyCollection<string?> _storeKeys =
        [.. stores.Where(static store => store.KeepsMarks).Select(static store => store.Key).Distinct()];

    public async Task PurgeOnceAsync(CancellationToken cancellationToken)
    {
        var durability = serviceProvider.GetRequiredService<IWolverineRuntime>().Options.Durability;

        if (!durability.DeadLetterQueueExpirationEnabled)
        {
            return;
        }

        var processedBefore = clock.Now - durability.DeadLetterQueueExpiration - RetryAllowance;

        foreach (var storeKey in _storeKeys)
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
        if (_storeKeys.Count == 0 || wiring.RunsAsMaintenanceJob || !await WaitForStartedHostAsync(stoppingToken).ConfigureAwait(false))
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
