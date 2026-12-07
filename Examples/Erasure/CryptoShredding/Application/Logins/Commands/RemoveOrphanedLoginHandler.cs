using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Application.Results;

namespace CryptoShredding;

/// <summary>
/// Removes a login linked in the moment its patient was erased, which <see cref="RemovePatientLoginsPolicy"/>
/// missed because the erasure event did not list it yet. A login that is gone, or whose patient still
/// has a key, is left alone.
/// </summary>
public sealed class RemoveOrphanedLoginHandler(IRepository<Login, LoginKey> repository, IDataSubjectKeyCheck keys)
    : ICommandHandler<RemoveOrphanedLogin, bool>
{
    public async Task<Result<bool>> HandleAsync(RemoveOrphanedLogin command, CancellationToken cancellationToken)
    {
        var login = await repository.GetByIdAsync(new LoginKey(command.Login), cancellationToken).ConfigureAwait(false);
        if (login is null || await keys.HasKeyAsync(login.PatientId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        login.Unlink();
        await repository.RemoveAsync(login, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
