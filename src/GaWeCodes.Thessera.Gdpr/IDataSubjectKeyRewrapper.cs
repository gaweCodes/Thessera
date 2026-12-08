namespace GaWeCodes.Thessera.Gdpr;

/// <summary>
/// Moves every stored data-subject key to the latest version of the master key, after it was rotated.
/// </summary>
/// <remarks>
/// Registered on the host that owns the keys and uses the PostgreSQL key store. Safe to run while the
/// host serves requests and to run again; a key erased meanwhile stays erased.
/// </remarks>
public interface IDataSubjectKeyRewrapper
{
    /// <summary>
    /// Re-wraps every key wrapped under an older version than the latest.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation; keys re-wrapped so far stay re-wrapped.</param>
    /// <returns>How many keys were re-wrapped.</returns>
    Task<int> RewrapAsync(CancellationToken cancellationToken);
}
