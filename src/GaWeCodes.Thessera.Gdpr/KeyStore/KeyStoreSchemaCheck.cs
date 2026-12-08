using GaWeCodes.Thessera.Core.Startup;
using Npgsql;

namespace GaWeCodes.Thessera.Gdpr.KeyStore;

internal sealed class KeyStoreSchemaCheck(string connectionString, bool owning, bool provision) : IStartupCheck
{
    private const string Provision =
        "SELECT pg_advisory_xact_lock(hashtextextended('thessera_keys', 0)); " +
        "CREATE SCHEMA IF NOT EXISTS thessera_keys; " +
        "CREATE TABLE IF NOT EXISTS thessera_keys.data_subject_keys (" +
        "subject_id text PRIMARY KEY, wrapped_key text NOT NULL, master_key_version integer NOT NULL, " +
        "created_at timestamptz NOT NULL); " +
        "CREATE INDEX IF NOT EXISTS data_subject_keys_master_key_version " +
        "ON thessera_keys.data_subject_keys (master_key_version); " +
        "CREATE TABLE IF NOT EXISTS thessera_keys.data_subject_tombstones (" +
        "subject_id text PRIMARY KEY, erased_at timestamptz NOT NULL);";

    private const string OwnedTablesPresent =
        "SELECT to_regclass('thessera_keys.data_subject_keys') IS NOT NULL " +
        "AND to_regclass('thessera_keys.data_subject_tombstones') IS NOT NULL";

    private const string KeysTablePresent =
        "SELECT to_regclass('thessera_keys.data_subject_keys') IS NOT NULL";

    private const string KeysTableLayout =
        "SELECT count(*) FROM information_schema.columns " +
        "WHERE table_schema = 'thessera_keys' AND table_name = 'data_subject_keys' AND (" +
        "(column_name = 'wrapped_key' AND data_type = 'text') OR " +
        "(column_name = 'master_key_version' AND data_type = 'integer'))";

    public StartupPhase Phase => StartupPhase.BeforeHostedServicesStart;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            if (provision)
            {
                await ProvisionAsync(connection, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await EnsurePresentAsync(connection, cancellationToken).ConfigureAwait(false);
            }

            await EnsureLayoutAsync(connection, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ProvisionAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var create = new NpgsqlCommand(Provision, connection, transaction);
            await using (create.ConfigureAwait(false))
            {
                await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task EnsureLayoutAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var layout = new NpgsqlCommand(KeysTableLayout, connection);
        await using (layout.ConfigureAwait(false))
        {
            if (await layout.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 2L)
            {
                throw new InvalidOperationException(
                    "The key store's table 'thessera_keys.data_subject_keys' has the layout of an earlier version, " +
                    "without the master key version a rotation needs. Recreate the 'thessera_keys' schema with the " +
                    "current layout; keys wrapped under the earlier format cannot be read by this version.");
            }
        }
    }

    private async Task EnsurePresentAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var check = owning ? new NpgsqlCommand(OwnedTablesPresent, connection) : new NpgsqlCommand(KeysTablePresent, connection);
        await using (check.ConfigureAwait(false))
        {
            if (await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
            {
                throw new InvalidOperationException(
                    "The key store has no 'thessera_keys' schema. Without it no personal data can be encrypted " +
                    "or read. Let the host that owns the keys create it with " +
                    "ProvisionInfrastructure(InfrastructureProvisioning.AtStartup), or create it in your " +
                    "migrations; a host wired read-only never creates it.");
            }
        }
    }
}
