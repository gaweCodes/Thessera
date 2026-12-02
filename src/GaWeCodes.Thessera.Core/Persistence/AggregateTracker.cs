using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;

namespace GaWeCodes.Thessera.Core.Persistence;

/// <summary>
/// Remembers which aggregates the current unit of work is responsible for, so that at commit time
/// their events can be handed to the envelope factory.
/// </summary>
/// <typeparam name="TEntry">
/// The store's own entry type, which may carry more than the shared contract — a state store also
/// needs the entity it loaded, for instance.
/// </typeparam>
/// <remarks>
/// Registered per scope and filled by the repository. Adding the same aggregate twice is a no-op, so
/// loading it and then adding it again cannot produce its events twice.
/// </remarks>
public abstract class AggregateTracker<TEntry>
    where TEntry : class, ITrackedAggregate
{
    private readonly List<TEntry> _entries = [];

    private readonly HashSet<object> _removed = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Gets the aggregates being tracked, in the order they were added.
    /// </summary>
    /// <remarks>
    /// A removed aggregate stays an entry, because its events are still published at commit.
    /// </remarks>
    public IReadOnlyList<TEntry> Entries => _entries;

    /// <summary>
    /// Marks a tracked aggregate to be removed, rather than saved, when the unit of work commits.
    /// </summary>
    /// <param name="aggregate">The aggregate to remove.</param>
    /// <exception cref="ArgumentNullException"><paramref name="aggregate"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The aggregate is not tracked, or it has raised no domain event to announce its removal.
    /// </exception>
    public void MarkRemoved(IDomainEventOwner aggregate)
    {
        ArgumentNullException.ThrowIfNull(aggregate);

        if (!_entries.Exists(existing => ReferenceEquals(existing.Aggregate, aggregate)))
        {
            throw new InvalidOperationException(
                $"'{aggregate.GetType()}' is not tracked. Only an aggregate loaded or added in the same scope can be removed.");
        }

        if (aggregate.DomainEvents.Count == 0)
        {
            throw new InvalidOperationException(
                $"'{aggregate.GetType()}' raised no domain event before its removal. An aggregate announces its own "
                + "removal with a domain event, so that projections, integration-event mappers and policies learn it is gone.");
        }

        _removed.Add(aggregate);
    }

    /// <summary>
    /// Tells whether an entry is to be removed at commit.
    /// </summary>
    /// <param name="entry">A tracked entry.</param>
    /// <returns><see langword="true"/> when the entry's aggregate was marked removed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is <see langword="null"/>.</exception>
    public bool IsRemoved(TEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return _removed.Contains(entry.Aggregate);
    }

    /// <summary>
    /// Drops the uncommitted events of every tracked aggregate and forgets them all.
    /// </summary>
    /// <remarks>
    /// Called by the unit of work <em>after</em> a successful commit, and by nothing else. Calling
    /// it earlier risks losing events nobody has durably published yet — whether that publishing
    /// is an outbox at all is runtime-dependent; see "What this package promises" in the package
    /// README.
    /// </remarks>
    public void ClearDomainEvents()
    {
        foreach (var entry in _entries)
        {
            entry.Aggregate.ClearDomainEvents();
        }

        _entries.Clear();
        _removed.Clear();
    }

    /// <summary>
    /// Starts tracking one aggregate.
    /// </summary>
    /// <param name="entry">The aggregate and what the store needs to know about it.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="entry"/> or its aggregate is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The entry carries no aggregate name or no identity — either would produce a stream key that
    /// addresses nothing.
    /// </exception>
    /// <remarks>
    /// Adding the same aggregate instance again does nothing, so a repository may call this on every
    /// load without checking first.
    /// </remarks>
    protected void Add(TEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(entry.Aggregate);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.AggregateName);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.AggregateId);

        if (_entries.Exists(existing => ReferenceEquals(existing.Aggregate, entry.Aggregate)))
        {
            return;
        }

        _entries.Add(entry);
    }
}
