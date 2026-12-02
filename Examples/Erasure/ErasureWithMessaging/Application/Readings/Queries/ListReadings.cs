using GaWeCodes.Thessera.Application.Cqrs;

namespace ErasureWithMessaging;

public sealed record ListReadings : IQuery<IReadOnlyList<ReadingView>>;
