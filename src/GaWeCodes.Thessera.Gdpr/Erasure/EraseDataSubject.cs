namespace GaWeCodes.Thessera.Gdpr.Erasure;

/// <summary>
/// The message that runs the erase command registered for a data subject.
/// </summary>
/// <param name="SubjectId">The erased subject, as its formatted id.</param>
/// <remarks>
/// Sent after the subject's key is deleted, and again at every start while its tombstone is retained.
/// Public only because the runtime's generated handler code has to see it.
/// </remarks>
public sealed record EraseDataSubject(string SubjectId);
