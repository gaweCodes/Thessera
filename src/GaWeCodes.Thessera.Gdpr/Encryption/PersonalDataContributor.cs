using System.Collections.Concurrent;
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

    private static readonly ConcurrentDictionary<Type, Func<DataSubjectKeys, object?, JsonConverter>> ConverterFactories = new();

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

        var encrypted = false;

        foreach (var property in typeInfo.Properties)
        {
            if (property.AttributeProvider is not MemberInfo member
                || member.GetCustomAttribute<PersonalDataAttribute>(inherit: false) is not { } marking
                || IsEncrypted(property))
            {
                continue;
            }

            property.CustomConverter = ConverterFactories.GetOrAdd(
                property.PropertyType,
                static type => CreateConverterDefinition
                    .MakeGenericMethod(type)
                    .CreateDelegate<Func<DataSubjectKeys, object?, JsonConverter>>())(keys, marking.Fallback);

            encrypted = true;
        }

        if (!encrypted)
        {
            return;
        }

        var onSerializing = typeInfo.OnSerializing;
        typeInfo.OnSerializing = instance =>
        {
            onSerializing?.Invoke(instance);
            SubjectScope.Enter(contract, instance);
        };

        var onSerialized = typeInfo.OnSerialized;
        typeInfo.OnSerialized = instance =>
        {
            SubjectScope.Leave();
            onSerialized?.Invoke(instance);
        };
    }
}
