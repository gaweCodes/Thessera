using GaWeCodes.Thessera.Application.ReadModels;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Core.ReadModels;

internal sealed class StagedRebuilderRegistry(IServiceCollection services)
{
    private readonly Lazy<Dictionary<string, RebuilderAborter>> _abortByAggregateName = new(() => Build(services));

    public IReadOnlyCollection<string> AggregateNames => _abortByAggregateName.Value.Keys;

    public bool IsEmpty => _abortByAggregateName.Value.Count == 0;

    public bool Contains(string aggregateName) => _abortByAggregateName.Value.ContainsKey(aggregateName);

    public Task AbortAllAsync(string aggregateName, IServiceProvider provider, CancellationToken cancellationToken) =>
        _abortByAggregateName.Value[aggregateName].AbortAllAsync(provider, cancellationToken);

    private static Dictionary<string, RebuilderAborter> Build(IServiceCollection services)
    {
        var aborts = new Dictionary<string, RebuilderAborter>(StringComparer.Ordinal);

        foreach (var serviceType in services.Select(static descriptor => descriptor.ServiceType).Distinct())
        {
            if (!serviceType.IsGenericType
                || serviceType.GetGenericTypeDefinition() != typeof(IStagedReadModelRebuilder<,>))
            {
                continue;
            }

            var arguments = serviceType.GetGenericArguments();
            aborts.TryAdd(
                EntityKeyFormatter.GetAggregateName(arguments[0]),
                (RebuilderAborter)Activator.CreateInstance(typeof(RebuilderAborter<,>).MakeGenericType(arguments))!);
        }

        return aborts;
    }

    private abstract class RebuilderAborter
    {
        public abstract Task AbortAllAsync(IServiceProvider provider, CancellationToken cancellationToken);
    }

    private sealed class RebuilderAborter<TAggregate, TKey> : RebuilderAborter
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        public override async Task AbortAllAsync(IServiceProvider provider, CancellationToken cancellationToken)
        {
            foreach (var rebuilder in provider.GetServices<IStagedReadModelRebuilder<TAggregate, TKey>>())
            {
                await rebuilder.AbortAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
