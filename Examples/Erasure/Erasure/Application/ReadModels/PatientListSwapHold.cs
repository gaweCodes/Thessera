namespace Erasure;

/// <summary>
/// Holds a rebuild of the patient list after its shadow is filled and before it is swapped in, so the
/// demonstration can show what happens meanwhile: the list stays stale, and the patient projections
/// are parked.
/// </summary>
public sealed class PatientListSwapHold
{
    private Func<CancellationToken, Task>? _hold;

    public void Set(Func<CancellationToken, Task>? hold) => Volatile.Write(ref _hold, hold);

    public Task WaitAsync(CancellationToken cancellationToken) =>
        Volatile.Read(ref _hold)?.Invoke(cancellationToken) ?? Task.CompletedTask;
}
