using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;

internal sealed class PersonalDataMaterializationInterceptor : IMaterializationInterceptor
{
    private PersonalDataMaterializationInterceptor()
    {
    }

    public static PersonalDataMaterializationInterceptor Instance { get; } = new();

    public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        IPersonalDataProtector? protector = null;

        foreach (var property in PersonalDataColumns.MarkedOn(entity.GetType()))
        {
            var shadow = PersonalDataColumns.ShadowOf(property.Name);

            if (materializationData.EntityType.FindProperty(shadow) is null)
            {
                continue;
            }

            protector ??= materializationData.Context.GetService<IPersonalDataProtector>();

            PersonalDataColumns.Restore(
                entity,
                property,
                protector.Unprotect(property, materializationData.GetPropertyValue<string?>(shadow)));
        }

        return entity;
    }
}
