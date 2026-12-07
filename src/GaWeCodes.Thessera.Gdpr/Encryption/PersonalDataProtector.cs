using System.Buffers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Privacy;

namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal sealed class PersonalDataProtector(DataSubjectKeys keys) : IPersonalDataProtector
{
    private static readonly JsonSerializerOptions Options = EntityKeyJsonOptions.Create();

    public bool IsProtected(object owner, string? storedValue)
    {
        ArgumentNullException.ThrowIfNull(owner);

        return storedValue is null
            || (TryReadField(Encoding.UTF8.GetBytes(storedValue)) is { } field
                && string.Equals(field.SubjectId, PersonalDataContract.SubjectIdOf(owner), StringComparison.Ordinal));
    }

    public string? Protect(object owner, PropertyInfo member, object? value)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(member);

        if (value is null)
        {
            return null;
        }

        var subjectId = RequireSubject(owner, member);

        return Seal(keys.ForWriting(subjectId), subjectId, member, value);
    }

    public bool TryReseal(object owner, PropertyInfo member, object? value, out string? storedValue)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(member);

        storedValue = null;

        if (value is null)
        {
            return true;
        }

        var subjectId = RequireSubject(owner, member);

        if (!keys.OwnsKeys)
        {
            if (keys.ForReading(subjectId) is not { } key)
            {
                return false;
            }

            storedValue = Seal(key, subjectId, member, value);
            return true;
        }

        try
        {
            storedValue = Seal(keys.ForWriting(subjectId), subjectId, member, value);
        }
        catch (DataSubjectErasedException)
        {
            var discarded = PersonalDataCipher.CreateKey();

            try
            {
                storedValue = Seal(discarded, subjectId, member, value);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(discarded);
            }
        }

        return true;
    }

    public object? Unprotect(PropertyInfo member, string? storedValue)
    {
        ArgumentNullException.ThrowIfNull(member);

        if (storedValue is null)
        {
            return null;
        }

        var bytes = Encoding.UTF8.GetBytes(storedValue);

        return TryReadField(bytes) is { } field
            ? Decrypt(member, field)
            : ReadPlaintext(member, storedValue, bytes);
    }

    private static string RequireSubject(object owner, PropertyInfo member) =>
        PersonalDataContract.SubjectIdOf(owner) ?? throw new InvalidOperationException(
            $"The [PersonalData] property '{member.DeclaringType}.{member.Name}' is being written without a data " +
            $"subject. The subject's key encrypts the value, so the [DataSubject] property of '{owner.GetType()}' " +
            "must have a value.");

    private static string Seal(byte[] key, string subjectId, PropertyInfo member, object? value)
    {
        var (nonce, sealedText) = PersonalDataCipher.Encrypt(
            key,
            subjectId,
            JsonSerializer.SerializeToUtf8Bytes(value, member.PropertyType, Options));

        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            new EncryptedField(subjectId, nonce, sealedText).WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static EncryptedField? TryReadField(byte[] bytes)
    {
        try
        {
            var reader = new Utf8JsonReader(bytes);

            return !reader.Read() || !EncryptedField.IsAt(reader) ? null : EncryptedField.ReadFrom(ref reader);
        }
        catch (JsonException) when (!LooksLikeField(bytes))
        {
            return null;
        }
    }

    private static bool LooksLikeField(byte[] bytes) =>
        bytes.AsSpan().IndexOf("\"$pd\""u8) >= 0;

    private static object? ReadPlaintext(PropertyInfo property, string storedValue, byte[] bytes)
    {
        var type = property.PropertyType;

        if (type == typeof(string))
        {
            return storedValue;
        }

        try
        {
            return JsonSerializer.Deserialize(bytes, type, Options);
        }
        catch (JsonException)
        {
            return JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(storedValue, Options), type, Options);
        }
    }

    private static object? Fallback(PropertyInfo property)
    {
        var type = property.PropertyType;
        var fallback = property.GetCustomAttribute<PersonalDataAttribute>(inherit: false)?.Fallback;

        return fallback switch
        {
            null => type.IsValueType ? Activator.CreateInstance(type) : null,
            _ when type.IsInstanceOfType(fallback) => fallback,
            _ => JsonSerializer.SerializeToElement(fallback, fallback.GetType(), Options).Deserialize(type, Options),
        };
    }

    private object? Decrypt(PropertyInfo property, EncryptedField field)
    {
        var key = keys.ForReading(field.SubjectId);

        return key is null
            ? Fallback(property)
            : JsonSerializer.Deserialize(
                PersonalDataCipher.Decrypt(key, field.SubjectId, field.Nonce, field.SealedText),
                property.PropertyType,
                Options);
    }
}
