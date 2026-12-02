namespace ErasureWithMessaging;

/// <summary>
/// The read side for patients. A read model holds personal data too, so an erasure has to reach it:
/// <see cref="PatientProjection"/> removes the patient's row when <see cref="PatientErased"/> arrives.
/// </summary>
public interface IPatientReadModelStore
{
    void Clear();

    void Upsert(PatientView view);

    PatientView? Find(Guid id);

    void Remove(Guid id);

    IReadOnlyCollection<PatientView> All();
}
