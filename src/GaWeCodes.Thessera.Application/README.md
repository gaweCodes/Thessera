# GaWeCodes.Thessera.Application

The contracts an application layer talks to: commands, queries and their handlers, the pipeline
behaviour, `Result`/`Failure`, the repository and unit-of-work contracts, projection handlers,
domain-event policies, the integration-event contracts and the pseudonym contract. **Contracts only** — no dispatcher, no composition root, no store
choice. It depends on `GaWeCodes.Thessera.Domain` and on nothing else.

**Why not just Wolverine?** Wolverine can already dispatch a message and give you an outbox. What it
does not give you is an application layer that compiles against a repository over _your_ aggregate,
a uniform failure channel your API can map to status codes, and a projection contract that survives
a switch between state store and event store. Those are the contracts in this package — and none of
them drags a runtime into your use-case project.

## When you need this package

- You are writing use cases and want to reference command, query, repository and result contracts
  **without** inheriting a dispatcher, a DI container or a message broker.
- You want your handlers testable by calling them directly, with no host in the picture.
- You are mapping domain events to integration events, or projecting them into a read model.

## When you don't

- You are only writing the domain model. `GaWeCodes.Thessera.Domain` is enough.
- You are wiring a host. `GaWeCodes.Thessera.Core` implements these contracts and brings this
  package with it.

## Install

```bash
dotnet add package GaWeCodes.Thessera.Application
```

Requires .NET 10 (`net10.0`). Pulls in `GaWeCodes.Thessera.Domain`; no third-party dependency.

## Getting started

A command, its handler, and a query — the shape of nearly everything in this layer:

```csharp
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;

public sealed record RecordReading(int Value) : ICommand<ReadingId>;

public sealed class RecordReadingHandler(IRepository<Reading, ReadingId> repository)
    : ICommandHandler<RecordReading, ReadingId>
{
    public async Task<Result<ReadingId>> HandleAsync(RecordReading command, CancellationToken cancellationToken)
    {
        var reading = Reading.Record(ReadingId.New(), command.Value);
        await repository.AddAsync(reading, cancellationToken).ConfigureAwait(false);

        return reading.Id;   // implicitly converted to Result<ReadingId>
    }
}

public sealed record GetReading(ReadingId Id) : IQuery<ReadingView>;

public sealed class GetReadingHandler(IReadingStore store) : IQueryHandler<GetReading, ReadingView>
{
    public async Task<Result<ReadingView>> HandleAsync(GetReading query, CancellationToken cancellationToken)
    {
        var view = await store.GetAsync(query.Id, cancellationToken).ConfigureAwait(false);

        return view is null
            ? Failure.NotFound("reading.not_found", "No such reading.")
            : view;          // both branches convert implicitly
    }
}
```

Where no target type is there to convert to — a `var` local, or an argument whose generic type
has to be inferred — name the conversion instead: `Result.Success(value)` for a success,
`failure.ToResult<TResult>()` for a failed `Result<TResult>` and `Result.FromFailure(failure)` for
a failed `Result`. They produce exactly what the implicit conversions do.

The handler never commits. `IUnitOfWork` is committed once per command by the runtime, in the same
transaction that writes the outbox. `IRepository<TAggregate, TKey>` is deliberately narrow —
`GetByIdAsync`, `AddAsync` and `RemoveAsync` — because everything else an aggregate needs is a
method on the aggregate.

### Removing an aggregate

`RemoveAsync` erases an aggregate for good: the next commit deletes its row and owned children, or
its whole event stream. The aggregate must first raise an event that announces the removal — a
removal without one throws, because nothing could react to it:

```csharp
public sealed class ErasePatientHandler(IRepository<Patient, PatientId> repository)
    : ICommandHandler<ErasePatient>
{
    public async Task<Result> HandleAsync(ErasePatient command, CancellationToken cancellationToken)
    {
        var patient = await repository.GetByIdAsync(command.Id, cancellationToken).ConfigureAwait(false);
        if (patient is null)
        {
            return Result.Success();
        }

        patient.Erase();
        await repository.RemoveAsync(patient, cancellationToken).ConfigureAwait(false);

        return Result.Success();
    }
}
```

Treating "already gone" as success keeps the command idempotent, which a retry or a policy needs.
A soft delete — a flag on a row that stays — is an ordinary state change and needs none of this.

To run these you need a dispatcher; `GaWeCodes.Thessera.Core` registers one and exposes `ISender`.
That dispatcher is glue, not a product: if you are shopping for a mediator, this is not the reason
to choose Thessera.

### Cross-cutting behaviour

A pipeline behaviour is an `IPipelineBehavior<TRequest, TResponse>` wrapped around every dispatched
command and query, registered with `options.AddPipelineBehavior(typeof(YourBehavior<,>), order)`
inside `AddThessera`. Lower order runs further out; the built-in behaviours sit at
`ThesseraOptions.LoggingBehaviorOrder` (0), `ExceptionToResultBehaviorOrder` (100) and
`UnitOfWorkBehaviorOrder` (300). A behaviour that wants to stop the request calls
`pipeline.Failed(failure)` instead of `pipeline.NextAsync(...)`. See the
[`GaWeCodes.Thessera.Core` README](../GaWeCodes.Thessera.Core/README.md#what-the-options-offer) for
the registration wiring.

### Projections and integration events

An `IProjectionHandler<TDomainEvent>` writes one domain event into a read model; an
`IIntegrationEventMapper<TDomainEvent>` turns one into the `[IntegrationEventTopic]`-tagged
`IIntegrationEvent`s other services should see. Both are discovered by assembly scanning and driven
by `GaWeCodes.Thessera.Core`. Delivery is at-least-once, so write projections idempotently using the
`Version` watermark on `DomainEventMetadata`. Where no per-aggregate watermark fits — a total across
aggregates, or a side effect such as sending a mail — deduplicate on `DomainEventMetadata.EventId`
instead, which stays the same across redeliveries. See
[`Examples/EventSourced`](../../Examples/EventSourced/README.md) for projections and
[`Examples/EventSourcedWithMessaging`](../../Examples/EventSourcedWithMessaging/README.md) for
integration events end to end.

**Personal data in a domain event is marked.** An event's payload is stored in the outbox, the
inbox and, if handling fails for good, in dead-letter storage, where erasing the aggregate cannot
reach it — and it is all a projection sees. Personal data the state or a read model needs therefore
travels in the event; mark it `[PersonalData]`, so that `GaWeCodes.Thessera.Gdpr` makes every copy
unreadable once its subject is erased. See the
[`GaWeCodes.Thessera.Domain` README](../GaWeCodes.Thessera.Domain/README.md#personal-data-in-a-domain-event-is-marked)
and [ADR 0040](../../docs/architecture/0040-a-domain-event-carries-the-personal-data-its-state-needs.md).

### Policies

An `IDomainEventPolicy<TDomainEvent>` reacts to a domain event by deciding which commands follow
from it — "whenever a patient is erased, erase their readings":

```csharp
public sealed class EraseReadingsOfErasedPatient : IDomainEventPolicy<PatientErased>
{
    public IEnumerable<ICommand> Decide(PatientErased domainEvent, DomainEventMetadata metadata) =>
        domainEvent.ReadingIds.Select(id => new EraseReading(id));
}
```

`Decide` only decides. The runtime sends each command through `ISender` in a scope and unit of
work of its own, after the original commit, so the aggregates involved become consistent
eventually rather than in one transaction. Only the event is persisted; the commands are decided
again whenever the message is retried. Each decided command carries an identity derived from the
event, the policy, the command's type and its position, and the store marks it processed in the
command's own transaction, so a retry skips the commands that already committed — and logs each
skip. The store has to keep those marks: Marten creates their table itself, an EF Core write
context maps it with `modelBuilder.MapThesseraProcessedCommands()` and creates it in a migration.
A command sent by any other path is not marked, so a command that can arrive twice still has to be
idempotent.

Because a command is recognised by its position, `Decide` has to decide the same commands, in the
same order, every time it sees the same event. Decide from the event and its metadata alone: no
injected service, no clock, no lookup. Analyzer rule `THSS0012` warns on a policy whose constructor
takes a dependency other than a logger. Prefer identifiers over personal data when deciding how many commands to send —
a field whose subject has been erased reads as its fallback on a later retry. See
[ADR 0044](../../docs/architecture/0044-a-retried-policy-skips-the-commands-that-already-committed.md).

### Reading another aggregate's value

A command changes one aggregate, but may need a value another one owns — the person's time zone to
decide which calendar day a measurement belongs to. Read it from a read model, through a narrow
interface of your own injected beside the one repository:

```csharp
public sealed class RecordMeasurementHandler(
    IRepository<MeasurementHistory, PersonId> histories,
    IPersonTimeZones timeZones) : ICommandHandler<RecordMeasurement>
{
    public async Task<Result> HandleAsync(RecordMeasurement command, CancellationToken cancellationToken)
    {
        var timeZone = await timeZones.FindAsync(command.Person, cancellationToken).ConfigureAwait(false);
        if (timeZone is null)
        {
            return Failure.NotFound("person.not_found", "No such person.");
        }

        var history = await histories.GetByIdAsync(command.Person, cancellationToken).ConfigureAwait(false);
        history?.Record(command.Value, command.MeasuredAt, timeZone);

        return Result.Success();
    }
}
```

The read model lags its source, so use this only for input that may be briefly stale, never to
enforce a rule across aggregates. The interface only reads, and its implementation reads without
tracking, so the command's commit cannot write what it loaded. A query through `ISender` is not an
alternative: it runs in the command's own scope, and the same sender would let a nested command
commit the outer one early. `THSS0010` in `GaWeCodes.Thessera.Analyzers` therefore fails the build
for a command handler that injects `ISender`, `IServiceProvider` or `IServiceScopeFactory`
([ADR 0034](../../docs/architecture/0034-an-analyzer-rule-refuses-a-command-handler-a-way-to-dispatch.md)).
[ADR 0033](../../docs/architecture/0033-a-command-handler-may-read-a-read-model-for-input.md) sets
out the limits and the alternatives — passing the value in the command, or copying it into the
aggregate through a policy.

### Pseudonyms

Where an identity has to be a key — an identity provider's issuer and subject, mapped to an
identifier of your own — key by an `IPseudonymizer` pseudonym rather than the identity, so the
identity never reaches the stores, the messages or the backups:

```csharp
var pseudonym = pseudonymizer.Compute("sign-in", command.Issuer, command.Subject);
var login = await logins.FindAsync(new LoginKey(pseudonym.Value), cancellationToken).ConfigureAwait(false);
```

The contract lives here so a handler does not depend on cryptography; `UseKeyedPseudonyms` in
[`GaWeCodes.Thessera.Gdpr`](../GaWeCodes.Thessera.Gdpr/README.md#keyed-pseudonyms) implements it and
explains the secret and its replacement.

### Erasing a data subject

`IDataSubjectEraser`, `IDataSubjectKeyCheck` and `DataSubjectErasedException` live in
`GaWeCodes.Thessera.Application.Privacy`, so a handler that forgets a person, or asks whether one was
forgotten, does not depend on cryptography; `UseGdpr` and `UseGdprReadOnly` in
[`GaWeCodes.Thessera.Gdpr`](../GaWeCodes.Thessera.Gdpr/README.md) implement them. A command that
writes personal data for an erased subject ends in a `NotFound` failure with the code
`DataSubjectErasedException.FailureCode`, `gdpr.data_subject_erased`.

## Two contracts worth reading before you depend on them

**`FailureCategory` is allowed to grow.** It has five members today — `Validation`, `BusinessRule`,
`NotFound`, `Conflict`, `Forbidden` — and new ones may be added in a **minor** version. That is a
deliberate trade: a closed enum would force a major version for every failure kind the family ever
learns. It means a `switch` over the category must carry a `_` arm, and that arm should map to a
generic server-side failure rather than throw. Code without one compiles today and breaks on an
upgrade that is otherwise not breaking.

**An integration-event topic is a published routing key.** `[IntegrationEventTopic]` requires the
form `<context>.<event>`, both segments lower-case kebab-case (`readings.reading-recorded`). The
first segment names the owning bounded context and is checked at publish time against the context
name the host registered — a service cannot publish under a foreign context. Consumers bind to
patterns such as `readings.*`, so the value is a contract with everyone who has ever subscribed,
and it is deliberately independent of the CLR type the attribute happens to sit on.

## What this package promises, and what the runtime adds

- Exactly one handler per command or query, and pipeline behaviour ordering: enforced by a startup
  check, only when the host is composed via `AddThessera` (`GaWeCodes.Thessera.Core`).
- The transaction that commits also writes the outbox: a property of the shipped `IUnitOfWork`
  implementations, which pair a persistence store with `GaWeCodes.Thessera.Wolverine`. A custom
  `IUnitOfWork` need not have an outbox at all.
- A unique-constraint violation or concurrency conflict arrives as `Failure.Conflict`: translated
  by the fault translators in `GaWeCodes.Thessera.Npgsql`, wired in by whichever store package you
  picked.
- Projections and policies each run on their own durable queue: a property of
  `GaWeCodes.Thessera.Wolverine`, not of `IProjectionHandler` or `IDomainEventPolicy` itself.
- An aggregate passed to `RemoveAsync` is deleted with the commit: a property of the shipped
  repositories in the two store packages.
- An integration-event topic's context segment is checked against the host's registered context:
  only once a messaging transport has called `UseTransport` (`GaWeCodes.Thessera.Core`).
- `IPseudonymizer` resolves only once `UseKeyedPseudonyms` (`GaWeCodes.Thessera.Gdpr`) is wired.
- `IDataSubjectEraser` and `IDataSubjectKeyCheck` resolve only once `UseGdpr` or `UseGdprReadOnly`
  (`GaWeCodes.Thessera.Gdpr`) is wired; turning `DataSubjectErasedException` into the
  `gdpr.data_subject_erased` failure is done by `ExceptionToResultBehavior`
  (`GaWeCodes.Thessera.Core`).

## Limits

- **`net10.0` only.** No multi-targeting.
- `Result<Failure>` is rejected at construction: a failure is never a success value, and both
  implicit conversions of `Result<TResult>` would apply to it. Use the non-generic `Result` for an
  operation with no return value.
- The family is **not trim-safe and not AOT-safe**. Handler discovery scans assemblies and the
  dispatcher builds generic types at run time. Publish without `PublishTrimmed` and without
  `PublishAot`.

## The family

Our packages. Exactly two of them are a choice you make; the rest follow from it.

- `GaWeCodes.Thessera.Domain` — aggregates, entities, domain events, typed keys, rules. BCL only.
- `GaWeCodes.Thessera.Application` — CQRS, persistence and integration-event contracts,
  `Result`/`Failure`. Contracts only, no runtime.
- `GaWeCodes.Thessera.Core` — composition root, dispatcher, projections, startup checks. No Wolverine.
- `GaWeCodes.Thessera.Wolverine` — the runtime that owns the outbox. Arrives with either store.
- `GaWeCodes.Thessera.Persistence.EfCore.Postgres` — **store choice 1**: aggregates as state in PostgreSQL.
- `GaWeCodes.Thessera.Persistence.Marten` — **store choice 2**: aggregates as an event stream in PostgreSQL.
- `GaWeCodes.Thessera.Persistence.EfCore` — the database-agnostic half of choice 1; write your own driver here.
- `GaWeCodes.Thessera.Npgsql` — PostgreSQL error translation and the rebuild gate, shared by both choices.
- `GaWeCodes.Thessera.Messaging.RabbitMq` — opt-in transport. Without one, no integration event leaves the service.
- `GaWeCodes.Thessera.Gdpr` — opt-in crypto-shredding of personal data in events and state columns.
- `GaWeCodes.Thessera.Gdpr.OpenBao` — the master key of `Gdpr` in OpenBao Transit, rotatable there.
- `GaWeCodes.Thessera.Testing` — convention checks and test helpers for all of the above.
- `GaWeCodes.Thessera.Analyzers` — the compile-time twin of those conventions, in every host.

## License

MIT. Source, issues and the full documentation: <https://github.com/GaWeCodes/Thessera>.
