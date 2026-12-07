using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Application.Results;

namespace CryptoShredding.Care;

/// <summary>
/// Opens a care plan when the patients context announces a patient. The broker delivers at least
/// once, so a plan that already exists counts as success. A patient whose key is already gone was
/// erased before the announcement arrived; there is nothing left to copy, so no plan is opened.
/// </summary>
public sealed class OpenCarePlanHandler(IRepository<CarePlan, CarePlanId> repository, IDataSubjectKeyCheck keys) : ICommandHandler<OpenCarePlan>
{
    public async Task<Result> HandleAsync(OpenCarePlan command, CancellationToken cancellationToken)
    {
        var id = new CarePlanId(command.PatientId);
        if (!await keys.HasKeyAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return Result.Success();
        }

        if (await repository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            await repository.AddAsync(CarePlan.Open(id, command.PatientName), cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
