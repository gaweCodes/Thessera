using CryptoShredding.Contracts;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Results;
using Microsoft.Extensions.DependencyInjection;

namespace CryptoShredding.Care;

/// <summary>
/// Turns the patients context's integration events into this context's commands. By the time a
/// message is handled, the name is already decrypted; a message that arrives after the erasure
/// carries the contract's fallback instead. A failed command throws, so the message is retried and,
/// if it keeps failing, dead-lettered rather than lost.
/// </summary>
public sealed class PatientEventsConsumer(IServiceScopeFactory scopeFactory)
{
    public Task Handle(PatientRegisteredIntegrationEvent message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return SendAsync(new OpenCarePlan(message.PatientId, message.Name), cancellationToken);
    }

    public Task Handle(PatientErasedIntegrationEvent message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return SendAsync(new EraseCarePlan(message.PatientId), cancellationToken);
    }

    private async Task SendAsync(ICommand command, CancellationToken cancellationToken)
    {
        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var result = await scope.ServiceProvider.GetRequiredService<ISender>()
                .SendAsync(command, cancellationToken)
                .ConfigureAwait(false);

            if (result.IsFailure)
            {
                throw new InvalidOperationException(
                    $"{command.GetType().Name} failed: " +
                    string.Join("; ", result.Failures.Select(failure => $"{failure.Code} {failure.Message}")));
            }
        }
    }
}
