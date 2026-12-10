using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Entities;

namespace GaWeCodes.Thessera.Application.ReadModels;

/// <summary>
/// Rebuilds a read model beside the live one and swaps it in once it is complete, so the live
/// model keeps serving reads during the rebuild.
/// </summary>
/// <typeparam name="TAggregate">The aggregate the read model is derived from.</typeparam>
/// <typeparam name="TKey">The aggregate's typed identity.</typeparam>
/// <remarks>
/// You implement this; the store package's runner drives it through <c>RebuildWithoutDowntimeAsync</c>.
/// Projections of the aggregate are held back while it runs and applied to the swapped-in model
/// afterwards, so the read model has to store the aggregate <c>Version</c> and its projection
/// handlers have to ignore an event that is not newer than the stored one.
/// <para>
/// The calls of one rebuild may reach different instances, so keep the shadow's state in the store,
/// not in fields.
/// </para>
/// <para>
/// An aggregate's read models are rebuilt either all this way or all through
/// <see cref="IReadModelRebuilder{TAggregate, TKey}"/>; the runner refuses a mix.
/// </para>
/// </remarks>
public interface IStagedReadModelRebuilder<in TAggregate, TKey>
    where TAggregate : class, IAggregateRoot<TKey>
    where TKey : struct, IEntityKey, IEquatable<TKey>
{
    /// <summary>
    /// Creates the empty shadow the rebuild writes into, replacing one an earlier run left behind.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the shadow is empty and ready.</returns>
    Task BeginAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Writes one aggregate's contribution to the shadow.
    /// </summary>
    /// <param name="aggregate">The rebuilt aggregate, in its current state.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once this aggregate has been written.</returns>
    Task RebuildAsync(TAggregate aggregate, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the live read model with the shadow, atomically for its readers.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the shadow is the live read model.</returns>
    Task SwapAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Discards the shadow and leaves the live read model as it is.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once no shadow is left.</returns>
    /// <remarks>
    /// Also called after a crash, when the shadow may not exist; that has to succeed.
    /// </remarks>
    Task AbortAsync(CancellationToken cancellationToken);
}
