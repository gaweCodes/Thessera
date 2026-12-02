using GaWeCodes.Thessera.Application.Cqrs;

namespace Erasure;

public sealed record ListReadings : IQuery<IReadOnlyList<ReadingView>>;
