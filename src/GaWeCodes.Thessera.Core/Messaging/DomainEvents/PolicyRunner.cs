using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Domain.Events;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Core.Messaging.DomainEvents;

/// <summary>
/// Asks every domain-event policy registered for an event which commands follow from it, and sends
/// each of them in a scope of its own.
/// </summary>
/// <param name="serviceProvider">Resolves the policies, and creates the scope each command is sent in.</param>
/// <remarks>
/// Public so that a runtime adapter can drive it from its own queue handler; a consumer writes
/// policies rather than calling this.
/// </remarks>
public sealed class PolicyRunner(IServiceProvider serviceProvider)
{
    private static readonly MethodInfo DecideDefinition =
        typeof(PolicyRunner).GetMethod(nameof(Decide), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly ConcurrentDictionary<Type, Func<IServiceProvider, IDomainEvent, DomainEventMetadata, List<ICommand>>>
        Deciders = new();

    /// <summary>
    /// Runs every policy registered for this event and sends the commands they decide.
    /// </summary>
    /// <param name="domainEvent">The event that happened.</param>
    /// <param name="metadata">Its context, handed to each policy alongside the event.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once every command has been sent.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="domainEvent"/> or <paramref name="metadata"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// At least one command returned a failure or threw. Every command is attempted first, so the
    /// others have committed. A command whose only failure is an erased data subject does not count:
    /// sending it again could never succeed.
    /// </exception>
    /// <remarks>
    /// Dispatch is by the event's runtime type, like projections. A single command that threw, with
    /// no other failure, is rethrown as it is, so the runtime can still tell a transient fault.
    /// </remarks>
    public async Task RunAsync(IDomainEvent domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(metadata);

        var decide = Deciders.GetOrAdd(
            domainEvent.GetType(),
            static type => DecideDefinition.MakeGenericMethod(type)
                .CreateDelegate<Func<IServiceProvider, IDomainEvent, DomainEventMetadata, List<ICommand>>>());

        var commands = decide(serviceProvider, domainEvent, metadata);
        var failures = new List<string>();
        var exceptions = new List<Exception>();

        foreach (var command in commands)
        {
            try
            {
                var result = await SendInOwnScopeAsync(command, cancellationToken).ConfigureAwait(false);
                if (result.IsFailure && !HitOnlyAnErasedSubject(result))
                {
                    failures.Add(
                        $"{command.GetType().Name}: " +
                        string.Join("; ", result.Failures.Select(failure => $"{failure.Code} {failure.Message}")));
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                exceptions.Add(exception);
            }
        }

        if (failures.Count == 0 && exceptions.Count == 1)
        {
            ExceptionDispatchInfo.Capture(exceptions[0]).Throw();
        }

        if (failures.Count > 0 || exceptions.Count > 0)
        {
            throw new InvalidOperationException(
                $"Not every command decided by the policies for {domainEvent.GetType().Name} of " +
                $"{metadata.AggregateName}/{metadata.AggregateId} succeeded. The others have committed; the message " +
                "is retried and sends all of them again, so they must be idempotent. " +
                string.Join(" ", failures),
                exceptions.Count == 0 ? null : new AggregateException(exceptions));
        }
    }

    private static bool HitOnlyAnErasedSubject(Result result) =>
        result.Failures.All(static failure => failure.Code == DataSubjectErasedException.FailureCode);

    private async Task<Result> SendInOwnScopeAsync(ICommand command, CancellationToken cancellationToken)
    {
        var scope = serviceProvider.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await scope.ServiceProvider.GetRequiredService<ISender>()
                .SendAsync(command, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static List<ICommand> Decide<TDomainEvent>(
        IServiceProvider services,
        IDomainEvent domainEvent,
        DomainEventMetadata metadata)
        where TDomainEvent : IDomainEvent
    {
        var typedEvent = (TDomainEvent)domainEvent;
        var commands = new List<ICommand>();

        foreach (var policy in services.GetServices<IDomainEventPolicy<TDomainEvent>>())
        {
            foreach (var command in policy.Decide(typedEvent, metadata))
            {
                ArgumentNullException.ThrowIfNull(command);
                commands.Add(command);
            }
        }

        return commands;
    }
}
