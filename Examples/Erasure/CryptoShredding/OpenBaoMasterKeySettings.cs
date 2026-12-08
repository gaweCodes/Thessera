using GaWeCodes.Thessera.Gdpr.OpenBao;

namespace CryptoShredding;

/// <summary>
/// Runs the example against OpenBao instead of the development master key. An operator provisions
/// the Transit key and two AppRoles first — the GaWeCodes.Thessera.Gdpr.OpenBao README walks through
/// the commands — and the application receives nothing but these options: the patients context the
/// role that may create, unwrap and re-wrap keys, the care context the one that may only unwrap.
/// </summary>
public sealed record OpenBaoMasterKeySettings(OpenBaoTransitOptions Patients, OpenBaoTransitOptions Care);
