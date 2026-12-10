namespace GaWeCodes.Thessera.Core.ReadModels;

internal sealed class ReadModelRebuildLease : IAsyncDisposable
{
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan RenewalInterval = TimeSpan.FromSeconds(30);

    private readonly IReadModelRebuildGate _gate;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationTokenSource _work;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _renewal;
    private volatile bool _isLost;

    private ReadModelRebuildLease(
        IReadModelRebuildGate gate,
        string aggregateName,
        string owner,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        _gate = gate;
        AggregateName = aggregateName;
        Owner = owner;
        _timeProvider = timeProvider;
        _work = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _renewal = Task.Run(RenewUntilStoppedAsync, CancellationToken.None);
    }

    public string AggregateName { get; }

    public string Owner { get; }

    public bool IsLost => _isLost;

    public CancellationToken Token => _work.Token;

    public static ReadModelRebuildLease Hold(
        IReadModelRebuildGate gate,
        string aggregateName,
        string owner,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        new(gate, aggregateName, owner, timeProvider, cancellationToken);

    public async Task EnsureHeldAsync(CancellationToken cancellationToken)
    {
        if (_isLost || !await _gate.RenewAsync(AggregateName, Owner, Duration, cancellationToken).ConfigureAwait(false))
        {
            MarkLost();
            throw LostException(null);
        }
    }

    public void MarkLost()
    {
        _isLost = true;
        _work.Cancel();
    }

    public InvalidOperationException LostException(Exception? innerException) => new(
        $"The rebuild of the read models of '{AggregateName}' lost its lease; another instance has taken " +
        "over its clean-up and applies the held-back projections. If the lease was lost before the swap, the " +
        "live read models are unchanged; run the rebuild again once the clean-up has finished.",
        innerException);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _renewal.ConfigureAwait(false);
        _stop.Dispose();
        _work.Dispose();
    }

    private async Task RenewUntilStoppedAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RenewalInterval, _timeProvider, _stop.Token).ConfigureAwait(false);

                if (!await _gate.RenewAsync(AggregateName, Owner, Duration, _stop.Token).ConfigureAwait(false))
                {
                    MarkLost();
                    return;
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                continue;
            }
        }
    }
}
