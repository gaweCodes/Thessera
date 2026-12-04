using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Naming;

namespace CryptoShredding;

/// <summary>
/// Maps an identity provider's login to a patient. Keyed by the login's pseudonym, so a login is unique
/// and found again on every sign-in while its issuer and subject never reach the store, an event or a
/// backup.
/// </summary>
[AggregateName("login")]
public sealed class Login : EventSourcedAggregateRoot<LoginKey, LoginState>
{
    private Login() : base(LoginState.Empty)
    {
    }

    public PatientId PatientId => State.PatientId;

    public static Login Link(LoginKey key, PatientId patientId)
    {
        var login = new Login();
        login.RaiseEvent(new LoginLinked(key, patientId, DateTimeOffset.UtcNow));
        return login;
    }

    /// <summary>
    /// Announces the removal; the caller then removes the stream through its repository.
    /// </summary>
    public void Unlink() => RaiseEvent(new LoginUnlinked(Id, PatientId, DateTimeOffset.UtcNow));
}
