using GaWeCodes.Thessera.Core.Messaging.DomainEvents;

namespace GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;

/// <summary>
/// Takes a domain event off the policy queue and sends the commands its policies decide.
/// </summary>
/// <param name="policyRunner">Asks the policies registered for the event and sends their commands.</param>
/// <param name="serializer">Turns the stored envelope back into the domain event.</param>
/// <remarks>
/// Policies have their own durable queue, partitioned by the aggregate like the others, so a failing
/// policy neither holds up integration events nor projections.
/// <para>
/// Public because the message engine discovers and invokes it; a consumer never calls it.
/// </para>
/// </remarks>
public sealed class PolicyEnvelopeHandler(
    PolicyRunner policyRunner,
    DomainEventEnvelopeSerializer serializer)
{
    /// <summary>
    /// Handles one queued policy envelope.
    /// </summary>
    /// <param name="envelope">The stored domain event, with its metadata.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once every decided command has been sent.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="envelope"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// When a command fails the message fails, is retried under the error policy and ends in the
    /// error queue; a retry sends every command of the message again.
    /// </remarks>
    public Task Handle(PolicyEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var domainEvent = serializer.Unwrap(envelope.Event);
        var metadata = DomainEventMetadataFactory.From(envelope.Event);

        return policyRunner.RunAsync(domainEvent, metadata, cancellationToken);
    }
}
