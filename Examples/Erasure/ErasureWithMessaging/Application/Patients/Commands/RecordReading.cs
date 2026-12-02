using GaWeCodes.Thessera.Application.Cqrs;

namespace ErasureWithMessaging;

public sealed record RecordReading(Guid PatientId, int Value) : ICommand<OperationResponse>;
