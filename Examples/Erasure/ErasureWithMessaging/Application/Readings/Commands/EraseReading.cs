using GaWeCodes.Thessera.Application.Cqrs;

namespace ErasureWithMessaging;

public sealed record EraseReading(Guid ReadingId) : ICommand;
