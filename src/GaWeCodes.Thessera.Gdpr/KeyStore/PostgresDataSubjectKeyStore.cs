using System.Security.Cryptography;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Gdpr.Encryption;
using Npgsql;

namespace GaWeCodes.Thessera.Gdpr.KeyStore;

internal sealed class PostgresDataSubjectKeyStore(string connectionString, IMasterKey masterKey, TimeProvider time)
    : IDataSubjectKeyStore, IDisposable, IAsyncDisposable
{
    private const string LockSubject = "SELECT pg_advisory_xact_lock(hashtextextended(@subject, 0))";

    private const string SelectKey =
        "SELECT wrapped_key, master_key_version FROM thessera_keys.data_subject_keys WHERE subject_id = @subject";

    private const string SelectTombstoneExists =
        "SELECT EXISTS (SELECT 1 FROM thessera_keys.data_subject_tombstones WHERE subject_id = @subject)";

    private const string InsertKey =
        "INSERT INTO thessera_keys.data_subject_keys (subject_id, wrapped_key, master_key_version, created_at) " +
        "VALUES (@subject, @wrapped_key, @master_key_version, @created_at)";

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

        using var reader = command.ExecuteReader();

        return reader.Read() ? masterKey.Unwrap(subjectId, ReadWrapped(reader)) : null;
    }

    public async ValueTask<byte[]?> FindKeyAsync(string subjectId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        var command = _dataSource.CreateCommand(SelectKey);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("subject", subjectId);

            WrappedDataSubjectKey? wrapped = null;

            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    wrapped = ReadWrapped(reader);
                }
            }

            return wrapped is null
                ? null
                : await masterKey.UnwrapAsync(subjectId, wrapped, cancellationToken).ConfigureAwait(false);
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

        WrappedDataSubjectKey? existing = null;

        using (var select = new NpgsqlCommand(SelectKey, connection, transaction))
        {
            select.Parameters.AddWithValue("subject", subjectId);

            using var reader = select.ExecuteReader();

            if (reader.Read())
            {
                existing = ReadWrapped(reader);
            }
        }

        if (existing is not null)
        {
            transaction.Commit();
            return masterKey.Unwrap(subjectId, existing);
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

        var key = new byte[PersonalDataCipher.KeySize];

        try
        {
            var wrapped = masterKey.CreateKey(subjectId, key);

            using (var insert = new NpgsqlCommand(InsertKey, connection, transaction))
            {
                insert.Parameters.AddWithValue("subject", subjectId);
                insert.Parameters.AddWithValue("wrapped_key", wrapped.Ciphertext);
                insert.Parameters.AddWithValue("master_key_version", wrapped.MasterKeyVersion);
                insert.Parameters.AddWithValue("created_at", time.GetUtcNow());
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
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

    private static WrappedDataSubjectKey ReadWrapped(NpgsqlDataReader reader) =>
        new(reader.GetString(0), reader.GetInt32(1));

    public void Dispose() => _dataSource.Dispose();

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();
}
