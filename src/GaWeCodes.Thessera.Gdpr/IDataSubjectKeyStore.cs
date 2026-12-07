using GaWeCodes.Thessera.Application.Privacy;

namespace GaWeCodes.Thessera.Gdpr;

/// <summary>
/// Owns the keys of data subjects: creates them, erases them, and remembers whom it erased.
/// </summary>
/// <remarks>
/// One service owns a subject's keys; every other service only reads them. A tombstone is what
/// survives an erasure: it refuses a new key for the subject, and it lets the erasure be applied
/// again to state restored from a backup taken before it.
/// </remarks>
public interface IDataSubjectKeyStore : IDataSubjectKeyReader
{
    /// <summary>
    /// Returns the subject's key, creating it on first use.
    /// </summary>
    /// <param name="subjectId">The subject, as its formatted id.</param>
    /// <returns>The 32-byte key.</returns>
    /// <exception cref="DataSubjectErasedException">The subject was erased and has a tombstone.</exception>
    byte[] GetOrCreateKey(string subjectId);

    /// <summary>
    /// Deletes the subject's key and records its tombstone, in one step.
    /// </summary>
    /// <param name="subjectId">The subject, as its formatted id.</param>
    /// <param name="erasedAt">When the erasure happened.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the key is gone.</returns>
    /// <remarks>Idempotent: erasing a subject again keeps its first tombstone.</remarks>
    Task EraseAsync(string subjectId, DateTimeOffset erasedAt, CancellationToken cancellationToken);

    /// <summary>
    /// Lists every tombstone.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The tombstones.</returns>
    Task<IReadOnlyList<DataSubjectTombstone>> GetTombstonesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the tombstones of erasures older than the cutoff.
    /// </summary>
    /// <param name="cutoff">Tombstones erased before this are deleted.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>How many tombstones were deleted.</returns>
    Task<int> DeleteTombstonesErasedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken);
}
