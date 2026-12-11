using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.Startup;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Gdpr.Pseudonyms;

internal sealed class KeyedPseudonymsFeatureAdapter(int currentSecretVersion, IReadOnlyDictionary<int, string> secrets) : IFeatureAdapter
{
    public string Description => "UseKeyedPseudonyms";

    public void Register(FeatureRegistrationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Services.AddSingleton<IPseudonymizer>(_ => HmacPseudonymizer.Create(currentSecretVersion, secrets));
        context.Services.AddSingleton<IStartupCheck>(provider => new PseudonymSecretsCheck(
            provider.GetRequiredService<IWiringSnapshot>(),
            provider.GetRequiredService<IPseudonymizer>));
    }
}
