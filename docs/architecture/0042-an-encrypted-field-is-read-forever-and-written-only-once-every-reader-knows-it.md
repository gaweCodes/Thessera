# 0042 — An encrypted field's format is read forever, and written only once every reader knows it

- **Status:** Accepted
- **Date:** 2026-12-08

## Context

[0031](0031-personal-data-in-events-is-crypto-shredded.md) gave the persisted form of an encrypted
field a format version, an algorithm and a key version, "so the scheme can change without rewriting
history", and [0038](0038-personal-data-in-state-columns-is-crypto-shredded.md) uses the same form for
the columns of a state-stored aggregate. Neither record says how such a change is made. The reader
in `EncryptedField` accepts exactly the one form it writes, which is right while there is only one —
but three questions were open:

- **Who reads a new form first.** An encrypted field lives in events, and events are kept forever.
  It also travels: an integration event is serialized once and the same bytes reach every receiving
  service, each deployed on its own schedule and reading with the keys of the owning service's key
  store. A service that meets a form it does not know cannot read the field.
- **What the key version means.** The key store holds one key per data subject, and nothing reads
  `kv`. The literature on envelope encryption versions the key-encryption key, not the data key:
  AWS KMS, Vault and OpenBao Transit and Tink's `KmsEnvelopeAead` rotate the key that wraps, and
  [0041](0041-the-master-key-lives-in-a-kms-and-rotates-there.md) does exactly that for the master
  key. Whether a subject's own key should rotate too had not been decided.
- **What a damaged field throws.** A field whose layout was damaged threw whatever the first failed
  read happened to throw: `InvalidOperationException` for a property of the wrong JSON type,
  `KeyNotFoundException` for a missing one, `FormatException` for broken Base64, a
  `CryptographicException` for a truncated nonce.

## Decision

A form of an encrypted field, once written, is read for as long as any copy of it can exist, and a
new form is written only once every service that may read it knows it.

- **Old forms are read forever.** A new format version, algorithm or key version adds a read path
  to `EncryptedField` beside the existing ones; no read path is ever removed. Stored fields are never
  rewritten into a new form — the same discipline as
  [0021](0021-a-stored-domain-event-changes-only-by-addition.md).
- **Readers first, writers later, in two releases.** The release that introduces a form reads it
  and still writes the old one. Only a later release writes the new form, and its release notes say
  so. A consumer moves every service that shares the key store, or receives the owning service's
  integration events, to the first release before any service moves to the second.
- **An unknown form is refused, never guessed.** A reader that meets a form it does not know throws
  a `JsonException` that names the form and the rule above. It does not fall back to the field's
  fallback value: a field it merely cannot read is not an erased one.
- **A data subject has one key for its lifetime; the master key is what rotates.** The key version
  stays `1`. Rotating a subject's key would protect none of its existing ciphertext, because every
  earlier key has to stay to decrypt events that are never rewritten; one subject's data stays far
  below the 2³² encryptions NIST SP 800-38D allows a key under random nonces; and erasure deletes one
  key rather than a set. `kv` is reserved for the day a subject's key gains versions, which would be
  a decision of its own, with the key store holding every version.
- **A damaged field is a `JsonException`.** A missing or mistyped property, Base64 that does not
  decode, a nonce or an authentication tag of the wrong length all throw a `JsonException` naming
  what is wrong. Ciphertext whose layout is intact but which fails authentication stays the
  `CryptographicException` of AES-GCM. A reader sees two outcomes: the layout is broken, or the
  content was tampered with or belongs to another subject.
- **No version dispatch is built ahead of a second version.** While only one form exists,
  `EncryptedField` reads only that one. The first new form brings its read path and its tests.

## Consequences

- A format change costs two releases and a deliberate order across every service that shares a key
  store. The slowest service decides when the new form can be written.
- The reading code grows with every form and never shrinks.
- A leaked key of one data subject exposes that subject's data until it is erased; no rotation
  recovers from that. What keeps the key from leaking is that it is stored only wrapped by the
  master key, which never leaves the KMS.
- A caller that caught `InvalidOperationException`, `KeyNotFoundException` or `FormatException` from
  reading a damaged field now gets a `JsonException`.

## Alternatives considered

**Dispatch on the version now.** Code that branches on format, algorithm and key version before a
second value exists only guesses what the second will need, and leaves a path no stored data
exercises. Rejected until there is a second form.

**Rewriting stored fields into the new form.** Re-encrypting every field on a format change falsifies
an append-only store, never reaches backups, and never reaches the copies in other services' inboxes
and dead-letter storage. Rejected, as 0031 rejected rewriting streams to scrub fields.

**Reading an unknown form as shredded.** Would let an old reader carry on, but it would turn data
that is merely newer into its fallback, indistinguishable from an erased subject, and a projection
or a backfill would persist that loss. Rejected.

**A setting that chooses the form a host writes.** Would let each consumer flip the writer on its
own schedule instead of with a release. It also lets a single misconfigured service write a form its
readers do not know, and doubles what a release has to test. The two-release order gives the same
sequencing without a switch.

**Versioned keys per data subject.** Tink's keysets and JWE's `kid` let the data key rotate, and
NIST SP 800-57 bounds a data key's period of use. Here the data key encrypts immutable events, so an
old version could never be retired; the bound that matters, the encryptions per key, is not reached
by one subject; and every version would have to be found and deleted at erasure. Rejected; the
master key carries the rotation.
