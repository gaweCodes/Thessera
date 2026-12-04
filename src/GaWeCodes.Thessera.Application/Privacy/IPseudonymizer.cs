namespace GaWeCodes.Thessera.Application.Privacy;

/// <summary>
/// Turns an identity that must not be stored as plaintext, such as an external login, into a stable
/// pseudonym to key or look up by.
/// </summary>
/// <remarks>
/// The same purpose and parts always give the same pseudonym under the same secret. Parts are taken
/// as they are: normalize them first if two spellings mean the same identity.
/// </remarks>
public interface IPseudonymizer
{
    /// <summary>
    /// Gets the version of the secret new pseudonyms are computed with.
    /// </summary>
    int CurrentSecretVersion { get; }

    /// <summary>
    /// Computes the pseudonym under the current secret.
    /// </summary>
    /// <param name="purpose">
    /// What the pseudonym is for, such as <c>"user-identity"</c>; the same parts give unrelated
    /// pseudonyms for different purposes.
    /// </param>
    /// <param name="parts">The parts of the identity, at least one; each may be empty.</param>
    /// <returns>The pseudonym.</returns>
    /// <exception cref="ArgumentException">
    /// The purpose is blank, no part is given, or a part is <see langword="null"/> or not valid UTF-16.
    /// </exception>
    Pseudonym Compute(string purpose, params ReadOnlySpan<string> parts);

    /// <summary>
    /// Computes the pseudonym under every configured secret, to find one persisted under another
    /// secret than the current one.
    /// </summary>
    /// <param name="purpose">What the pseudonym is for.</param>
    /// <param name="parts">The parts of the identity, at least one; each may be empty.</param>
    /// <returns>The current secret's pseudonym first, then the others, highest version first.</returns>
    /// <exception cref="ArgumentException">
    /// The purpose is blank, no part is given, or a part is <see langword="null"/> or not valid UTF-16.
    /// </exception>
    IReadOnlyList<Pseudonym> ComputeUnderEverySecret(string purpose, params ReadOnlySpan<string> parts);
}
