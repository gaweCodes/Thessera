using GaWeCodes.Thessera.Domain.Entities;

namespace CryptoShredding;

public readonly record struct PatientId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;
}
