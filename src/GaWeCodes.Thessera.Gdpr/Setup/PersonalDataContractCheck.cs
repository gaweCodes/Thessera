using System.Reflection;
using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Core.Startup;
using GaWeCodes.Thessera.Gdpr.Encryption;

namespace GaWeCodes.Thessera.Gdpr.Setup;

internal sealed class PersonalDataContractCheck(
    DomainEventTypeRegistry registry,
    IWiringSnapshot wiring,
    bool owning) : SynchronousStartupCheck
{
    public override StartupPhase Phase => StartupPhase.BeforeHostedServicesStart;

    protected override void Run()
    {
        if (owning && !wiring.PersistenceSelected)
        {
            throw new InvalidOperationException(
                "UseGdpr owns the keys of data subjects, and erasing one sends its erase command through a durable " +
                "queue, which needs a store. Select UseEfCoreStateStore<TContext>(writeConnectionString) or " +
                "UseMartenEventStore(writeConnectionString) as well, or wire UseGdprReadOnly on a host that only " +
                "reads personal data another service owns.");
        }

        var assemblies = registry.NamesByType.Keys
            .Select(static type => type.Assembly)
            .Append(wiring.Subscription?.ConsumerAssembly)
            .OfType<Assembly>()
            .Distinct();

        foreach (var assembly in assemblies)
        {
            foreach (var type in assembly.GetTypes())
            {
                if (!type.IsGenericTypeDefinition && (type.IsClass || type.IsValueType))
                {
                    _ = PersonalDataContract.For(type);
                }
            }
        }
    }
}
