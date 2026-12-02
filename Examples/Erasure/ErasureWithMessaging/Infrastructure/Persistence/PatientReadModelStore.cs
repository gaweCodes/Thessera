using System.Collections.Concurrent;

namespace ErasureWithMessaging;

/// <summary>
/// An in-memory stand-in for a dedicated read database.
/// </summary>
public sealed class PatientReadModelStore : IPatientReadModelStore
{
    private readonly ConcurrentDictionary<Guid, PatientView> _rows = new();

    public void Clear() => _rows.Clear();

    public void Upsert(PatientView view) => _rows[view.Id] = view;

    public PatientView? Find(Guid id) => _rows.TryGetValue(id, out var view) ? view : null;

    public void Remove(Guid id) => _rows.TryRemove(id, out _);

    public IReadOnlyCollection<PatientView> All() => [.. _rows.Values];
}
