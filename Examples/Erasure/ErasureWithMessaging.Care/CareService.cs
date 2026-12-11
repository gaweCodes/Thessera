using GaWeCodes.Thessera;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Wolverine;

namespace ErasureWithMessaging.Care;

/// <summary>
/// The care context: a service of its own, with its own database and its own queue. It learns about
/// patients only by key, from the patients context's integration events, and erases its care plan
/// when it hears that a patient was erased.
/// </summary>
public sealed class CareService : IAsyncDisposable
{
    public const string ContextName = "care";
    public const string EndpointName = "care.integration-events";

    private readonly IHost _host;

    private CareService(IHost host) => _host = host;

    public static async Task<CareService> StartAsync(
        string connectionString,
        Uri rabbitMqUri,
        string exchangeName,
        CancellationToken cancellationToken = default)
    {
        await RunMigrationJobAsync(connectionString, rabbitMqUri, exchangeName, cancellationToken).ConfigureAwait(false);

        var builder = Host.CreateApplicationBuilder();
        builder.AddThessera(options => Compose(options, connectionString, rabbitMqUri, exchangeName));

        var host = builder.Build();
        await host.StartAsync(cancellationToken).ConfigureAwait(false);
        return new CareService(host);
    }

    public async Task<Result> WriteCareNoteAsync(Guid patientId, string note, CancellationToken cancellationToken = default)
    {
        using var scope = _host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>()
            .SendAsync(new WriteCareNote(patientId, note), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the patient's care plan straight from the write store; <see langword="null"/> when there is none.
    /// </summary>
    public async Task<CarePlanState?> FindCarePlanAsync(Guid patientId, CancellationToken cancellationToken = default)
    {
        using var scope = _host.Services.CreateScope();
        var carePlan = await scope.ServiceProvider.GetRequiredService<IRepository<CarePlan, CarePlanId>>()
            .GetByIdAsync(new CarePlanId(patientId), cancellationToken)
            .ConfigureAwait(false);
        return carePlan is null ? null : new CarePlanState(new CarePlanId(patientId), carePlan.Note, carePlan.OpenedAt);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync().ConfigureAwait(false);
        _host.Dispose();
    }

    private static async Task RunMigrationJobAsync(string connectionString, Uri rabbitMqUri, string exchangeName, CancellationToken cancellationToken)
    {
        await EnsureDatabaseExistsAsync(connectionString, cancellationToken).ConfigureAwait(false);

        var builder = Host.CreateApplicationBuilder();
        builder.AddThessera(options => Compose(options, connectionString, rabbitMqUri, exchangeName)
            .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
            .RunAsMaintenanceJob());

        using var job = builder.Build();
        await job.StartAsync(cancellationToken).ConfigureAwait(false);

        using (var scope = job.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<CareDbContext>().Database.ExecuteSqlRawAsync(
                """
                create table if not exists care_plans (
                    id uuid primary key,
                    note text null,
                    opened_at timestamp with time zone not null,
                    version bigint not null
                )
                """,
                cancellationToken).ConfigureAwait(false);
        }

        await job.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ThesseraOptions Compose(ThesseraOptions options, string connectionString, Uri rabbitMqUri, string exchangeName) => options
        .AddHandlersFrom(typeof(CareService).Assembly)
        .AddDomainEventsFrom(typeof(CarePlan).Assembly)
        .UseEfCoreStateStore<CareDbContext>(connectionString)
        .UseWolverineMessaging(rabbitMqUri, exchangeName, ContextName)
        .SubscribeToIntegrationEvents(EndpointName, typeof(CareService).Assembly, "patients.patient-registered", "patients.patient-erased")
        .CustomizeWolverine(wolverine =>
        {
            wolverine.Durability.Mode = DurabilityMode.Solo;
            wolverine.ApplicationAssembly = typeof(CareService).Assembly;
        });

    private static async Task EnsureDatabaseExistsAsync(string connectionString, CancellationToken cancellationToken)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        var databaseName = target.Database ?? throw new ArgumentException("The connection string names no database.", nameof(connectionString));
        var maintenance = new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres", Pooling = false };

        var connection = new NpgsqlConnection(maintenance.ConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            var exists = new NpgsqlCommand("select 1 from pg_database where datname = @name", connection);
            await using (exists.ConfigureAwait(false))
            {
                exists.Parameters.AddWithValue("name", databaseName);
                if (await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null)
                {
                    return;
                }
            }

            var create = new NpgsqlCommand($"create database \"{databaseName.Replace("\"", "\"\"", StringComparison.Ordinal)}\"", connection);
            await using (create.ConfigureAwait(false))
            {
                await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
