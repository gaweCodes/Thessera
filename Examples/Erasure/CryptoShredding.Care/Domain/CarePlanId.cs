using GaWeCodes.Thessera.Domain.Entities;

namespace CryptoShredding.Care;

/// <summary>
/// One care plan per patient, so its key is the patient's key.
/// </summary>
public readonly record struct CarePlanId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;
}
