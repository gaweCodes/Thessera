namespace ErasureWithMessaging;

public sealed record PatientView(Guid Id, string Name, DateTimeOffset RegisteredAt, IReadOnlyList<Guid> ReadingIds)
{
    public static PatientView From(Patient patient) =>
        new(patient.Id.Value, patient.Name, patient.RegisteredAt, [.. patient.Readings.Select(reading => reading.Id.Value)]);
}
