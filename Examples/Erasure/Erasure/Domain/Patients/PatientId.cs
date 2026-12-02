using GaWeCodes.Thessera.Domain.Entities;

namespace Erasure;

public readonly record struct PatientId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;
}
