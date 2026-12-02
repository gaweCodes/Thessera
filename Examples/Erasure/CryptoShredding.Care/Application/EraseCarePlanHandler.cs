using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;

namespace CryptoShredding.Care;

/// <summary>
/// Erases this context's copy of a patient. A plan that is already gone counts as success, because
/// the broker may deliver the erasure more than once and the owner re-sends it after a restore.
/// </summary>
public sealed class EraseCarePlanHandler(IRepository<CarePlan, CarePlanId> repository) : ICommandHandler<EraseCarePlan>
{
    public async Task<Result> HandleAsync(EraseCarePlan command, CancellationToken cancellationToken)
    {
        var carePlan = await repository.GetByIdAsync(new CarePlanId(command.PatientId), cancellationToken).ConfigureAwait(false);
        if (carePlan is not null)
        {
            carePlan.Erase();
            await repository.RemoveAsync(carePlan, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
