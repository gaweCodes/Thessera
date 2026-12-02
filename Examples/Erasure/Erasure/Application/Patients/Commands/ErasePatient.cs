using GaWeCodes.Thessera.Application.Cqrs;

namespace Erasure;

public sealed record ErasePatient(Guid PatientId) : ICommand<OperationResponse>;
