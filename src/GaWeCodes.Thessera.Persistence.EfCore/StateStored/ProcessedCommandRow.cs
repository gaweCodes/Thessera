namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored;

internal sealed class ProcessedCommandRow
{
    public Guid CommandId { get; init; }

    public DateTimeOffset ProcessedAt { get; init; }
}
