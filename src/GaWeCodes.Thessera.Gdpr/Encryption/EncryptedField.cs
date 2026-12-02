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

        if (!root.TryGetProperty(MarkerProperty, out var format) || format.GetInt32() != FormatVersion)
        {
            throw new JsonException($"The encrypted value has format '{format}', which this version cannot read.");
        }

        var algorithm = root.GetProperty(AlgorithmProperty).GetString();
        var keyVersion = root.GetProperty(KeyVersionProperty).GetInt32();

        return algorithm != Algorithm || keyVersion != KeyVersion
            ? throw new JsonException(
                $"The encrypted value uses algorithm '{algorithm}' with key version {keyVersion}, which this version " +
                "cannot read.")
            : new EncryptedField(
                root.GetProperty(SubjectProperty).GetString() ?? throw new JsonException("The encrypted value names no subject."),
                root.GetProperty(NonceProperty).GetBytesFromBase64(),
                root.GetProperty(SealedTextProperty).GetBytesFromBase64());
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
}
