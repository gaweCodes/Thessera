using GaWeCodes.Thessera.Application.Cqrs;

namespace Erasure;

public sealed record ListPatients : IQuery<IReadOnlyList<PatientView>>;
