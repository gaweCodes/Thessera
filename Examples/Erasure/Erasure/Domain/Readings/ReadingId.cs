using GaWeCodes.Thessera.Domain.Entities;

namespace Erasure;

public readonly record struct ReadingId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;
}
