using System.Reflection;
using GaWeCodes.Thessera.Application.ReadModels;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Core.ReadModels;

internal sealed class StagedRebuilderRegistry(IServiceCollection services)
{
    private static readonly MethodInfo AbortAllDefinition = typeof(StagedRebuilderRegistry).GetMethod(
        nameof(AbortAllOfAsync),
        BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly Lazy<Dictionary<string, Func<IServiceProvider, CancellationToken, Task>>> _abortByAggregateName =
        new(() => Build(services));

    public IReadOnlyCollection<string> AggregateNames => _abortByAggregateName.Value.Keys;

    public bool IsEmpty => _abortByAggregateName.Value.Count == 0;

    public bool Contains(string aggregateName) => _abortByAggregateName.Value.ContainsKey(aggregateName);

    public Task AbortAllAsync(string aggregateName, IServiceProvider provider, CancellationToken cancellationToken) =>
        _abortByAggregateName.Value[aggregateName](provider, cancellationToken);

    private static Dictionary<string, Func<IServiceProvider, CancellationToken, Task>> Build(IServiceCollection services)
    {
        var aborts = new Dictionary<string, Func<IServiceProvider, CancellationToken, Task>>(StringComparer.Ordinal);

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
                AbortAllDefinition
                    .MakeGenericMethod(arguments)
                    .CreateDelegate<Func<IServiceProvider, CancellationToken, Task>>());
        }

        return aborts;
    }

    private static async Task AbortAllOfAsync<TAggregate, TKey>(IServiceProvider provider, CancellationToken cancellationToken)
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        foreach (var rebuilder in provider.GetServices<IStagedReadModelRebuilder<TAggregate, TKey>>())
        {
            await rebuilder.AbortAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
