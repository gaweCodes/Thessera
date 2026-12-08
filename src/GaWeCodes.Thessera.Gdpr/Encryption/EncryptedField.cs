using System.Text.Json;

namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal sealed class EncryptedField(string subjectId, byte[] nonce, byte[] sealedText)
{
    private const string MarkerProperty = "$pd";
    private const string AlgorithmProperty = "alg";
    private const string KeyVersionProperty = "kv";
    private const string SubjectProperty = "sub";
    private const string NonceProperty = "iv";
    private const string SealedTextProperty = "ct";

    private const int FormatVersion = 1;
    private const string Algorithm = "A256GCM";
    private const int KeyVersion = 1;

    public string SubjectId => subjectId;

    public byte[] Nonce => nonce;

    public byte[] SealedText => sealedText;

    public static bool IsAt(Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals(MarkerProperty))
            {
                return true;
            }

            reader.Read();
            reader.Skip();
        }

        return false;
    }

    public static EncryptedField ReadFrom(ref Utf8JsonReader reader)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;

        var format = ReadInt32(root, MarkerProperty);

        if (format != FormatVersion)
        {
            throw Unreadable($"format version {format}");
        }

        var algorithm = ReadString(root, AlgorithmProperty);
        var keyVersion = ReadInt32(root, KeyVersionProperty);

        if (algorithm != Algorithm || keyVersion != KeyVersion)
        {
            throw Unreadable($"algorithm '{algorithm}' with key version {keyVersion}");
        }

        var subject = ReadString(root, SubjectProperty);
        var nonceBytes = ReadBytes(root, NonceProperty);
        var sealedBytes = ReadBytes(root, SealedTextProperty);

        return nonceBytes.Length != PersonalDataCipher.NonceSize || sealedBytes.Length < PersonalDataCipher.TagSize
            ? throw new JsonException("The encrypted value is damaged: its nonce or its authentication tag is truncated.")
            : new EncryptedField(subject, nonceBytes, sealedBytes);
    }

    public void WriteTo(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber(MarkerProperty, FormatVersion);
        writer.WriteString(AlgorithmProperty, Algorithm);
        writer.WriteNumber(KeyVersionProperty, KeyVersion);
        writer.WriteString(SubjectProperty, subjectId);
        writer.WriteBase64String(NonceProperty, nonce);
        writer.WriteBase64String(SealedTextProperty, sealedText);
        writer.WriteEndObject();
    }

    private static int ReadInt32(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : throw Damaged(name);

    private static string ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && value.GetString() is { Length: > 0 } text
            ? text
            : throw Damaged(name);

    private static byte[] ReadBytes(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && value.TryGetBytesFromBase64(out var bytes)
            ? bytes
            : throw Damaged(name);

    private static JsonException Damaged(string name) =>
        new($"The encrypted value is damaged: its '{name}' property is missing or malformed.");

    private static JsonException Unreadable(string scheme) =>
        new($"The encrypted value uses {scheme}, which this version of GaWeCodes.Thessera.Gdpr cannot read. A newer " +
            "version wrote it: every service that reads a format has to be updated before any service writes it.");
}
