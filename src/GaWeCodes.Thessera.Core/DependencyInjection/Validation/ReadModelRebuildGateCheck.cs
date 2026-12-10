using GaWeCodes.Thessera.Core.DependencyInjection.Wiring;
using GaWeCodes.Thessera.Core.ReadModels;
using GaWeCodes.Thessera.Core.Startup;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Core.DependencyInjection.Validation;

internal sealed class ReadModelRebuildGateCheck(
    IServiceProvider provider,
    StagedRebuilderRegistry registry,
    ProvisioningSelection provisioning) : IStartupCheck
{
    public StartupPhase Phase => StartupPhase.BeforeHostedServicesStart;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (registry.IsEmpty)
        {
            return;
        }

        var gate = provider.GetService<IReadModelRebuildGate>() ?? throw new InvalidOperationException(
            $"A read model of {string.Join(", ", registry.AggregateNames.Select(static name => $"'{name}'"))} " +
            $"implements IStagedReadModelRebuilder, but no {nameof(IReadModelRebuildGate)} is registered. Its " +
            "projections are parked behind a durable marker while it rebuilds, and the marker needs a home that " +
            "every instance of the host sees. The EF Core store on PostgreSQL and the Marten store provide one; " +
            "select such a store, or implement IReadModelRebuilder instead.");

        await gate.EnsureSchemaAsync(provisioning.ProvisionsInfrastructure, cancellationToken).ConfigureAwait(false);
    }
}
