using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Results;
using Microsoft.EntityFrameworkCore;

namespace Erasure;

public sealed class ListPatientsHandler(PatientListDbContext context) : IQueryHandler<ListPatients, IReadOnlyList<PatientView>>
{
    public async Task<Result<IReadOnlyList<PatientView>>> HandleAsync(ListPatients query, CancellationToken cancellationToken)
    {
        var rows = await context.Patients
            .AsNoTracking()
            .OrderBy(row => row.RegisteredAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        IReadOnlyList<PatientView> patients = [.. rows.Select(row => row.ToView())];
        return Result<IReadOnlyList<PatientView>>.Success(patients);
    }
}
