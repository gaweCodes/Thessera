using GaWeCodes.Thessera.Core.Messaging.DomainEvents;

namespace GaWeCodes.Thessera.Core.ReadModels;

/// <summary>
/// The durable marker that a read model is being rebuilt without downtime, and the place the
/// projections it holds back are parked meanwhile.
/// </summary>
/// <remarks>
/// A store package supplies the implementation, next to the message store, so every instance of
/// the host sees the same marker. The runtime drives it; a consumer never calls it.
/// <para>
/// A marker carries an owner and a lease. The owner renews the lease while it works; once the lease
/// has run out, any instance may claim the marker and finish the rebuild's clean-up.
/// </para>
/// </remarks>
public interface IReadModelRebuildGate
{
    /// <summary>
    /// Creates the marker and parking tables if asked to, or else verifies that they exist.
    /// </summary>
    /// <param name="provision"><see langword="true"/> to create what is missing.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the tables are known to exist.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="provision"/> is <see langword="false"/> and the tables are missing.
    /// </exception>
    Task EnsureSchemaAsync(bool provision, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the marker for an aggregate, from which point its projections are parked.
    /// </summary>
    /// <param name="aggregateName">The aggregate's persisted name.</param>
    /// <param name="owner">Identifies the run that holds the marker.</param>
    /// <param name="lease">How long the marker stays owned without a renewal.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the marker is committed.</returns>
    /// <exception cref="InvalidOperationException">A marker for the aggregate already exists.</exception>
    Task BeginAsync(string aggregateName, string owner, TimeSpan lease, CancellationToken cancellationToken);

    /// <summary>
    /// Extends the lease on a marker.
    /// </summary>
    /// <param name="aggregateName">The aggregate's persisted name.</param>
    /// <param name="owner">The run that expects to hold the marker.</param>
    /// <param name="lease">How long from now the marker stays owned.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns><see langword="false"/> if <paramref name="owner"/> no longer holds the marker.</returns>
    Task<bool> RenewAsync(string aggregateName, string owner, TimeSpan lease, CancellationToken cancellationToken);

    /// <summary>
    /// Records that the rebuild has swapped or been aborted, and only the parked projections are left.
    /// </summary>
    /// <param name="aggregateName">The aggregate's persisted name.</param>
    /// <param name="owner">The run that expects to hold the marker.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns><see langword="false"/> if <paramref name="owner"/> no longer holds the marker.</returns>
    Task<bool> MarkDrainingAsync(string aggregateName, string owner, CancellationToken cancellationToken);

    /// <summary>
    /// Parks a projection if its aggregate has a marker.
    /// </summary>
    /// <param name="envelope">The domain event the projection is for.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>
    /// <see langword="true"/> if the projection is parked, including when it already was;
    /// <see langword="false"/> if there is no marker and the projection should run now.
    /// </returns>
    Task<bool> TryParkAsync(DomainEventEnvelope envelope, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the oldest parked projections of an aggregate, in the order they were parked.
    /// </summary>
    /// <param name="aggregateName">The aggregate's persisted name.</param>
    /// <param name="maxCount">How many to read at most.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The parked projections, oldest first.</returns>
    Task<IReadOnlyList<ParkedProjection>> ReadParkedAsync(
        string aggregateName,
        int maxCount,
        CancellationToken cancellationToken);

    /// <summary>
    /// Removes a parked projection once it has run.
    /// </summary>
    /// <param name="sequence">The <see cref="ParkedProjection.Sequence"/> to remove.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the projection is removed.</returns>
    Task DeleteParkedAsync(long sequence, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the marker, provided nothing is parked for the aggregate any more.
    /// </summary>
    /// <param name="aggregateName">The aggregate's persisted name.</param>
    /// <param name="owner">The run that expects to hold the marker.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>
    /// <see langword="true"/> once the marker is gone; <see langword="false"/> if a projection is
    /// still parked, or <paramref name="owner"/> no longer holds the marker.
    /// </returns>
    /// <remarks>
    /// Parking and completing exclude each other, so no projection can be parked behind a marker
    /// that is being removed.
    /// </remarks>
    Task<bool> TryCompleteAsync(string aggregateName, string owner, CancellationToken cancellationToken);

    /// <summary>
    /// Takes over a marker whose lease has run out.
    /// </summary>
    /// <param name="aggregateNames">The aggregates this host can finish a rebuild for.</param>
    /// <param name="owner">Identifies the run taking over.</param>
    /// <param name="lease">How long from now the marker stays owned.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The claimed marker, or <see langword="null"/> if none had expired.</returns>
    Task<ReadModelRebuildClaim?> ClaimExpiredAsync(
        IReadOnlyCollection<string> aggregateNames,
        string owner,
        TimeSpan lease,
        CancellationToken cancellationToken);
}
