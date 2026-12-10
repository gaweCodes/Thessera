using GaWeCodes.Thessera.Application.DomainEvents;
using Microsoft.EntityFrameworkCore;

namespace Erasure;

/// <summary>
/// Keeps the <c>patient_list</c> table current. An event the row's <see cref="PatientListRow.Version"/>
/// already reflects is skipped, so a retried projection - or one parked during a rebuild that already
/// holds it - changes nothing.
/// </summary>
public sealed class PatientProjection(PatientListDbContext context)
    : IProjectionHandler<PatientRegistered>,
      IProjectionHandler<ReadingAssigned>,
      IProjectionHandler<PatientErased>
{
    public async Task HandleAsync(PatientRegistered domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(metadata);

        if (await context.Patients.AnyAsync(row => row.Id == domainEvent.PatientId.Value, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        context.Patients.Add(new PatientListRow
        {
            Id = domainEvent.PatientId.Value,
            Name = domainEvent.Name,
            RegisteredAt = domainEvent.OccurredAt,
            Version = metadata.Version,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(ReadingAssigned domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(metadata);

        var row = await context.Patients.FindAsync([domainEvent.PatientId.Value], cancellationToken).ConfigureAwait(false);
        if (row is null || row.Version >= metadata.Version)
        {
            return;
        }

        row.ReadingIds = [.. row.ReadingIds, domainEvent.ReadingId.Value];
        row.Version = metadata.Version;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task HandleAsync(PatientErased domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return context.Patients.Where(row => row.Id == domainEvent.PatientId.Value).ExecuteDeleteAsync(cancellationToken);
    }
}
