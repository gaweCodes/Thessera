using Microsoft.EntityFrameworkCore.Metadata;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;

internal sealed class PersonalDataParameterBindingFactory(PersonalDataParameterRegistry parameters) : IParameterBindingFactory
{
    public bool CanBind(Type parameterType, string parameterName) =>
        parameters.Contains(parameterType, parameterName);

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
            : throw new InvalidOperationException(
                $"The constructor parameter '{parameterName}' of '{entityType.ClrType}' has the type and name of a "
                + "[PersonalData] constructor parameter of another entity type in this model, but "
                + $"'{entityType.ClrType}' maps no encrypted column for it. Bind the parameter to a property of "
                + "its own type, or rename it so the names no longer collide.");
    }
}
