using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Application.Results;

namespace CryptoShredding;

/// <summary>
/// Looks the login up under the current secret first, then under the older ones. A login found under an
/// older secret is moved to the current one: the new login is added and the old one removed in the
/// same unit of work, and the policies on both events update the patient's list. Once every login has
/// signed in again the older secret can be dropped.
/// </summary>
public sealed class SignInHandler(IPseudonymizer pseudonymizer, IRepository<Login, LoginKey> logins)
    : ICommandHandler<SignIn, OperationResponse>
{
    public async Task<Result<OperationResponse>> HandleAsync(SignIn command, CancellationToken cancellationToken)
    {
        var pseudonyms = pseudonymizer.ComputeUnderEverySecret(LoginPseudonym.Purpose, command.Issuer, command.Subject);
        foreach (var pseudonym in pseudonyms)
        {
            var login = await logins.GetByIdAsync(new LoginKey(pseudonym.Value), cancellationToken).ConfigureAwait(false);
            if (login is null)
            {
                continue;
            }

            if (pseudonym.SecretVersion != pseudonymizer.CurrentSecretVersion)
            {
                await RekeyAsync(login, new LoginKey(pseudonyms[0].Value), cancellationToken).ConfigureAwait(false);
            }

            return new OperationResponse("SignIn", login.PatientId.Value);
        }

        return Failure.NotFound("login.not_found", "No patient is linked to this login.");
    }

    private async Task RekeyAsync(Login stale, LoginKey current, CancellationToken cancellationToken)
    {
        stale.Unlink();
        await logins.RemoveAsync(stale, cancellationToken).ConfigureAwait(false);

        var rekeyed = Login.Link(current, stale.PatientId);
        await logins.AddAsync(rekeyed, cancellationToken).ConfigureAwait(false);
    }
}
