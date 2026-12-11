using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Gdpr;
using GaWeCodes.Thessera.Gdpr.KeyStore;
using GaWeCodes.Thessera.Gdpr.Pseudonyms;
using GaWeCodes.Thessera.Gdpr.Setup;
using Microsoft.Extensions.DependencyInjection;

#pragma warning disable IDE0130
namespace GaWeCodes.Thessera;
#pragma warning restore IDE0130

/// <summary>
/// The entry points that encrypt fields marked <c>[PersonalData]</c> with a key per data subject, so that
/// erasing the subject shreds every persisted copy of them, and that pseudonymize identities used as keys.
/// </summary>
/// <remarks>
/// Declared in the shared <c>GaWeCodes.Thessera</c> namespace rather than this package's own, so a
/// consumer reaches every <c>Use*</c>/<c>AddThessera</c> call with a single <c>using</c>.
/// </remarks>
public static class GdprExtensions
{
    /// <summary>
    /// Makes this host the owner of its data subjects' keys, kept in a PostgreSQL database of their own.
    /// </summary>
    /// <param name="options">The options being configured inside <c>AddThessera</c>.</param>
    /// <param name="keyStoreConnectionString">
    /// The key store's database. Not the aggregate store's: keys restored with the data would bring
    /// back everything their erasure shredded.
    /// </param>
    /// <param name="masterKey">
    /// Creates the master key that wraps every stored key, once per host: a KMS key that can be rotated, or
    /// a <see cref="DevelopmentMasterKey"/> in development.
    /// </param>
    /// <param name="tombstoneRetention">
    /// How long an erasure is re-applied at start; at least as long as the oldest backup of the data is kept.
    /// </param>
    /// <param name="eraseCommand">Creates the idempotent command that removes a subject's aggregates.</param>
    /// <returns>The same <paramref name="options"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The connection string is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tombstoneRetention"/> is not positive.</exception>
    public static ThesseraOptions UseGdpr(
        this ThesseraOptions options,
        string keyStoreConnectionString,
        Func<IServiceProvider, IMasterKey> masterKey,
        TimeSpan tombstoneRetention,
        Func<string, ICommand> eraseCommand)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyStoreConnectionString);
        ArgumentNullException.ThrowIfNull(masterKey);
        EnsureOwnership(tombstoneRetention, eraseCommand);

        return options.UseFeature(GdprFeatureAdapter.Owning(
            "UseGdpr",
            provider => CreatePostgresStore(keyStoreConnectionString, provider),
            keyStoreConnectionString,
            masterKey,
            tombstoneRetention,
            eraseCommand));
    }

    /// <summary>
    /// Makes this host the owner of its data subjects' keys, kept in a key store of your own.
    /// </summary>
    /// <param name="options">The options being configured inside <c>AddThessera</c>.</param>
    /// <param name="keyStore">Creates the key store, once per host.</param>
    /// <param name="tombstoneRetention">
    /// How long an erasure is re-applied at start; at least as long as the oldest backup of the data is kept.
    /// </param>
    /// <param name="eraseCommand">Creates the idempotent command that removes a subject's aggregates.</param>
    /// <returns>The same <paramref name="options"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tombstoneRetention"/> is not positive.</exception>
    public static ThesseraOptions UseGdpr(
        this ThesseraOptions options,
        Func<IServiceProvider, IDataSubjectKeyStore> keyStore,
        TimeSpan tombstoneRetention,
        Func<string, ICommand> eraseCommand)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(keyStore);
        EnsureOwnership(tombstoneRetention, eraseCommand);

        return options.UseFeature(GdprFeatureAdapter.Owning(
            "UseGdpr",
            keyStore,
            postgresConnectionString: null,
            masterKey: null,
            tombstoneRetention,
            eraseCommand));
    }

    /// <summary>
    /// Lets this host read personal data whose subjects another service owns, from that service's
    /// PostgreSQL key store.
    /// </summary>
    /// <param name="options">The options being configured inside <c>AddThessera</c>.</param>
    /// <param name="keyStoreConnectionString">The owning service's key store; read access suffices.</param>
    /// <param name="masterKey">Creates the owning service's master key, once per host.</param>
    /// <returns>The same <paramref name="options"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The connection string is blank.</exception>
    public static ThesseraOptions UseGdprReadOnly(
        this ThesseraOptions options,
        string keyStoreConnectionString,
        Func<IServiceProvider, IMasterKey> masterKey)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyStoreConnectionString);
        ArgumentNullException.ThrowIfNull(masterKey);

        return options.UseFeature(GdprFeatureAdapter.ReadOnly(
            "UseGdprReadOnly",
            provider => CreatePostgresStore(keyStoreConnectionString, provider),
            keyStoreConnectionString,
            masterKey));
    }

    /// <summary>
    /// Lets this host read personal data whose subjects another service owns, from a key store of your own.
    /// </summary>
    /// <param name="options">The options being configured inside <c>AddThessera</c>.</param>
    /// <param name="keyReader">Creates the key reader, once per host.</param>
    /// <returns>The same <paramref name="options"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static ThesseraOptions UseGdprReadOnly(
        this ThesseraOptions options,
        Func<IServiceProvider, IDataSubjectKeyReader> keyReader)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(keyReader);

        return options.UseFeature(GdprFeatureAdapter.ReadOnly("UseGdprReadOnly", keyReader, postgresConnectionString: null, masterKey: null));
    }

    /// <summary>
    /// Registers an <see cref="IPseudonymizer"/> that computes keyed HMAC-SHA256 pseudonyms. Needs neither
    /// <c>UseGdpr</c> nor a key store.
    /// </summary>
    /// <param name="options">The options being configured inside <c>AddThessera</c>.</param>
    /// <param name="currentSecretVersion">The version new pseudonyms are computed with.</param>
    /// <param name="secrets">
    /// Every secret by version, each at least 32 random bytes, Base64-encoded, and none the master key.
    /// Keep a replaced secret only for as long as pseudonyms computed with it still need re-keying.
    /// </param>
    /// <returns>The same <paramref name="options"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <remarks>
    /// The version and the secrets are checked when the host starts, so a maintenance job runs the same
    /// composition without them. A service with invalid ones refuses to start with an
    /// <see cref="ArgumentOutOfRangeException"/> or <see cref="ArgumentException"/>.
    /// </remarks>
    public static ThesseraOptions UseKeyedPseudonyms(
        this ThesseraOptions options,
        int currentSecretVersion,
        IReadOnlyDictionary<int, string> secrets)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(secrets);

        return options.UseFeature(new KeyedPseudonymsFeatureAdapter(currentSecretVersion, secrets.ToDictionary()));
    }

    private static void EnsureOwnership(TimeSpan tombstoneRetention, Func<string, ICommand> eraseCommand)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(tombstoneRetention, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(eraseCommand);
    }

    private static PostgresDataSubjectKeyStore CreatePostgresStore(string connectionString, IServiceProvider provider) =>
        new(connectionString, provider.GetRequiredService<IMasterKey>(), provider.GetRequiredService<TimeProvider>());
}
