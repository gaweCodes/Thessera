using System.Reflection;
using GaWeCodes.Thessera.Application.IntegrationEvents;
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

        var types = assemblies
            .SelectMany(static assembly => assembly.GetTypes())
            .Where(static type => !type.IsGenericTypeDefinition && (type.IsClass || type.IsValueType))
            .ToList();

        var events = ReachableFrom(registry.NamesByType.Keys
            .Concat(types.Where(static type => typeof(IIntegrationEvent).IsAssignableFrom(type))));

        foreach (var type in types.Concat(events).Distinct())
        {
            if (!events.Contains(type) && PersonalDataContract.InheritsItsSubject(type))
            {
                PersonalDataContract.EnsureFallbacksFit(type);
                continue;
            }

            _ = PersonalDataContract.For(type);
        }
    }

    private static HashSet<Type> ReachableFrom(IEnumerable<Type> roots)
    {
        var reached = new HashSet<Type>();
        var pending = new Stack<Type>(roots);

        while (pending.TryPop(out var type))
        {
            if (type.IsGenericTypeDefinition || type.IsPrimitive || type == typeof(string) || !reached.Add(type))
            {
                continue;
            }

            if (type.GetElementType() is { } element)
            {
                pending.Push(element);
            }

            foreach (var argument in type.IsGenericType ? type.GetGenericArguments() : [])
            {
                pending.Push(argument);
            }

            if (type.Namespace is "System" || type.Namespace?.StartsWith("System.", StringComparison.Ordinal) == true)
            {
                continue;
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                pending.Push(property.PropertyType);
            }
        }

        return reached;
    }
}
