# 0041 — The master key lives in a KMS and rotates there

- **Status:** Accepted
- **Date:** 2026-12-08

## Context

[0031](0031-personal-data-in-events-is-crypto-shredded.md) stores every data-subject key wrapped by
a master key the consumer supplies from configuration. That key had a single version: the stored
key carried no reference to the master key that wrapped it, and unwrapping knew only the one key
configured. A master key that leaked, or one that policy says to replace, could only be swapped by
re-wrapping every stored key in one go under exclusive access — and a master key held in
configuration sits in every deployment, every environment file and every memory dump of the
service, beside the key store it protects.

For a package whose purpose is that personal data stays unreadable for years, that is the weak
point. The literature on key management and envelope encryption agrees on the shape of the answer:
NIST SP 800-57 Part 1 Rev. 5 (Barker, 2020) gives every key a cryptoperiod after which it is
replaced; AWS KMS (`GenerateDataKey`), Google Tink (`KmsEnvelopeAead`) and the Transit secrets
engine of HashiCorp Vault, from which OpenBao is forked, keep the key-encryption key in a key
management service it never leaves, version it there, let a wrapped key name its version, and
re-wrap stored keys without exposing them.

When this was decided the package had one consumer and no production data, so the stored layout
could change without a migration.

## Decision

The master key is a seam, `IMasterKey`, and outside development it lives in a KMS. The package
`GaWeCodes.Thessera.Gdpr.OpenBao` implements it against OpenBao Transit; nothing else changes in
how fields are encrypted or erased.

- **The seam.** `IMasterKey` creates a data-subject key and returns it with its wrapped form,
  unwraps synchronously for serialization and asynchronously for everything else
  ([0037](0037-a-key-reader-finds-a-key-asynchronously.md)), re-wraps a wrapped key under its latest
  version, and reports the latest version and the oldest it can still unwrap (`MasterKeyVersions`).
  A wrapped key is a `WrappedDataSubjectKey`: the text the KMS returned and the master key version
  it was wrapped under. `UseGdpr` and `UseGdprReadOnly` take the master key as a factory.
- **The KMS generates the data-subject keys.** OpenBao's `datakey/plaintext` endpoint returns a
  fresh key and its wrapped form in one call, as AWS's `GenerateDataKey` does.
- **A wrapped key is bound to its subject by key derivation, not by associated data.** The Transit
  key is created with `derived=true`, and every call passes the subject's id as its context, so a
  wrapped key copied to another subject's row cannot be unwrapped. Associated data would give the
  same binding, but Transit's `rewrap` does not take any, and without `rewrap` the plaintext key
  would have to pass through the service on every rotation.
- **Rotation happens in the KMS, re-wrapping in the key store, retirement in the KMS again.** The
  operator rotates the Transit key; new keys are wrapped under the new version at once. The owning
  host's `IDataSubjectKeyRewrapper.RewrapAsync` then moves every stored key of an older version to
  the latest one through `rewrap`, which never returns plaintext. It works in batches, writes each
  key back only if it is unchanged — so a concurrent erasure wins and no key is revived — and may
  run while the service serves requests. Last, the operator raises `min_decryption_version`, and a
  stolen copy of the key store wrapped under an older version becomes worthless.
- **The key store records the version.** `thessera_keys.data_subject_keys` gains
  `master_key_version`, indexed, and keeps the wrapped key as text. A key store of the earlier
  layout stops the host with the instruction to recreate the schema.
- **The host refuses to start when the master key cannot do its job.** At start it requires the
  Transit key to be hardened — `aes256-gcm96`, derived, not convergent, not exportable, no plaintext
  backup, deletion not allowed — requires every stored key to lie within the versions the key can
  unwrap, naming how many do not and that `IDataSubjectKeyRewrapper` moves them, and unwraps one
  stored key of every version, to catch a master key that is not the one the keys were wrapped with.
- **OpenBao is reached over HTTPS and logged into through AppRole.** Plain HTTP is accepted only on
  a loopback address. The token is renewed by logging in again, and a refused token is replaced
  once. An owning service's policy grants `datakey/plaintext`, `decrypt`, `rewrap` and reading the
  key; a receiving service's grants `decrypt` and reading the key. Neither may rotate or reconfigure
  it.
- **A master key in configuration is for development only.** `DevelopmentMasterKey` keeps the
  former AES-GCM wrapping under a single, unrotatable version, and refuses to be created outside the
  `Development` environment.
- **The OpenBao client is a package of its own.** `GaWeCodes.Thessera.Gdpr` stays free of a KMS
  dependency; another KMS is another implementation of `IMasterKey`.

This is not the "only an external KMS" that 0031 rejected. There, every key would have lived in the
KMS, putting a network call into every serialization. Here the KMS holds only the master key: the
data-subject keys stay in the PostgreSQL key store, the key cache stays as it is, and the KMS is
called when a key is created, when one is unwrapped on a cache miss, and when keys are re-wrapped.

## Consequences

- The master key never reaches the service, its configuration or its memory. A dump of the key
  store, of the service or of its configuration decrypts nothing on its own.
- Rotating the master key no longer touches the personal data or needs downtime. It is three steps
  the operator runs, and the host refuses to start if the last one came before the second.
- Every service that reads marked fields now depends on OpenBao being reachable, beyond the key
  cache's minute. OpenBao becomes infrastructure to run, back up and unseal; losing it and its backup
  loses every personal field for good, exactly as losing the configured key did.
- Rotation protects keys wrapped in the future and copies of the key store taken before it, once
  the old version is retired. It does not protect against someone who holds a role that can unwrap
  and a copy of the key store while that role is valid: the personal fields themselves are never
  re-encrypted. Revoking the role is the answer; the KMS makes such a leak audited and short-lived,
  not impossible.
- The public surface of `GaWeCodes.Thessera.Gdpr` breaks: the overloads that took the master key
  as a Base64 string are gone, and the key store's layout changed.
- The sync path of the OpenBao client blocks on a cache miss, because serialization cannot await.
  The cache keeps that rare.

## Alternatives considered

**A versioned master key in configuration.** A keyring of local keys, each with a version stored
beside the wrapped key, would allow rotation without new infrastructure. But the key would still
sit in configuration beside the key store it protects, and re-wrapping would pass every
data-subject key through the service in plaintext. It fixes the rotation and not the exposure.

**A secrets manager instead of a KMS.** Bitwarden Secrets Manager, or Vault's KV engine, would hand
the master key to the service at start: safer storage, but the key still ends up in the service's
memory, and the manager knows nothing of versions or re-wrapping.

**A cloud KMS.** AWS KMS, Azure Key Vault or Google Cloud KMS offer the same operations, backed by
HSMs. They cost per key and per call and require the cloud provider; the only consumer runs on
premises. Each remains one implementation of `IMasterKey` away.

**Associated data instead of a derived key.** Binding a wrapped key to its subject through
associated data is what the development key does. Transit's `rewrap` does not accept associated
data, so it would have forced plaintext through the service on every rotation.

**Re-wrapping lazily, on read.** Re-wrapping a key the next time it is read needs no explicit step,
but keys of subjects nobody reads would stay on the old version for ever, and the old version could
never be retired. An explicit, resumable run that reports how many keys it moved has a visible end.

**Re-wrapping automatically at start or in the background.** Would spare the operator a step, but
hides how far the rotation got and when the old version can be retired. The operator who rotated
is the one who knows when to run it.
