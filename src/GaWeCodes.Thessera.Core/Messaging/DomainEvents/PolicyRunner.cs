using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.Dispatching;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Core.Telemetry;
using GaWeCodes.Thessera.Domain;
using GaWeCodes.Thessera.Domain.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
public sealed partial class PolicyRunner(IServiceProvider serviceProvider)
{
    private static readonly ConcurrentDictionary<Type, PolicyDecider> Deciders = new();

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
    /// <para>
    /// Each command gets an identity derived from the event, the policy, the command type and its
    /// position, so a retry gives it the same one. A command whose identity its store has already
    /// committed is skipped; otherwise its mark is staged in the command's own scope and commits with
    /// it. This relies on <see cref="IDomainEventPolicy{TDomainEvent}.Decide"/> deciding the same
    /// commands, in the same order, on every attempt.
    /// </para>
    /// </remarks>
    public async Task RunAsync(IDomainEvent domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(metadata);

        var decider = Deciders.GetOrAdd(
            domainEvent.GetType(),
            static type => (PolicyDecider)Activator.CreateInstance(
                typeof(PolicyDecider<>).MakeGenericType(type))!);

        var commands = decider.Decide(serviceProvider, domainEvent, metadata);
        var failures = new List<string>();
        var exceptions = new List<Exception>();

        foreach (var decided in commands)
        {
            try
            {
                var result = await SendInOwnScopeAsync(decided, metadata, cancellationToken).ConfigureAwait(false);
                if (result.IsFailure && !HitOnlyAnErasedSubject(result))
                {
                    failures.Add(
                        $"{decided.Command.GetType().Name}: " +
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
                "is retried, and the retry skips those. " +
                string.Join(" ", failures),
                exceptions.Count == 0 ? null : new AggregateException(exceptions));
        }
    }

    private static bool HitOnlyAnErasedSubject(Result result) =>
        result.Failures.All(static failure => failure.Code == DataSubjectErasedException.FailureCode);

    private async Task<Result> SendInOwnScopeAsync(
        DecidedCommand decided,
        DomainEventMetadata metadata,
        CancellationToken cancellationToken)
    {
        var scope = serviceProvider.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;

            if (ProcessedCommandsFor(services, decided.Command.GetType()) is { } processedCommands)
            {
                var now = services.GetRequiredService<IClock>().Now;

                if (await processedCommands.ContainsAsync(decided.Id, cancellationToken).ConfigureAwait(false))
                {
                    await processedCommands.RefreshAsync(decided.Id, now, cancellationToken).ConfigureAwait(false);
                    ReportSkipped(services, decided, metadata);
                    return Result.Success();
                }

                processedCommands.Record(decided.Id, now);
            }

            return await services.GetRequiredService<ISender>()
                .SendAsync(decided.Command, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static IProcessedCommandLog? ProcessedCommandsFor(IServiceProvider services, Type commandType) =>
        services.GetRequiredService<CommandStoreRouter>().StoreIdFor(commandType) is { } storeId
            ? services.GetKeyedService<IProcessedCommandLog>(storeId)
            : services.GetService<IProcessedCommandLog>();

    private static void ReportSkipped(IServiceProvider services, DecidedCommand decided, DomainEventMetadata metadata)
    {
        var commandName = decided.Command.GetType().Name;

        Activity.Current?.AddEvent(new ActivityEvent(
            TelemetryTags.PolicyCommandSkipped,
            tags: new ActivityTagsCollection
            {
                [TelemetryTags.RequestName] = commandName,
                [TelemetryTags.PolicyCommandId] = decided.Id,
            }));

        if (services.GetService<ILogger<PolicyRunner>>() is { } logger)
        {
            LogSkipped(logger, commandName, decided.PolicyType.Name, metadata.EventId, decided.Id);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Skipped {CommandName} decided by {PolicyName} for event {EventId}: its store already committed " +
            "command {CommandId}, so this is a retry.")]
    private static partial void LogSkipped(ILogger logger, string commandName, string policyName, Guid eventId, Guid commandId);

    private readonly record struct DecidedCommand(ICommand Command, Type PolicyType, Guid Id);

    private abstract class PolicyDecider
    {
        public abstract List<DecidedCommand> Decide(
            IServiceProvider services,
            IDomainEvent domainEvent,
            DomainEventMetadata metadata);
    }

    private sealed class PolicyDecider<TDomainEvent> : PolicyDecider
        where TDomainEvent : IDomainEvent
    {
        public override List<DecidedCommand> Decide(
            IServiceProvider services,
            IDomainEvent domainEvent,
            DomainEventMetadata metadata)
        {
            var typedEvent = (TDomainEvent)domainEvent;
            var commands = new List<DecidedCommand>();

            foreach (var policy in services.GetServices<IDomainEventPolicy<TDomainEvent>>())
            {
                var policyType = policy.GetType();
                var ordinals = new Dictionary<Type, int>();

                foreach (var command in policy.Decide(typedEvent, metadata))
                {
                    ArgumentNullException.ThrowIfNull(command);

                    var commandType = command.GetType();
                    var ordinal = ordinals.GetValueOrDefault(commandType);
                    ordinals[commandType] = ordinal + 1;

                    commands.Add(new DecidedCommand(
                        command,
                        policyType,
                        PolicyCommandIdentity.For(metadata.EventId, policyType, commandType, ordinal)));
                }
            }

            return commands;
        }
    }
}
