using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Gdpr.Encryption;
using Npgsql;

namespace GaWeCodes.Thessera.Gdpr.KeyStore;

internal sealed class PostgresDataSubjectKeyStore(string connectionString, MasterKey masterKey, TimeProvider time)
    : IDataSubjectKeyStore, IDisposable, IAsyncDisposable
{
    private const string LockSubject = "SELECT pg_advisory_xact_lock(hashtextextended(@subject, 0))";

    private const string SelectKey =
        "SELECT wrapped_key FROM thessera_keys.data_subject_keys WHERE subject_id = @subject";

    private const string SelectTombstoneExists =
        "SELECT EXISTS (SELECT 1 FROM thessera_keys.data_subject_tombstones WHERE subject_id = @subject)";

    private const string InsertKey =
        "INSERT INTO thessera_keys.data_subject_keys (subject_id, wrapped_key, created_at) " +
        "VALUES (@subject, @wrapped_key, @created_at)";

    private const string EraseSubject =
        LockSubject + "; " +
        "DELETE FROM thessera_keys.data_subject_keys WHERE subject_id = @subject; " +
        "INSERT INTO thessera_keys.data_subject_tombstones (subject_id, erased_at) VALUES (@subject, @erased_at) " +
        "ON CONFLICT (subject_id) DO NOTHING";

    private const string SelectTombstones =
        "SELECT subject_id, erased_at FROM thessera_keys.data_subject_tombstones ORDER BY erased_at, subject_id";

    private const string DeleteTombstones =
        "DELETE FROM thessera_keys.data_subject_tombstones WHERE erased_at < @cutoff";

    private readonly NpgsqlDataSource _dataSource = NpgsqlDataSource.Create(connectionString);

    public byte[]? FindKey(string subjectId)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        using var command = _dataSource.CreateCommand(SelectKey);
        command.Parameters.AddWithValue("subject", subjectId);

        return command.ExecuteScalar() is byte[] wrapped ? masterKey.Unwrap(subjectId, wrapped) : null;
    }

    public async ValueTask<byte[]?> FindKeyAsync(string subjectId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        var command = _dataSource.CreateCommand(SelectKey);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("subject", subjectId);

            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is byte[] wrapped
                ? masterKey.Unwrap(subjectId, wrapped)
                : null;
        }
    }

    public byte[] GetOrCreateKey(string subjectId)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        using var connection = _dataSource.OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var lockSubject = new NpgsqlCommand(LockSubject, connection, transaction))
        {
            lockSubject.Parameters.AddWithValue("subject", subjectId);
            lockSubject.ExecuteNonQuery();
        }

        using (var select = new NpgsqlCommand(SelectKey, connection, transaction))
        {
            select.Parameters.AddWithValue("subject", subjectId);

            if (select.ExecuteScalar() is byte[] wrapped)
            {
                transaction.Commit();
                return masterKey.Unwrap(subjectId, wrapped);
            }
        }

        using (var tombstone = new NpgsqlCommand(SelectTombstoneExists, connection, transaction))
        {
            tombstone.Parameters.AddWithValue("subject", subjectId);

            if (tombstone.ExecuteScalar() is true)
            {
                throw new DataSubjectErasedException(
                    $"The data subject '{subjectId}' was erased. Its personal data cannot be written again while its " +
                    "tombstone is retained, because the erasure is re-applied at every start and would shred it.");
            }
        }

        var key = PersonalDataCipher.CreateKey();

        using (var insert = new NpgsqlCommand(InsertKey, connection, transaction))
        {
            insert.Parameters.AddWithValue("subject", subjectId);
            insert.Parameters.AddWithValue("wrapped_key", masterKey.Wrap(subjectId, key));
            insert.Parameters.AddWithValue("created_at", time.GetUtcNow());
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
        return key;
    }

    public async Task EraseAsync(string subjectId, DateTimeOffset erasedAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var erase = new NpgsqlCommand(EraseSubject, connection, transaction);
                await using (erase.ConfigureAwait(false))
                {
                    erase.Parameters.AddWithValue("subject", subjectId);
                    erase.Parameters.AddWithValue("erased_at", erasedAt.ToUniversalTime());
                    await erase.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<IReadOnlyList<DataSubjectTombstone>> GetTombstonesAsync(CancellationToken cancellationToken)
    {
        var command = _dataSource.CreateCommand(SelectTombstones);
        await using (command.ConfigureAwait(false))
        {
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                var tombstones = new List<DataSubjectTombstone>();

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var erasedAt = await reader.GetFieldValueAsync<DateTimeOffset>(1, cancellationToken).ConfigureAwait(false);
                    tombstones.Add(new DataSubjectTombstone(reader.GetString(0), erasedAt));
                }

                return tombstones;
            }
        }
    }

    public async Task<int> DeleteTombstonesErasedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var command = _dataSource.CreateCommand(DeleteTombstones);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("cutoff", cutoff.ToUniversalTime());
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose() => _dataSource.Dispose();

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();
}
