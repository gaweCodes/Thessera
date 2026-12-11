using GaWeCodes.Thessera;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.ReadModels;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Core.ReadModels;
using GaWeCodes.Thessera.Persistence.EfCore.ReadModels;
using GaWeCodes.Thessera.Persistence.Marten.ReadModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Wolverine;

namespace Erasure;

/// <summary>
/// Erasing a person's data across two stores. <see cref="Patient"/> runs on the EF Core main store,
/// each <see cref="Reading"/> on the Marten ancillary store. Erasing a patient removes its row in one
/// command; <see cref="ErasePatientReadingsPolicy"/> then deletes every reading stream, and the
/// projections remove both from the read models.
/// </summary>
public sealed class ErasureApplication : IAsyncDisposable
{
    public const string DefaultConnectionString = "Host=localhost;Port=5432;Database=thessera_erasure_example;Username=postgres;Password=postgres";

    private readonly IHost _host;

    private ErasureApplication(IHost host) => _host = host;

    public static async Task<ErasureApplication> StartAsync(string? connectionString = null, CancellationToken cancellationToken = default)
    {
        var selectedConnectionString = string.IsNullOrWhiteSpace(connectionString)
            ? DefaultConnectionString
            : connectionString;

        await RunMigrationJobAsync(selectedConnectionString, cancellationToken).ConfigureAwait(false);

        var builder = CreateHostBuilder(selectedConnectionString);
        builder.AddThessera(options => Compose(options, selectedConnectionString));
        builder.Services.AddSingleton<SwapHold>();
        builder.Services.AddScoped<PatientReadModelRebuilder>();
        builder.Services.Replace(ServiceDescriptor.Scoped<IStagedReadModelRebuilder<Patient, PatientId>>(provider =>
            new SwapHoldingRebuilder<Patient, PatientId>(
                provider.GetRequiredService<PatientReadModelRebuilder>(),
                provider.GetRequiredService<SwapHold>())));

        var host = builder.Build();
        await host.StartAsync(cancellationToken).ConfigureAwait(false);

        var application = new ErasureApplication(host);
        await application.RebuildReadingsAsync(cancellationToken).ConfigureAwait(false);
        return application;
    }

    public Task<Result<OperationResponse>> RegisterPatientAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync(new RegisterPatient(name), cancellationToken);

    public Task<Result<OperationResponse>> RecordReadingAsync(Guid patientId, int value, CancellationToken cancellationToken = default) =>
        SendAsync(new RecordReading(patientId, value), cancellationToken);

    public Task<Result<OperationResponse>> ErasePatientAsync(Guid patientId, CancellationToken cancellationToken = default) =>
        SendAsync(new ErasePatient(patientId), cancellationToken);

    public Task<Result<IReadOnlyList<PatientView>>> ListPatientsAsync(CancellationToken cancellationToken = default) =>
        QueryAsync(new ListPatients(), cancellationToken);

    public Task<Result<IReadOnlyList<ReadingView>>> ListReadingsAsync(CancellationToken cancellationToken = default) =>
        QueryAsync(new ListReadings(), cancellationToken);

    /// <summary>
    /// Asks the write side directly, bypassing the read models: is the patient's row still stored?
    /// </summary>
    public async Task<bool> PatientIsStoredAsync(Guid patientId, CancellationToken cancellationToken = default)
    {
        using var scope = _host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<Patient, PatientId>>();
        return await repository.GetByIdAsync(new PatientId(patientId), cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>
    /// Asks the write side directly, bypassing the read models: is the reading's stream still stored?
    /// </summary>
    public async Task<bool> ReadingIsStoredAsync(Guid readingId, CancellationToken cancellationToken = default)
    {
        using var scope = _host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<Reading, ReadingId>>();
        return await repository.GetByIdAsync(new ReadingId(readingId), cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>
    /// Counts the patient's rows left in <c>patient_readings</c>, the owned table the erasure must clear too.
    /// </summary>
    public async Task<int> CountReadingReferencesAsync(Guid patientId, CancellationToken cancellationToken = default)
    {
        using var scope = _host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ErasureDbContext>();
        return await context.Database
            .SqlQuery<int>($"select count(*)::int as \"Value\" from patient_readings where patient_id = {patientId}")
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Counts the patient projections parked while a rebuild runs, waiting to be applied once its shadow is swapped in.
    /// </summary>
    public async Task<int> CountParkedProjectionsAsync(CancellationToken cancellationToken = default)
    {
        using var scope = _host.Services.CreateScope();
        var parked = await scope.ServiceProvider
            .GetRequiredService<IReadModelRebuildGate>()
            .ReadParkedAsync(EntityKeyFormatter.GetAggregateName(typeof(Patient)), int.MaxValue, cancellationToken)
            .ConfigureAwait(false);
        return parked.Count;
    }

    /// <summary>
    /// Rebuilds both read models without downtime: each is built into a shadow and swapped in, while
    /// the live one keeps answering queries. At startup the migration job rebuilds the patient list,
    /// which is stored, and the service the readings, which live only in memory.
    /// </summary>
    public Task RebuildReadModelsAsync(CancellationToken cancellationToken = default) =>
        RebuildReadModelsAsync(static _ => Task.CompletedTask, cancellationToken);

    /// <summary>
    /// Rebuilds both read models without downtime, awaiting <paramref name="beforeThePatientListIsSwapped"/>
    /// once the patient list's shadow is filled. Until it completes, the list stays stale and the
    /// patient projections are parked; the readings are rebuilt afterwards.
    /// </summary>
    public async Task RebuildReadModelsAsync(Func<CancellationToken, Task> beforeThePatientListIsSwapped, CancellationToken cancellationToken = default)
    {
        var hold = _host.Services.GetRequiredService<SwapHold>();
        hold.Set(beforeThePatientListIsSwapped);
        try
        {
            await _host.Services
                .GetRequiredService<StateStoredReadModelRebuildRunner<ErasureDbContext>>()
                .RebuildWithoutDowntimeAsync<Patient, PatientId, PatientState>(cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            hold.Set(null);
        }

        await RebuildReadingsAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync().ConfigureAwait(false);
        _host.Dispose();
    }

    private static async Task RunMigrationJobAsync(string connectionString, CancellationToken cancellationToken)
    {
        var builder = CreateHostBuilder(connectionString);
        builder.AddThessera(options => Compose(options, connectionString)
            .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
            .RunAsMaintenanceJob());

        using var job = builder.Build();
        await job.StartAsync(cancellationToken).ConfigureAwait(false);

        using (var scope = job.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ErasureDbContext>().Database.ExecuteSqlRawAsync(
                """
                create table if not exists patients (
                    id uuid primary key,
                    name text not null,
                    registered_at timestamp with time zone not null,
                    version bigint not null
                );
                create table if not exists patient_readings (
                    id uuid primary key,
                    patient_id uuid not null references patients (id) on delete cascade,
                    assigned_at timestamp with time zone not null
                );
                create table if not exists thessera_processed_commands (
                    command_id uuid primary key,
                    processed_at timestamp with time zone not null
                );
                create index if not exists ix_thessera_processed_commands_processed_at
                    on thessera_processed_commands (processed_at);
                create table if not exists patient_list (
                    id uuid primary key,
                    name text not null,
                    registered_at timestamp with time zone not null,
                    reading_ids uuid[] not null,
                    version bigint not null
                );
                create index if not exists ix_patient_list_registered_at
                    on patient_list (registered_at)
                """,
                cancellationToken).ConfigureAwait(false);
        }

        await job.Services
            .GetRequiredService<StateStoredReadModelRebuildRunner<ErasureDbContext>>()
            .RebuildWithoutDowntimeAsync<Patient, PatientId, PatientState>(cancellationToken)
            .ConfigureAwait(false);

        await job.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private static HostApplicationBuilder CreateHostBuilder(string connectionString)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<PatientListDbContext>(options => options.UseNpgsql(connectionString));
        builder.Services.AddSingleton<IReadingReadModelStore, ReadingReadModelStore>();
        return builder;
    }

    private static ThesseraOptions Compose(ThesseraOptions options, string connectionString) => options
        .AddHandlersFrom(typeof(ErasureApplication).Assembly)
        .AddDomainEventsFrom(typeof(Patient).Assembly)
        .UseEfCoreStateStore<ErasureDbContext>(connectionString)
        .UseMartenEventStore(connectionString, typeof(Reading))
        .CustomizeWolverine(wolverine =>
        {
            wolverine.Durability.Mode = DurabilityMode.Solo;
            wolverine.ApplicationAssembly = typeof(ErasureApplication).Assembly;
        });

    private Task RebuildReadingsAsync(CancellationToken cancellationToken) =>
        _host.Services
            .GetRequiredService<EventSourcedReadModelRebuildRunner>()
            .RebuildWithoutDowntimeAsync<Reading, ReadingId>(cancellationToken);

    private async Task<Result<TResult>> SendAsync<TResult>(ICommand<TResult> command, CancellationToken cancellationToken)
        where TResult : notnull
    {
        using var scope = _host.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        return await sender.SendAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<TResult>> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken cancellationToken)
        where TResult : notnull
    {
        using var scope = _host.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        return await sender.SendAsync(query, cancellationToken).ConfigureAwait(false);
    }
}
