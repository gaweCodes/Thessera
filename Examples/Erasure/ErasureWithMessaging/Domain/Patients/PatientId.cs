using GaWeCodes.Thessera.Domain.Entities;

namespace ErasureWithMessaging;

public readonly record struct PatientId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;
}
