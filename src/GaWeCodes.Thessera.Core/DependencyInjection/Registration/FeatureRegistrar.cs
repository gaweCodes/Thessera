using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.DependencyInjection.Wiring;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Core.DependencyInjection.Registration;

internal sealed class FeatureRegistrar(IServiceCollection services, ProvisioningSelection provisioning)
{
    private readonly Dictionary<Type, string> _selected = [];

    public void Use(IFeatureAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);

        if (_selected.TryGetValue(adapter.GetType(), out var existing))
        {
            throw new InvalidOperationException(
                $"The feature {adapter.Description} was selected although {existing} already selected the same " +
                "feature. A feature is wired once per host; registering it twice would leave two competing sets " +
                "of its services. Remove one of the calls.");
        }

        _selected.Add(adapter.GetType(), adapter.Description);
        adapter.Register(new FeatureRegistrationContext(services, () => provisioning.ProvisionsInfrastructure));
    }
}
