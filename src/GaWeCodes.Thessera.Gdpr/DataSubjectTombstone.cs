namespace GaWeCodes.Thessera.Gdpr;

/// <summary>
/// The record that a data subject was erased.
/// </summary>
/// <param name="SubjectId">The erased subject, as its formatted id.</param>
/// <param name="ErasedAt">When the erasure happened.</param>
public sealed record DataSubjectTombstone(string SubjectId, DateTimeOffset ErasedAt);
