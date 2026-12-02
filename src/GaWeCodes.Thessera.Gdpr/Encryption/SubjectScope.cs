namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal static class SubjectScope
{
    [field: ThreadStatic]
    public static string? Current { get; set; }
}
