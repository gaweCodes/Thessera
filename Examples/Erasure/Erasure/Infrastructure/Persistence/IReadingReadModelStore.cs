namespace Erasure;

/// <summary>
/// The read side for readings. <see cref="ReadingProjection"/> removes a reading's row when
/// <see cref="ReadingErased"/> arrives. A rebuild fills a shadow beside the live rows and swaps it
/// in, so a reader never sees a half-built model.
/// </summary>
public interface IReadingReadModelStore
{
    ReadingView? Find(Guid id);

    void Upsert(ReadingView view);

    void Remove(Guid id);

    IReadOnlyCollection<ReadingView> All();

    void BeginShadow();

    void UpsertShadow(ReadingView view);

    void SwapShadow();

    void DropShadow();
}
