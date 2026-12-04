using System.Globalization;

namespace GaWeCodes.Thessera.Application.Privacy;

/// <summary>
/// A keyed pseudonym of an identity, as <see cref="IPseudonymizer"/> computes it.
/// </summary>
/// <remarks>
/// Persist <see cref="Value"/>, <c>&lt;version&gt;:&lt;hash&gt;</c>; that format only ever changes by
/// addition. A pseudonym still is personal data: erase it together with what it identifies.
/// </remarks>
public sealed record Pseudonym
{
    private const char Separator = ':';

    /// <summary>
    /// Creates a pseudonym from its parts, for example to fake <see cref="IPseudonymizer"/> in a test.
    /// </summary>
    /// <param name="secretVersion">The version of the secret it was computed with; at least 1.</param>
    /// <param name="hash">The Base64url hash without padding.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="secretVersion"/> is less than 1.</exception>
    /// <exception cref="ArgumentException"><paramref name="hash"/> is empty or not Base64url.</exception>
    public Pseudonym(int secretVersion, string hash)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(secretVersion, 1);
        ArgumentException.ThrowIfNullOrEmpty(hash);

        if (!IsBase64Url(hash))
        {
            throw new ArgumentException(
                "A pseudonym's hash consists of Base64url characters (A-Z, a-z, 0-9, '-', '_') without padding.",
                nameof(hash));
        }

        SecretVersion = secretVersion;
        Value = string.Create(CultureInfo.InvariantCulture, $"{secretVersion}{Separator}{hash}");
    }

    /// <summary>
    /// Gets the version of the secret it was computed with; one other than
    /// <see cref="IPseudonymizer.CurrentSecretVersion"/> is due for re-keying.
    /// </summary>
    public int SecretVersion { get; }

    /// <summary>
    /// Gets the canonical form to persist and to look up by.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Reads a persisted <see cref="Value"/> back.
    /// </summary>
    /// <param name="value">A value in the canonical form.</param>
    /// <returns>The pseudonym.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException"><paramref name="value"/> is not in the canonical form.</exception>
    public static Pseudonym Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var separator = value.IndexOf(Separator, StringComparison.Ordinal);
        return separator > 0
            && value[0] != '0'
            && int.TryParse(value.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            && separator < value.Length - 1
            && IsBase64Url(value.AsSpan(separator + 1))
            ? new Pseudonym(version, value[(separator + 1)..])
            : throw new FormatException($"'{value}' is not a pseudonym; expected '<version>:<Base64url hash>', such as '1:3q2-7w'.");
    }

    /// <inheritdoc cref="Value"/>
    public override string ToString() => Value;

    private static bool IsBase64Url(ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_')
            {
                return false;
            }
        }

        return true;
    }
}
