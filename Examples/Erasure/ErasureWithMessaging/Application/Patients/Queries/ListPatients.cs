using GaWeCodes.Thessera.Application.Cqrs;

namespace ErasureWithMessaging;

public sealed record ListPatients : IQuery<IReadOnlyList<PatientView>>;
