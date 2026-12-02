using GaWeCodes.Thessera.Application.Cqrs;

namespace ErasureWithMessaging;

public sealed record CreateReading(Guid ReadingId, Guid PatientId, int Value) : ICommand;
