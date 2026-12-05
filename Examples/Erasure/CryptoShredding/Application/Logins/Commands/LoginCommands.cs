using GaWeCodes.Thessera.Application.Cqrs;

namespace CryptoShredding;

/// <summary>
/// Links the login an identity provider issued for a patient. Only the login's pseudonym is stored.
/// </summary>
public sealed record LinkLogin(Guid PatientId, string Issuer, string Subject) : ICommand<OperationResponse>;

/// <summary>
/// Finds the patient a login belongs to, re-keys the login when it was found under an older secret,
/// and removes it when its patient was erased.
/// </summary>
public sealed record SignIn(string Issuer, string Subject) : ICommand<SignInResponse>;

/// <summary>
/// Removes a login. Sent only by <see cref="RemovePatientLoginsPolicy"/> when its patient is erased.
/// </summary>
public sealed record RemoveLogin(string Login) : ICommand;

/// <summary>
/// Removes a login whose patient has no key any more, and answers whether it did. Sent only by
/// <see cref="OrphanedLoginSweep"/>.
/// </summary>
public sealed record RemoveOrphanedLogin(string Login) : ICommand<bool>;

public static class LoginPseudonym
{
    /// <summary>
    /// Separates these pseudonyms from any other the application computes from the same issuer and
    /// subject. Never change it: every stored login would stop matching.
    /// </summary>
    public const string Purpose = "sign-in";
}
