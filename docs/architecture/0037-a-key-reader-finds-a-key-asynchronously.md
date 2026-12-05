# 0037 — A key reader finds a key asynchronously, by default through its synchronous lookup

- **Status:** Accepted
- **Date:** 2026-12-05

## Context

`IDataSubjectKeyReader.FindKey` is synchronous, because its first caller is JSON serialization, and
System.Text.Json converters cannot await. [0036](0036-a-mapping-left-behind-by-an-erasure-is-repaired-on-read-and-swept.md)
added a second caller, `IDataSubjectKeyCheck.HasKeyAsync`, that runs in a command handler — on a
sign-in, on the request path. Built on `FindKey`, it returned an already completed task after a
blocking database round trip: asynchronous by name only, holding a thread-pool thread for the
round trip and ignoring its cancellation token once the query had started.

The .NET guidance is to not wrap synchronous I/O in an asynchronous signature (Toub, "Should I
expose asynchronous wrappers for synchronous methods?"), and to keep data access on the request
path asynchronous throughout (ASP.NET Core performance best practices). The base class library
solved the same tension for `Stream.ReadAsync` and `DbCommand.ExecuteScalarAsync`: an asynchronous
member whose default calls the synchronous one, overridden by implementations that do real I/O.

## Decision

`IDataSubjectKeyReader` gains `ValueTask<byte[]?> FindKeyAsync(string subjectId, CancellationToken
cancellationToken)`, a default interface member that checks the token and calls `FindKey`.

- **The PostgreSQL key store implements it** with an asynchronous query that passes the token on.
- **`IDataSubjectKeyCheck` uses only `FindKeyAsync`.** It stays uncached, as 0036 requires.
- **Serialization keeps `FindKey`.** It is the only lookup a converter can make.
- **`ValueTask`**, because the default and a synchronous implementation complete at once and should
  not allocate a task.

## Consequences

- A sign-in that checks a key no longer blocks a thread, and its cancellation reaches the query.
- A key reader written before this change keeps compiling and behaves as before: it inherits the
  default, which blocks as `FindKey` does. A reader backed by a KMS or an HSM can implement
  `FindKeyAsync` to stop blocking.
- A key reader now answers the same question twice; an implementation has to keep both in
  agreement.

## Alternatives considered

**Leaving it synchronous and documenting it.** Cheap, and harmless at a sign-in's volume, but the
signature keeps promising what it does not do, and the cost lands on every consumer that calls the
check on a busy path.

**Recognizing the PostgreSQL store inside the check.** Keeps the public surface unchanged, but a
custom key reader could never answer asynchronously, and the check would depend on a concrete type
behind an interface.

**Making `FindKey` asynchronous.** Serialization cannot await it; it would have to block on the
task instead, which is worse than blocking on the query.

**A separate asynchronous interface.** Every key reader would have to implement and register two
types for one question, and a reader that implements only one would leave the check without an
answer.
