using GaWeCodes.Thessera.Application.ReadModels;
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Entities;

namespace Erasure;

/// <summary>
/// Wraps a staged rebuilder for the demonstration and, once its shadow is filled, awaits the hold set
/// through <see cref="SwapHold"/> before swapping it in, so the demonstration can show what happens
/// meanwhile: the read model stays stale, and its projections are parked. The rebuilder it wraps stays
/// as a real one is written. Generic, so the handler scan does not register it as a rebuilder of its
/// own; <see cref="ErasureApplication"/> registers it in place of the patient list's rebuilder.
/// </summary>
public sealed class SwapHoldingRebuilder<TAggregate, TKey>(
    IStagedReadModelRebuilder<TAggregate, TKey> inner,
    SwapHold hold)
    : IStagedReadModelRebuilder<TAggregate, TKey>
    where TAggregate : class, IAggregateRoot<TKey>
    where TKey : struct, IEntityKey, IEquatable<TKey>
{
    public Task BeginAsync(CancellationToken cancellationToken) => inner.BeginAsync(cancellationToken);

    public Task RebuildAsync(TAggregate aggregate, CancellationToken cancellationToken) =>
        inner.RebuildAsync(aggregate, cancellationToken);

    public async Task SwapAsync(CancellationToken cancellationToken)
    {
        await hold.WaitAsync(cancellationToken).ConfigureAwait(false);
        await inner.SwapAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task AbortAsync(CancellationToken cancellationToken) => inner.AbortAsync(cancellationToken);
}

/// <summary>
/// The hold a <see cref="SwapHoldingRebuilder{TAggregate, TKey}"/> awaits before it swaps; none is set
/// outside the demonstration.
/// </summary>
public sealed class SwapHold
{
    private Func<CancellationToken, Task>? _hold;

    public void Set(Func<CancellationToken, Task>? hold) => Volatile.Write(ref _hold, hold);

    public Task WaitAsync(CancellationToken cancellationToken) =>
        Volatile.Read(ref _hold)?.Invoke(cancellationToken) ?? Task.CompletedTask;
}