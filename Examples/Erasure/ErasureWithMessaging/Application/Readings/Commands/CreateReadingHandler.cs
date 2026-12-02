using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Domain.Rules;

namespace ErasureWithMessaging;

/// <summary>
/// Writes the reading's stream. Sent only by <see cref="RecordAssignedReadingPolicy"/>, which may run
/// again after a failure, so a reading that already exists counts as success.
/// </summary>
public sealed class CreateReadingHandler(IRepository<Reading, ReadingId> repository) : ICommandHandler<CreateReading>
{
    public async Task<Result> HandleAsync(CreateReading command, CancellationToken cancellationToken)
    {
        var readingId = new ReadingId(command.ReadingId);
        if (await repository.GetByIdAsync(readingId, cancellationToken).ConfigureAwait(false) is not null)
        {
            return Result.Success();
        }

        try
        {
            var reading = Reading.Record(readingId, new PatientId(command.PatientId), command.Value);
            await repository.AddAsync(reading, cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (DomainValidationException exception)
        {
            return Failure.Validation(exception.Violations[0].Code, exception.Message);
        }
    }
}
