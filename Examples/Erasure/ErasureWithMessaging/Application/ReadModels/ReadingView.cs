namespace ErasureWithMessaging;

public sealed record ReadingView(Guid Id, Guid PatientId, int Value, DateTimeOffset RecordedAt)
{
    public static ReadingView From(Reading reading) =>
        new(reading.Id.Value, reading.PatientId.Value, reading.Value, reading.RecordedAt);
}
