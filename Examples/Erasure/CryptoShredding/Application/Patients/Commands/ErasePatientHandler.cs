using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;

namespace CryptoShredding;

/// <summary>
/// Removes the patient's stream. It runs once after every erasure and again at every start for as long
/// as the tombstone is retained, so a patient that is already gone is success: that is how a stream
/// that came back with a restored backup disappears again. Its logins are removed by
/// <see cref="RemovePatientLoginsPolicy"/>.
/// </summary>
public sealed class ErasePatientHandler(IRepository<Patient, PatientId> repository) : ICommandHandler<ErasePatient>
{
    public async Task<Result> HandleAsync(ErasePatient command, CancellationToken cancellationToken)
    {
        var patient = await repository.GetByIdAsync(new PatientId(command.PatientId), cancellationToken).ConfigureAwait(false);
        if (patient is not null)
        {
            patient.Erase();
            await repository.RemoveAsync(patient, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
