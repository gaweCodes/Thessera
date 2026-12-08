using System.Security.Cryptography;
using GaWeCodes.Thessera.Core.Startup;
using Npgsql;

namespace GaWeCodes.Thessera.Gdpr.KeyStore;

internal sealed class MasterKeyCheck(string connectionString, IMasterKey masterKey) : IStartupCheck
{
    private const string CountOutOfRange =
        "SELECT count(*) FROM thessera_keys.data_subject_keys " +
        "WHERE master_key_version < @oldest OR master_key_version > @latest";

    private const string SampleOfVersion =
        "SELECT subject_id, wrapped_key FROM thessera_keys.data_subject_keys " +
        "WHERE master_key_version = @version LIMIT 1";

    public StartupPhase Phase => StartupPhase.BeforeHostedServicesStart;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var versions = await masterKey.GetVersionsAsync(cancellationToken).ConfigureAwait(false);

        var dataSource = NpgsqlDataSource.Create(connectionString);
        await using (dataSource.ConfigureAwait(false))
        {
            await EnsureEveryKeyDecryptableAsync(dataSource, versions, cancellationToken).ConfigureAwait(false);

            for (var version = versions.OldestDecryptable; version <= versions.Latest; version++)
            {
                await EnsureSampleUnwrapsAsync(dataSource, version, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task EnsureEveryKeyDecryptableAsync(
        NpgsqlDataSource dataSource,
        MasterKeyVersions versions,
        CancellationToken cancellationToken)
    {
        var count = dataSource.CreateCommand(CountOutOfRange);
        await using (count.ConfigureAwait(false))
        {
            count.Parameters.AddWithValue("oldest", versions.OldestDecryptable);
            count.Parameters.AddWithValue("latest", versions.Latest);

            var outOfRange = (long)(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;

            if (outOfRange > 0)
            {
                throw new InvalidOperationException(
                    $"{outOfRange} data-subject keys are wrapped under a version of the master key outside " +
                    $"{versions.OldestDecryptable} to {versions.Latest}, the versions it can unwrap now. Their " +
                    "personal data could not be read. Lower the master key's minimum decryption version until " +
                    "IDataSubjectKeyRewrapper has re-wrapped every key, or restore the master key's lost versions.");
            }
        }
    }

    private async Task EnsureSampleUnwrapsAsync(NpgsqlDataSource dataSource, int version, CancellationToken cancellationToken)
    {
        string subjectId;
        WrappedDataSubjectKey wrapped;

        var sample = dataSource.CreateCommand(SampleOfVersion);
        await using (sample.ConfigureAwait(false))
        {
            sample.Parameters.AddWithValue("version", version);

            var reader = await sample.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                subjectId = reader.GetString(0);
                wrapped = new WrappedDataSubjectKey(reader.GetString(1), version);
            }
        }

        try
        {
            var key = await masterKey.UnwrapAsync(subjectId, wrapped, cancellationToken).ConfigureAwait(false);
            CryptographicOperations.ZeroMemory(key);
        }
        catch (CryptographicException exception)
        {
            throw new InvalidOperationException(
                $"The configured master key cannot unwrap a data-subject key stored under its version {version}. " +
                "It is not the master key these keys were wrapped with; every personal field would be unreadable.",
                exception);
        }
    }
}
