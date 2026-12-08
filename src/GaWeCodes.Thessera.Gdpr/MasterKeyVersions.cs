namespace GaWeCodes.Thessera.Gdpr;

/// <summary>
/// The versions of a master key.
/// </summary>
/// <param name="Latest">The version new keys are wrapped under.</param>
/// <param name="OldestDecryptable">The oldest version that can still unwrap a key.</param>
public sealed record MasterKeyVersions(int Latest, int OldestDecryptable);
