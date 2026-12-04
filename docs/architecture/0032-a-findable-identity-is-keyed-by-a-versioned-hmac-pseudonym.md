# 0032 — An identity that must stay findable is keyed by a versioned HMAC pseudonym

- **Status:** Accepted
- **Date:** 2026-12-04

## Context

A consumer that maps an identity-provider identity — issuer and subject — to an identifier of its
own needs a key that is unique per identity, so that two concurrent first sign-ins never create
two subjects. `IRepository` loads by key only, so the identity itself becomes the key of an
aggregate or of a read-model row.

Used as it is, the identity then sits in plaintext in the state store, in every event that names
the aggregate, in the message storage and in every backup. Crypto-shredding
([0031](0031-personal-data-in-events-is-crypto-shredded.md)) cannot help: an encrypted value is
useless as a key, because the same input does not encrypt to the same value again, so nothing can
be loaded by it. What is needed is a value that is deterministic like a hash but cannot be
computed, nor traced back, without a secret (issue #38). VitalSync already keys its authenticated
identities this way by hand, with an HMAC of issuer and subject.

A key derived from a secret is a persisted format, and secrets get replaced. Whatever is decided
has to say what a pseudonym looks like on disk and what happens to the stored ones when the secret
changes.

## Decision

Thessera computes keyed pseudonyms: an HMAC-SHA256 of the identity under a secret the consumer
supplies. The contract, `IPseudonymizer` and `Pseudonym`, lives in `GaWeCodes.Thessera.Application`
under `Privacy`; the implementation and its wiring, `UseKeyedPseudonyms`, live in
`GaWeCodes.Thessera.Gdpr`.

- **What is hashed.** A mandatory purpose, then the parts of the identity, each written as a
  four-byte big-endian length followed by its UTF-8 bytes. The length prefix keeps the parts
  apart, so `("ab", "c")` and `("a", "bc")` differ. The purpose keeps pseudonyms of one identity
  for different uses unlinkable, so a table leaked from one use cannot be joined with another. A
  string that is not valid UTF-16 is refused rather than silently replaced.
- **The persisted format.** `Pseudonym.Value` is `<version>:<hash>`: the decimal version of the
  secret, a colon and the Base64url hash without padding. It changes only by addition, the same
  discipline as [0021](0021-a-stored-domain-event-changes-only-by-addition.md). The version names
  the secret *and* the algorithm, so a future algorithm is a new version, not a new format.
  `Pseudonym.Parse` reads back only the canonical form.
- **Versioned secrets.** `UseKeyedPseudonyms` takes the current version and every secret by
  version. `Compute` always uses the current one; `ComputeUnderEverySecret` returns the pseudonym
  under each secret, the current one first, then the others from the highest version down. A
  secret is at least 32 random bytes, Base64-encoded; no two versions share one; the host does not
  start with an invalid set. A secret *newer* than the current one is allowed, so a rolling
  deployment can stage the next secret on every instance before any instance writes with it.
- **Re-keying is the consumer's.** The package never rewrites anything. A consumer that changes the
  current version looks up by `ComputeUnderEverySecret` on a miss under the current secret and, on a
  hit under an older one, moves the entry in one command: it removes the old key through
  `RemoveAsync` ([0027](0027-an-aggregate-is-removed-through-its-repository.md)) and adds the new
  one, in the same unit of work. `Pseudonym.SecretVersion` tells it which entries are due. How long
  the older secrets stay configured is the consumer's decision.
- **No normalization.** The parts are hashed exactly as given. Whether a subject is case-sensitive
  or needs a Unicode normal form is a property of the identity provider — an OpenID Connect `sub`
  is case-sensitive — and only the consumer knows it.
- **No typed key.** `Pseudonym` is a value with a canonical string form. A consumer wraps
  `Value` into its own strongly typed key, as it does with any other identifier.
- **The secret stands alone.** It is not the master key of 0031 and is not derived from it: the
  two are replaced, leaked and backed up independently. Wiring pseudonyms needs neither a key
  store nor messaging, and it combines with `UseGdpr` and `UseGdprReadOnly`.

## Consequences

- A pseudonym is still personal data (Art. 4(5) GDPR): whoever holds the secret can recompute it
  from a known identity. It is erased with what it identifies, through `RemoveAsync`; the package
  does not change that.
- Losing every copy of a secret loses every mapping keyed under it: no identity can be found
  again. The secret is backed up like the master key — apart from the data, and never left out.
- A leaked secret lets anyone holding the data test guessed identities against it. Replacing a
  secret is the answer to a leak; routine rotation buys little and costs a re-keying, so the
  package does not encourage it.
- Every configured secret costs one HMAC per lookup that misses under the current one. Retiring an
  old secret is what bounds that cost.
- While instances disagree on the current version, two concurrent first sign-ins of one identity
  can create two entries, one under each version, and the unique key does not catch it. Switching
  the current version is therefore a short, deliberate step after the new secret is staged
  everywhere, not a side effect of a deployment.
- A pseudonym is a persisted format; an old `Value` stays readable by every later version.
- Application owns a contract its own package does not implement. That keeps a handler that
  computes pseudonyms independent of cryptography and of the Gdpr package, at the cost of one more
  seam that is resolved only when `UseKeyedPseudonyms` is wired.

## Alternatives considered

**Extending 0031.** The issue left this open. Records here are append-only, and a pseudonym is not
crypto-shredding: it is a different mechanism with a different persisted format and a different
answer to erasure. It gets a record of its own.

**Everything in the Gdpr package.** Simpler to find, but a command handler that only needs to
compute a key would depend on the package that also brings the key store, Npgsql and Wolverine
integration. The contract sits where handlers already depend.

**A package of its own.** One more package to version and document for one interface and one
value; not worth it while the implementation is small and naturally belongs with the other privacy
mechanics.

**A plain hash, such as SHA-256.** Deterministic, but anyone can hash a guessed identity and find
it. A keyed hash is the point of the decision.

**No version in the format.** Smaller, but a new secret then turns every stored pseudonym into an
unknown one, and nothing on disk says which secret produced what. Adding the version later would
have changed a persisted format.

**Rejecting a version newer than the current one.** Looked safer, but makes a rolling deployment
impossible: an instance still on the old current version could not find what an upgraded instance
already wrote.

**The package re-keys by itself.** It would have to know every place a pseudonym is stored and
rewrite keys under the consumer's transactions. Re-keying stays a command of the consumer, built
from `RemoveAsync` and an add.

**Normalizing in the package.** Lowercasing or Unicode normalization would merge identities that
the identity provider keeps apart. Left to the consumer, who knows its provider.

**A typed `IEntityKey`.** Would force one key shape on every consumer and tie `Application` to a
domain type for a value most consumers wrap anyway.
