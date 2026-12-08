using Npgsql;

namespace GaWeCodes.Thessera.Gdpr.KeyStore;

internal sealed class PostgresDataSubjectKeyRewrapper(string connectionString, IMasterKey masterKey)
    : IDataSubjectKeyRewrapper, IDisposable, IAsyncDisposable
{
    private const int BatchSize = 100;

    private const string SelectBatch =
        "SELECT subject_id, wrapped_key, master_key_version FROM thessera_keys.data_subject_keys " +
        "WHERE master_key_version < @latest AND subject_id > @after ORDER BY subject_id LIMIT @limit";

    private const string UpdateKey =
        "UPDATE thessera_keys.data_subject_keys SET wrapped_key = @rewrapped, master_key_version = @version " +
        "WHERE subject_id = @subject AND wrapped_key = @wrapped";

    private readonly NpgsqlDataSource _dataSource = NpgsqlDataSource.Create(connectionString);

    public async Task<int> RewrapAsync(CancellationToken cancellationToken)
    {
        var versions = await masterKey.GetVersionsAsync(cancellationToken).ConfigureAwait(false);
        var rewrapped = 0;
        var after = string.Empty;

        while (true)
        {
            var batch = await SelectBatchAsync(versions.Latest, after, cancellationToken).ConfigureAwait(false);

            foreach (var (subjectId, wrapped) in batch)
            {
                var replacement = await masterKey.RewrapAsync(subjectId, wrapped, cancellationToken).ConfigureAwait(false);
                rewrapped += await UpdateAsync(subjectId, wrapped, replacement, cancellationToken).ConfigureAwait(false);
            }

            if (batch.Count < BatchSize)
            {
                return rewrapped;
            }

            after = batch[^1].SubjectId;
        }
    }

    public void Dispose() => _dataSource.Dispose();

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private async Task<List<(string SubjectId, WrappedDataSubjectKey Wrapped)>> SelectBatchAsync(
        int latest,
        string after,
        CancellationToken cancellationToken)
    {
        var command = _dataSource.CreateCommand(SelectBatch);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("latest", latest);
            command.Parameters.AddWithValue("after", after);
            command.Parameters.AddWithValue("limit", BatchSize);

            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                var batch = new List<(string, WrappedDataSubjectKey)>(BatchSize);

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    batch.Add((reader.GetString(0), new WrappedDataSubjectKey(reader.GetString(1), reader.GetInt32(2))));
                }

                return batch;
            }
        }
    }

    private async Task<int> UpdateAsync(
        string subjectId,
        WrappedDataSubjectKey wrapped,
        WrappedDataSubjectKey replacement,
        CancellationToken cancellationToken)
    {
        var command = _dataSource.CreateCommand(UpdateKey);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("subject", subjectId);
            command.Parameters.AddWithValue("wrapped", wrapped.Ciphertext);
            command.Parameters.AddWithValue("rewrapped", replacement.Ciphertext);
            command.Parameters.AddWithValue("version", replacement.MasterKeyVersion);

            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
