using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Entities;
using GaWeCodes.Thessera.Gdpr.Encryption;
using Wolverine;

namespace GaWeCodes.Thessera.Gdpr.Erasure;

internal sealed class DataSubjectEraser(
    IDataSubjectKeyStore store,
    DataSubjectKeys keys,
    IMessageBus bus,
    TimeProvider time) : IDataSubjectEraser
{
    public Task EraseAsync(IEntityKey subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return EraseAsync(EntityKeyFormatter.GetKeyValue(subject), cancellationToken);
    }

    public async Task EraseAsync(string subjectId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        await store.EraseAsync(subjectId, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        keys.Evict(subjectId);
        await bus.PublishAsync(new EraseDataSubject(subjectId)).ConfigureAwait(false);
    }
}
