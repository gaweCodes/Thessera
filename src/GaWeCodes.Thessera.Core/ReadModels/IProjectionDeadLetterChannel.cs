using GaWeCodes.Thessera.Core.Messaging.DomainEvents;

namespace GaWeCodes.Thessera.Core.ReadModels;

/// <summary>
/// Where a projection held back during a rebuild goes when it cannot be applied: the dead letter
/// channel the live projection queue already uses.
/// </summary>
/// <remarks>
/// Registered by the runtime. Without one, a held-back projection that fails stops the drain, and
/// the rebuild stays unfinished until the projection is fixed.
/// </remarks>
public interface IProjectionDeadLetterChannel
{
    /// <summary>
    /// Moves a held-back projection to the dead letter channel.
    /// </summary>
    /// <param name="envelope">The domain event whose projection failed.</param>
    /// <param name="exception">Why it failed.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the projection is stored as a dead letter.</returns>
    Task DeadLetterAsync(DomainEventEnvelope envelope, Exception exception, CancellationToken cancellationToken);
}
