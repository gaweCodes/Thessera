# 0034 — An analyzer rule refuses a command handler a way to dispatch

- **Status:** Accepted
- **Date:** 2026-12-04

## Context

[0033](0033-a-command-handler-may-read-a-read-model-for-input.md) lets a command handler read a value
another aggregate owns through a narrow read-only interface, and rejects sending a query through
`ISender` instead. It left open whether that rejection is a recommendation or a rule.

The reason it was rejected is the reason it matters. `ISender` resolves from the command's own scope.
A command sent from inside a handler runs its own `UnitOfWorkBehavior` there, and that behaviour
commits the scope's `IUnitOfWork` — the one the outer command shares. The outer command's changes
become durable before its handler returns, outside the transaction the outer command's pipeline
controls; if the outer handler then fails, its changes are already written. That is the unit-of-work
bypass [0018](0018-analyzer-catches-unit-of-work-bypass.md) closed for the raw session, reopened
through the dispatcher. A query sent the same way commits nothing, but runs a second pipeline on the
same `DbContext` or `IDocumentSession` and hides what the handler reads behind a dependency that
says only that it may send anything.

`ISender` is not the only way in. `IServiceProvider` resolves the same `ISender`, and
`IServiceScopeFactory` opens a scope of its own, where a sent command commits a second transaction
inside one command — again outside the outer command's control. A rule that refused `ISender` alone
would be satisfied by injecting either of the two and resolving it there.

All three are visible in a handler's constructor, which is where `THSS0007` and `THSS0008` already
look.

## Decision

A new Roslyn analyzer rule, `THSS0010`, in `GaWeCodes.Thessera.Analyzers`, flags a command handler (a
type implementing `ICommandHandler<>`/`ICommandHandler<,>`) whose constructor injects a parameter that
is or implements `GaWeCodes.Thessera.Application.Cqrs.ISender`, `System.IServiceProvider` or
`Microsoft.Extensions.DependencyInjection.IServiceScopeFactory`. Like `THSS0008`, it flags the
dependency itself, unconditionally, regardless of what the handler does with it, and like every rule
in this package it is `Error` severity.

The three types are matched by their metadata name, without a reference from the analyzer package
to the assemblies that declare them.

What a handler does instead:

- **A value another aggregate owns** is read through a narrow read-only interface, as 0033 describes.
- **A change to another aggregate** follows from a domain event, through a policy
  ([0028](0028-domain-event-policies-turn-an-event-into-commands.md)), which runs every command in a
  scope of its own.

Query handlers are out of scope. They have no unit of work to commit, and the rule protects the
command's single transaction, not read/write separation.

## Consequences

- No command handler in this repository's packages or examples injects any of the three types, so
  adding the rule reports no new diagnostic there.
- The guidance in 0033 is now a build error: a handler cannot reach another command or query from
  inside its own, through the dispatcher or around it.
- A new rule of severity `Error` is a breaking change for a consumer whose command handler injects one
  of the three; under [0025](0025-a-stable-release-promotes-the-public-surface.md) it can only ship in
  a release whose number says so.
- A handler that needs a factory for something else — an `HttpClient`, an options snapshot — injects
  that factory, not the container. The rule makes the service-locator form unavailable in command
  handlers, which the family has never documented as a pattern.

## Alternatives considered

**Refuse `ISender` only.** Rejected: `IServiceProvider` and `IServiceScopeFactory` reach the same
sender, or a second transaction, with one extra line, and a rule that a single line defeats protects
nothing.

**Let the dispatcher refuse a nested command at runtime**, for example by marking the scope while a
command runs. Rejected as the only guard: it fails the first time the path runs, possibly in
production, while the dependency is already visible at compile time. It is not ruled out as a second
line of defence; it is a decision of its own.

**Refuse `ISender` in query handlers too.** Rejected for this record: a query sent from a query
handler commits nothing, so it does not touch the guarantee this rule protects. Whether queries may
compose is a question of read-side design, not of the command's transaction.
