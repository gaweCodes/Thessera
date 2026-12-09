using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Core.Startup;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Core.DependencyInjection.Validation;

internal sealed class ProcessedCommandLogPresenceCheck(IServiceCollection services) : SynchronousStartupCheck
{
    public override StartupPhase Phase => StartupPhase.BeforeHostedServicesStart;

    protected override void Run()
    {
        if (!services.Any(static descriptor => IsPolicyContract(descriptor.ServiceType)))
        {
            return;
        }

        var logKeys = services
            .Where(static descriptor => descriptor.ServiceType == typeof(IProcessedCommandLog))
            .Select(static descriptor => descriptor.ServiceKey)
            .ToList();

        var unprotected = services
            .Where(static descriptor => descriptor.ServiceType == typeof(IUnitOfWork))
            .Where(static descriptor => ImplementationTypeOf(descriptor) != typeof(NullUnitOfWork))
            .Where(descriptor => !logKeys.Contains(descriptor.ServiceKey))
            .Select(static descriptor => descriptor.ServiceKey is null ? "the unkeyed one" : $"'{descriptor.ServiceKey}'")
            .Distinct()
            .ToList();

        if (unprotected.Count == 0)
        {
            return;
        }

        throw new InvalidOperationException(
            "A domain-event policy is registered, but no IProcessedCommandLog sits next to the unit of work " +
            $"registered as {string.Join(", ", unprotected)}. A policy message that is retried would run every " +
            "command it decided again, the ones that already committed included, and nothing would report it. " +
            "Register an IProcessedCommandLog under the same key as the unit of work; the EF Core and Marten " +
            "stores register one themselves.");
    }

    private static bool IsPolicyContract(Type serviceType) =>
        serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(IDomainEventPolicy<>);

    private static Type? ImplementationTypeOf(ServiceDescriptor descriptor) =>
        descriptor.IsKeyedService
            ? descriptor.KeyedImplementationType ?? descriptor.KeyedImplementationInstance?.GetType()
            : descriptor.ResolveImplementationType();
}
