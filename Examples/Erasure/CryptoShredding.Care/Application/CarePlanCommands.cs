using GaWeCodes.Thessera.Application.Cqrs;

namespace CryptoShredding.Care;

public sealed record OpenCarePlan(Guid PatientId, string PatientName) : ICommand;

public sealed record EraseCarePlan(Guid PatientId) : ICommand;
