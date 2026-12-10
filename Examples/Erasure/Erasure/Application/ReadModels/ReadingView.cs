namespace Erasure;

public sealed record ReadingView(Guid Id, Guid PatientId, int Value, DateTimeOffset RecordedAt, long Version)
{
    public static ReadingView From(Reading reading) =>
        new(reading.Id.Value, reading.PatientId.Value, reading.Value, reading.RecordedAt, reading.Version);
}
