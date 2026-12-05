using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Entities;

namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal sealed class DataSubjectKeyCheck(IDataSubjectKeyReader reader) : IDataSubjectKeyCheck
{
    public Task<bool> HasKeyAsync(IEntityKey subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return HasKeyAsync(EntityKeyFormatter.GetKeyValue(subject), cancellationToken);
    }

    public Task<bool> HasKeyAsync(string subjectId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(reader.FindKey(subjectId) is not null);
    }
}
