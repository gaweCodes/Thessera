using GaWeCodes.Thessera.Application.Cqrs;

namespace ErasureWithMessaging.Care;

public sealed record OpenCarePlan(Guid PatientId) : ICommand;

public sealed record WriteCareNote(Guid PatientId, string Note) : ICommand;

public sealed record EraseCarePlan(Guid PatientId) : ICommand;
