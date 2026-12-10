using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Npgsql;
using Npgsql;

namespace GaWeCodes.Thessera.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class PostgresReadModelRebuildGateTests(PostgreSqlFixture fixture)
{
    private const string GateDatabase = "rebuild_gate";
    private const string UnprovisionedDatabase = "rebuild_gate_unprovisioned";

    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    [Fact]
    public async Task EnsureSchema_WithoutProvisioning_RefusesADatabaseWithoutTheSchema()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var gate = new PostgresReadModelRebuildGate(await DatabaseAsync(UnprovisionedDatabase));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => gate.EnsureSchemaAsync(provision: false, TestContext.Current.CancellationToken));

        Assert.Contains("thessera_rebuilds", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Begin_ASecondTimeForTheSameAggregate_Refuses()
    {
        var gate = await ProvisionedGateAsync();
        var aggregate = NewAggregateName();
        await gate.BeginAsync(aggregate, "first", Lease, TestContext.Current.CancellationToken);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => gate.BeginAsync(aggregate, "second", Lease, TestContext.Current.CancellationToken));

        Assert.Contains(aggregate, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Park_WithoutAMarker_LetsTheProjectionRunNow()
    {
        var gate = await ProvisionedGateAsync();

        Assert.False(await gate.TryParkAsync(Envelope(NewAggregateName(), 1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Park_BehindAMarker_KeepsEachEventOnceAndReadsThemBackInOrder()
    {
        var gate = await ProvisionedGateAsync();
        var aggregate = NewAggregateName();
        var first = Envelope(aggregate, 2);
        var second = Envelope(aggregate, 3);
        await gate.BeginAsync(aggregate, "owner", Lease, TestContext.Current.CancellationToken);

        Assert.True(await gate.TryParkAsync(first, TestContext.Current.CancellationToken));
        Assert.True(await gate.TryParkAsync(second, TestContext.Current.CancellationToken));
        Assert.True(await gate.TryParkAsync(first, TestContext.Current.CancellationToken));

        var parked = await gate.ReadParkedAsync(aggregate, 10, TestContext.Current.CancellationToken);

        Assert.Equal([first, second], parked.Select(entry => entry.Envelope));
        Assert.True(parked[0].Sequence < parked[1].Sequence);
    }

    [Fact]
    public async Task Complete_RefusesWhileAProjectionIsParked_AndSucceedsOnceItIsDeleted()
    {
        var gate = await ProvisionedGateAsync();
        var aggregate = NewAggregateName();
        await gate.BeginAsync(aggregate, "owner", Lease, TestContext.Current.CancellationToken);
        await gate.TryParkAsync(Envelope(aggregate, 2), TestContext.Current.CancellationToken);

        Assert.False(await gate.TryCompleteAsync(aggregate, "owner", TestContext.Current.CancellationToken));

        var parked = await gate.ReadParkedAsync(aggregate, 10, TestContext.Current.CancellationToken);
        await gate.DeleteParkedAsync(parked.Single().Sequence, TestContext.Current.CancellationToken);

        Assert.True(await gate.TryCompleteAsync(aggregate, "owner", TestContext.Current.CancellationToken));
        Assert.False(await gate.TryParkAsync(Envelope(aggregate, 3), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnotherOwner_CanNeitherRenewNorDrainNorComplete()
    {
        var gate = await ProvisionedGateAsync();
        var aggregate = NewAggregateName();
        await gate.BeginAsync(aggregate, "owner", Lease, TestContext.Current.CancellationToken);

        Assert.False(await gate.RenewAsync(aggregate, "stranger", Lease, TestContext.Current.CancellationToken));
        Assert.False(await gate.MarkDrainingAsync(aggregate, "stranger", TestContext.Current.CancellationToken));
        Assert.False(await gate.TryCompleteAsync(aggregate, "stranger", TestContext.Current.CancellationToken));
        Assert.True(await gate.RenewAsync(aggregate, "owner", Lease, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Claim_TakesOverOnlyAnExpiredMarker_AndTheFormerOwnerLosesIt()
    {
        var gate = await ProvisionedGateAsync();
        var expired = NewAggregateName();
        var live = NewAggregateName();
        await gate.BeginAsync(expired, "crashed", TimeSpan.FromMilliseconds(-1), TestContext.Current.CancellationToken);
        await gate.MarkDrainingAsync(expired, "crashed", TestContext.Current.CancellationToken);
        await gate.BeginAsync(live, "running", Lease, TestContext.Current.CancellationToken);

        var claim = await gate.ClaimExpiredAsync([expired, live], "rescuer", Lease, TestContext.Current.CancellationToken);
        var nothingLeft = await gate.ClaimExpiredAsync([expired, live], "another", Lease, TestContext.Current.CancellationToken);

        Assert.NotNull(claim);
        Assert.Equal(expired, claim.AggregateName);
        Assert.True(claim.IsDraining);
        Assert.Null(nothingLeft);
        Assert.False(await gate.RenewAsync(expired, "crashed", Lease, TestContext.Current.CancellationToken));
        Assert.True(await gate.TryCompleteAsync(expired, "rescuer", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ParkAndComplete_RacingEachOther_NeverLeaveAProjectionParkedBehindNoMarker()
    {
        var gate = await ProvisionedGateAsync();

        for (var attempt = 0; attempt < 50; attempt++)
        {
            var aggregate = NewAggregateName();
            await gate.BeginAsync(aggregate, "owner", Lease, TestContext.Current.CancellationToken);
            var park = Task.Run(() => gate.TryParkAsync(Envelope(aggregate, 2), TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
            var complete = Task.Run(() => gate.TryCompleteAsync(aggregate, "owner", TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);

            var parked = await park;
            var completed = await complete;

            Assert.NotEqual(parked, completed);
            Assert.Equal(parked ? 1 : 0, (await gate.ReadParkedAsync(aggregate, 10, TestContext.Current.CancellationToken)).Count);
        }
    }

    private static string NewAggregateName() => $"gate-{Guid.NewGuid():N}";

    private static DomainEventEnvelope Envelope(string aggregateName, long version) =>
        new(
            "gate-probe-v1",
            "{\"value\":1}",
            Guid.NewGuid(),
            aggregateName,
            "probe-1",
            version,
            new DateTimeOffset(2026, 3, 1, 12, 30, 15, TimeSpan.FromHours(2)).AddTicks(7));

    private async Task<PostgresReadModelRebuildGate> ProvisionedGateAsync()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var gate = new PostgresReadModelRebuildGate(await DatabaseAsync(GateDatabase));
        await gate.EnsureSchemaAsync(provision: true, TestContext.Current.CancellationToken);
        await gate.EnsureSchemaAsync(provision: false, TestContext.Current.CancellationToken);
        return gate;
    }

    private async Task<string> DatabaseAsync(string name)
    {
        var statement = name switch
        {
            GateDatabase => "CREATE DATABASE " + GateDatabase,
            UnprovisionedDatabase => "CREATE DATABASE " + UnprovisionedDatabase,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

        await using (var connection = new NpgsqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var exists = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", connection);
            exists.Parameters.AddWithValue("name", name);

            if (await exists.ExecuteScalarAsync(TestContext.Current.CancellationToken) is null)
            {
                await using var create = new NpgsqlCommand(statement, connection);

                try
                {
                    await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                }
                catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.DuplicateDatabase)
                {
                }
            }
        }

        return new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = name }.ConnectionString;
    }
}
