using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Domain.Privacy;

namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal sealed class PersonalDataContributor(DataSubjectKeys keys) : IJsonSerializationContributor
{
    private static readonly MethodInfo CreateConverterDefinition =
        typeof(PersonalDataContributor).GetMethod(nameof(CreateConverter), BindingFlags.NonPublic | BindingFlags.Static)!;

    public void Apply(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.TypeInfoResolver = (options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver())
            .WithAddedModifier(Encrypt);
    }

    private static PersonalDataConverter<T> CreateConverter<T>(DataSubjectKeys keys, object? fallback) =>
        new(keys, fallback);

    private static bool IsEncrypted(JsonPropertyInfo property) =>
        property.CustomConverter?.GetType() is { IsGenericType: true } converterType
        && converterType.GetGenericTypeDefinition() == typeof(PersonalDataConverter<>);

    private void Encrypt(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object || PersonalDataContract.For(typeInfo.Type) is not { } contract)
        {
            return;
        }

        foreach (var property in typeInfo.Properties)
        {
            if (property.AttributeProvider is not MemberInfo member
                || member.GetCustomAttribute<PersonalDataAttribute>(inherit: false) is not { } marking
                || IsEncrypted(property))
            {
                continue;
            }

            property.CustomConverter = (JsonConverter)CreateConverterDefinition
                .MakeGenericMethod(property.PropertyType)
                .Invoke(null, [keys, marking.Fallback])!;

            if (property.Get is { } get)
            {
                property.Get = instance =>
                {
                    var value = get(instance);
                    SubjectScope.Current = value is null ? null : contract.SubjectOf(instance);
                    return value;
                };
            }
        }
    }
}
