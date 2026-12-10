using GaWeCodes.Thessera.Core.Messaging.DomainEvents;

namespace GaWeCodes.Thessera.Core.ReadModels;

/// <summary>
/// A projection held back while its aggregate's read model was rebuilt.
/// </summary>
/// <param name="Sequence">Its position in the order projections were parked.</param>
/// <param name="Envelope">The domain event the projection is for.</param>
public sealed record ParkedProjection(long Sequence, DomainEventEnvelope Envelope);
