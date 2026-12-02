using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Privacy;

namespace GaWeCodes.Thessera.Tests;

[EventName("guid-subject-noted-v1")]
public sealed record GuidSubjectNoted([property: DataSubject] Guid SubjectId, [property: PersonalData] string Note)
    : DomainEvent;

[EventName("string-subject-noted-v1")]
public sealed record StringSubjectNoted([property: DataSubject] string SubjectId, [property: PersonalData] string Note)
    : DomainEvent;

[EventName("int-subject-noted-v1")]
public sealed record IntSubjectNoted([property: DataSubject] int SubjectId, [property: PersonalData] string Note)
    : DomainEvent;

[EventName("long-subject-noted-v1")]
public sealed record LongSubjectNoted([property: DataSubject] long SubjectId, [property: PersonalData] string Note)
    : DomainEvent;
