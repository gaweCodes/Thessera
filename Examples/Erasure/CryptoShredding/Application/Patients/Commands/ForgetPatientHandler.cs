using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Application.Results;

namespace CryptoShredding;

/// <summary>
/// Forgets a patient by deleting its key. From that moment every copy of its marked fields is
/// unreadable - in the stream, in the outbox, in the care context and in every backup without the key.
/// The package then sends <see cref="ErasePatient"/>, which removes the stream itself.
/// </summary>
public sealed class ForgetPatientHandler(IRepository<Patient, PatientId> repository, IDataSubjectEraser eraser)
    : ICommandHandler<ForgetPatient, OperationResponse>
{
    public async Task<Result<OperationResponse>> HandleAsync(ForgetPatient command, CancellationToken cancellationToken)
    {
        var id = new PatientId(command.PatientId);
        if (await repository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            return Failure.NotFound("patient.not_found", "Patient not found.");
        }

        await eraser.EraseAsync(id, cancellationToken).ConfigureAwait(false);
        return new OperationResponse("ForgetPatient", command.PatientId);
    }
}
