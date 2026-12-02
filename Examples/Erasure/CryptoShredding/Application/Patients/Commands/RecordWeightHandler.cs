using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Domain.Rules;

namespace CryptoShredding;

public sealed class RecordWeightHandler(IRepository<Patient, PatientId> repository)
    : ICommandHandler<RecordWeight, OperationResponse>
{
    public async Task<Result<OperationResponse>> HandleAsync(RecordWeight command, CancellationToken cancellationToken)
    {
        var patient = await repository.GetByIdAsync(new PatientId(command.PatientId), cancellationToken).ConfigureAwait(false);
        if (patient is null)
        {
            return Failure.NotFound("patient.not_found", "Patient not found.");
        }

        try
        {
            patient.RecordWeight(command.Kilograms);
            return new OperationResponse("RecordWeight", command.PatientId);
        }
        catch (DomainValidationException exception)
        {
            return Failure.Validation(exception.Violations[0].Code, exception.Message);
        }
    }
}
