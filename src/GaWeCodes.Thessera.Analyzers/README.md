# GaWeCodes.Thessera.Analyzers

A set of Roslyn analyzers, each the compile-time twin of a check the runtime otherwise performs only
when a host starts, or that `GaWeCodes.Thessera.Testing` otherwise performs only when a test runs.
It makes no store choice, brings no runtime dependency, and ships no code that runs in a deployed
host — the compiled analyzer runs inside the compiler process only. Reference it from **every**
host project, regardless of which store or broker it selects.

**Why not just the startup checks or `GaWeCodes.Thessera.Testing`?** Both exist and stay exactly as
they are — this package does not replace either. A startup check needs a running host to fail, and
a convention test needs someone to have written and be running one. This package moves those same
violations into the build itself, so a misconfigured aggregate, event or state is a red
squiggle in the editor and a failed `dotnet build`, not a message the first affected host prints at
boot or a test a project happened to include.

## When you need this package

- You want a missing `[AggregateName]`, a missing `[EventName]`, an aggregate whose parameterless
  constructor is absent or not private, a child entity with a constructor that is not internal, an
  aggregate- or entity-state that names the wrong type as itself, a command handler that
  dispatches to more than one aggregate type, a command handler that injects a store's raw
  session directly instead of `IRepository<,>`, an aggregate or child entity that raises a
  retired domain event, a command handler that can dispatch another command or query from
  inside its own, or a raised domain event the aggregate state's `Apply` has no case for caught
  while you are writing the type — not the first time a repository,
  the event-catalogue build, or the first applied event touches it.
- You maintain more than one host or more than one team writes aggregates, and want the same
  rules enforced identically everywhere without relying on everyone remembering to write (and run)
  the equivalent `GaWeCodes.Thessera.Testing` check.

## When you don't

- Nothing here belongs in a library that only defines contracts and never derives from
  `AggregateRoot<TKey, TState>`, `EventSourcedAggregateRoot<TKey, TState>`, `Entity<TKey, TState>`,
  `AggregateState<TSelf, TKey>`, `EntityState<TSelf, TKey>` or `IDomainEvent` — every rule is a
  no-op on a compilation that never references `GaWeCodes.Thessera.Domain` at all, so referencing
  this package there costs nothing, but it also adds nothing.

## Install

```bash
dotnet add package GaWeCodes.Thessera.Analyzers
```

```xml
<PackageReference Include="GaWeCodes.Thessera.Analyzers" PrivateAssets="all" />
```

`PrivateAssets="all"` keeps the analyzer from being offered transitively to whatever references your
project — it is a development-time tool, not a runtime dependency, and every consuming project should
add its own reference rather than inherit one. The package carries no `lib/` assembly: nothing is
added to your build output, and nothing needs a version bump when the rest of the family does.

## The rules

| Diagnostic | Flags |
| --- | --- |
| `THSS0001` | A non-abstract type deriving from `AggregateRoot<TKey, TState>` (directly, or through `EventSourcedAggregateRoot<TKey, TState>`) that does not carry `[AggregateName]` directly. |
| `THSS0002` | A non-abstract type implementing `IDomainEvent` that does not carry `[EventName]` directly. |
| `THSS0003` | A non-abstract type deriving from `AggregateRoot<TKey, TState>` that has no parameterless constructor, or whose parameterless constructor is not `private`. |
| `THSS0004` | A non-abstract type deriving from `Entity<TKey, TState>` that has any constructor that is not `internal` — `public`, `protected`, `private` or the implicit default constructor alike. |
| `THSS0005` | A non-abstract type deriving from `AggregateState<TSelf, TKey>` whose first type argument does not name the deriving type itself. |
| `THSS0006` | A non-abstract type deriving from `EntityState<TSelf, TKey>` whose first type argument does not name the deriving type itself. |
| `THSS0007` | A command handler whose constructor injects `IRepository<TAggregate, TKey>` for more than one distinct aggregate type. |
| `THSS0008` | A command handler whose constructor injects an EF Core `DbContext`-derived type or a Marten `IDocumentSession` directly, instead of only `IRepository<TAggregate, TKey>`. |
| `THSS0009` | A call to `RaiseEvent` on `AggregateRoot<TKey, TState>` or `Entity<TKey, TState>` whose argument implements `IRetiredDomainEvent<TSuccessor>` — the compile-time twin of the exception `RaiseEvent` throws. |
| `THSS0010` | A command handler whose constructor injects `ISender`, `IServiceProvider` or `IServiceScopeFactory` — any of which can dispatch another command or query from inside the command and commit its unit of work early. |
| `THSS0011` | A call to `RaiseEvent` on `AggregateRoot<TKey, TState>` or `Entity<TKey, TState>` whose event type has no case in the `Apply` of the root aggregate state that folds it — for a child entity, the state of every root that owns it. A catch-all (`_`, `object`, `IDomainEvent`) is no case; an event that leaves the state unchanged on purpose gets an explicit `X => this` case. Reported at the end of the compilation, so an IDE shows it only with full solution analysis. |
| `THSS0012` | A non-abstract type implementing `IDomainEventPolicy<TDomainEvent>` whose constructor takes a parameter other than an `ILogger` or `ILogger<T>`. A retried policy skips the commands that already committed by their position among those `Decide` returns, so `Decide` has to decide from the event and its metadata alone; a dependency is the usual way an answer that changes between two attempts gets in, and a logger is exempt because writing to it cannot change that answer. |

Every rule is enabled by default and of `Error` severity, apart from `THSS0012` — a build with one of
these violations does not merely warn, it fails, the same way a build with a missing `using` fails.
`THSS0012` is a `Warning`, because a dependency that cannot change, such as configuration, is
legitimate and no compiler can tell it apart from one that can; suppress it on such a policy with a
justification. All rules read their types
directly off the compilation being built, by metadata name and owning assembly
(`Compilation.GetTypesByMetadataName`, keeping only the type from `GaWeCodes.Thessera.Domain`,
`GaWeCodes.Thessera.Application`, EF Core or Marten), never by referencing
`GaWeCodes.Thessera.Domain` (or, for THSS0007/THSS0008, EF Core or Marten) from this package's own
code. A same-named type in another assembly is therefore ignored; a compilation that does not
reference the relevant type at all resolves nothing and the rule silently reports zero diagnostics
for it. `THSS0010` resolves the command-handler contracts the same way, and recognises the three
injected types by their full name — `ISender`, `System.IServiceProvider` and
`Microsoft.Extensions.DependencyInjection.IServiceScopeFactory`. `THSS0012` resolves `ILogger` from
`Microsoft.Extensions.Logging.Abstractions` the same way, so a same-named logger elsewhere is no
exemption.

Read the reasoning behind each rule in
[ADR 0014](../../docs/architecture/0014-a-compile-time-analyzer-catches-four-startup-checks.md),
[ADR 0015](../../docs/architecture/0015-two-more-analyzer-rules-catch-self-binding.md),
[ADR 0016](../../docs/architecture/0016-one-store-per-aggregate-not-per-host.md),
[ADR 0018](../../docs/architecture/0018-analyzer-catches-unit-of-work-bypass.md),
[ADR 0022](../../docs/architecture/0022-retired-domain-events-are-upcast-when-read.md),
[ADR 0034](../../docs/architecture/0034-an-analyzer-rule-refuses-a-command-handler-a-way-to-dispatch.md),
[ADR 0043](../../docs/architecture/0043-an-analyzer-rule-requires-a-case-in-apply-for-every-raised-event.md) and
[ADR 0044](../../docs/architecture/0044-a-retried-policy-skips-the-commands-that-already-committed.md).

## What this deliberately does not check

- **Persistence-strategy matches its store**, and **a handler that is registered but has no
  aggregate to dispatch to** — both are `HandlerRegistrationCheck`/`AggregatePersistenceMatchCheck`
  concerns that depend on the DI container actually being assembled; there is nothing for a syntax-
  or symbol-level analyzer to look at before that happens.

That remains exactly what it is today: a startup check, not a build error. Extending this package
to it is a decision for a later ADR, not an accident of scope creep in this one.

## Getting started

```csharp
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Naming;

// THSS0001: missing [AggregateName].
public sealed class Reading : AggregateRoot<ReadingId, ReadingState>
{
    private Reading(ReadingState state) : base(state) { }
}

// Compiles cleanly.
[AggregateName("reading")]
public sealed class Reading : AggregateRoot<ReadingId, ReadingState>
{
    private Reading(ReadingState state) : base(state) { }
}
```

```csharp
// THSS0005: ReadingState names Reading2State as its own TSelf.
public sealed record ReadingState(ReadingId Id) : AggregateState<Reading2State, ReadingId>
{
    public override Reading2State Apply(IDomainEvent domainEvent) => new(Id);
}

// Compiles cleanly.
public sealed record ReadingState(ReadingId Id) : AggregateState<ReadingState, ReadingId>
{
    public override ReadingState Apply(IDomainEvent domainEvent) => this;
}
```

```csharp
// THSS0008: bypasses IUnitOfWork by injecting the DbContext directly.
public sealed class RenameReadingHandler(ReadingsDbContext context) : ICommandHandler<RenameReading>
{
    public async Task<Result> HandleAsync(RenameReading command, CancellationToken cancellationToken)
    {
        // ... mutate the aggregate through `context` and call SaveChangesAsync directly.
    }
}

// Compiles cleanly: the aggregate's state and its domain events commit together.
public sealed class RenameReadingHandler(IRepository<Reading, ReadingId> readings) : ICommandHandler<RenameReading>
{
    public async Task<Result> HandleAsync(RenameReading command, CancellationToken cancellationToken)
    {
        var reading = await readings.GetByIdAsync(command.ReadingId, cancellationToken);
        reading!.Rename(command.NewName);
        // No explicit save: IUnitOfWork commits the tracked change, and its domain events, together.
        return Result.Success();
    }
}
```

```csharp
// THSS0009: ReadingRecorded is retired; its stored occurrences are read as ReadingRecordedV2.
public void Record(decimal value) => RaiseEvent(new ReadingRecorded(Id, value));

// Compiles cleanly.
public void Record(decimal value) => RaiseEvent(new ReadingRecordedV2(Id, value, Unit: "mmol/L"));
```

```csharp
// THSS0011: Reading raises ReadingErased, but ReadingState.Apply has no case for it.
public override ReadingState Apply(IDomainEvent domainEvent) => domainEvent switch
{
    ReadingRecorded recorded => this with { Value = recorded.Value },
    _ => this,
};

// Compiles cleanly: the no-op is intended, and says so.
public override ReadingState Apply(IDomainEvent domainEvent) => domainEvent switch
{
    ReadingRecorded recorded => this with { Value = recorded.Value },
    ReadingErased => this,
    _ => this,
};
```

```csharp
// THSS0010: the nested command commits this command's unit of work early.
public sealed class RecordReadingHandler(IRepository<Reading, ReadingId> readings, ISender sender)
    : ICommandHandler<RecordReading>
{
    public async Task<Result> HandleAsync(RecordReading command, CancellationToken cancellationToken)
    {
        // ... record the reading, then send UpdateDailyAverage through `sender`.
    }
}

// Compiles cleanly: a policy reacts to ReadingRecorded and sends UpdateDailyAverage in a scope of its own.
public sealed class RecordReadingHandler(IRepository<Reading, ReadingId> readings)
    : ICommandHandler<RecordReading>
{
    public async Task<Result> HandleAsync(RecordReading command, CancellationToken cancellationToken)
    {
        var reading = await readings.GetByIdAsync(command.ReadingId, cancellationToken);
        reading!.Record(command.Value);
        return Result.Success();
    }
}
```

```csharp
// THSS0012: what Decide returns depends on the clock, so a retry may decide other commands.
public sealed class RemindOfMissingReading(TimeProvider time) : IDomainEventPolicy<ReadingSkipped>
{
    public IEnumerable<ICommand> Decide(ReadingSkipped domainEvent, DomainEventMetadata metadata) =>
        time.GetUtcNow().Hour < 22 ? [new RemindPatient(domainEvent.PatientId)] : [];
}

// Compiles cleanly: the decision rests on the event and its metadata alone.
public sealed class RemindOfMissingReading : IDomainEventPolicy<ReadingSkipped>
{
    public IEnumerable<ICommand> Decide(ReadingSkipped domainEvent, DomainEventMetadata metadata) =>
        metadata.OccurredAt.Hour < 22 ? [new RemindPatient(domainEvent.PatientId)] : [];
}
```

## Limits

- **`netstandard2.0` only**, because a Roslyn analyzer runs inside whatever compiler loaded it, not
  inside your project's own target framework. This is the one package in the family not built on
  `net10.0`.
- A deliberately scoped rule set. See "What this deliberately does not check" above for what stays a
  startup check on purpose.
- **No symbols, no `lib/` assembly.** The compiled analyzer is packed under `analyzers/dotnet/cs`
  instead, so it is never offered to a consumer as an ordinary reference assembly — an analyzer is a
  build-time tool, not something to debug into at runtime.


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
