namespace Erasure;

/// <summary>
/// One row of the <c>patient_list</c> table. It stores the patient's <see cref="Version"/>, so
/// <see cref="PatientProjection"/> can skip an event the row already reflects.
/// </summary>
public sealed class PatientListRow
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset RegisteredAt { get; set; }

    public Guid[] ReadingIds { get; set; } = [];

    public long Version { get; set; }

    public static PatientListRow From(Patient patient) => new()
    {
        Id = patient.Id.Value,
        Name = patient.Name,
        RegisteredAt = patient.RegisteredAt,
        ReadingIds = [.. patient.Readings.Select(reading => reading.Id.Value)],
        Version = patient.Version,
    };

    public PatientView ToView() => new(Id, Name, RegisteredAt, ReadingIds);
}
