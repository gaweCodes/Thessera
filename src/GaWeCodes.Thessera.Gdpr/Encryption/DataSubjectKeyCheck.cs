using GaWeCodes.Thessera.Application.Privacy;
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

    public async Task<bool> HasKeyAsync(string subjectId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        return await reader.FindKeyAsync(subjectId, cancellationToken).ConfigureAwait(false) is not null;
    }
}
