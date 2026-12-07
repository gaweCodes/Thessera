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
    private const string CreateEmptyDatabase = "CREATE DATABASE " + EmptyDatabase;
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    [Fact]
    public async Task TheKeyStoreSchema_IsRequiredByAReadOnlyHost_AndCreatedByAnOwningHostThatProvisions()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var database = await CreateEmptyDatabaseAsync();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => GdprTestSupport.BuildAndStartAsync(
            options => options.UseGdprReadOnly(database, GdprTestSupport.MasterKey)));
        Assert.Contains("thessera_keys", failure.Message, StringComparison.Ordinal);
        Assert.False(await TableExistsAsync(database, "thessera_keys.data_subject_keys"));

        await using (await OwningAsync(database, GdprTestSupport.MasterKey))
        {
            Assert.True(await TableExistsAsync(database, "thessera_keys.data_subject_keys"));
            Assert.True(await TableExistsAsync(database, "thessera_keys.data_subject_tombstones"));
        }

        await using var reader = await GdprTestSupport.BuildAndStartAsync(
            options => options.UseGdprReadOnly(database, GdprTestSupport.MasterKey));
    }

    [Fact]
    public async Task AReadOnlyHost_ReadsTheKeyTheOwnerCreated()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var subject = Guid.NewGuid().ToString();
        await using var owner = await OwningAsync(fixture.ConnectionString, GdprTestSupport.MasterKey);
        var key = owner.GetRequiredService<IDataSubjectKeyStore>().GetOrCreateKey(subject);

        await using var reader = await GdprTestSupport.BuildAndStartAsync(
            options => options.UseGdprReadOnly(fixture.ConnectionString, GdprTestSupport.MasterKey));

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
    public async Task AKeyWrappedWithAnotherMasterKey_CannotBeRead()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var subject = Guid.NewGuid().ToString();
        await using var owner = await OwningAsync(fixture.ConnectionString, GdprTestSupport.MasterKey);
        _ = owner.GetRequiredService<IDataSubjectKeyStore>().GetOrCreateKey(subject);

        await using var stranger = await GdprTestSupport.BuildAndStartAsync(
            options => options.UseGdprReadOnly(fixture.ConnectionString, GdprTestSupport.OtherMasterKey));

        Assert.ThrowsAny<CryptographicException>(
            () => stranger.GetRequiredService<IDataSubjectKeyReader>().FindKey(subject));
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
        Assert.Throws<DataSubjectErasedException>(() => store.GetOrCreateKey(subject));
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
        GdprTestSupport.BuildAndStartAsync(options =>
        {
            options.AddDomainEventsFrom(typeof(PatientRegistered).Assembly);
            options.UseMartenEventStore(database).ProvisionInfrastructure(InfrastructureProvisioning.AtStartup);
            options.UseGdpr(database, masterKey, Retention, static subjectId => new ForgetSubject(subjectId));
        });

    private static async Task<bool> TableExistsAsync(string database, string table)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("select to_regclass(@table) is not null", connection);
        command.Parameters.AddWithValue("table", table);

        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) is true;
    }

    private async Task<string> CreateEmptyDatabaseAsync()
    {
        await using (var connection = new NpgsqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = new NpgsqlCommand(CreateEmptyDatabase, connection);
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = EmptyDatabase }.ConnectionString;
    }

    private sealed record ForgetSubject(string SubjectId) : ICommand;
}
