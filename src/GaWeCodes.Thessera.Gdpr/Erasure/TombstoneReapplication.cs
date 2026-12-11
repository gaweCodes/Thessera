using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.Startup;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;

namespace GaWeCodes.Thessera.Gdpr.Erasure;

internal sealed class TombstoneReapplication(
    IDataSubjectKeyStore store,
    IWiringSnapshot wiring,
    IServiceScopeFactory scopes,
    TimeProvider time,
    TimeSpan retention) : IStartupCheck
{
    public StartupPhase Phase => StartupPhase.AfterHostedServicesStarted;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (wiring.RunsAsMaintenanceJob)
        {
            return;
        }

        await store.DeleteTombstonesErasedBeforeAsync(time.GetUtcNow() - retention, cancellationToken).ConfigureAwait(false);

        var tombstones = await store.GetTombstonesAsync(cancellationToken).ConfigureAwait(false);

        if (tombstones.Count == 0)
        {
            return;
        }

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

            foreach (var tombstone in tombstones)
            {
                await bus.PublishAsync(new EraseDataSubject(tombstone.SubjectId)).ConfigureAwait(false);
            }
        }
    }
}
