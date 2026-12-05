using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Gdpr;

namespace CryptoShredding;

/// <summary>
/// Looks the login up under the current secret first, then under the older ones. A login found under an
/// older secret is moved to the current one: the new login is added and the old one removed in the
/// same unit of work, and the policies on both events update the patient's list. Once every login has
/// signed in again the older secret can be dropped. A login whose patient has no key any more was linked
/// in the moment the patient was erased; it is removed here, and the answer names no patient.
/// </summary>
public sealed class SignInHandler(IPseudonymizer pseudonymizer, IRepository<Login, LoginKey> logins, IDataSubjectKeyCheck keys)
    : ICommandHandler<SignIn, SignInResponse>
{
    public async Task<Result<SignInResponse>> HandleAsync(SignIn command, CancellationToken cancellationToken)
    {
        var pseudonyms = pseudonymizer.ComputeUnderEverySecret(LoginPseudonym.Purpose, command.Issuer, command.Subject);
        foreach (var pseudonym in pseudonyms)
        {
            var login = await logins.GetByIdAsync(new LoginKey(pseudonym.Value), cancellationToken).ConfigureAwait(false);
            if (login is null)
            {
                continue;
            }

            if (!await keys.HasKeyAsync(login.PatientId, cancellationToken).ConfigureAwait(false))
            {
                login.Unlink();
                await logins.RemoveAsync(login, cancellationToken).ConfigureAwait(false);
                return new SignInResponse(null);
            }

            if (pseudonym.SecretVersion != pseudonymizer.CurrentSecretVersion)
            {
                await RekeyAsync(login, new LoginKey(pseudonyms[0].Value), cancellationToken).ConfigureAwait(false);
            }

            return new SignInResponse(login.PatientId.Value);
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
