namespace Erasure;

public sealed record PatientView(Guid Id, string Name, DateTimeOffset RegisteredAt, IReadOnlyList<Guid> ReadingIds);
