using Microsoft.EntityFrameworkCore.Metadata;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;

internal sealed class PersonalDataParameterBindingFactory : IParameterBindingFactory
{
    public bool CanBind(Type parameterType, string parameterName) =>
        PersonalDataColumns.IsParameter(parameterType, parameterName);

    public ParameterBinding Bind(IMutableEntityType entityType, Type parameterType, string parameterName) =>
        Bind((IReadOnlyEntityType)entityType, parameterType, parameterName);

    public ParameterBinding Bind(IConventionEntityType entityType, Type parameterType, string parameterName) =>
        Bind((IReadOnlyEntityType)entityType, parameterType, parameterName);

    public ParameterBinding Bind(IReadOnlyEntityType entityType, Type parameterType, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        var marked = Array.Find(
            PersonalDataColumns.MarkedOn(entityType.ClrType),
            property => property.PropertyType == parameterType
                && string.Equals(property.Name, parameterName, StringComparison.OrdinalIgnoreCase));

        return marked is not null && entityType.FindProperty(PersonalDataColumns.ShadowOf(marked.Name)) is not null
            ? new PersonalDataParameterBinding(parameterType)
            : null!;
    }
}
