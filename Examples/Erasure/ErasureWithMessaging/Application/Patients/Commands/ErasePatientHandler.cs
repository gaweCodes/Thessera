using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;

namespace ErasureWithMessaging;

/// <summary>
/// Erases a patient: <see cref="Patient.Erase"/> announces it, <see cref="IRepository{TAggregate, TKey}.RemoveAsync"/>
/// deletes the row and its reading references in the same transaction that stores the event. Erasing
/// a patient that is already gone succeeds, so a repeated erasure request is harmless.
/// </summary>
public sealed class ErasePatientHandler(IRepository<Patient, PatientId> repository)
    : ICommandHandler<ErasePatient, OperationResponse>
{
    public async Task<Result<OperationResponse>> HandleAsync(ErasePatient command, CancellationToken cancellationToken)
    {
        var patient = await repository.GetByIdAsync(new PatientId(command.PatientId), cancellationToken).ConfigureAwait(false);
        if (patient is not null)
        {
            patient.Erase();
            await repository.RemoveAsync(patient, cancellationToken).ConfigureAwait(false);
        }

        return new OperationResponse("ErasePatient", command.PatientId);
    }
}
