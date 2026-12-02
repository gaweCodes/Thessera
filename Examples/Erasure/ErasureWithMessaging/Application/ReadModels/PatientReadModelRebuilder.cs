using GaWeCodes.Thessera.Application.ReadModels;

namespace ErasureWithMessaging;

/// <summary>
/// Refills <see cref="IPatientReadModelStore"/> from the EF Core rows at startup. An erased patient
/// has no row any more, so a rebuild can never bring one back.
/// </summary>
public sealed class PatientReadModelRebuilder(IPatientReadModelStore store) : IReadModelRebuilder<Patient, PatientId>
{
    public Task ClearAsync(CancellationToken cancellationToken)
    {
        store.Clear();
        return Task.CompletedTask;
    }

    public Task RebuildAsync(Patient aggregate, CancellationToken cancellationToken)
    {
        store.Upsert(PatientView.From(aggregate));
        return Task.CompletedTask;
    }
}
