namespace ErasureWithMessaging;

/// <summary>
/// The read side for readings. <see cref="ReadingProjection"/> removes a reading's row when
/// <see cref="ReadingErased"/> arrives.
/// </summary>
public interface IReadingReadModelStore
{
    void Clear();

    void Upsert(ReadingView view);

    void Remove(Guid id);

    IReadOnlyCollection<ReadingView> All();
}
