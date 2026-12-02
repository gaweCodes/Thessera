using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Domain.Rules;

namespace CryptoShredding;

public sealed class RegisterPatientHandler(IRepository<Patient, PatientId> repository)
    : ICommandHandler<RegisterPatient, OperationResponse>
{
    public async Task<Result<OperationResponse>> HandleAsync(RegisterPatient command, CancellationToken cancellationToken)
    {
        try
        {
            var patient = Patient.Register(new PatientId(Guid.NewGuid()), command.Name, command.BirthDate);
            await repository.AddAsync(patient, cancellationToken).ConfigureAwait(false);
            return new OperationResponse("RegisterPatient", patient.Id.Value);
        }
        catch (DomainValidationException exception)
        {
            return Failure.Validation(exception.Violations[0].Code, exception.Message);
        }
    }
}
