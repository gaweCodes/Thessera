using System.Collections.Concurrent;
using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.ReadModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;

/// <summary>
/// Encrypts the <c>[PersonalData]</c> columns that still hold plaintext written before encryption was
/// turned on, in batches over every aggregate state the context maps.
/// </summary>
/// <typeparam name="TContext">The write context whose states are encrypted.</typeparam>
/// <param name="scopeFactory">Opens a fresh scope, and so a fresh context, for every batch.</param>
/// <remarks>
/// Registered with the EF Core state store; it needs <c>UseGdpr</c>. Every commit of an aggregate
/// already encrypts its plaintext, so this only reaches the rows nothing writes. It is idempotent: a row
/// that is already encrypted is left as it is, and running it again finds nothing to do. Plaintext of a
/// subject that was erased is overwritten so that it reads as erased, except on a host that only reads
/// keys, which cannot tell an erased subject from one without a key and leaves it as it is. The version
/// of a rewritten state is not raised, but still guards the write: a row a concurrent commit changed is
/// read again.
/// </remarks>
public sealed class PersonalDataBackfillRunner<TContext>(IServiceScopeFactory scopeFactory)
    where TContext : DbContext
{
    private const int MaxAttempts = 3;

    private static readonly ConcurrentDictionary<Type, StateBackfiller> Backfillers = new();

    /// <summary>
    /// Encrypts every plaintext <c>[PersonalData]</c> column of every aggregate state the context maps.
    /// </summary>
    /// <param name="cancellationToken">Cancels the run between batches; finished batches stay written.</param>
    /// <returns>The number of aggregate states that had a column rewritten.</returns>
    /// <exception cref="InvalidOperationException">No personal data protector is registered.</exception>
    /// <remarks>
    /// Rows are read in pages of their primary key. A row inserted or deleted while it runs can shift a
    /// page, so run it again until it returns zero when the application kept writing meanwhile.
    /// </remarks>
    public async Task<int> EncryptPlaintextAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<IEntityType> states;

        using (var scope = scopeFactory.CreateScope())
        {
            if (scope.ServiceProvider.GetServices<IPersonalDataProtector>().LastOrDefault() is null)
            {
                throw new InvalidOperationException(
                    "No personal data protector is registered, so there is nothing to encrypt plaintext with. " +
                    "Call UseGdpr before running the backfill.");
            }

            states = [.. scope.ServiceProvider.GetRequiredService<TContext>().Model
                .GetEntityTypes()
                .Where(static entityType => !entityType.IsOwned()
                    && PersonalDataColumns.IsAggregateState(entityType.ClrType)
                    && HoldsPersonalData(entityType, []))];
        }

        var rewritten = 0;

        foreach (var state in states)
        {
            var backfiller = Backfillers.GetOrAdd(
                state.ClrType,
                static type => (StateBackfiller)Activator.CreateInstance(
                    typeof(StateBackfiller<>).MakeGenericType(typeof(TContext), type))!);

            rewritten += await backfiller.BackfillAsync(
                this,
                [.. state.FindPrimaryKey()!.Properties.Select(static key => key.Name)],
                cancellationToken).ConfigureAwait(false);
        }

        return rewritten;
    }

    private static bool HoldsPersonalData(IEntityType entityType, HashSet<IEntityType> visited) =>
        visited.Add(entityType)
        && (entityType.GetProperties().Any(static property =>
                property.FindAnnotation(PersonalDataColumns.MarkedPropertyAnnotation) is not null)
            || entityType.GetNavigations().Any(navigation =>
                !navigation.IsOnDependent && HoldsPersonalData(navigation.TargetEntityType, visited)));

    private async Task<int> BackfillStateAsync<TState>(string[] keys, CancellationToken cancellationToken)
        where TState : class
    {
        var rewritten = 0;

        for (var offset = 0; ; offset += ReadModelRebuildWriter.BatchSize)
        {
            var (read, written) = await BackfillPageAsync<TState>(keys, offset, cancellationToken).ConfigureAwait(false);
            rewritten += written;

            if (read < ReadModelRebuildWriter.BatchSize)
            {
                return rewritten;
            }
        }
    }

    private async Task<(int Read, int Written)> BackfillPageAsync<TState>(
        string[] keys,
        int offset,
        CancellationToken cancellationToken)
        where TState : class
    {
        for (var attempt = 1; ; attempt++)
        {
            using var scope = scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<TContext>();
            var protector = scope.ServiceProvider.GetServices<IPersonalDataProtector>().Last();

            var query = context.Set<TState>().OrderBy(state => EF.Property<object>(state, keys[0]));

            for (var index = 1; index < keys.Length; index++)
            {
                var key = keys[index];
                query = query.ThenBy(state => EF.Property<object>(state, key));
            }

            var page = await query
                .Skip(offset)
                .Take(ReadModelRebuildWriter.BatchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var written = page.Count(state => PersonalDataColumns.Protect(context.Entry(state), protector));

            if (written == 0)
            {
                return (page.Count, 0);
            }

            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return (page.Count, written);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
            }
        }
    }

    private abstract class StateBackfiller
    {
        public abstract Task<int> BackfillAsync(
            PersonalDataBackfillRunner<TContext> runner,
            string[] keys,
            CancellationToken cancellationToken);
    }

    private sealed class StateBackfiller<TState> : StateBackfiller
        where TState : class
    {
        public override Task<int> BackfillAsync(
            PersonalDataBackfillRunner<TContext> runner,
            string[] keys,
            CancellationToken cancellationToken) =>
            runner.BackfillStateAsync<TState>(keys, cancellationToken);
    }
}
