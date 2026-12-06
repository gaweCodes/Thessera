using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored;

internal sealed class EfCoreUnitOfWork<TContext>(
    IDbContextOutbox<TContext> outbox,
    EfCoreAggregateTracker tracker,
    DomainEventEnvelopeFactory envelopeFactory,
    IEnumerable<IPersonalDataProtector> protectors) : IUnitOfWork
    where TContext : DbContext
{
    private readonly IPersonalDataProtector? _protector = protectors.LastOrDefault();

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        var entries = tracker.Entries;
        var context = outbox.DbContext;
        var kept = new List<object>(entries.Count);

        foreach (var entry in entries)
        {
            if (tracker.IsRemoved(entry))
            {
                context.Remove(entry.PersistedState);
                continue;
            }

            AggregateStateGraph.Reconcile(context.Entry(entry.PersistedState), entry.StateOwner.State);
            kept.Add(entry.PersistedState);
        }

        if (_protector is not null)
        {
            context.ChangeTracker.DetectChanges();

            foreach (var persisted in kept)
            {
                PersonalDataColumns.Protect(context.Entry(persisted), _protector);
            }
        }

        foreach (var envelope in envelopeFactory.WrapUncommitted(entries))
        {
            await outbox.PublishAsync(envelope).ConfigureAwait(false);
        }

        await outbox.SaveChangesAndFlushMessagesAsync(cancellationToken).ConfigureAwait(false);

        tracker.ClearDomainEvents();
    }
}
