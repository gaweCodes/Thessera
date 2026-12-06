using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Privacy;

namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal sealed class PersonalDataContract
{
    private static readonly ConcurrentDictionary<Type, PersonalDataContract?> Contracts = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> Subjects = new();

    private readonly PropertyInfo _subject;

    private PersonalDataContract(PropertyInfo subject) => _subject = subject;

    public static PersonalDataContract? For(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return Contracts.GetOrAdd(type, Create);
    }

    public static bool InheritsItsSubject(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);

        return Array.Exists(properties, static property => property.IsDefined(typeof(PersonalDataAttribute), inherit: false))
            && !Array.Exists(properties, static property => property.IsDefined(typeof(DataSubjectAttribute), inherit: false));
    }

    public static string? SubjectIdOf(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var subject = Subjects.GetOrAdd(owner.GetType(), static type =>
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(static property => property.IsDefined(typeof(DataSubjectAttribute), inherit: false))
                .Take(2)
                .ToArray() is [var single] && SubjectIdFormatter.Supports(single.PropertyType)
                ? single
                : null);

        return subject is null ? null : SubjectIdFormatter.Format(subject.GetValue(owner));
    }

    public string? SubjectOf(object instance) => SubjectIdFormatter.Format(_subject.GetValue(instance));

    public static void EnsureFallbacksFit(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.IsDefined(typeof(PersonalDataAttribute), inherit: false))
            {
                EnsureFallbackFits(type, property);
            }
        }
    }

    private static PersonalDataContract? Create(Type type)
    {
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var personal = Array.FindAll(properties, static property => property.IsDefined(typeof(PersonalDataAttribute), inherit: false));

        if (personal.Length == 0)
        {
            return null;
        }

        var subjects = Array.FindAll(properties, static property => property.IsDefined(typeof(DataSubjectAttribute), inherit: false));

        if (subjects.Length != 1)
        {
            throw new InvalidOperationException(
                $"The type '{type}' marks {string.Join(", ", personal.Select(static property => property.Name))} as " +
                $"[PersonalData] but declares {subjects.Length} [DataSubject] properties. Exactly one public property " +
                "has to name whose data it is, because that subject's key encrypts the fields and erasing the subject " +
                "shreds them.");
        }

        var subject = subjects[0];

        if (!SubjectIdFormatter.Supports(subject.PropertyType))
        {
            throw new InvalidOperationException(
                $"The [DataSubject] property '{type}.{subject.Name}' has the type '{subject.PropertyType}', which has no " +
                "declared id format. The id names the subject's key in a store shared by every service, so its text " +
                "has to stay stable forever. Use a typed key, Guid, string, int or long.");
        }

        if (Array.IndexOf(personal, subject) >= 0)
        {
            throw new InvalidOperationException(
                $"The property '{type}.{subject.Name}' is both [DataSubject] and [PersonalData]. The subject's id is " +
                "what finds its key, so it cannot itself be encrypted with that key.");
        }

        foreach (var property in personal)
        {
            EnsureFallbackFits(type, property);
        }

        return new PersonalDataContract(subject);
    }

    private static void EnsureFallbackFits(Type type, PropertyInfo property)
    {
        var fallback = property.GetCustomAttribute<PersonalDataAttribute>(inherit: false)!.Fallback;

        if (fallback is null || property.PropertyType.IsInstanceOfType(fallback))
        {
            return;
        }

        try
        {
            var options = EntityKeyJsonOptions.Create();
            _ = JsonSerializer.SerializeToElement(fallback, fallback.GetType(), options).Deserialize(property.PropertyType, options);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"The fallback '{fallback}' of the [PersonalData] property '{type}.{property.Name}' cannot become a " +
                $"'{property.PropertyType}'. The fallback is what a reader sees once the subject is erased, so it has " +
                "to be a valid value of the property.",
                exception);
        }
    }
}
