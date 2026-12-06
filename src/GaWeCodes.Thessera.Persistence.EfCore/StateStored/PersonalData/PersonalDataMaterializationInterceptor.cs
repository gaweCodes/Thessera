using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;

internal sealed class PersonalDataMaterializationInterceptor(IPersonalDataProtector protector) : IMaterializationInterceptor
{
    public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        foreach (var property in PersonalDataColumns.MarkedOn(entity.GetType()))
        {
            var shadow = PersonalDataColumns.ShadowOf(property.Name);

            if (materializationData.EntityType.FindProperty(shadow) is null)
            {
                continue;
            }

            PersonalDataColumns.Restore(
                entity,
                property,
                protector.Unprotect(property, materializationData.GetPropertyValue<string?>(shadow)));
        }

        return entity;
    }
}
