using GaWeCodes.Thessera.Application.Cqrs;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Gdpr.Erasure;

/// <summary>
/// Sends the erase command registered for a data subject.
/// </summary>
/// <param name="scopes">Creates the scope the command runs in.</param>
/// <remarks>Public only because the runtime's generated handler code has to see it.</remarks>
public sealed class EraseDataSubjectHandler(IServiceScopeFactory scopes)
{
    /// <summary>
    /// Sends the command in a scope of its own.
    /// </summary>
    /// <param name="message">The subject to erase.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the command succeeded.</returns>
    /// <exception cref="InvalidOperationException">The command failed, so the message is retried.</exception>
    public async Task Handle(EraseDataSubject message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var command = scope.ServiceProvider.GetRequiredService<ErasureCommandFactory>().Create(message.SubjectId);
            var result = await scope.ServiceProvider.GetRequiredService<ISender>()
                .SendAsync(command, cancellationToken)
                .ConfigureAwait(false);

            if (result.IsFailure)
            {
                throw new InvalidOperationException(
                    $"The erase command {command.GetType().Name} for the data subject '{message.SubjectId}' failed: " +
                    string.Join("; ", result.Failures.Select(static failure => $"{failure.Code} {failure.Message}")) +
                    ". The key is already deleted; the message is retried, and the command is sent again at the next " +
                    "start, so it must be idempotent.");
            }
        }
    }
}
