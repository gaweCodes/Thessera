namespace CryptoShredding;

/// <summary>
/// Where a rotation stands: which versions the master key has, and how many stored patient keys are
/// wrapped under each. The old version is safe to retire once every stored key sits on the latest.
/// </summary>
public sealed record MasterKeyStatus(int LatestVersion, int OldestDecryptableVersion, IReadOnlyDictionary<int, int> StoredKeysByVersion);
