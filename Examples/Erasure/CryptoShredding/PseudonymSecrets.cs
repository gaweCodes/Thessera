namespace CryptoShredding;

/// <summary>
/// The secrets logins are keyed by. Keep an older version listed until every login stored under it
/// has signed in again and been moved to <paramref name="CurrentVersion"/>.
/// </summary>
public sealed record PseudonymSecrets(int CurrentVersion, IReadOnlyDictionary<int, string> Secrets);
