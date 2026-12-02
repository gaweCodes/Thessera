using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Domain.Rules;

namespace ErasureWithMessaging.Care;

public sealed class WriteCareNoteHandler(IRepository<CarePlan, CarePlanId> repository) : ICommandHandler<WriteCareNote>
{
    public async Task<Result> HandleAsync(WriteCareNote command, CancellationToken cancellationToken)
    {
        var carePlan = await repository.GetByIdAsync(new CarePlanId(command.PatientId), cancellationToken).ConfigureAwait(false);
        if (carePlan is null)
        {
            return Failure.NotFound("care-plan.not_found", "No care plan for this patient.");
        }

        try
        {
            carePlan.WriteNote(command.Note);
            return Result.Success();
        }
        catch (DomainValidationException exception)
        {
            return Failure.Validation(exception.Violations[0].Code, exception.Message);
        }
    }
}
