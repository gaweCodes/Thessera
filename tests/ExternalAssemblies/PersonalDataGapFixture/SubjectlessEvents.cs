using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Privacy;

namespace PersonalDataGapFixture;

[EventName("subjectless-note-written-v1")]
public sealed record SubjectlessNoteWritten([property: PersonalData] string Text) : DomainEvent;
