using GaWeCodes.Thessera.Application.ReadModels;
using GaWeCodes.Thessera.Persistence.EfCore.Postgres.ReadModels;

namespace Erasure;

/// <summary>
/// Rebuilds the <c>patient_list</c> table without downtime: <see cref="PostgresShadowTable{TContext, TReadModel}"/>
/// fills a shadow beside it and renames the shadow into place, while the live table keeps answering
/// <see cref="ListPatients"/>. An erased patient has no row any more, so a rebuild can never bring
/// one back.
/// </summary>
public sealed class PatientReadModelRebuilder(PatientListDbContext context, PatientListSwapHold hold)
    : IStagedReadModelRebuilder<Patient, PatientId>
{
    private readonly PostgresShadowTable<PatientListDbContext, PatientListRow> _table = new(context);

    public Task BeginAsync(CancellationToken cancellationToken) => _table.BeginAsync(cancellationToken);

    public Task RebuildAsync(Patient aggregate, CancellationToken cancellationToken) =>
        _table.WriteAsync([PatientListRow.From(aggregate)], cancellationToken);

    public async Task SwapAsync(CancellationToken cancellationToken)
    {
        await hold.WaitAsync(cancellationToken).ConfigureAwait(false);
        await _table.SwapAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task AbortAsync(CancellationToken cancellationToken) => _table.AbortAsync(cancellationToken);
}