using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;

namespace CryptoShredding;

/// <summary>
/// Sent only by <see cref="RemovePatientLoginsPolicy"/>, which may run again after a failure and again
/// whenever a restored patient is erased once more, so a login that is already gone counts as success.
/// </summary>
public sealed class RemoveLoginHandler(IRepository<Login, LoginKey> repository) : ICommandHandler<RemoveLogin>
{
    public async Task<Result> HandleAsync(RemoveLogin command, CancellationToken cancellationToken)
    {
        var login = await repository.GetByIdAsync(new LoginKey(command.Login), cancellationToken).ConfigureAwait(false);
        if (login is not null)
        {
            login.Unlink();
            await repository.RemoveAsync(login, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
