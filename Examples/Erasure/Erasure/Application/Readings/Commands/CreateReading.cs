using GaWeCodes.Thessera.Application.Cqrs;

namespace Erasure;

public sealed record CreateReading(Guid ReadingId, Guid PatientId, int Value) : ICommand;
