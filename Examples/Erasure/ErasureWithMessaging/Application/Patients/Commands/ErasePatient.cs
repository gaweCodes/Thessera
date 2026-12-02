using GaWeCodes.Thessera.Application.Cqrs;

namespace ErasureWithMessaging;

public sealed record ErasePatient(Guid PatientId) : ICommand<OperationResponse>;
