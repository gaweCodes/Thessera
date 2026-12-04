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
    /// <param name="masterKey">32 random bytes, Base64-encoded, that wrap every stored key.</param>
    /// <param name="tombstoneRetention">
    /// How long an erasure is re-applied at start; at least as long as the oldest backup of the data is kept.
    /// </param>
    /// <param name="eraseCommand">Creates the idempotent command that removes a subject's aggregates.</param>
    /// <returns>The same <paramref name="options"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The connection string is blank, or the master key is not 32 Base64-encoded bytes.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tombstoneRetention"/> is not positive.</exception>
    public static ThesseraOptions UseGdpr(
        this ThesseraOptions options,
        string keyStoreConnectionString,
        string masterKey,
        TimeSpan tombstoneRetention,
        Func<string, ICommand> eraseCommand)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyStoreConnectionString);
        var wrapping = MasterKey.Parse(masterKey, nameof(masterKey));
        EnsureOwnership(tombstoneRetention, eraseCommand);

        return options.UseFeature(GdprFeatureAdapter.Owning(
            "UseGdpr",
            provider => new PostgresDataSubjectKeyStore(keyStoreConnectionString, wrapping, provider.GetRequiredService<TimeProvider>()),
            keyStoreConnectionString,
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
            tombstoneRetention,
            eraseCommand));
    }

    /// <summary>
    /// Lets this host read personal data whose subjects another service owns, from that service's
    /// PostgreSQL key store.
    /// </summary>
    /// <param name="options">The options being configured inside <c>AddThessera</c>.</param>
    /// <param name="keyStoreConnectionString">The owning service's key store; read access suffices.</param>
    /// <param name="masterKey">The owning service's master key, 32 random bytes, Base64-encoded.</param>
    /// <returns>The same <paramref name="options"/>, so calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The connection string is blank, or the master key is not 32 Base64-encoded bytes.
    /// </exception>
    public static ThesseraOptions UseGdprReadOnly(
        this ThesseraOptions options,
        string keyStoreConnectionString,
        string masterKey)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyStoreConnectionString);
        var wrapping = MasterKey.Parse(masterKey, nameof(masterKey));

        return options.UseFeature(GdprFeatureAdapter.ReadOnly(
            "UseGdprReadOnly",
            provider => new PostgresDataSubjectKeyStore(keyStoreConnectionString, wrapping, provider.GetRequiredService<TimeProvider>()),
            keyStoreConnectionString));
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

        return options.UseFeature(GdprFeatureAdapter.ReadOnly("UseGdprReadOnly", keyReader, postgresConnectionString: null));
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
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="currentSecretVersion"/> is less than 1.</exception>
    /// <exception cref="ArgumentException">
    /// A version is less than 1 or has no secret for the current version, a secret is not Base64 or
    /// shorter than 32 bytes, or two versions share a secret.
    /// </exception>
    public static ThesseraOptions UseKeyedPseudonyms(
        this ThesseraOptions options,
        int currentSecretVersion,
        IReadOnlyDictionary<int, string> secrets)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.UseFeature(new KeyedPseudonymsFeatureAdapter(HmacPseudonymizer.Create(currentSecretVersion, secrets)));
    }

    private static void EnsureOwnership(TimeSpan tombstoneRetention, Func<string, ICommand> eraseCommand)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(tombstoneRetention, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(eraseCommand);
    }
}
