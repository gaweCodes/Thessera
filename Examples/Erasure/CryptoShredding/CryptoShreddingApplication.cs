using CryptoShredding.Care;
using GaWeCodes.Thessera;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Gdpr;
using GaWeCodes.Thessera.Gdpr.OpenBao;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wolverine;

namespace CryptoShredding;

/// <summary>
/// Crypto-shredding of personal data that has to live in events. The patients context keeps its
/// patients as Marten event streams whose personal fields are encrypted with a key per patient, and
/// publishes the name, still encrypted, to the care context over RabbitMQ. Forgetting a patient
/// deletes the key; the stream is then removed, and removed again whenever it comes back with a
/// restored backup. Both hosts run in this process only so the example starts with one command.
/// </summary>
public sealed class CryptoShreddingApplication : IAsyncDisposable
{
    public const string DefaultConnectionString = "Host=localhost;Port=5432;Database=thessera_crypto_shredding_example;Username=postgres;Password=postgres";
    public const string DefaultRabbitMqUri = "amqp://guest:guest@localhost:5672/";

    /// <summary>
    /// A fixed development master key so the example starts without a key management service. Never use
    /// a key from source code outside an example: it wraps every patient's key, so whoever holds it and a
    /// dump of the key store can read every personal field. Outside development the master key lives in a
    /// KMS, such as OpenBao through GaWeCodes.Thessera.Gdpr.OpenBao.
    /// </summary>
    public const string DefaultMasterKey = "V1uGqz3fDQDOV+ucyBCqnRiwiUM9rsy4RTm2DlVNYaQ=";

    /// <summary>
    /// A fixed pseudonym secret so the example starts without a secret store. Never use a secret from
    /// source code outside an example: whoever holds it can test any guessed login against the store.
    /// </summary>
    public const string DefaultPseudonymSecret = "KIvFgAFQHiDL3bwyMca+Rle1pcwZOaPo0qR5pjFj1yw=";

    public const string ExchangeName = "thessera-crypto-shredding-example";
    public const string ContextName = "patients";

    /// <summary>
    /// How long an erasure keeps being re-applied at start. Keep it at least as long as your oldest
    /// backup of the event store.
    /// </summary>
    public static readonly TimeSpan TombstoneRetention = TimeSpan.FromDays(90);

    /// <summary>
    /// How often logins left behind by an erasure are looked for. It bounds how long such a login is kept
    /// for someone who never signs in again.
    /// </summary>
    public static readonly TimeSpan DefaultOrphanedLoginSweepInterval = TimeSpan.FromDays(1);

    private readonly IHost _host;
    private readonly CareService _care;
    private readonly string _connectionString;
    private readonly string _keysConnectionString;

    private CryptoShreddingApplication(IHost host, CareService care, string connectionString, string keysConnectionString)
    {
        _host = host;
        _care = care;
        _connectionString = connectionString;
        _keysConnectionString = keysConnectionString;
    }

    /// <summary>
    /// Runs the patients' migration job first, because it creates the key store's schema, then the
    /// patients host, then the care context's own migration job and host, which only read that schema.
    /// The key store and the care context get databases of their own,
    /// named after the event store's with <c>_keys</c> and <c>_care</c> appended. With
    /// <paramref name="openBao"/>, both hosts wrap the patients' keys through OpenBao and
    /// <paramref name="masterKey"/> is ignored; without it they use <see cref="DevelopmentMasterKey"/>.
    /// Without <paramref name="pseudonymSecrets"/>, logins are keyed by <see cref="DefaultPseudonymSecret"/> as version 1.
    /// Without <paramref name="orphanedLoginSweepInterval"/>, orphaned logins are looked for once every
    /// <see cref="DefaultOrphanedLoginSweepInterval"/>.
    /// </summary>
    public static async Task<CryptoShreddingApplication> StartAsync(
        string? connectionString = null,
        Uri? rabbitMqUri = null,
        string? masterKey = null,
        OpenBaoMasterKeySettings? openBao = null,
        PseudonymSecrets? pseudonymSecrets = null,
        TimeSpan? orphanedLoginSweepInterval = null,
        CancellationToken cancellationToken = default)
    {
        var selectedConnectionString = string.IsNullOrWhiteSpace(connectionString)
            ? DefaultConnectionString
            : connectionString;
        var selectedRabbitMqUri = rabbitMqUri ?? new Uri(DefaultRabbitMqUri);
        var selectedMasterKey = string.IsNullOrWhiteSpace(masterKey) ? DefaultMasterKey : masterKey;
        var selectedPseudonymSecrets = pseudonymSecrets
            ?? new PseudonymSecrets(1, new Dictionary<int, string> { [1] = DefaultPseudonymSecret });

        Func<IServiceProvider, IMasterKey> patientsMasterKey = openBao is null
            ? services => new DevelopmentMasterKey(selectedMasterKey, services.GetRequiredService<IHostEnvironment>())
            : _ => new OpenBaoTransitMasterKey(openBao.Patients);
        Func<IServiceProvider, IMasterKey> careMasterKey = openBao is null
            ? services => new DevelopmentMasterKey(selectedMasterKey, services.GetRequiredService<IHostEnvironment>())
            : _ => new OpenBaoTransitMasterKey(openBao.Care);

        var keysConnectionString = WithDatabaseSuffix(selectedConnectionString, "_keys");
        var careConnectionString = WithDatabaseSuffix(selectedConnectionString, "_care");

        var host = await StartPatientsHostAsync(
                selectedConnectionString,
                keysConnectionString,
                patientsMasterKey,
                selectedPseudonymSecrets,
                orphanedLoginSweepInterval ?? DefaultOrphanedLoginSweepInterval,
                selectedRabbitMqUri,
                cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var care = await CareService.StartAsync(careConnectionString, keysConnectionString, careMasterKey, selectedRabbitMqUri, ExchangeName, cancellationToken)
                .ConfigureAwait(false);
            return new CryptoShreddingApplication(host, care, selectedConnectionString, keysConnectionString);
        }
        catch
        {
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
            host.Dispose();
            throw;
        }
    }

    public Task<Result<OperationResponse>> RegisterPatientAsync(string name, DateOnly birthDate, CancellationToken cancellationToken = default) =>
        SendAsync(new RegisterPatient(name, birthDate), cancellationToken);

    /// <summary>
    /// Records a weight. Refused once the patient was forgotten, even if a restored backup brought its
    /// stream back: the key store will not create a new key for an erased patient.
    /// </summary>
    public Task<Result<OperationResponse>> RecordWeightAsync(Guid patientId, decimal kilograms, CancellationToken cancellationToken = default) =>
        SendAsync(new RecordWeight(patientId, kilograms), cancellationToken);

    public Task<Result<OperationResponse>> ForgetPatientAsync(Guid patientId, CancellationToken cancellationToken = default) =>
        SendAsync(new ForgetPatient(patientId), cancellationToken);

    public Task<Result<OperationResponse>> LinkLoginAsync(Guid patientId, string issuer, string subject, CancellationToken cancellationToken = default) =>
        SendAsync(new LinkLogin(patientId, issuer, subject), cancellationToken);

    /// <summary>
    /// Returns the id of the patient the login belongs to, re-keying the login when it was stored under
    /// an older secret. Names no patient, and removes the login, when its patient was erased.
    /// </summary>
    public Task<Result<SignInResponse>> SignInAsync(string issuer, string subject, CancellationToken cancellationToken = default) =>
        SendAsync(new SignIn(issuer, subject), cancellationToken);

    /// <summary>
    /// Runs the sweep the host otherwise runs once per interval, and returns how many orphaned logins it
    /// removed.
    /// </summary>
    public Task<int> RemoveOrphanedLoginsAsync(CancellationToken cancellationToken = default) =>
        _host.Services.GetRequiredService<OrphanedLoginSweep>().RunAsync(cancellationToken);

    /// <summary>
    /// Rehydrates the patient from its stream; <see langword="null"/> when there is none. The fields
    /// read as plaintext while the key exists and as their fallbacks once it is deleted.
    /// </summary>
    public async Task<PatientView?> FindPatientAsync(Guid patientId, CancellationToken cancellationToken = default)
    {
        using var scope = _host.Services.CreateScope();
        var patient = await scope.ServiceProvider.GetRequiredService<IRepository<Patient, PatientId>>()
            .GetByIdAsync(new PatientId(patientId), cancellationToken)
            .ConfigureAwait(false);
        return patient is null ? null : new PatientView(patientId, patient.Name, patient.BirthDate, patient.Kilograms, [.. patient.Logins.Select(login => login.Value)]);
    }

    /// <summary>
    /// Reads the patient's events as Marten stored them, bypassing every deserializer: the marked
    /// fields show up as ciphertext.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadStoredEventsAsync(Guid patientId, CancellationToken cancellationToken = default) =>
        await ReadStoredEventsAsync(StreamKey(patientId), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Reads the events of any stream as Marten stored them; empty when the stream does not exist.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadStoredEventsAsync(string streamKey, CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(_connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            var command = new NpgsqlCommand("select data::text from public.mt_events where stream_id = @stream order by version", connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue("stream", streamKey);

                var stored = new List<string>();
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        stored.Add(reader.GetString(0));
                    }
                }

                return stored;
            }
        }
    }

    /// <summary>
    /// Reads the patient's care plan from the care context's store; <see langword="null"/> when there is none.
    /// </summary>
    public Task<CarePlanState?> FindCarePlanAsync(Guid patientId, CancellationToken cancellationToken = default) =>
        _care.FindCarePlanAsync(patientId, cancellationToken);

    /// <summary>
    /// Reads the care plan's name as the care context stored it: ciphertext once encrypted.
    /// </summary>
    public Task<string?> ReadStoredCarePlanNameAsync(Guid patientId, CancellationToken cancellationToken = default) =>
        _care.ReadStoredPatientNameAsync(patientId, cancellationToken);

    /// <summary>
    /// Encrypts care plan names still stored in plaintext, and returns how many plans it rewrote.
    /// </summary>
    public Task<int> EncryptPlaintextCarePlansAsync(CancellationToken cancellationToken = default) =>
        _care.EncryptPlaintextAsync(cancellationToken);

    /// <summary>
    /// Moves every stored patient key to the latest version of the master key, and returns how many it
    /// moved. Run it after rotating the master key, and retire the old version only once it returns
    /// zero. Under <see cref="DevelopmentMasterKey"/> there is only one version, so nothing ever moves.
    /// </summary>
    public Task<int> RewrapStoredKeysAsync(CancellationToken cancellationToken = default) =>
        _host.Services.GetRequiredService<IDataSubjectKeyRewrapper>().RewrapAsync(cancellationToken);

    /// <summary>
    /// Reads the master key's versions and counts the stored patient keys per version they are
    /// wrapped under, to see where a rotation stands.
    /// </summary>
    public async Task<MasterKeyStatus> ReadMasterKeyStatusAsync(CancellationToken cancellationToken = default)
    {
        var versions = await _host.Services.GetRequiredService<IMasterKey>()
            .GetVersionsAsync(cancellationToken)
            .ConfigureAwait(false);

        var storedKeys = new Dictionary<int, int>();
        var connection = new NpgsqlConnection(_keysConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            var command = new NpgsqlCommand(
                "select master_key_version, count(*) from thessera_keys.data_subject_keys group by master_key_version order by master_key_version",
                connection);
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        storedKeys[reader.GetInt32(0)] = (int)reader.GetInt64(1);
                    }
                }
            }
        }

        return new MasterKeyStatus(versions.Latest, versions.OldestDecryptable, storedKeys);
    }

    /// <summary>
    /// The id of the patient's stream in Marten's tables.
    /// </summary>
    public static string StreamKey(Guid patientId) => "patient/" + patientId;

    /// <summary>
    /// The id of a login's stream in Marten's tables.
    /// </summary>
    public static string LoginStreamKey(string login) => "login/" + login;

    public async ValueTask DisposeAsync()
    {
        await _care.DisposeAsync().ConfigureAwait(false);
        await _host.StopAsync().ConfigureAwait(false);
        _host.Dispose();
    }

    private static async Task<IHost> StartPatientsHostAsync(
        string connectionString,
        string keysConnectionString,
        Func<IServiceProvider, IMasterKey> masterKey,
        PseudonymSecrets pseudonymSecrets,
        TimeSpan orphanedLoginSweepInterval,
        Uri rabbitMqUri,
        CancellationToken cancellationToken)
    {
        await RunMigrationJobAsync(connectionString, keysConnectionString, masterKey, rabbitMqUri, cancellationToken)
            .ConfigureAwait(false);

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Services.AddSingleton(provider =>
            new OrphanedLoginSweep(connectionString, provider.GetRequiredService<IServiceScopeFactory>()));
        builder.Services.AddHostedService(provider => new OrphanedLoginSweepService(
            provider.GetRequiredService<OrphanedLoginSweep>(),
            orphanedLoginSweepInterval,
            provider.GetRequiredService<ILogger<OrphanedLoginSweepService>>()));
        builder.AddThessera(options => Compose(options, connectionString, keysConnectionString, masterKey, pseudonymSecrets, rabbitMqUri));

        var host = builder.Build();
        await host.StartAsync(cancellationToken).ConfigureAwait(false);
        return host;
    }

    private static async Task RunMigrationJobAsync(
        string connectionString,
        string keysConnectionString,
        Func<IServiceProvider, IMasterKey> masterKey,
        Uri rabbitMqUri,
        CancellationToken cancellationToken)
    {
        await EnsureDatabaseExistsAsync(keysConnectionString, cancellationToken).ConfigureAwait(false);

        var noPseudonymSecrets = new PseudonymSecrets(1, new Dictionary<int, string>());
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.AddThessera(options => Compose(options, connectionString, keysConnectionString, masterKey, noPseudonymSecrets, rabbitMqUri)
            .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
            .RunAsMaintenanceJob());

        using var job = builder.Build();
        await job.StartAsync(cancellationToken).ConfigureAwait(false);
        await job.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ThesseraOptions Compose(
        ThesseraOptions options,
        string connectionString,
        string keysConnectionString,
        Func<IServiceProvider, IMasterKey> masterKey,
        PseudonymSecrets pseudonymSecrets,
        Uri rabbitMqUri) => options
        .AddHandlersFrom(typeof(CryptoShreddingApplication).Assembly)
        .AddDomainEventsFrom(typeof(Patient).Assembly)
        .UseMartenEventStore(connectionString)
        .UseWolverineMessaging(rabbitMqUri, ExchangeName, ContextName)
        .UseGdpr(
            keysConnectionString,
            masterKey,
            TombstoneRetention,
            subjectId => new ErasePatient(Guid.Parse(subjectId)))
        .UseKeyedPseudonyms(pseudonymSecrets.CurrentVersion, pseudonymSecrets.Secrets)
        .CustomizeWolverine(wolverine =>
        {
            wolverine.Durability.Mode = DurabilityMode.Solo;
            wolverine.ApplicationAssembly = typeof(CryptoShreddingApplication).Assembly;
        });

    private static string WithDatabaseSuffix(string connectionString, string suffix)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.Database += suffix;
        return builder.ConnectionString;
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

    private async Task<Result<TResult>> SendAsync<TResult>(ICommand<TResult> command, CancellationToken cancellationToken)
        where TResult : notnull
    {
        using var scope = _host.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        return await sender.SendAsync(command, cancellationToken).ConfigureAwait(false);
    }
}
