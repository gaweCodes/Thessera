# GaWeCodes.Thessera.Gdpr.OpenBao

The master key of [`GaWeCodes.Thessera.Gdpr`](../GaWeCodes.Thessera.Gdpr/README.md), held in
[OpenBao](https://openbao.org) Transit. The key store keeps every data-subject key wrapped under the
master key; with this package that key never leaves OpenBao. OpenBao generates each data-subject key,
unwraps it on request, and wraps it again under a newer version after you rotate — so the master key
can be replaced without a single personal field being decrypted or re-encrypted. The decision is
recorded in
[ADR 0041](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0041-the-master-key-lives-in-a-kms-and-rotates-there.md).

OpenBao is the open-source fork of HashiCorp Vault; its Transit engine speaks the same API.

## When you need this package

- You wire `UseGdpr` or `UseGdprReadOnly` with the PostgreSQL key store outside development, where
  `DevelopmentMasterKey` refuses to start.
- You run your own infrastructure — on premises or on a single server — and want the master key in a
  key management service rather than in your application's configuration.

## When you don't

- You are in development. Use `DevelopmentMasterKey` from `GaWeCodes.Thessera.Gdpr`.
- Your cloud already offers a KMS. Implement `IMasterKey` against it instead; this package is that
  implementation for OpenBao.
- You keep the keys in a store of your own through `IDataSubjectKeyStore`; then no master key is
  involved.

## Install

```bash
dotnet add package GaWeCodes.Thessera.Gdpr.OpenBao
```

Requires .NET 10 (`net10.0`) and an OpenBao server with the Transit secrets engine and the AppRole
auth method. Brings `GaWeCodes.Thessera.Gdpr` and nothing else.

## Getting started

### 1. Create the master key in OpenBao

```bash
bao secrets enable transit
bao write -f transit/keys/thessera-patients type=aes256-gcm96 derived=true
```

`derived=true` binds every wrapped key to its data subject: OpenBao derives the wrapping key from the
subject's id, so a key copied to another subject's row cannot be unwrapped. Leave the key as it is
otherwise — not exportable, without plaintext backup, protected from deletion. A host whose key is
anything else does not start, and the message names what is wrong.

### 2. Give each service a role

The owning service creates, unwraps and re-wraps keys:

```hcl
path "transit/datakey/plaintext/thessera-patients" { capabilities = ["update"] }
path "transit/decrypt/thessera-patients"           { capabilities = ["update"] }
path "transit/rewrap/thessera-patients"            { capabilities = ["update"] }
path "transit/keys/thessera-patients"              { capabilities = ["read"] }
```

A receiving service only unwraps, and so does a migration job that runs as a maintenance job, since
it never creates a key:

```hcl
path "transit/decrypt/thessera-patients" { capabilities = ["update"] }
path "transit/keys/thessera-patients"    { capabilities = ["read"] }
```

Neither may rotate the key, change its configuration, or read anything else. Bind each policy to an
AppRole, and bind the role to the addresses the service runs on:

```bash
bao auth enable approle
bao policy write patients-owner patients-owner.hcl
bao write auth/approle/role/patients-owner token_policies=patients-owner \
    token_ttl=1h token_max_ttl=4h \
    secret_id_bound_cidrs=10.0.0.12/32 token_bound_cidrs=10.0.0.12/32
bao read -field=role_id auth/approle/role/patients-owner/role-id
bao write -f -field=secret_id auth/approle/role/patients-owner/secret-id
```

The role id names the service; the secret id is its password. Deliver the secret id the way you
deliver any other secret, and give it a `secret_id_ttl` if your deployment can hand out a new one.

### 3. Wire the master key

```csharp
using GaWeCodes.Thessera;
using GaWeCodes.Thessera.Gdpr.OpenBao;

var openBao = new OpenBaoTransitOptions
{
    Address = new Uri("https://openbao.internal:8200"),
    KeyName = "thessera-patients",
    RoleId = builder.Configuration["OpenBao:RoleId"]!,
    SecretId = builder.Configuration["OpenBao:SecretId"]!,
};

builder.AddThessera(options =>
{
    options.UseGdpr(
        keyStoreConnectionString,
        _ => new OpenBaoTransitMasterKey(openBao),
        tombstoneRetention: TimeSpan.FromDays(90),
        subjectId => new ErasePatient(new PatientId(Guid.Parse(subjectId))));
});
```

A receiving service passes its own role to `UseGdprReadOnly` the same way. `TransitMount` and
`AppRoleMount` default to `transit` and `approle`; set them if you mounted the engines elsewhere.
The [CryptoShredding example](../../Examples/Erasure/CryptoShredding/README.md) runs this wiring end
to end, both roles included, against an OpenBao you provision exactly as above.

The master key sends with an `HttpClient` of its own: ten-second timeout, connections recycled
every two minutes so a changed DNS entry for OpenBao is picked up — the long-lived client Microsoft
recommends in its HttpClient guidelines for .NET. A host that wants its own handler, timeout or
resilience passes a client and a clock instead; it keeps owning the client, which the master key
does not dispose:

```csharp
builder.Services.AddHttpClient("openbao");

options.UseGdpr(
    keyStoreConnectionString,
    services => new OpenBaoTransitMasterKey(
        openBao,
        services.GetRequiredService<IHttpClientFactory>().CreateClient("openbao"),
        services.GetRequiredService<TimeProvider>()),
    tombstoneRetention: TimeSpan.FromDays(90),
    subjectId => new ErasePatient(new PatientId(Guid.Parse(subjectId))));
```

The address has to be HTTPS: every data-subject key travels over this connection in plaintext.
Plain HTTP is accepted only on a loopback address. If OpenBao's certificate is issued by a CA of
your own, add that CA to the trust store of the machine or container the service runs in; the
package does not switch certificate validation off.

At start, the host reads the key's configuration and versions, and unwraps a sample key of every
version still stored. It does not start if the key is not hardened, if a stored key was wrapped
under a version OpenBao can no longer unwrap, or if the configured key is not the one the keys were
wrapped with.

## Rotating the master key

Rotation never touches the personal data. It moves the data-subject keys, each wrapped under the
master key, to its newest version:

1. Rotate the key in OpenBao. New keys are wrapped under the new version at once; the old version
   keeps unwrapping.

   ```bash
   bao write -f transit/keys/thessera-patients/rotate
   ```

2. Re-wrap the stored keys on the owning service. OpenBao unwraps and wraps each key internally;
   the data-subject key never reaches the service.

   ```csharp
   var rewrapped = await app.Services.GetRequiredService<IDataSubjectKeyRewrapper>()
       .RewrapAsync(cancellationToken);
   ```

   It is safe while the service serves requests, and safe to run again; it returns how many keys it
   moved, and zero once none is left behind.

3. Retire the old version, so that a stolen copy of the key store wrapped under it is worthless:

   ```bash
   bao write transit/keys/thessera-patients/config min_decryption_version=2
   ```

Raise the minimum only after step 2 returned zero. If you raise it too early, every host refuses to
start and says how many keys are behind; lower it again, re-wrap, and raise it then.

## Operating it

- **Where OpenBao runs decides what it protects against.** A hardened container on the same
  machine as the database keeps the master key out of every dump and backup of the key store, but
  not from whoever takes over that machine. A separate machine or VM also withstands a compromised
  database server. Run it in a container either way: the `openbao/openbao` image, a persistent
  volume for its Raft storage, TLS, and its port reachable only by the services that need it.
- **The host keeps OpenBao's memory off the disk.** OpenBao no longer locks its memory since 2.0,
  so `mlock`, `IPC_LOCK` and `disable_mlock` have no effect. Run it on a host whose swap is disabled
  or encrypted, as
  [OpenBao's installation guide](https://openbao.org/docs/install/#post-installation-hardening)
  describes.
- **OpenBao now holds the only copy of the master key.** The key cannot be exported, so a backup of
  OpenBao's storage — a Raft snapshot — together with what unseals it is the master key's backup:
  with the default Shamir seal, its unseal keys; with an auto-unseal such as the static seal, the
  seal key itself. The recovery keys an auto-unseal hands out at initialization authorize operations
  but cannot unseal OpenBao, and without the seal key the snapshot cannot be restored. Keep both
  apart from the backups of the data and of the key store. Losing OpenBao and its backup loses
  every personal field for good.
- **OpenBao is on the path of every key.** Creating a key and unwrapping one that is not cached is a
  call to OpenBao. A key is cached for one minute per instance; past that, a service cannot read
  personal data while OpenBao is unreachable. Run OpenBao where its availability matches the
  service's.
- **Every call is audited by OpenBao,** with the role that made it. Enable an audit device.
- **The token is renewed by logging in again** at two thirds of its lifetime. A refused token is
  replaced once, transparently; a refused login fails the call and names the likely cause. Every
  such login spends one use of the secret id, so leave `secret_id_num_uses` unset — or hand the
  service a fresh secret id before the old one's uses run out.

## Limits

- **A role that can unwrap reads every key while it can.** Whoever holds a service's secret id and
  a copy of the key store unwraps all of its keys until the secret id is revoked. Rotation does not
  help then — the personal fields themselves are never re-encrypted. Revoke the secret id; the KMS
  makes such a leak short-lived and audited, not impossible.
- **AppRole is the only way to log in.** Other auth methods would need an `IMasterKey` of your own.
  The secret id stays in the process memory for those logins as long as the master key lives; it is
  zeroed when the key is disposed.
- **Every call to OpenBao times out after ten seconds** on the master key's own client. A host that
  needs another timeout, or its own handler, passes an `HttpClient` of its own — see above.
- **One key name per service.** A service whose subjects live under several master keys is not
  supported.
- **`net10.0` only**, and **not trim-safe or AOT-safe**.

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
