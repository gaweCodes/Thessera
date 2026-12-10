namespace EventSourced;

/// <summary>
/// A dedicated read side for <see cref="Reading"/>, kept separate from the Marten event store so
/// <see cref="ListReadingsHandler"/> never has to replay a stream to answer a query. A rebuild
/// fills a shadow beside the live rows and swaps it in, so a reader never sees a half-built model.
/// </summary>
public interface IReadingReadModelStore
{
    void BeginShadow();

    void UpsertShadow(ReadingSnapshot snapshot);

    void SwapShadow();

    void DropShadow();

    IReadOnlyCollection<ReadingSnapshot> All();
}
