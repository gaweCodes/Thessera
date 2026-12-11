using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.Startup;

namespace GaWeCodes.Thessera.Gdpr.Pseudonyms;

internal sealed class PseudonymSecretsCheck(IWiringSnapshot wiring, Func<IPseudonymizer> pseudonymizer) : SynchronousStartupCheck
{
    public override StartupPhase Phase => StartupPhase.BeforeHostedServicesStart;

    protected override void Run()
    {
        if (wiring.RunsAsMaintenanceJob)
        {
            return;
        }

        _ = pseudonymizer();
    }
}
