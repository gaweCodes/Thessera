using System.Text.Json;
using System.Text.Json.Serialization;

namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal sealed class PersonalDataConverter<T>(DataSubjectKeys keys, object? fallback) : JsonConverter<T>
{
    public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (!EncryptedField.IsAt(reader))
        {
            return JsonSerializer.Deserialize<T>(ref reader, options);
        }

        var field = EncryptedField.ReadFrom(ref reader);
        var key = keys.ForReading(field.SubjectId);

        return key is null
            ? Fallback(options)
            : JsonSerializer.Deserialize<T>(
                PersonalDataCipher.Decrypt(key, field.SubjectId, field.Nonce, field.SealedText),
                options);
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        var subjectId = SubjectScope.CurrentSubjectId ?? throw new InvalidOperationException(
            $"A [PersonalData] value of type '{typeof(T)}' is being written without a data subject. The subject's key " +
            "encrypts the value, so the [DataSubject] property of the same object must have a value.");

        var key = keys.ForWriting(subjectId);
        var (nonce, sealedText) = PersonalDataCipher.Encrypt(
            key,
            subjectId,
            JsonSerializer.SerializeToUtf8Bytes(value, options));

        new EncryptedField(subjectId, nonce, sealedText).WriteTo(writer);
    }

    private T? Fallback(JsonSerializerOptions options) => fallback switch
    {
        null => default,
        T typed => typed,
        _ => JsonSerializer.SerializeToElement(fallback, fallback.GetType(), options).Deserialize<T>(options),
    };
}
