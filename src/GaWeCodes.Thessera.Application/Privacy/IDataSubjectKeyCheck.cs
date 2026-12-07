using GaWeCodes.Thessera.Domain.Entities;

namespace GaWeCodes.Thessera.Application.Privacy;

/// <summary>
/// Tells whether a data subject still has a key, so data that only points to the subject — a login, a
/// lookup entry — can be removed once the subject was erased.
/// </summary>
/// <remarks>
/// Available on the host that owns the keys and on a read-only host. Asks the key store on every call,
/// bypassing the cache serialization uses, so an erasure is seen at once. A subject that never had a key
/// answers <see langword="false"/> as well.
/// </remarks>
public interface IDataSubjectKeyCheck
{
    /// <summary>
    /// Tells whether the subject identified by a typed key still has a key.
    /// </summary>
    /// <param name="subject">The subject's key, formatted like a stream key.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns><see langword="true"/> while the subject has a key.</returns>
    Task<bool> HasKeyAsync(IEntityKey subject, CancellationToken cancellationToken);

    /// <summary>
    /// Tells whether the subject identified by an already formatted id still has a key.
    /// </summary>
    /// <param name="subjectId">
    /// The id exactly as <c>[DataSubject]</c> renders it: a <see cref="Guid"/> in format <c>D</c>, a
    /// number as an invariant decimal, a string verbatim.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns><see langword="true"/> while the subject has a key.</returns>
    Task<bool> HasKeyAsync(string subjectId, CancellationToken cancellationToken);
}
