using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GaWeCodes.Thessera.Core.ReadModels;

internal sealed partial class ReadModelRebuildRecovery(
    IServiceProvider serviceProvider,
    StagedRebuilderRegistry registry,
    TimeProvider timeProvider,
    ILogger<ReadModelRebuildRecovery> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    public async Task RecoverOnceAsync(CancellationToken cancellationToken)
    {
        if (serviceProvider.GetService<IReadModelRebuildGate>() is not { } gate)
        {
            return;
        }

        var owner = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

        while (await gate
            .ClaimExpiredAsync(registry.AggregateNames, owner, ReadModelRebuildLease.Duration, cancellationToken)
            .ConfigureAwait(false) is { } claim)
        {
            try
            {
                await FinishAsync(gate, claim, owner, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogRecoveryFailed(logger, claim.AggregateName, exception);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (registry.IsEmpty || !await WaitForStartedHostAsync(stoppingToken).ConfigureAwait(false))
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval, timeProvider);

        do
        {
            try
            {
                await RecoverOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogClaimFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task FinishAsync(
        IReadModelRebuildGate gate,
        ReadModelRebuildClaim claim,
        string owner,
        CancellationToken cancellationToken)
    {
        var scopeFactory = serviceProvider.GetRequiredService<IServiceScopeFactory>();
        var lease = ReadModelRebuildLease.Hold(gate, claim.AggregateName, owner, timeProvider, logger, cancellationToken);

        await using (lease.ConfigureAwait(false))
        {
            if (!claim.IsDraining)
            {
                var scope = scopeFactory.CreateAsyncScope();
                await using (scope.ConfigureAwait(false))
                {
                    await registry
                        .AbortAllAsync(claim.AggregateName, scope.ServiceProvider, lease.Token)
                        .ConfigureAwait(false);
                }

                if (!await gate.MarkDrainingAsync(claim.AggregateName, owner, lease.Token).ConfigureAwait(false))
                {
                    lease.MarkLost();
                    throw lease.LostException(null);
                }
            }

            await ReadModelRebuildDrain.RunAsync(scopeFactory, gate, lease, lease.Token).ConfigureAwait(false);
        }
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
        Message = "Looking for read-model rebuilds whose lease has run out failed; the next run tries again.")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Warning,
        Message = "Finishing the interrupted read-model rebuild of '{AggregateName}' failed; it is taken over again once its lease has run out.")]
    private static partial void LogRecoveryFailed(ILogger logger, string aggregateName, Exception exception);
}
