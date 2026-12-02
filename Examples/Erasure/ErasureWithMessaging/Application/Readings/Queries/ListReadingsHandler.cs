using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Results;

namespace ErasureWithMessaging;

public sealed class ListReadingsHandler(IReadingReadModelStore store) : IQueryHandler<ListReadings, IReadOnlyList<ReadingView>>
{
    public Task<Result<IReadOnlyList<ReadingView>>> HandleAsync(ListReadings query, CancellationToken cancellationToken)
    {
        IReadOnlyList<ReadingView> readings = [.. store.All().OrderBy(reading => reading.RecordedAt)];
        return Task.FromResult(Result<IReadOnlyList<ReadingView>>.Success(readings));
    }
}
