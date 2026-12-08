namespace GaWeCodes.Thessera.Gdpr;

/// <summary>
/// The key-encryption key that wraps every data-subject key the PostgreSQL key store keeps.
/// </summary>
/// <remarks>
/// A wrapped key is bound to its subject: unwrapping it under another subject fails. A master key that
/// lives in a KMS rotates there; <see cref="RewrapAsync"/> moves a wrapped key to its latest version
/// without the data key ever leaving the KMS.
/// </remarks>
public interface IMasterKey
{
    /// <summary>
    /// Creates a new data-subject key and wraps it.
    /// </summary>
    /// <param name="subjectId">The subject, as its formatted id.</param>
    /// <param name="key">Receives the 32-byte key in plaintext.</param>
    /// <returns>The key, wrapped under the latest version of the master key.</returns>
    WrappedDataSubjectKey CreateKey(string subjectId, Span<byte> key);

    /// <summary>
    /// Unwraps a subject's key. Serialization cannot await, so this is the path it takes.
    /// </summary>
    /// <param name="subjectId">The subject, as its formatted id.</param>
    /// <param name="wrapped">The key as the key store holds it.</param>
    /// <returns>The 32-byte key.</returns>
    /// <exception cref="System.Security.Cryptography.CryptographicException">
    /// The key was not wrapped for this subject under this master key.
    /// </exception>
    byte[] Unwrap(string subjectId, WrappedDataSubjectKey wrapped);

    /// <inheritdoc cref="Unwrap"/>
    /// <param name="subjectId">The subject, as its formatted id.</param>
    /// <param name="wrapped">The key as the key store holds it.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    ValueTask<byte[]> UnwrapAsync(string subjectId, WrappedDataSubjectKey wrapped, CancellationToken cancellationToken);

    /// <summary>
    /// Wraps a subject's key again under the latest version of the master key.
    /// </summary>
    /// <param name="subjectId">The subject, as its formatted id.</param>
    /// <param name="wrapped">The key as the key store holds it.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The same key, wrapped under the latest version.</returns>
    Task<WrappedDataSubjectKey> RewrapAsync(string subjectId, WrappedDataSubjectKey wrapped, CancellationToken cancellationToken);

    /// <summary>
    /// Reads which versions of the master key exist and which can still unwrap.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The latest version and the oldest one that can still unwrap.</returns>
    /// <exception cref="InvalidOperationException">The master key is configured unsafely.</exception>
    Task<MasterKeyVersions> GetVersionsAsync(CancellationToken cancellationToken);
}
