# GaWeCodes.Thessera.Domain

Tactical DDD building blocks — aggregates, entities, domain events, typed identifiers and business
rules — written so that the *same* domain code can later be stored as state (EF Core) or as an event
stream (Marten). This package is the base of the Thessera family and makes no store choice: it
declares no package reference at all and depends on nothing but the BCL.

**Why not just Wolverine?** Wolverine is an excellent message engine, and Thessera runs on it further
up. What Wolverine does not give you is an aggregate, business rules, typed identifiers, domain
events with stable persisted names, or a switch between state store and event store. That is what
this family adds — and this package is the layer where none of that has met a framework yet.

## When you need this package

- You are writing a domain model and want aggregate, entity, domain-event, typed-key and rule
  primitives without inheriting a framework.
- You want the option, later, to persist that model as state or as an event stream without
  rewriting it.
- You want a domain project whose dependency graph contains no EF Core, no Marten, no Wolverine and
  no Npgsql — and stays that way, provably.

## When you don't

- You only need messaging, an outbox or a mediator. Use [Wolverine](https://wolverinefx.net)
  directly; this package has nothing to add there.
- You are writing an application or infrastructure layer. Those reference
  `GaWeCodes.Thessera.Application` and `GaWeCodes.Thessera.Core`, which bring this package with them.

## Install

```bash
dotnet add package GaWeCodes.Thessera.Domain
```

Requires .NET 10 (`net10.0`). No other dependency.

## Getting started

An aggregate is a pair: a `record` holding the state and a class holding the behaviour. The state
folds events; the aggregate raises them.

```csharp
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Entities;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Rules;

public readonly record struct ReadingId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;

    public static ReadingId New() => new(Guid.NewGuid());
}

[EventName("reading-recorded-v1")]
public sealed record ReadingRecorded(ReadingId ReadingId, int Value) : DomainEvent;

public sealed record ReadingValueMustBePositive(int Value) : IDomainValidationRule
{
    public string Code => "reading.value.not-positive";

    public string? Target => nameof(Value);

    public string Message => "A reading must carry a positive value.";

    public bool IsInvalid() => Value <= 0;
}

public sealed record ReadingState(ReadingId Id, int Value) : AggregateState<ReadingState, ReadingId>
{
    public static ReadingState Empty => new(default, 0);

    public override ReadingState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        ReadingRecorded recorded => this with { Id = recorded.ReadingId, Value = recorded.Value },
        _ => this,
    };
}

[AggregateName("reading")]
public sealed class Reading : AggregateRoot<ReadingId, ReadingState>
{
    private Reading() : base(ReadingState.Empty)
    {
    }

    public int Value => State.Value;

    public static Reading Record(ReadingId id, int value)
    {
        RuleChecker.CheckValidationRule(new ReadingValueMustBePositive(value));

        var reading = new Reading();
        reading.RaiseEvent(new ReadingRecorded(id, value));
        return reading;
    }
}
```

`Reading.Record(...)` returns an aggregate whose `Version` is 1 and whose `DomainEvents` holds the
one event that produced it. Nothing has been stored — that is the job of a store package, and the
code above does not change when you pick one.

The rules that make this work, and where each of them is caught:

- The parameterless constructor exists and is **private**. A repository reconstitutes through it; a
  caller must go through the factory method. That it exists is checked while the host is composed,
  once a store is selected. That it exists and is private is caught at build time by `THSS0003`
  and by the convention test below ([ADR 0020](../../docs/architecture/0020-aggregate-parameterless-constructor-must-be-private.md)).
- `Apply` returns the state that follows the event and returns `this` unchanged for events it does
  not know. Returning `null` is rejected the moment an event is applied, not at startup.
- The applied event must set a non-empty identity. An aggregate without one cannot be addressed;
  this is checked when the event is applied, too.
- Child entities derive from `Entity<TKey, TState>`, keep an **internal** constructor and raise
  through their root via `IChildOwner<TKey, TState>` — a child hull built without its root would
  have nothing to raise into. Nothing in the runtime checks this one; `THSS0004` flags any child
  constructor that is not internal at build time, and the convention test below checks the same.

`GaWeCodes.Thessera.Analyzers` catches the two constructor rules — and the presence of
`[AggregateName]` and `[EventName]` — while you write the type. `GaWeCodes.Thessera.Testing`
checks the same in a single test, before any host starts, for a project that does not reference
the analyzers.

### Which base class

`AggregateRoot<TKey, TState>` is the state-stored form. `EventSourcedAggregateRoot<TKey, TState>`
adds replay from history and nothing else — same state record, same `Apply`, same rules.

The choice is worth making deliberately, because it decides how portable the model is:

- An `EventSourcedAggregateRoot` runs on **both** store choices. On the event store it keeps its
  stream; on the state store it keeps state and version, once that host states the intent with
  `WithoutEventHistory()`. The repo proves this with one aggregate driven through both stores and
  compared.
- A plain `AggregateRoot` runs on the **state** store only. An event store has to replay history to
  reconstitute it, and this base class cannot.

## The names in the attributes are a contract

`[AggregateName]` and `[EventName]` are validated against `NameSegment`: lower-case ASCII letters,
digits and single, non-leading, non-trailing hyphens — `widget-created-v1`, not `WidgetCreated`.

That character set is deliberately narrow because these names leave the process. An aggregate name
prefixes every stream key, an event name is written into every persisted event row, and both
travel on the domain-event envelope. A published integration-event topic is built from the same
segment grammar, so the set also has to survive as a routing key. Renaming an attribute value
orphans everything already stored under the old one; renaming the C# type does not, which is the
entire point of writing the name down.

## Changing an event that has already been stored

A stored event is read back into whatever its type looks like *today* — on every replay of an
event-sourced stream, and on both stores for every envelope still waiting in the outbox, a queue or
dead-letter storage. So:

- **Adding a property** is the one change made in place. Old events read it as its default, so make
  it nullable, or give it a default the domain reads as "not recorded".
- **Anything else** — removing, renaming or retyping a property, or changing what it means — is a
  new event: a new type named with the next version, `reading-recorded-v2`. Keep the retired type
  and its `[EventName]` unchanged, and let it declare how it becomes its successor:

```csharp
[EventName("reading-recorded-v1")]
public sealed record ReadingRecorded(ReadingId ReadingId, decimal Value)
    : DomainEvent, IRetiredDomainEvent<ReadingRecordedV2>
{
    public ReadingRecordedV2 Upcast() => new(ReadingId, Value, Unit: "mmol/L");
}
```

Every stored occurrence is then read as `ReadingRecordedV2` — on replay, on rebuild and on every
envelope, on both stores — so `Apply`, projection handlers and integration-event mappers handle the
successor only. A chain `v1 → v2 → v3` is followed to its end. A retired event cannot be raised:
`RaiseEvent` throws, and `THSS0009` in `GaWeCodes.Thessera.Analyzers` makes it a build error.

A renamed property does not fail; the stored value is dropped and the new one reads as its default.
`PersistedSchema` in `GaWeCodes.Thessera.Testing` shows every such change as a diff, and a declared
upcast as an added `=> reading-recorded-v2` line. See
[ADR 0021](../../docs/architecture/0021-a-stored-domain-event-changes-only-by-addition.md) and
[ADR 0022](../../docs/architecture/0022-retired-domain-events-are-upcast-when-read.md).

## Personal data in a domain event is marked

An event outlives the aggregate that raised it: its payload is copied into the outbox, the inbox
and, when handling fails for good, into dead-letter storage, and removing the aggregate does not
reach those copies. Yet an aggregate's state changes only by applying its events, so whatever
personal data the state holds — a name, a birth date, a measurement — travels in the event that puts
it there. Mark such a property `[PersonalData]` and wire `GaWeCodes.Thessera.Gdpr`: every copy then
becomes unreadable once its subject is erased. Without that package the copies stay readable until
dead-letter retention runs out, and in backups for their lifetime. A large binary stays outside,
with only its reference in the event — see the
[`GaWeCodes.Thessera.Gdpr` README](../GaWeCodes.Thessera.Gdpr/README.md).

An event that changes nothing personal names the person by their key and carries nothing more. So
does the event an aggregate raises before it is removed — `PatientErased(PatientId)`, not the
patient's details. Removing an aggregate requires that event: it is what projections and policies
react to — see
[ADR 0027](../../docs/architecture/0027-an-aggregate-is-removed-through-its-repository.md) and
[ADR 0040](../../docs/architecture/0040-a-domain-event-carries-the-personal-data-its-state-needs.md).

## What this package promises, and what the runtime adds

- Domain events reaching an outbox in the same transaction as the aggregate's state: a property of
  the shipped `IUnitOfWork` implementations, which pair a persistence store with
  `GaWeCodes.Thessera.Wolverine`. A custom `IUnitOfWork` need not have an outbox at all.
- `BusinessRuleViolationException` and `DomainValidationException` being caught and turned into a
  failed result: done by `ExceptionToResultBehavior`, registered only when the host is composed via
  `AddThessera` (`GaWeCodes.Thessera.Core`).
- An `AggregateState<TSelf, TKey>` bound to the wrong `TSelf`, or an aggregate's event-sourced style
  mismatching the selected store, being caught at startup instead of on first use: startup checks
  registered the same way.
- A typed key's value being restricted to `Guid`, `string`, `int` or `long`, and an empty or
  separator-containing key being refused before it becomes a stream key: enforced by
  `EntityKeyFormatter` in `GaWeCodes.Thessera.Core`, called by whichever store package you picked.
- A type missing `[AggregateName]` or `[EventName]` being refused rather than silently named after
  its CLR type: enforced the same way, when `EntityKeyFormatter` or `DomainEventTypeRegistry`
  (`GaWeCodes.Thessera.Core`) first reads the attribute — or earlier, by the convention test in
  `GaWeCodes.Thessera.Testing`.

## Limits

- **`net10.0` only.** No multi-targeting.
- **This package uses no reflection**, but the family as a whole is **not trim-safe and not
  AOT-safe**: the runtime packages discover your handlers and domain events by scanning assemblies
  and build generic types at run time. Publish without `PublishTrimmed` and without `PublishAot`.
  The affected members carry `[RequiresUnreferencedCode]` / `[RequiresDynamicCode]` and say so.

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
