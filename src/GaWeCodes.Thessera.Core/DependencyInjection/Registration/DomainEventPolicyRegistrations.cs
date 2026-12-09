using GaWeCodes.Thessera.Application.DomainEvents;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Core.DependencyInjection.Registration;

internal static class DomainEventPolicyRegistrations
{
    public static bool AnyIn(IServiceCollection services) =>
        services.Any(static descriptor => descriptor.ServiceType.IsGenericType
            && descriptor.ServiceType.GetGenericTypeDefinition() == typeof(IDomainEventPolicy<>));
}
