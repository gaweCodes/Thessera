using ErasureWithMessaging.Care;
using GaWeCodes.Thessera;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Persistence.EfCore.ReadModels;
using GaWeCodes.Thessera.Persistence.Marten.ReadModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Wolverine;

namespace ErasureWithMessaging;

/// <summary>
/// The erasure of <c>Erasure</c>, carried across a service boundary. The patients context publishes
/// <see cref="Contracts.PatientRegisteredIntegrationEvent"/> and <see cref="Contracts.PatientErasedIntegrationEvent"/>
/// through RabbitMQ; the care context, a separate host with its own database, keeps a care plan per
/// patient and erases it when it hears of the erasure. Both hosts run in this process only so the
/// example starts with one command.
/// </summary>
public sealed class ErasureWithMessagingApplication : IAsyncDisposable
{
    public const string DefaultConnectionString = "Host=localhost;Port=5432;Database=thessera_erasure_messaging_example;Username=postgres;Password=postgres";
    public const string DefaultRabbitMqUri = "amqp://guest:guest@localhost:5672/";
    public const string ExchangeName = "thessera-erasure-example";
    public const string ContextName = "patients";

    private readonly IHost _host;
    private readonly CareService _care;

    private ErasureWithMessagingApplication(IHost host, CareService care)
    {
        _host = host;
        _care = care;
    }

    public static async Task<ErasureWithMessagingApplication> StartAsync(
        string? connectionString = null,
        Uri? rabbitMqUri = null,
        CancellationToken cancellationToken = default)
    {
        var selectedConnectionString = string.IsNullOrWhiteSpace(connectionString)
            ? DefaultConnectionString
            : connectionString;
        var selectedRabbitMqUri = rabbitMqUri ?? new Uri(DefaultRabbitMqUri);

        var careConnectionString = new NpgsqlConnectionStringBuilder(selectedConnectionString);
        careConnectionString.Database += "_care";

        var care = await CareService.StartAsync(careConnectionString.ConnectionString, selectedRabbitMqUri, ExchangeName, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var host = await StartPatientsHostAsync(selectedConnectionString, selectedRabbitMqUri, cancellationToken).ConfigureAwait(false);
            var application = new ErasureWithMessagingApplication(host, care);
            await application.RebuildReadModelsAsync(cancellationToken).ConfigureAwait(false);
            return application;
        }
        catch
        {
            await care.DisposeAsync().ConfigureAwait(false);
            throw;
        }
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
    /// Writes a note into the care context. Fails with <c>care-plan.not_found</c> until the care
    /// context has heard of the patient, and again after it has heard of the erasure.
    /// </summary>
    public Task<Result> WriteCareNoteAsync(Guid patientId, string note, CancellationToken cancellationToken = default) =>
        _care.WriteCareNoteAsync(patientId, note, cancellationToken);

    /// <summary>
    /// Reads the patient's care plan from the care context's store; <see langword="null"/> when there is none.
    /// </summary>
    public Task<CarePlanState?> FindCarePlanAsync(Guid patientId, CancellationToken cancellationToken = default) =>
        _care.FindCarePlanAsync(patientId, cancellationToken);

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
    /// Clears and refills both read models from the stores. Runs once at startup, because the read
    /// models live only in memory; after that, the projections keep them current.
    /// </summary>
    public async Task RebuildReadModelsAsync(CancellationToken cancellationToken = default)
    {
        await _host.Services
            .GetRequiredService<StateStoredReadModelRebuildRunner<ErasureDbContext>>()
            .RebuildAsync<Patient, PatientId, PatientState>(cancellationToken)
            .ConfigureAwait(false);

        await _host.Services
            .GetRequiredService<EventSourcedReadModelRebuildRunner>()
            .RebuildAsync<Reading, ReadingId>(cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync().ConfigureAwait(false);
        _host.Dispose();
        await _care.DisposeAsync().ConfigureAwait(false);
    }

    private static async Task<IHost> StartPatientsHostAsync(string connectionString, Uri rabbitMqUri, CancellationToken cancellationToken)
    {
        await RunMigrationJobAsync(connectionString, rabbitMqUri, cancellationToken).ConfigureAwait(false);

        var builder = CreateHostBuilder();
        builder.AddThessera(options => Compose(options, connectionString, rabbitMqUri));

        var host = builder.Build();
        await host.StartAsync(cancellationToken).ConfigureAwait(false);
        return host;
    }

    private static async Task RunMigrationJobAsync(string connectionString, Uri rabbitMqUri, CancellationToken cancellationToken)
    {
        var builder = CreateHostBuilder();
        builder.AddThessera(options => Compose(options, connectionString, rabbitMqUri)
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
                    on thessera_processed_commands (processed_at)
                """,
                cancellationToken).ConfigureAwait(false);
        }

        await job.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private static HostApplicationBuilder CreateHostBuilder()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<IPatientReadModelStore, PatientReadModelStore>();
        builder.Services.AddSingleton<IReadingReadModelStore, ReadingReadModelStore>();
        return builder;
    }

    private static ThesseraOptions Compose(ThesseraOptions options, string connectionString, Uri rabbitMqUri) => options
        .AddHandlersFrom(typeof(ErasureWithMessagingApplication).Assembly)
        .AddDomainEventsFrom(typeof(Patient).Assembly)
        .UseEfCoreStateStore<ErasureDbContext>(connectionString)
        .UseMartenEventStore(connectionString, typeof(Reading))
        .UseWolverineMessaging(rabbitMqUri, ExchangeName, ContextName)
        .CustomizeWolverine(wolverine =>
        {
            wolverine.Durability.Mode = DurabilityMode.Solo;
            wolverine.ApplicationAssembly = typeof(ErasureWithMessagingApplication).Assembly;
        });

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
