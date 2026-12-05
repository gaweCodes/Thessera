namespace GaWeCodes.Thessera.Gdpr;

/// <summary>
/// Finds the key a data subject's personal data is encrypted with.
/// </summary>
/// <remarks>
/// All a host needs that only reads personal data another service owns. Called synchronously from
/// inside JSON serialization; the package caches the answer, a key and its absence alike, for about a
/// minute.
/// </remarks>
public interface IDataSubjectKeyReader
{
    /// <summary>
    /// Finds the subject's key.
    /// </summary>
    /// <param name="subjectId">The subject, as its formatted id.</param>
    /// <returns>The 32-byte key, or <see langword="null"/> when the subject never had one or was erased.</returns>
    byte[]? FindKey(string subjectId);

    /// <summary>
    /// Finds the subject's key without blocking, for callers outside serialization.
    /// </summary>
    /// <remarks>
    /// The default calls <see cref="FindKey"/>; a reader that does I/O implements it asynchronously. Not
    /// cached.
    /// </remarks>
    /// <param name="subjectId">The subject, as its formatted id.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The 32-byte key, or <see langword="null"/> when the subject never had one or was erased.</returns>
    ValueTask<byte[]?> FindKeyAsync(string subjectId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return ValueTask.FromResult(FindKey(subjectId));
    }
}
