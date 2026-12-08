namespace GaWeCodes.Thessera.Gdpr;

/// <summary>
/// A data-subject key as the key store holds it: wrapped under one version of the master key.
/// </summary>
/// <param name="Ciphertext">The wrapped key, in the master key's own text format.</param>
/// <param name="MasterKeyVersion">The version of the master key that wrapped it.</param>
public sealed record WrappedDataSubjectKey(string Ciphertext, int MasterKeyVersion);
