using Microsoft.Extensions.Logging;

namespace GaWeCodes.Thessera.Core.ReadModels;

internal sealed partial class ReadModelRebuildLease : IAsyncDisposable
{
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan RenewalInterval = TimeSpan.FromSeconds(30);

    private readonly IReadModelRebuildGate _gate;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _lost = new();
    private readonly CancellationTokenSource _work;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _renewal;
    private volatile bool _isLost;

    private ReadModelRebuildLease(
        IReadModelRebuildGate gate,
        string aggregateName,
        string owner,
        TimeProvider timeProvider,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        _gate = gate;
        AggregateName = aggregateName;
        Owner = owner;
        _timeProvider = timeProvider;
        _logger = logger;
        _work = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lost.Token);
        _renewal = Task.Run(RenewUntilStoppedAsync, CancellationToken.None);
    }

    public string AggregateName { get; }

    public string Owner { get; }

    public bool IsLost => _isLost;

    public CancellationToken Token => _work.Token;

    public CancellationToken LostToken => _lost.Token;

    public static ReadModelRebuildLease Hold(
        IReadModelRebuildGate gate,
        string aggregateName,
        string owner,
        TimeProvider timeProvider,
        ILogger logger,
        CancellationToken cancellationToken) =>
        new(gate, aggregateName, owner, timeProvider, logger, cancellationToken);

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
        _lost.Cancel();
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
        _lost.Dispose();
    }

    private async Task RenewUntilStoppedAsync()
    {
        var renewedAt = _timeProvider.GetUtcNow();

        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RenewalInterval, _timeProvider, _stop.Token).ConfigureAwait(false);

                if (!await _gate.RenewAsync(AggregateName, Owner, Duration, _stop.Token).ConfigureAwait(false))
                {
                    LogLeaseTakenOver(_logger, AggregateName);
                    MarkLost();
                    return;
                }

                renewedAt = _timeProvider.GetUtcNow();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !_stop.IsCancellationRequested)
            {
                if (_stop.IsCancellationRequested)
                {
                    return;
                }

                if (_timeProvider.GetUtcNow() - renewedAt >= Duration)
                {
                    LogLeaseExpired(_logger, AggregateName, exception);
                    MarkLost();
                    return;
                }

                LogRenewalFailed(_logger, AggregateName, exception);
            }
        }
    }

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Warning,
        Message = "Renewing the lease of the read-model rebuild of '{AggregateName}' failed; the next renewal tries again.")]
    private static partial void LogRenewalFailed(ILogger logger, string aggregateName, Exception exception);

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Error,
        Message = "The lease of the read-model rebuild of '{AggregateName}' ran out because it could not be renewed; the run stops and another instance takes over its clean-up.")]
    private static partial void LogLeaseExpired(ILogger logger, string aggregateName, Exception exception);

    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Warning,
        Message = "The lease of the read-model rebuild of '{AggregateName}' was taken over by another instance; the run stops.")]
    private static partial void LogLeaseTakenOver(ILogger logger, string aggregateName);
}
