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

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<IPatientReadModelStore, PatientReadModelStore>();
        builder.Services.AddSingleton<IReadingReadModelStore, ReadingReadModelStore>();
        builder.AddThessera(options => options
            .AddHandlersFrom(typeof(ErasureApplication).Assembly)
            .AddDomainEventsFrom(typeof(Patient).Assembly)
            .UseEfCoreStateStore<ErasureDbContext>(selectedConnectionString)
            .UseMartenEventStore(selectedConnectionString, typeof(Reading))
            .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
            .CustomizeWolverine(wolverine =>
            {
                wolverine.Durability.Mode = DurabilityMode.Solo;
                wolverine.ApplicationAssembly = typeof(ErasureApplication).Assembly;
            }));

        var host = builder.Build();
        await host.StartAsync(cancellationToken).ConfigureAwait(false);

        using (var scope = host.Services.CreateScope())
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

        var application = new ErasureApplication(host);
        await application.RebuildReadModelsAsync(cancellationToken).ConfigureAwait(false);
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
    }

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
