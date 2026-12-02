using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Results;

namespace ErasureWithMessaging;

public sealed class ListPatientsHandler(IPatientReadModelStore store) : IQueryHandler<ListPatients, IReadOnlyList<PatientView>>
{
    public Task<Result<IReadOnlyList<PatientView>>> HandleAsync(ListPatients query, CancellationToken cancellationToken)
    {
        IReadOnlyList<PatientView> patients = [.. store.All().OrderBy(patient => patient.RegisteredAt)];
        return Task.FromResult(Result<IReadOnlyList<PatientView>>.Success(patients));
    }
}
