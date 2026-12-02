using GaWeCodes.Thessera.Domain.Entities;

namespace ErasureWithMessaging;

public readonly record struct ReadingId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;
}
