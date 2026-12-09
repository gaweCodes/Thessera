using System.Security.Cryptography;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Gdpr;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GaWeCodes.Thessera.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class PostgresKeyStoreTests(PostgreSqlFixture fixture)
{
    private const string EmptyDatabase = "gdpr_key_store_schema";
    private const string RotationDatabase = "gdpr_master_key_rotation";
    private const string RetiredEarlyDatabase = "gdpr_master_key_retired_early";
    private const string EarlierLayoutDatabase = "gdpr_key_store_earlier_layout";
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    [Fact]
    public async Task TheKeyStoreSchema_IsRequiredByAReadOnlyHost_AndCreatedByAnOwningHostThatProvisions()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var database = await CreateEmptyDatabaseAsync();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => GdprTestSupport.BuildAndStartAsync(
            options => options.UseGdprReadOnly(database, GdprTestSupport.DevelopmentKey(GdprTestSupport.MasterKey))));
        Assert.Contains("thessera_keys", failure.Message, StringComparison.Ordinal);
        Assert.False(await TableExistsAsync(database, "thessera_keys.data_subject_keys"));

        await using (await OwningAsync(database, GdprTestSupport.MasterKey))
        {
            Assert.True(await TableExistsAsync(database, "thessera_keys.data_subject_keys"));
            Assert.True(await TableExistsAsync(database, "thessera_keys.data_subject_tombstones"));
        }

        await using var reader = await GdprTestSupport.BuildAndStartAsync(
            options => options.UseGdprReadOnly(database, GdprTestSupport.DevelopmentKey(GdprTestSupport.MasterKey)));
    }

    [Fact]
    public async Task AReadOnlyHost_ReadsTheKeyTheOwnerCreated()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var subject = Guid.NewGuid().ToString();
        await using var owner = await OwningAsync(fixture.ConnectionString, GdprTestSupport.MasterKey);
        var key = owner.GetRequiredService<IDataSubjectKeyStore>().GetOrCreateKey(subject);

        await using var reader = await GdprTestSupport.BuildAndStartAsync(
            options => options.UseGdprReadOnly(fixture.ConnectionString, GdprTestSupport.DevelopmentKey(GdprTestSupport.MasterKey)));

        Assert.Equal(key, reader.GetRequiredService<IDataSubjectKeyReader>().FindKey(subject));
        Assert.Equal(key, owner.GetRequiredService<IDataSubjectKeyStore>().GetOrCreateKey(subject));
    }

    [Fact]
    public async Task FindingAKeyAsynchronously_ReadsTheKeyOrNothing_AndHonoursCancellation()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var subject = Guid.NewGuid().ToString();
        await using var owner = await OwningAsync(fixture.ConnectionString, GdprTestSupport.MasterKey);
        var store = owner.GetRequiredService<IDataSubjectKeyStore>();
        var key = store.GetOrCreateKey(subject);

        Assert.Equal(key, await store.FindKeyAsync(subject, TestContext.Current.CancellationToken));
        Assert.Null(await store.FindKeyAsync(Guid.NewGuid().ToString(), TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await store.FindKeyAsync(subject, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task AHostWithAnotherMasterKey_DoesNotStart()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var subject = Guid.NewGuid().ToString();
        await using var owner = await OwningAsync(fixture.ConnectionString, GdprTestSupport.MasterKey);
        _ = owner.GetRequiredService<IDataSubjectKeyStore>().GetOrCreateKey(subject);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => GdprTestSupport.BuildAndStartAsync(
            options => options.UseGdprReadOnly(fixture.ConnectionString, GdprTestSupport.DevelopmentKey(GdprTestSupport.OtherMasterKey))));

        Assert.IsType<CryptographicException>(failure.InnerException, exactMatch: false);
    }

    [Fact]
    public async Task RotatingTheMasterKey_RewrapsEveryKeyToTheLatestVersion_SoTheOldOneCanBeRetired()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var database = await CreateEmptyDatabaseAsync(RotationDatabase);
        var masterKey = new RotatingMasterKey();
        var subjects = Enumerable.Range(0, 3).Select(static _ => Guid.NewGuid().ToString()).ToList();
        var erased = Guid.NewGuid().ToString();
        await using var owner = await OwningAsync(database, _ => masterKey);
        var store = owner.GetRequiredService<IDataSubjectKeyStore>();
        var keys = subjects.Select(store.GetOrCreateKey).ToList();
        _ = store.GetOrCreateKey(erased);
        await store.EraseAsync(erased, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);

        masterKey.Rotate();
        var rewrapped = await owner.GetRequiredService<IDataSubjectKeyRewrapper>().RewrapAsync(TestContext.Current.CancellationToken);
        masterKey.OldestDecryptable = masterKey.Latest;

        Assert.Equal(subjects.Count, rewrapped);
        Assert.All(await StoredVersionsAsync(database), static version => Assert.Equal(2, version));
        await using var reader = await GdprTestSupport.BuildAndStartAsync(
            options => options.UseGdprReadOnly(database, _ => masterKey));
        Assert.Equal(keys, subjects.Select(reader.GetRequiredService<IDataSubjectKeyReader>().FindKey));
        Assert.Null(reader.GetRequiredService<IDataSubjectKeyReader>().FindKey(erased));
        Assert.Equal(0, await owner.GetRequiredService<IDataSubjectKeyRewrapper>().RewrapAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RetiringAMasterKeyVersionThatStillWrapsKeys_RefusesTheStart()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var database = await CreateEmptyDatabaseAsync(RetiredEarlyDatabase);
        var masterKey = new RotatingMasterKey();
        await using (var owner = await OwningAsync(database, _ => masterKey))
        {
            _ = owner.GetRequiredService<IDataSubjectKeyStore>().GetOrCreateKey(Guid.NewGuid().ToString());
        }

        masterKey.Rotate();
        masterKey.OldestDecryptable = masterKey.Latest;

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => OwningAsync(database, _ => masterKey));
        Assert.Contains("IDataSubjectKeyRewrapper", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AKeyStoreOfAnEarlierLayout_RefusesTheStart()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var database = await CreateEmptyDatabaseAsync(EarlierLayoutDatabase);
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = new NpgsqlCommand(
                "CREATE SCHEMA thessera_keys; " +
                "CREATE TABLE thessera_keys.data_subject_keys (" +
                "subject_id text PRIMARY KEY, wrapped_key bytea NOT NULL, created_at timestamptz NOT NULL); " +
                "CREATE TABLE thessera_keys.data_subject_tombstones (" +
                "subject_id text PRIMARY KEY, erased_at timestamptz NOT NULL);",
                connection);
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => GdprTestSupport.BuildAndStartAsync(
            options => options.UseGdprReadOnly(database, GdprTestSupport.DevelopmentKey(GdprTestSupport.MasterKey))));
        Assert.Contains("earlier version", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Erasing_DeletesTheKey_AndLeavesATombstoneThatRefusesANewKey()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var subject = Guid.NewGuid().ToString();
        var erasedAt = new DateTimeOffset(2026, 1, 15, 8, 30, 0, TimeSpan.Zero);
        await using var owner = await OwningAsync(fixture.ConnectionString, GdprTestSupport.MasterKey);
        var store = owner.GetRequiredService<IDataSubjectKeyStore>();
        _ = store.GetOrCreateKey(subject);

        await store.EraseAsync(subject, erasedAt, TestContext.Current.CancellationToken);
        await store.EraseAsync(subject, erasedAt.AddDays(1), TestContext.Current.CancellationToken);

        Assert.Null(store.FindKey(subject));
        Assert.Equal(
            [new DataSubjectTombstone(subject, erasedAt)],
            (await store.GetTombstonesAsync(TestContext.Current.CancellationToken))
                .Where(tombstone => tombstone.SubjectId == subject));
        var refused = Assert.Throws<DataSubjectErasedException>(() => store.GetOrCreateKey(subject));
        Assert.DoesNotContain(subject, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeletingTombstones_RemovesOnlyThoseErasedBeforeTheCutoff()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var expired = Guid.NewGuid().ToString();
        var retained = Guid.NewGuid().ToString();
        var cutoff = new DateTimeOffset(2000, 1, 15, 0, 0, 0, TimeSpan.Zero);
        await using var owner = await OwningAsync(fixture.ConnectionString, GdprTestSupport.MasterKey);
        var store = owner.GetRequiredService<IDataSubjectKeyStore>();
        await store.EraseAsync(expired, cutoff.AddTicks(-10), TestContext.Current.CancellationToken);
        await store.EraseAsync(retained, cutoff, TestContext.Current.CancellationToken);

        await store.DeleteTombstonesErasedBeforeAsync(cutoff, TestContext.Current.CancellationToken);

        var remaining = (await store.GetTombstonesAsync(TestContext.Current.CancellationToken))
            .Select(static tombstone => tombstone.SubjectId)
            .ToList();
        Assert.DoesNotContain(expired, remaining);
        Assert.Contains(retained, remaining);
    }

    private static Task<ServiceProvider> OwningAsync(string database, string masterKey) =>
        OwningAsync(database, GdprTestSupport.DevelopmentKey(masterKey));

    private static Task<ServiceProvider> OwningAsync(string database, Func<IServiceProvider, IMasterKey> masterKey) =>
        GdprTestSupport.BuildAndStartAsync(options =>
        {
            options.AddDomainEventsFrom(typeof(PatientRegistered).Assembly);
            options.UseMartenEventStore(database).ProvisionInfrastructure(InfrastructureProvisioning.AtStartup);
            options.UseGdpr(database, masterKey, Retention, static subjectId => new ForgetSubject(subjectId));
        });

    private static async Task<IReadOnlyList<int>> StoredVersionsAsync(string database)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "select master_key_version from thessera_keys.data_subject_keys order by subject_id",
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);

        var versions = new List<int>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private static async Task<bool> TableExistsAsync(string database, string table)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("select to_regclass(@table) is not null", connection);
        command.Parameters.AddWithValue("table", table);

        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) is true;
    }

    private async Task<string> CreateEmptyDatabaseAsync(string name = EmptyDatabase)
    {
        var statement = name switch
        {
            EmptyDatabase => "CREATE DATABASE " + EmptyDatabase,
            RotationDatabase => "CREATE DATABASE " + RotationDatabase,
            RetiredEarlyDatabase => "CREATE DATABASE " + RetiredEarlyDatabase,
            EarlierLayoutDatabase => "CREATE DATABASE " + EarlierLayoutDatabase,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

        await using (var connection = new NpgsqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = new NpgsqlCommand(statement, connection);
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = name }.ConnectionString;
    }

    private sealed record ForgetSubject(string SubjectId) : ICommand;
}
