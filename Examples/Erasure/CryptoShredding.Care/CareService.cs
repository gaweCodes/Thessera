using GaWeCodes.Thessera;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Core.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Wolverine;

namespace CryptoShredding.Care;

/// <summary>
/// The care context: a service of its own, with its own database and its own queue. It receives the
/// patient's name encrypted and reads it with the patients context's keys, which it may read but never
/// create or delete. The name it copies into its care plan is its own copy, so it erases the plan when
/// it hears that the patient was erased.
/// </summary>
public sealed class CareService : IAsyncDisposable
{
    public const string ContextName = "care";
    public const string EndpointName = "care.crypto-shredding-events";

    private readonly IHost _host;

    private CareService(IHost host) => _host = host;

    public static async Task<CareService> StartAsync(
        string connectionString,
        string ownersKeyStoreConnectionString,
        string ownersMasterKey,
        Uri rabbitMqUri,
        string exchangeName,
        CancellationToken cancellationToken = default)
    {
        await EnsureDatabaseExistsAsync(connectionString, cancellationToken).ConfigureAwait(false);

        var builder = Host.CreateApplicationBuilder();
        builder.AddThessera(options => options
            .AddHandlersFrom(typeof(CareService).Assembly)
            .AddDomainEventsFrom(typeof(CarePlan).Assembly)
            .UseEfCoreStateStore<CareDbContext>(connectionString)
            .UseWolverineMessaging(rabbitMqUri, exchangeName, ContextName)
            .SubscribeToIntegrationEvents(EndpointName, typeof(CareService).Assembly, "patients.patient-registered", "patients.patient-erased")
            .UseGdprReadOnly(ownersKeyStoreConnectionString, ownersMasterKey)
            .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
            .CustomizeWolverine(wolverine =>
            {
                wolverine.Durability.Mode = DurabilityMode.Solo;
                wolverine.ApplicationAssembly = typeof(CareService).Assembly;
            }));

        var host = builder.Build();
        await host.StartAsync(cancellationToken).ConfigureAwait(false);

        using (var scope = host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<CareDbContext>().Database.ExecuteSqlRawAsync(
                """
                create table if not exists care_plans (
                    id uuid primary key,
                    patient_name text not null,
                    opened_at timestamp with time zone not null,
                    version bigint not null
                )
                """,
                cancellationToken).ConfigureAwait(false);
        }

        return new CareService(host);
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
        return carePlan is null ? null : new CarePlanState(new CarePlanId(patientId), carePlan.PatientName, carePlan.OpenedAt);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync().ConfigureAwait(false);
        _host.Dispose();
    }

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
