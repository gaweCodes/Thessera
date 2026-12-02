namespace GaWeCodes.Thessera.Core.Messaging.DomainEvents;

/// <summary>
/// The same domain event again, on its way to the policy queue.
/// </summary>
/// <param name="Event">The domain event envelope the policies decide on.</param>
/// <remarks>
/// A distinct type for the same reason as <see cref="ProjectionEnvelope"/>: a slow or failing
/// policy neither holds up integration events nor projections, and its retry runs neither of them
/// again. Only the event is persisted; the commands are decided each time it is handled.
/// </remarks>
public sealed record PolicyEnvelope(DomainEventEnvelope Event);
