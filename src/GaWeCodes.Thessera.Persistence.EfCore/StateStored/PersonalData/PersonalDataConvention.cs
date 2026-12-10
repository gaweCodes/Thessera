using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;

internal sealed class PersonalDataConvention(PersonalDataParameterRegistry parameters) : IModelFinalizingConvention
{
    public void ProcessModelFinalizing(
        IConventionModelBuilder modelBuilder,
        IConventionContext<IConventionModelBuilder> context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        var offenses = new List<string>();

        foreach (var (entityType, subjectAbove) in PartsOfAggregateStates((IMutableModel)modelBuilder.Metadata))
        {
            if (entityType.IsMappedToJson())
            {
                RefuseAny(entityType, "is stored inside a JSON column, where it has no column of its own", offenses);
            }
            else
            {
                Replace(entityType, subjectAbove || PersonalDataColumns.DeclaresSubject(entityType.ClrType), offenses);
            }

            foreach (var complexProperty in entityType.GetComplexProperties())
            {
                RefuseComplex(complexProperty.ComplexType, offenses);
            }
        }

        if (offenses.Count > 0)
        {
            throw new InvalidOperationException(
                "Aggregate state mapping validation failed at startup. A [PersonalData] property of an aggregate state "
                + "or of a part it holds is stored encrypted under its data subject's key, in a column of its own: the "
                + "ciphertext is random, so it can never be used to find, sort or constrain a row, and the type itself "
                + "or a type holding it names the subject. Keep a pseudonym beside the value where a lookup needs one: "
                + $"{string.Join("; ", offenses)}.");
        }
    }

    private static Dictionary<IMutableEntityType, bool> PartsOfAggregateStates(IMutableModel model)
    {
        var parts = new Dictionary<IMutableEntityType, bool>();
        var pending = new Queue<(IMutableEntityType EntityType, bool SubjectAbove)>();

        foreach (var entityType in model.GetEntityTypes())
        {
            if (!entityType.IsOwned() && PersonalDataColumns.IsAggregateState(entityType.ClrType))
            {
                pending.Enqueue((entityType, false));
            }
        }

        while (pending.TryDequeue(out var part))
        {
            if (parts.TryGetValue(part.EntityType, out var known) && (!known || part.SubjectAbove))
            {
                continue;
            }

            parts[part.EntityType] = part.SubjectAbove;
            var subjectBelow = part.SubjectAbove || PersonalDataColumns.DeclaresSubject(part.EntityType.ClrType);

            foreach (var navigation in part.EntityType.GetNavigations())
            {
                if (!navigation.IsOnDependent)
                {
                    pending.Enqueue((navigation.TargetEntityType, subjectBelow));
                }
            }
        }

        return parts;
    }

    private void Replace(IMutableEntityType entityType, bool hasSubject, List<string> offenses)
    {
        var replaceable = new List<(System.Reflection.PropertyInfo Marked, IMutableProperty Property)>();

        foreach (var marked in PersonalDataColumns.MarkedOn(entityType.ClrType))
        {
            var name = Describe(entityType, marked.Name);

            if (entityType.FindNavigation(marked.Name) is not null || entityType.FindComplexProperty(marked.Name) is not null)
            {
                offenses.Add($"{name} does not map to a single column");
                continue;
            }

            if (entityType.FindProperty(marked.Name) is not { } property || property.DeclaringType != entityType)
            {
                continue;
            }

            var before = offenses.Count;

            if (property.IsKey())
            {
                offenses.Add($"{name} is part of a key");
            }

            if (property.IsForeignKey())
            {
                offenses.Add($"{name} is part of a foreign key");
            }

            if (property.IsIndex())
            {
                offenses.Add($"{name} is part of an index");
            }

            if (property.IsConcurrencyToken)
            {
                offenses.Add($"{name} is a concurrency token");
            }

            if (!hasSubject)
            {
                offenses.Add($"{name} has no [DataSubject] on its own type or on a type holding it");
            }

            if (!PersonalDataColumns.CanAssign(marked))
            {
                offenses.Add($"{name} has no setter to restore the decrypted value through; an init accessor is enough");
            }

            if (offenses.Count == before)
            {
                replaceable.Add((marked, property));
            }
        }

        foreach (var (marked, property) in replaceable)
        {
            var columnName = property.FindAnnotation(RelationalAnnotationNames.ColumnName)?.Value as string;
            var isNullable = property.IsNullable;

            entityType.RemoveProperty(property);
            entityType.AddIgnored(marked.Name);

            var shadow = entityType.AddProperty(PersonalDataColumns.ShadowOf(marked.Name), typeof(string));
            shadow.IsNullable = isNullable;
            shadow.SetAnnotation(PersonalDataColumns.MarkedPropertyAnnotation, marked.Name);

            if (columnName is not null)
            {
                shadow.SetColumnName(columnName);
            }

            parameters.Register(marked.PropertyType, marked.Name);
        }
    }

    private static void RefuseAny(IMutableEntityType entityType, string reason, List<string> offenses)
    {
        foreach (var marked in PersonalDataColumns.MarkedOn(entityType.ClrType))
        {
            if (entityType.FindProperty(marked.Name) is not null
                || entityType.FindNavigation(marked.Name) is not null
                || entityType.FindComplexProperty(marked.Name) is not null)
            {
                offenses.Add($"{Describe(entityType, marked.Name)} {reason}");
            }
        }
    }

    private static void RefuseComplex(IMutableComplexType complexType, List<string> offenses)
    {
        foreach (var marked in PersonalDataColumns.MarkedOn(complexType.ClrType))
        {
            if (complexType.FindProperty(marked.Name) is not null || complexType.FindComplexProperty(marked.Name) is not null)
            {
                offenses.Add($"{Describe(complexType, marked.Name)} sits in a complex type, which has no shadow column to hold its ciphertext");
            }
        }

        foreach (var nested in complexType.GetComplexProperties())
        {
            RefuseComplex(nested.ComplexType, offenses);
        }
    }

    private static string Describe(IReadOnlyTypeBase type, string propertyName) => $"'{type.ClrType.Name}.{propertyName}'";
}
