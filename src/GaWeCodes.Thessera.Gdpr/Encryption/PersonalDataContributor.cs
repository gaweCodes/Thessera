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
    private static readonly ConcurrentDictionary<Type, ConverterFactory> ConverterFactories = new();

    public void Apply(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.TypeInfoResolver = (options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver())
            .WithAddedModifier(Encrypt);
    }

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
                static type => (ConverterFactory)Activator.CreateInstance(
                    typeof(ConverterFactory<>).MakeGenericType(type))!)
                .Create(keys, marking.Fallback);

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

    private abstract class ConverterFactory
    {
        public abstract JsonConverter Create(DataSubjectKeys keys, object? fallback);
    }

    private sealed class ConverterFactory<T> : ConverterFactory
    {
        public override JsonConverter Create(DataSubjectKeys keys, object? fallback) =>
            new PersonalDataConverter<T>(keys, fallback);
    }
}
