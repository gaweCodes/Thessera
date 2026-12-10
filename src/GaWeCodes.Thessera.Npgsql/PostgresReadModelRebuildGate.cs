using System.Globalization;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Core.ReadModels;
using Npgsql;

namespace GaWeCodes.Thessera.Npgsql;

/// <summary>
/// Keeps the marker of a read model rebuild without downtime, and the projections it holds back,
/// in the <c>thessera_rebuilds</c> schema of a PostgreSQL database.
/// </summary>
/// <remarks>
/// Both shipped stores register it against the database their message store lives in. Register it
/// yourself only when you write your own PostgreSQL-backed adapter. Leases are measured on the
/// database clock, so the instances of a host need not agree on the time.
/// </remarks>
public sealed class PostgresReadModelRebuildGate : IReadModelRebuildGate
{
    private const string Provision =
        "SELECT pg_advisory_xact_lock(hashtextextended('thessera_rebuilds', 0)); " +
        "CREATE SCHEMA IF NOT EXISTS thessera_rebuilds; " +
        "CREATE TABLE IF NOT EXISTS thessera_rebuilds.markers (" +
        "aggregate_name text PRIMARY KEY, owner text NOT NULL, lease_until timestamptz NOT NULL, " +
        "draining boolean NOT NULL DEFAULT false, started_at timestamptz NOT NULL DEFAULT now()); " +
        "CREATE TABLE IF NOT EXISTS thessera_rebuilds.parked_projections (" +
        "sequence bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, aggregate_name text NOT NULL, " +
        "event_id uuid NOT NULL, event_name text NOT NULL, payload text NOT NULL, aggregate_id text NOT NULL, " +
        "version bigint NOT NULL, occurred_at text NOT NULL, UNIQUE (aggregate_name, event_id)); " +
        "CREATE INDEX IF NOT EXISTS parked_projections_aggregate_sequence " +
        "ON thessera_rebuilds.parked_projections (aggregate_name, sequence);";

    private const string TablesPresent =
        "SELECT to_regclass('thessera_rebuilds.markers') IS NOT NULL " +
        "AND to_regclass('thessera_rebuilds.parked_projections') IS NOT NULL";

    private const string Begin =
        "INSERT INTO thessera_rebuilds.markers (aggregate_name, owner, lease_until) " +
        "VALUES (@aggregate, @owner, now() + @lease)";

    private const string Renew =
        "UPDATE thessera_rebuilds.markers SET lease_until = now() + @lease " +
        "WHERE aggregate_name = @aggregate AND owner = @owner";

    private const string MarkDraining =
        "UPDATE thessera_rebuilds.markers SET draining = true " +
        "WHERE aggregate_name = @aggregate AND owner = @owner";

    private const string ShareMarker =
        "SELECT 1 FROM thessera_rebuilds.markers WHERE aggregate_name = @aggregate FOR SHARE";

    private const string Park =
        "INSERT INTO thessera_rebuilds.parked_projections " +
        "(aggregate_name, event_id, event_name, payload, aggregate_id, version, occurred_at) " +
        "VALUES (@aggregate, @event_id, @event_name, @payload, @aggregate_id, @version, @occurred_at) " +
        "ON CONFLICT (aggregate_name, event_id) DO NOTHING";

    private const string ReadParked =
        "SELECT sequence, event_name, payload, event_id, aggregate_id, version, occurred_at " +
        "FROM thessera_rebuilds.parked_projections WHERE aggregate_name = @aggregate " +
        "ORDER BY sequence LIMIT @max_count";

    private const string DeleteParked =
        "DELETE FROM thessera_rebuilds.parked_projections WHERE sequence = @sequence";

    private const string LockOwnedMarker =
        "SELECT 1 FROM thessera_rebuilds.markers WHERE aggregate_name = @aggregate AND owner = @owner FOR UPDATE";

    private const string AnyParked =
        "SELECT EXISTS (SELECT 1 FROM thessera_rebuilds.parked_projections WHERE aggregate_name = @aggregate)";

    private const string RemoveMarker =
        "DELETE FROM thessera_rebuilds.markers WHERE aggregate_name = @aggregate";

    private const string ClaimExpired =
        "UPDATE thessera_rebuilds.markers SET owner = @owner, lease_until = now() + @lease " +
        "WHERE aggregate_name = (SELECT aggregate_name FROM thessera_rebuilds.markers " +
        "WHERE lease_until < now() AND aggregate_name = ANY(@aggregates) " +
        "ORDER BY started_at LIMIT 1 FOR UPDATE SKIP LOCKED) " +
        "RETURNING aggregate_name, draining";

    private readonly string _connectionString;

    /// <summary>
    /// Creates a gate on the given database.
    /// </summary>
    /// <param name="connectionString">The database the message store lives in.</param>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or whitespace.</exception>
    public PostgresReadModelRebuildGate(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    public async Task EnsureSchemaAsync(bool provision, CancellationToken cancellationToken)
    {
        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            if (provision)
            {
                var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await ExecuteAsync(() => new NpgsqlCommand(Provision, connection, transaction), [], cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            var check = new NpgsqlCommand(TablesPresent, connection);
            await using (check.ConfigureAwait(false))
            {
                if (await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
                {
                    throw new InvalidOperationException(
                        "A read model is rebuilt without downtime, but the database has no 'thessera_rebuilds' " +
                        "schema to keep its marker and the projections it holds back. Let the host create it with " +
                        "ProvisionInfrastructure(InfrastructureProvisioning.AtStartup), or create it in your " +
                        "migrations.");
                }
            }
        }
    }

    /// <inheritdoc />
    public async Task BeginAsync(string aggregateName, string owner, TimeSpan lease, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteAsync(
                connection => new NpgsqlCommand(Begin, connection),
                [new("aggregate", aggregateName), new("owner", owner), new("lease", lease)],
                cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new InvalidOperationException(
                $"The read models of '{aggregateName}' are already being rebuilt. Wait until that rebuild has " +
                "finished; if its instance has stopped, another instance finishes its clean-up once the lease " +
                "has run out.",
                exception);
        }
    }

    /// <inheritdoc />
    public async Task<bool> RenewAsync(string aggregateName, string owner, TimeSpan lease, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            connection => new NpgsqlCommand(Renew, connection),
            [new("aggregate", aggregateName), new("owner", owner), new("lease", lease)],
            cancellationToken).ConfigureAwait(false) == 1;

    /// <inheritdoc />
    public async Task<bool> MarkDrainingAsync(string aggregateName, string owner, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            connection => new NpgsqlCommand(MarkDraining, connection),
            [new("aggregate", aggregateName), new("owner", owner)],
            cancellationToken).ConfigureAwait(false) == 1;

    /// <inheritdoc />
    public async Task<bool> TryParkAsync(DomainEventEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                if (!await ExistsAsync(() => new NpgsqlCommand(ShareMarker, connection, transaction), envelope.AggregateName, null, cancellationToken)
                    .ConfigureAwait(false))
                {
                    return false;
                }

                await ExecuteAsync(() => new NpgsqlCommand(Park, connection, transaction),
                    [
                        new("aggregate", envelope.AggregateName),
                        new("event_id", envelope.EventId),
                        new("event_name", envelope.EventName),
                        new("payload", envelope.Payload),
                        new("aggregate_id", envelope.AggregateId),
                        new("version", envelope.Version),
                        new("occurred_at", envelope.OccurredAt.ToString("O", CultureInfo.InvariantCulture)),
                    ],
                    cancellationToken).ConfigureAwait(false);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ParkedProjection>> ReadParkedAsync(
        string aggregateName,
        int maxCount,
        CancellationToken cancellationToken)
    {
        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = new NpgsqlCommand(ReadParked, connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue("aggregate", aggregateName);
                command.Parameters.AddWithValue("max_count", maxCount);

                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    var parked = new List<ParkedProjection>();

                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        parked.Add(new ParkedProjection(
                            reader.GetInt64(0),
                            new DomainEventEnvelope(
                                reader.GetString(1),
                                reader.GetString(2),
                                reader.GetGuid(3),
                                aggregateName,
                                reader.GetString(4),
                                reader.GetInt64(5),
                                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))));
                    }

                    return parked;
                }
            }
        }
    }

    /// <inheritdoc />
    public Task DeleteParkedAsync(long sequence, CancellationToken cancellationToken) =>
        ExecuteAsync(connection => new NpgsqlCommand(DeleteParked, connection), [new("sequence", sequence)], cancellationToken);

    /// <inheritdoc />
    public async Task<bool> TryCompleteAsync(string aggregateName, string owner, CancellationToken cancellationToken)
    {
        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                if (!await ExistsAsync(() => new NpgsqlCommand(LockOwnedMarker, connection, transaction), aggregateName, owner, cancellationToken)
                        .ConfigureAwait(false)
                    || await ExistsAsync(() => new NpgsqlCommand(AnyParked, connection, transaction), aggregateName, null, cancellationToken)
                        .ConfigureAwait(false))
                {
                    return false;
                }

                await ExecuteAsync(() => new NpgsqlCommand(RemoveMarker, connection, transaction), [new("aggregate", aggregateName)], cancellationToken)
                    .ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
        }
    }

    /// <inheritdoc />
    public async Task<ReadModelRebuildClaim?> ClaimExpiredAsync(
        IReadOnlyCollection<string> aggregateNames,
        string owner,
        TimeSpan lease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(aggregateNames);

        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = new NpgsqlCommand(ClaimExpired, connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue("owner", owner);
                command.Parameters.AddWithValue("lease", lease);
                command.Parameters.AddWithValue("aggregates", aggregateNames.ToArray());

                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                        ? new ReadModelRebuildClaim(reader.GetString(0), reader.GetBoolean(1))
                        : null;
                }
            }
        }
    }

    private static async Task<int> ExecuteAsync(
        Func<NpgsqlCommand> createCommand,
        NpgsqlParameter[] parameters,
        CancellationToken cancellationToken)
    {
        var command = createCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddRange(parameters);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<bool> ExistsAsync(
        Func<NpgsqlCommand> createCommand,
        string aggregateName,
        string? owner,
        CancellationToken cancellationToken)
    {
        var command = createCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("aggregate", aggregateName);

            if (owner is not null)
            {
                command.Parameters.AddWithValue("owner", owner);
            }

            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is 1 or true;
        }
    }

    private async Task<int> ExecuteAsync(
        Func<NpgsqlConnection, NpgsqlCommand> createCommand,
        NpgsqlParameter[] parameters,
        CancellationToken cancellationToken)
    {
        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            return await ExecuteAsync(() => createCommand(connection), parameters, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);

        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
