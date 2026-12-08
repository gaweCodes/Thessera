namespace GaWeCodes.Thessera.Gdpr.OpenBao;

/// <summary>
/// Where the master key lives in OpenBao and how this host logs in to use it.
/// </summary>
public sealed class OpenBaoTransitOptions
{
    /// <summary>
    /// The OpenBao server, for example <c>https://openbao.internal:8200</c>. Plain HTTP is accepted only on a
    /// loopback address.
    /// </summary>
    public required Uri Address { get; init; }

    /// <summary>
    /// The name of the Transit key that is the master key.
    /// </summary>
    public required string KeyName { get; init; }

    /// <summary>
    /// The AppRole role ID of this host.
    /// </summary>
    public required string RoleId { get; init; }

    /// <summary>
    /// The AppRole secret ID of this host.
    /// </summary>
    public required string SecretId { get; init; }

    /// <summary>
    /// The path the Transit secrets engine is mounted at; <c>transit</c> unless set.
    /// </summary>
    public string TransitMount { get; init; } = "transit";

    /// <summary>
    /// The path the AppRole auth method is mounted at; <c>approle</c> unless set.
    /// </summary>
    public string AppRoleMount { get; init; } = "approle";
}
