using GaWeCodes.Thessera.Domain.Entities;

namespace GaWeCodes.Thessera.Application.Privacy;

/// <summary>
/// Erases a data subject: deletes its key, so every encrypted copy of its personal data becomes
/// unreadable, and then sends the erase command the host registered.
/// </summary>
/// <remarks>
/// Only available on the host that owns the keys. The erase command runs from a durable queue and is
/// sent again at every start for as long as the tombstone is retained, so it must be idempotent.
/// </remarks>
public interface IDataSubjectEraser
{
    /// <summary>
    /// Erases the subject identified by a typed key.
    /// </summary>
    /// <param name="subject">The subject's key, formatted like a stream key.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the key is deleted and the erase command is queued.</returns>
    Task EraseAsync(IEntityKey subject, CancellationToken cancellationToken);

    /// <summary>
    /// Erases the subject identified by an already formatted id.
    /// </summary>
    /// <param name="subjectId">
    /// The id exactly as <c>[DataSubject]</c> renders it: a <see cref="Guid"/> in format <c>D</c>, a
    /// number as an invariant decimal, a string verbatim.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the key is deleted and the erase command is queued.</returns>
    Task EraseAsync(string subjectId, CancellationToken cancellationToken);
}
