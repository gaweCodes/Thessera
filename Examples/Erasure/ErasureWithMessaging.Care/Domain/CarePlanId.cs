using GaWeCodes.Thessera.Domain.Entities;

namespace ErasureWithMessaging.Care;

/// <summary>
/// One care plan per patient, so its key is the patient's key — the only thing the care context
/// learns about the patient from the broker.
/// </summary>
public readonly record struct CarePlanId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;
}
