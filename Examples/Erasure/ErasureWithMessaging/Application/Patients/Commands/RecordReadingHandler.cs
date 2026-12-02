using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Domain.Rules;

namespace ErasureWithMessaging;

/// <summary>
/// Records a reading by assigning it to its patient. Only the patient is touched here; the reading's
/// own stream is written afterwards by <see cref="RecordAssignedReadingPolicy"/>. A patient that has
/// been erased is gone, so no reading can be recorded for it any more.
/// </summary>
public sealed class RecordReadingHandler(IRepository<Patient, PatientId> repository)
    : ICommandHandler<RecordReading, OperationResponse>
{
    public async Task<Result<OperationResponse>> HandleAsync(RecordReading command, CancellationToken cancellationToken)
    {
        var patient = await repository.GetByIdAsync(new PatientId(command.PatientId), cancellationToken).ConfigureAwait(false);
        if (patient is null)
        {
            return Failure.NotFound("patient.not_found", "Patient not found.");
        }

        try
        {
            var readingId = patient.AssignReading(command.Value);
            return new OperationResponse("RecordReading", readingId.Value);
        }
        catch (DomainValidationException exception)
        {
            return Failure.Validation(exception.Violations[0].Code, exception.Message);
        }
    }
}
