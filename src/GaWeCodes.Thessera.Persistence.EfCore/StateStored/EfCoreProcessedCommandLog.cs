using GaWeCodes.Thessera.Core.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored;

internal sealed class EfCoreProcessedCommandLog<TContext>(TContext context) : IProcessedCommandLog
    where TContext : DbContext
{
    private DbSet<ProcessedCommandRow> Rows => context.Set<ProcessedCommandRow>();

    public Task<bool> ContainsAsync(Guid commandId, CancellationToken cancellationToken) =>
        Rows.AsNoTracking().AnyAsync(row => row.CommandId == commandId, cancellationToken);

    public void Record(Guid commandId, DateTimeOffset processedAt) =>
        Rows.Add(new ProcessedCommandRow { CommandId = commandId, ProcessedAt = processedAt.ToUniversalTime() });

    public async Task RefreshAsync(Guid commandId, DateTimeOffset processedAt, CancellationToken cancellationToken)
    {
        var latest = processedAt.ToUniversalTime();

        await Rows
            .Where(row => row.CommandId == commandId && row.ProcessedAt < latest)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ProcessedAt, latest), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task PurgeAsync(DateTimeOffset processedBefore, CancellationToken cancellationToken)
    {
        if (context.Model.FindEntityType(typeof(ProcessedCommandRow)) is null)
        {
            return;
        }

        var cutoff = processedBefore.ToUniversalTime();

        await Rows.Where(row => row.ProcessedAt < cutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
