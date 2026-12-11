using GaWeCodes.Thessera;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Persistence.EfCore.ReadModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;

namespace StateStored;

public sealed class StateStoredApplication : IAsyncDisposable
{
    public const string DefaultConnectionString = "Host=localhost;Port=5432;Database=thessera_state_stored_example;Username=postgres;Password=postgres";

    private readonly IHost _host;

    private StateStoredApplication(IHost host) => _host = host;

    public static async Task<StateStoredApplication> StartAsync(string? connectionString = null, CancellationToken cancellationToken = default)
    {
        var selectedConnectionString = string.IsNullOrWhiteSpace(connectionString)
            ? DefaultConnectionString
            : connectionString;

        await RunMigrationJobAsync(selectedConnectionString, cancellationToken).ConfigureAwait(false);

        var builder = CreateHostBuilder();
        builder.AddThessera(options => Compose(options, selectedConnectionString));

        var host = builder.Build();
        await host.StartAsync(cancellationToken).ConfigureAwait(false);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ReadingDbContext>();
        var maxId = (await context.Readings
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false))
            .Select(state => state.Id.Value)
            .DefaultIfEmpty(0)
            .Max();
        scope.ServiceProvider.GetRequiredService<IReadingIdSequence>().Initialize(maxId);

        var application = new StateStoredApplication(host);

        // The read model lives only in memory, so it starts empty on every process start
        // regardless of what is already in the write table - catch it up before anyone lists.
        await application.RebuildReadModelAsync(cancellationToken).ConfigureAwait(false);

        return application;
    }

    public Task<Result<ReadingOperationResponse>> CreateAsync(int value, CancellationToken cancellationToken = default) =>
        MutateAsync(new CreateReading(value), cancellationToken);

    public Task<Result<ReadingListResponse>> ListAsync(CancellationToken cancellationToken = default) =>
        SendAsync(new ListReadings(), cancellationToken);

    public Task<Result<ReadingOperationResponse>> UpdateAsync(int id, int value, CancellationToken cancellationToken = default) =>
        MutateAsync(new UpdateReading(id, value), cancellationToken);

    public Task<Result<ReadingOperationResponse>> DeleteAsync(int id, CancellationToken cancellationToken = default) =>
        MutateAsync(new DeleteReading(id), cancellationToken);

    /// <summary>
    /// Clears and re-reads every current <see cref="Reading"/> row into the read model. Called once
    /// at startup and after every successful mutation; a real system with a larger read model would
    /// instead catch up incrementally or on a schedule, but a full rebuild is cheap enough here to
    /// double as the demonstration of <c>StateStoredReadModelRebuildRunner{TContext}</c>.
    /// </summary>
    public Task RebuildReadModelAsync(CancellationToken cancellationToken = default) =>
        _host.Services
            .GetRequiredService<StateStoredReadModelRebuildRunner<ReadingDbContext>>()
            .RebuildAsync<Reading, ReadingId, ReadingState>(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync().ConfigureAwait(false);
        _host.Dispose();
    }

    private static async Task RunMigrationJobAsync(string connectionString, CancellationToken cancellationToken)
    {
        var builder = CreateHostBuilder();
        builder.AddThessera(options => Compose(options, connectionString)
            .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
            .RunAsMaintenanceJob());

        using var job = builder.Build();
        await job.StartAsync(cancellationToken).ConfigureAwait(false);

        using (var scope = job.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ReadingDbContext>().Database.ExecuteSqlRawAsync(
                """
                create table if not exists readings (
                    id integer primary key,
                    value integer not null,
                    created_at timestamp with time zone not null,
                    updated_at timestamp with time zone null,
                    is_deleted boolean not null,
                    deleted_at timestamp with time zone null,
                    version bigint not null
                )
                """,
                cancellationToken).ConfigureAwait(false);
        }

        await job.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private static HostApplicationBuilder CreateHostBuilder()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<IReadingIdSequence, ReadingIdSequence>();
        builder.Services.AddSingleton<IReadingReadModelStore, ReadingReadModelStore>();
        return builder;
    }

    private static ThesseraOptions Compose(ThesseraOptions options, string connectionString) => options
        .AddHandlersFrom(typeof(StateStoredApplication).Assembly)
        .AddDomainEventsFrom(typeof(Reading).Assembly)
        .UseEfCoreStateStore<ReadingDbContext>(connectionString)
        .CustomizeWolverine(wolverine =>
        {
            wolverine.Durability.Mode = DurabilityMode.Solo;
            wolverine.ApplicationAssembly = typeof(StateStoredApplication).Assembly;
        });

    private async Task<Result<ReadingOperationResponse>> MutateAsync(
        ICommand<ReadingOperationResponse> command,
        CancellationToken cancellationToken)
    {
        var result = await SendAsync(command, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            await RebuildReadModelAsync(cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<Result<TResult>> SendAsync<TResult>(ICommand<TResult> command, CancellationToken cancellationToken)
        where TResult : notnull
    {
        using var scope = _host.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        return await sender.SendAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<TResult>> SendAsync<TResult>(IQuery<TResult> query, CancellationToken cancellationToken)
        where TResult : notnull
    {
        using var scope = _host.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        return await sender.SendAsync(query, cancellationToken).ConfigureAwait(false);
    }
}
