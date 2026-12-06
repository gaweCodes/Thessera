using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;

internal sealed class PersonalDataParameterBinding(Type parameterType) : ParameterBinding(parameterType)
{
    public override Expression BindToParameter(ParameterBindingInfo bindingInfo) => Expression.Default(ParameterType);

    public override ParameterBinding With(IPropertyBase[] consumedProperties) => new PersonalDataParameterBinding(ParameterType);
}
