using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Core.Startup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored;

internal sealed class ProcessedCommandMappingCheck<TContext>(IServiceCollection services, IServiceProvider serviceProvider)
    : SynchronousStartupCheck
    where TContext : DbContext
{
    public override StartupPhase Phase => StartupPhase.BeforeHostedServicesStart;

    protected override void Run()
    {
        if (!services.Any(static descriptor => descriptor.ServiceType.IsGenericType
                && descriptor.ServiceType.GetGenericTypeDefinition() == typeof(IDomainEventPolicy<>)))
        {
            return;
        }

        using var scope = serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();

        if (context.Model.FindEntityType(typeof(ProcessedCommandRow)) is not null)
        {
            return;
        }

        throw new InvalidOperationException(
            $"'{typeof(TContext).Name}' does not map the processed-command table. The host registers a "
            + "domain-event policy, and a retried policy skips the commands that already committed by looking "
            + "them up in that table, which is written in the same transaction as the command's own changes. "
            + $"Call modelBuilder.{nameof(ProcessedCommandModelBuilderExtensions.MapThesseraProcessedCommands)}() "
            + $"in {typeof(TContext).Name}.OnModelCreating and add a migration that creates the table.");
    }
}
