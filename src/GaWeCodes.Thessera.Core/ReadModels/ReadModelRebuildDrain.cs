using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Core.ReadModels;

internal static class ReadModelRebuildDrain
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
                await ApplyAsync(scopeFactory, projection.Envelope, cancellationToken).ConfigureAwait(false);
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
}
