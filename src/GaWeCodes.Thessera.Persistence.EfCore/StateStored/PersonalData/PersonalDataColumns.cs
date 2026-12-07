using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Privacy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;

internal static class PersonalDataColumns
{
    public const string MarkedPropertyAnnotation = "Thessera:PersonalData";

    private const string ShadowSuffix = "__personal";

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Marked = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> Subjects = new();
    private static readonly ConcurrentDictionary<(Type Type, string Name), byte> Parameters = new();
    private static readonly ConditionalWeakTable<object, Snapshot> Snapshots = new();

    public static PropertyInfo[] MarkedOn(Type type) => Marked.GetOrAdd(type, static type => Array.FindAll(
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance),
        static property => property.IsDefined(typeof(PersonalDataAttribute), inherit: false)));

    public static string ShadowOf(string propertyName) => propertyName + ShadowSuffix;

    public static bool IsAggregateState(Type clrType)
    {
        for (var current = clrType.BaseType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(AggregateState<,>))
            {
                return true;
            }
        }

        return false;
    }

    public static bool CanAssign(PropertyInfo property) =>
        property.SetMethod is not null || BackingFieldOf(property) is not null;

    public static void RegisterParameter(Type parameterType, string parameterName) =>
        Parameters.TryAdd((parameterType, parameterName.ToUpperInvariant()), 0);

    public static bool IsParameter(Type parameterType, string parameterName) =>
        Parameters.ContainsKey((parameterType, parameterName.ToUpperInvariant()));

    public static bool DeclaresSubject(Type type) => SubjectPropertyOf(type) is not null;

    public static void Restore(object entity, PropertyInfo property, object? value)
    {
        Assign(entity, property, value);
        Snapshots.GetValue(entity, static _ => new Snapshot()).Values[property.Name] = Copy(value);
    }

    public static void CopyMarked(EntityEntry tracked, object state)
    {
        if (ReferenceEquals(tracked.Entity, state))
        {
            return;
        }

        foreach (var property in MarkedOn(state.GetType()))
        {
            if (tracked.Metadata.FindProperty(ShadowOf(property.Name)) is not null)
            {
                Assign(tracked.Entity, property, property.GetValue(state));
            }
        }
    }

    public static bool Protect(EntityEntry tracked, IPersonalDataProtector protector) =>
        Protect(tracked, tracked.Entity, protector);

    private static bool Protect(EntityEntry tracked, object subjectOwner, IPersonalDataProtector protector)
    {
        var entity = tracked.Entity;
        var owner = DeclaresSubject(entity.GetType()) ? entity : subjectOwner;
        var rewritten = ProtectColumns(tracked, owner, protector);

        foreach (var navigation in tracked.Navigations)
        {
            if (navigation.Metadata is not INavigation { IsOnDependent: false })
            {
                continue;
            }

            if (navigation is CollectionEntry collection)
            {
                foreach (var child in collection.CurrentValue ?? Array.Empty<object>())
                {
                    if (collection.FindEntry(child) is { } childEntry)
                    {
                        rewritten |= Protect(childEntry, owner, protector);
                    }
                }
            }
            else if (((ReferenceEntry)navigation).TargetEntry is { } target)
            {
                rewritten |= Protect(target, owner, protector);
            }
        }

        return rewritten;
    }

    private static bool ProtectColumns(EntityEntry tracked, object owner, IPersonalDataProtector protector)
    {
        var entity = tracked.Entity;
        var marked = MarkedOn(entity.GetType());
        var rewritten = false;

        if (marked.Length == 0)
        {
            return rewritten;
        }

        var snapshot = Snapshots.GetValue(entity, static _ => new Snapshot());

        foreach (var property in marked)
        {
            var shadow = ShadowOf(property.Name);

            if (tracked.Metadata.FindProperty(shadow) is null)
            {
                continue;
            }

            var column = tracked.Property(shadow);
            var value = property.GetValue(entity);

            if (snapshot.Values.TryGetValue(property.Name, out var loaded) && Unchanged(loaded, value))
            {
                var stored = tracked.State == EntityState.Added ? null : (string?)column.OriginalValue;

                if (protector.IsProtected(owner, stored))
                {
                    continue;
                }

                if (!protector.TryReseal(owner, property, value, out var resealed))
                {
                    continue;
                }

                column.CurrentValue = resealed;
            }
            else
            {
                column.CurrentValue = protector.Protect(owner, property, value);
            }

            snapshot.Values[property.Name] = Copy(value);
            rewritten = true;
        }

        return rewritten;
    }

    private static object? Copy(object? value) => value is byte[] bytes ? bytes.ToArray() : value;

    private static bool Unchanged(object? loaded, object? value) =>
        loaded is byte[] before && value is byte[] after
            ? before.AsSpan().SequenceEqual(after)
            : Equals(loaded, value);

    private static void Assign(object entity, PropertyInfo property, object? value)
    {
        if (property.SetMethod is not null)
        {
            property.SetValue(entity, value);
            return;
        }

        BackingFieldOf(property)!.SetValue(entity, value);
    }

    private static FieldInfo? BackingFieldOf(PropertyInfo property) =>
        property.DeclaringType?.GetField(
            $"<{property.Name}>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic);

    private static PropertyInfo? SubjectPropertyOf(Type type) =>
        Subjects.GetOrAdd(type, static type => Array.Find(
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance),
            static property => property.IsDefined(typeof(DataSubjectAttribute), inherit: false)));

    private sealed class Snapshot
    {
        public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);
    }
}
