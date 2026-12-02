using GaWeCodes.Thessera.Application.Cqrs;

namespace Erasure;

public sealed record EraseReading(Guid ReadingId) : ICommand;
