using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Application.Results;

namespace CryptoShredding;

/// <summary>
/// Links a login to a patient. The login is an aggregate of its own, so a second link for the same
/// identity fails, and the patient lists it only once <see cref="ListLoginOnPatientPolicy"/> has run.
/// It refuses a login already linked under any configured secret, not only under the current one: a
/// login linked before the last secret change would otherwise be linked a second time. It does not
/// check that the patient exists, which would take a second aggregate; a real system takes the
/// patient id from a step that already proved it.
/// </summary>
public sealed class LinkLoginHandler(IPseudonymizer pseudonymizer, IRepository<Login, LoginKey> logins)
    : ICommandHandler<LinkLogin, OperationResponse>
{
    public async Task<Result<OperationResponse>> HandleAsync(LinkLogin command, CancellationToken cancellationToken)
    {
        var pseudonyms = pseudonymizer.ComputeUnderEverySecret(LoginPseudonym.Purpose, command.Issuer, command.Subject);
        foreach (var pseudonym in pseudonyms)
        {
            if (await logins.GetByIdAsync(new LoginKey(pseudonym.Value), cancellationToken).ConfigureAwait(false) is not null)
            {
                return Failure.Conflict("login.taken", "The login is already linked to a patient.");
            }
        }

        var login = Login.Link(new LoginKey(pseudonyms[0].Value), new PatientId(command.PatientId));
        await logins.AddAsync(login, cancellationToken).ConfigureAwait(false);
        return new OperationResponse("LinkLogin", command.PatientId);
    }
}
