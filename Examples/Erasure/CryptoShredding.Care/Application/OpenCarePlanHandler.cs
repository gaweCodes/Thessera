using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;

namespace CryptoShredding.Care;

/// <summary>
/// Opens a care plan when the patients context announces a patient. The broker delivers at least
/// once, so a plan that already exists counts as success.
/// </summary>
public sealed class OpenCarePlanHandler(IRepository<CarePlan, CarePlanId> repository) : ICommandHandler<OpenCarePlan>
{
    public async Task<Result> HandleAsync(OpenCarePlan command, CancellationToken cancellationToken)
    {
        var id = new CarePlanId(command.PatientId);
        if (await repository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            await repository.AddAsync(CarePlan.Open(id, command.PatientName), cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
