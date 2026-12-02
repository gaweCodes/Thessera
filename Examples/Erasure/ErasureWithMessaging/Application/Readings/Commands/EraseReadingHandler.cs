using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;

namespace ErasureWithMessaging;

/// <summary>
/// Deletes the reading's whole stream. Sent only by <see cref="ErasePatientReadingsPolicy"/>, which
/// may run again after a failure, so a reading that is already gone counts as success.
/// </summary>
public sealed class EraseReadingHandler(IRepository<Reading, ReadingId> repository) : ICommandHandler<EraseReading>
{
    public async Task<Result> HandleAsync(EraseReading command, CancellationToken cancellationToken)
    {
        var reading = await repository.GetByIdAsync(new ReadingId(command.ReadingId), cancellationToken).ConfigureAwait(false);
        if (reading is not null)
        {
            reading.Erase();
            await repository.RemoveAsync(reading, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
