using GaWeCodes.Thessera.Application.Cqrs;

namespace Erasure;

public sealed record RecordReading(Guid PatientId, int Value) : ICommand<OperationResponse>;
