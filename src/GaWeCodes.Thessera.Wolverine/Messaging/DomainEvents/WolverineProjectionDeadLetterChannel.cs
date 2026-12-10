using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Core.ReadModels;
using Wolverine;
using Wolverine.Persistence.Durability;

namespace GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;

internal sealed class WolverineProjectionDeadLetterChannel(IMessageBus bus, IMessageStore store)
    : IProjectionDeadLetterChannel
{
    public async Task DeadLetterAsync(DomainEventEnvelope envelope, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(exception);

        var routes = bus.PreviewSubscriptions(new ProjectionEnvelope(envelope));

        if (routes.Count != 1)
        {
            throw new InvalidOperationException(
                $"A projection envelope is routed to {routes.Count} destinations instead of the projection queue alone, " +
                $"so the held-back projection of '{envelope.EventName}' ({envelope.EventId}) cannot be dead-lettered " +
                "where the live projections are.");
        }

        var deadLetter = routes[0];
        deadLetter.Id = envelope.EventId;
        cancellationToken.ThrowIfCancellationRequested();

        await store.Inbox.MoveToDeadLetterStorageAsync(deadLetter, exception).ConfigureAwait(false);
    }
}
