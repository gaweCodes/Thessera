using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GaWeCodes.Thessera.Core.ReadModels;

internal static partial class ReadModelRebuildDrain
{
    private const int ReadBatchSize = 100;

    public static async Task RunAsync(
        IServiceScopeFactory scopeFactory,
        IReadModelRebuildGate gate,
        ReadModelRebuildLease lease,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var parked = await gate
                .ReadParkedAsync(lease.AggregateName, ReadBatchSize, cancellationToken)
                .ConfigureAwait(false);

            if (parked.Count == 0)
            {
                if (await gate.TryCompleteAsync(lease.AggregateName, lease.Owner, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            foreach (var projection in parked)
            {
                try
                {
                    await ApplyAsync(scopeFactory, projection.Envelope, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (CannotSucceedOnRetry(scopeFactory, exception, cancellationToken))
                {
                    if (!await TryDeadLetterAsync(scopeFactory, projection.Envelope, exception, cancellationToken).ConfigureAwait(false))
                    {
                        throw;
                    }
                }

                await gate.DeleteParkedAsync(projection.Sequence, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task ApplyAsync(
        IServiceScopeFactory scopeFactory,
        DomainEventEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var provider = scope.ServiceProvider;
            var domainEvent = provider.GetRequiredService<DomainEventEnvelopeSerializer>().Unwrap(envelope);

            await provider
                .GetRequiredService<ProjectionRunner>()
                .RunAsync(domainEvent, DomainEventMetadataFactory.From(envelope), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static bool CannotSucceedOnRetry(
        IServiceScopeFactory scopeFactory,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (exception is TimeoutException)
        {
            return false;
        }

        using var scope = scopeFactory.CreateScope();
        return scope.ServiceProvider.GetService<IWiringSnapshot>()?.IsTransientFault(exception) != true;
    }

    private static async Task<bool> TryDeadLetterAsync(
        IServiceScopeFactory scopeFactory,
        DomainEventEnvelope envelope,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var provider = scope.ServiceProvider;

            if (provider.GetService<IProjectionDeadLetterChannel>() is not { } channel)
            {
                return false;
            }

            await channel.DeadLetterAsync(envelope, exception, cancellationToken).ConfigureAwait(false);

            var logger = provider.GetService<ILoggerFactory>()?.CreateLogger(typeof(ReadModelRebuildDrain))
                ?? NullLogger.Instance;
            LogDeadLettered(logger, envelope.EventName, envelope.EventId, envelope.AggregateName, envelope.AggregateId, exception);
            return true;
        }
    }

    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Error,
        Message = "The held-back projection of '{EventName}' ({EventId}) for {AggregateName} '{AggregateId}' could not be applied and was moved to the dead letter queue; the read model misses that change until the dead letter is replayed or the read model is rebuilt.")]
    private static partial void LogDeadLettered(
        ILogger logger,
        string eventName,
        Guid eventId,
        string aggregateName,
        string aggregateId,
        Exception exception);
}
