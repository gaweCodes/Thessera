using System.Globalization;
using GaWeCodes.Thessera.Application.ReadModels;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GaWeCodes.Thessera.Core.ReadModels;

/// <summary>
/// The half of a read-model rebuild that is the same whatever the store: find the rebuilders, clear
/// them, and feed them aggregates a batch at a time.
/// </summary>
/// <param name="scopeFactory">
/// Opens a scope per call, so a long rebuild does not hold one open across the whole run.
/// </param>
/// <remarks>
/// A store package supplies the other half — reading state, or replaying streams — and drives this.
/// Consumers use the runner their store registered rather than this type directly.
/// </remarks>
public sealed class ReadModelRebuildWriter(IServiceScopeFactory scopeFactory)
{
    /// <summary>
    /// How many aggregates a store should hand over per call.
    /// </summary>
    /// <remarks>
    /// Large enough that a rebuild is not dominated by scope creation, small enough that a batch and
    /// its scope stay bounded in memory.
    /// </remarks>
    public const int BatchSize = 500;

    /// <summary>
    /// Empties the read models derived from one aggregate type.
    /// </summary>
    /// <typeparam name="TAggregate">The aggregate the read models are derived from.</typeparam>
    /// <typeparam name="TKey">The aggregate's typed identity.</typeparam>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once every registered rebuilder has cleared.</returns>
    /// <exception cref="InvalidOperationException">
    /// No <c>IReadModelRebuilder</c> is registered for <typeparamref name="TAggregate"/>. A rebuild
    /// that projects nothing would otherwise report success while the read model stays empty.
    /// </exception>
    /// <remarks>
    /// Every rebuilder registered for the aggregate is cleared, so an aggregate feeding several read
    /// models rebuilds all of them together.
    /// </remarks>
    public async Task ClearAsync<TAggregate, TKey>(CancellationToken cancellationToken)
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        using var scope = scopeFactory.CreateScope();

        foreach (var rebuilder in RebuildersOf<TAggregate, TKey>(scope.ServiceProvider))
        {
            await rebuilder.ClearAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Feeds one batch of rebuilt aggregates through every registered rebuilder.
    /// </summary>
    /// <typeparam name="TAggregate">The aggregate the read models are derived from.</typeparam>
    /// <typeparam name="TKey">The aggregate's typed identity.</typeparam>
    /// <param name="batch">
    /// The aggregates to write, at most <see cref="BatchSize"/> of them.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the batch has been written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="batch"/> is <see langword="null"/>.</exception>
    public async Task WriteAsync<TAggregate, TKey>(
        IReadOnlyList<TAggregate> batch,
        CancellationToken cancellationToken)
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(batch);

        using var scope = scopeFactory.CreateScope();
        var rebuilders = RebuildersOf<TAggregate, TKey>(scope.ServiceProvider);

        foreach (var aggregate in batch)
        {
            foreach (var rebuilder in rebuilders)
            {
                await rebuilder.RebuildAsync(aggregate, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Rebuilds the read models derived from one aggregate type beside the live ones and swaps them in,
    /// while the live ones keep serving reads.
    /// </summary>
    /// <typeparam name="TAggregate">The aggregate the read models are derived from.</typeparam>
    /// <typeparam name="TKey">The aggregate's typed identity.</typeparam>
    /// <param name="aggregates">
    /// Every aggregate of the type, in its current state, read lazily by the store.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>
    /// A task that completes once the rebuilt read models are live and the projections held back
    /// meanwhile have been applied to them.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="aggregates"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// No <c>IStagedReadModelRebuilder</c> is registered for <typeparamref name="TAggregate"/>, an
    /// <c>IReadModelRebuilder</c> is registered for it as well, the store has no rebuild gate, a
    /// rebuild of the aggregate is already running, or this run lost its lease.
    /// </exception>
    /// <remarks>
    /// A failed run discards the shadows, applies the held-back projections to the live read models and
    /// rethrows. A run that crashes or is cancelled is cleaned up the same way by any instance once its
    /// lease runs out.
    /// </remarks>
    public async Task RebuildWithoutDowntimeAsync<TAggregate, TKey>(
        IAsyncEnumerable<TAggregate> aggregates,
        CancellationToken cancellationToken)
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(aggregates);

        var aggregateName = EntityKeyFormatter.GetAggregateName(typeof(TAggregate));
        var (gate, timeProvider, logger) = ResolveStagedRebuild<TAggregate, TKey>();
        var owner = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

        await gate.BeginAsync(aggregateName, owner, ReadModelRebuildLease.Duration, cancellationToken)
            .ConfigureAwait(false);

        var lease = ReadModelRebuildLease.Hold(gate, aggregateName, owner, timeProvider, logger, cancellationToken);
        await using (lease.ConfigureAwait(false))
        {
            try
            {
                await BuildShadowsAsync<TAggregate, TKey>(aggregates, lease.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (lease.IsLost)
            {
                throw lease.LostException(exception);
            }
            catch (Exception exception)
            {
                await DiscardShadowsAsync<TAggregate, TKey>(gate, lease, exception).ConfigureAwait(false);
                throw;
            }

            await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await ForEachStagedAsync<TAggregate, TKey>(
                    static (rebuilder, token) => rebuilder.SwapAsync(token),
                    lease.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (lease.IsLost)
            {
                throw lease.LostException(exception);
            }
            catch (Exception exception)
            {
                await DiscardShadowsAsync<TAggregate, TKey>(gate, lease, exception).ConfigureAwait(false);
                throw;
            }

            try
            {
                await DrainAsync(gate, lease, lease.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (lease.IsLost)
            {
                throw lease.LostException(exception);
            }
        }
    }

    private static IReadModelRebuilder<TAggregate, TKey>[] RebuildersOf<TAggregate, TKey>(
        IServiceProvider services)
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        var rebuilders = services.GetServices<IReadModelRebuilder<TAggregate, TKey>>().ToArray();

        return rebuilders.Length > 0
            ? rebuilders
            : throw new InvalidOperationException(
                $"No {typeof(IReadModelRebuilder<,>).Name} was registered for aggregate '{typeof(TAggregate)}'. " +
                "A rebuild that projects nothing reports success while the read model stays empty; " +
                "register one through AddHandlersFrom, or do not run the rebuild. If the aggregate's read " +
                $"models implement {typeof(IStagedReadModelRebuilder<,>).Name}, rebuild them without downtime instead.");
    }

    private (IReadModelRebuildGate Gate, TimeProvider TimeProvider, ILogger Logger) ResolveStagedRebuild<TAggregate, TKey>()
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        using var scope = scopeFactory.CreateScope();
        var provider = scope.ServiceProvider;

        if (!provider.GetServices<IStagedReadModelRebuilder<TAggregate, TKey>>().Any())
        {
            throw new InvalidOperationException(
                $"No {typeof(IStagedReadModelRebuilder<,>).Name} was registered for aggregate '{typeof(TAggregate)}'. " +
                "A rebuild without downtime builds every read model of the aggregate beside the live one; " +
                "implement it for each of them and register it through AddHandlersFrom.");
        }

        if (provider.GetServices<IReadModelRebuilder<TAggregate, TKey>>().Any())
        {
            throw new InvalidOperationException(
                $"Aggregate '{typeof(TAggregate)}' has read models registered through both " +
                $"{typeof(IReadModelRebuilder<,>).Name} and {typeof(IStagedReadModelRebuilder<,>).Name}. " +
                "Its projections are held back for the whole aggregate while it rebuilds, so a read model that " +
                "is cleared in place would serve partial data meanwhile; implement one contract for all of them.");
        }

        var gate = provider.GetService<IReadModelRebuildGate>() ?? throw new InvalidOperationException(
            $"No {nameof(IReadModelRebuildGate)} is registered, so no read model can be rebuilt without downtime. " +
            "The store selected for the message store provides one; select a store that does.");

        return (
            gate,
            provider.GetService<TimeProvider>() ?? TimeProvider.System,
            (ILogger?)provider.GetService<ILoggerFactory>()?.CreateLogger<ReadModelRebuildWriter>() ?? NullLogger.Instance);
    }

    private async Task BuildShadowsAsync<TAggregate, TKey>(
        IAsyncEnumerable<TAggregate> aggregates,
        CancellationToken cancellationToken)
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        await ForEachStagedAsync<TAggregate, TKey>(
            static (rebuilder, token) => rebuilder.BeginAsync(token),
            cancellationToken).ConfigureAwait(false);

        var batch = new List<TAggregate>(BatchSize);

        await foreach (var aggregate in aggregates.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            batch.Add(aggregate);

            if (batch.Count == BatchSize)
            {
                await WriteShadowBatchAsync<TAggregate, TKey>(batch, cancellationToken).ConfigureAwait(false);
                batch.Clear();
            }
        }

        if (batch.Count > 0)
        {
            await WriteShadowBatchAsync<TAggregate, TKey>(batch, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WriteShadowBatchAsync<TAggregate, TKey>(
        List<TAggregate> batch,
        CancellationToken cancellationToken)
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var rebuilders = scope.ServiceProvider.GetServices<IStagedReadModelRebuilder<TAggregate, TKey>>().ToArray();

            foreach (var aggregate in batch)
            {
                foreach (var rebuilder in rebuilders)
                {
                    await rebuilder.RebuildAsync(aggregate, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task ForEachStagedAsync<TAggregate, TKey>(
        Func<IStagedReadModelRebuilder<TAggregate, TKey>, CancellationToken, Task> action,
        CancellationToken cancellationToken)
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            foreach (var rebuilder in scope.ServiceProvider.GetServices<IStagedReadModelRebuilder<TAggregate, TKey>>())
            {
                await action(rebuilder, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task DiscardShadowsAsync<TAggregate, TKey>(
        IReadModelRebuildGate gate,
        ReadModelRebuildLease lease,
        Exception failure)
        where TAggregate : class, IAggregateRoot<TKey>
        where TKey : struct, IEntityKey, IEquatable<TKey>
    {
        try
        {
            await ForEachStagedAsync<TAggregate, TKey>(
                static (rebuilder, token) => rebuilder.AbortAsync(token),
                lease.LostToken).ConfigureAwait(false);

            await DrainAsync(gate, lease, lease.LostToken).ConfigureAwait(false);
        }
        catch (Exception cleanUpFailure)
        {
            throw new AggregateException(
                $"The rebuild of the read models of '{lease.AggregateName}' failed, and so did discarding it. " +
                "The live read models are unchanged; once the run's lease has run out, an instance of the host " +
                "discards the shadows and applies the held-back projections.",
                failure,
                cleanUpFailure);
        }
    }

    private async Task DrainAsync(IReadModelRebuildGate gate, ReadModelRebuildLease lease, CancellationToken cancellationToken)
    {
        if (!await gate.MarkDrainingAsync(lease.AggregateName, lease.Owner, cancellationToken).ConfigureAwait(false))
        {
            lease.MarkLost();
            throw lease.LostException(null);
        }

        await ReadModelRebuildDrain.RunAsync(scopeFactory, gate, lease, cancellationToken).ConfigureAwait(false);
    }
}
