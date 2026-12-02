using GaWeCodes.Thessera.Application.Cqrs;

namespace CryptoShredding;

public sealed record RegisterPatient(string Name, DateOnly BirthDate) : ICommand<OperationResponse>;

public sealed record RecordWeight(Guid PatientId, decimal Kilograms) : ICommand<OperationResponse>;

/// <summary>
/// The request to forget a patient: it shreds the patient's key and, through the package, sends
/// <see cref="ErasePatient"/>.
/// </summary>
public sealed record ForgetPatient(Guid PatientId) : ICommand<OperationResponse>;

/// <summary>
/// What erasing a patient removes. Never sent by the application itself: the Gdpr package sends it
/// after every erasure and again at every start while the patient's tombstone is retained.
/// </summary>
public sealed record ErasePatient(Guid PatientId) : ICommand;
