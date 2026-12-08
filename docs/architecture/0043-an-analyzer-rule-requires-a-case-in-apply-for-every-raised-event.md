# 0043 — An analyzer rule requires a case in Apply for every raised event

- **Status:** Accepted
- **Date:** 2026-12-08

## Context

Every event an aggregate raises — a child entity's included — is folded by the root state's
`Apply`. `AggregateRoot.RaiseEvent` hands the event to `TState.Apply` and keeps what it returns; a
child entity raises through `IChildOwner<TChildKey, TChildState>`, which the root implements, so
its events reach the same `Apply`. That follows from the root being the only entry point into an
aggregate (Evans, *Domain-Driven Design*, 2003, ch. 6; Vernon, *Implementing Domain-Driven Design*,
2013, ch. 10).

`IDomainEvent` is an open interface, and C# has no closed union to switch over, so every `Apply`
ends in a catch-all `_ => this`; without one the compiler reports `CS8509`. The catch-all is also
what the `Apply` contract asks for: a state returns itself unchanged for an event it does not know.
Together they hide a mistake the compiler cannot see — an aggregate that raises an event its
`Apply` never folds. The event is stored and published, but the state ignores it, and nothing fails:
not the build, not the test that checks the raised event, not the command.

A state that ignores an event can be correct. The state holds only what the aggregate's decisions
need (Young, *CQRS Documents*, 2010), so an event that informs other parts of the system but changes
no decision rightly leaves the state as it was. A forgotten case and an intended no-op look
identical once the catch-all has matched them.

A functional decider names the same fold `evolve` and lets the compiler check that it handles every
event, because there the events form a closed union (Chassaing, *Functional Event Sourcing
Decider*, 2021). The set of events an aggregate raises is the closest C# equivalent of that union,
and it is visible at compile time.

## Decision

A new Roslyn analyzer rule, `THSS0011`, in `GaWeCodes.Thessera.Analyzers`, flags a call to
`RaiseEvent` on `AggregateRoot<TKey, TState>` or `Entity<TKey, TState>` whose event type has no case
in the `Apply` of the root aggregate state that folds it. Like every rule in this package it is
`Error` severity: the mistake is caught where it is made, not where it surfaces (Shore, "Fail
Fast", *IEEE Software*, 2004), and the easy way is the correct one (Abrams, "The Pit of Success",
2005).

An event that leaves the state unchanged on purpose is written as an explicit case, `X => this`.
The intent then stands where a reader of `Apply` looks for it, and the catch-all keeps meaning
"an event this aggregate never raises".

What counts as a case:

- **A type test on the `Apply` parameter** — a declaration, type or recursive pattern in a switch
  expression or switch statement, or an `is` test. A case for a base type or an interface covers
  every event deriving from or implementing it; a `when` guard still counts as a case.
- **Not a catch-all** — `_`, `var`, `object`, `IDomainEvent` and the `DomainEvent` base record match
  every event and therefore name none of them.

Which `Apply` is checked:

- **A root's event** is checked against the `Apply` of the root's `TState`, or of the nearest base
  type that overrides it.
- **A child entity's event** is checked against the `Apply` of every root that implements
  `IChildOwner<TChildKey, TChildState>` for the child's state, through any number of nested owners.
  The child state's own `Apply` is not required to handle it. `THSS0004` keeps a child entity's
  constructor `internal`, so its owners are in the same compilation.

The rule stays silent where it cannot tell:

- **An `Apply` it cannot read** — one that passes its parameter on, uses it other than as the
  subject of a type test, negates a type test, or is generated or declared outside the compilation.
- **An event whose static type is not concrete** — an `IDomainEvent` argument, or an abstract type.
- **A child entity without an owner in the compilation.**

There is no runtime twin. `RaiseEvent` cannot tell a forgotten case from an intended `X => this`:
both return the same instance.

## Consequences

- The Erasure and CryptoShredding examples raise erase and unlink events whose state is deleted with
  the aggregate. Their `Apply` now carries an explicit `X => this` case for each; no other example
  or package changed.
- The rule reports at the end of the compilation, because the raise and the `Apply` can sit in
  different files. The build always shows it; an IDE shows it only with full solution analysis
  enabled.
- A new rule of severity `Error` is a breaking change for a consumer whose aggregate raises an
  event its `Apply` has no case for; under [0025](0025-a-stable-release-promotes-the-public-surface.md)
  it ships in the 2.0 release, which is still a release candidate.
- The `Apply` contract stays as it is: a state still returns itself for an event it does not know.
  What changes is that every event the aggregate raises must be known.

## Alternatives considered

**A runtime check in `RaiseEvent`**, failing when `Apply` returns the same instance. Rejected: it
cannot tell an intended no-op from a forgotten case without a second way to declare intent, and it
fails the first time the path runs, possibly in production, while the mistake is visible at compile
time.

**An attribute on the event that declares it a no-op for the state.** Rejected: whether an event
changes a state is a property of that state, not of the event, and an event folded by several
states would need one answer per state. An explicit case keeps the answer in the `Apply` it
concerns.

**An `Apply` without a catch-all, checked by the compiler.** Not available: `IDomainEvent` is open,
so a switch over it is never exhaustive and the compiler requires the catch-all.

**`Warning` severity.** Rejected: every rule in this package is an error, and a warning that a
build tolerates is the silence this rule exists to end.
