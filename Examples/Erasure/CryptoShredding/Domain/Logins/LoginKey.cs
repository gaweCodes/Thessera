using GaWeCodes.Thessera.Domain.Entities;

namespace CryptoShredding;

/// <summary>
/// A login's key: the pseudonym of its issuer and subject, never the identity itself.
/// </summary>
public readonly record struct LoginKey(string Value) : IEntityKey<string>
{
    public bool IsEmpty => string.IsNullOrEmpty(Value);
}
