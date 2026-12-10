using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Tests;

namespace Erasure.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class ErasureApplicationTests(PostgreSqlFixture fixture)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ErasingAPatient_RemovesItsDataFromEveryStoreAndReadModel()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var app = await ErasureApplication.StartAsync(fixture.ConnectionString, cancellationToken);
        var patientId = await RegisterAsync(app, "Ada Lovelace");
        var first = await RecordAsync(app, patientId, 72);
        var second = await RecordAsync(app, patientId, 75);
        await WaitUntilAsync(async () => await ReadingIdsAsync(app) is var ids && ids.Contains(first) && ids.Contains(second), "both readings to be projected");

        var erased = await app.ErasePatientAsync(patientId, cancellationToken);

        Assert.True(erased.IsSuccess);
        Assert.False(await app.PatientIsStoredAsync(patientId, cancellationToken));
        Assert.Equal(0, await app.CountReadingReferencesAsync(patientId, cancellationToken));
        await WaitUntilAsync(async () => !await app.ReadingIsStoredAsync(first, cancellationToken) && !await app.ReadingIsStoredAsync(second, cancellationToken), "both reading streams to be deleted");
        await WaitUntilAsync(async () => !(await PatientIdsAsync(app)).Contains(patientId), "the patient to leave the read model");
        await WaitUntilAsync(async () => await ReadingIdsAsync(app) is var ids && !ids.Contains(first) && !ids.Contains(second), "both readings to leave the read model");
    }

    [Fact]
    public async Task RecordingAReading_ForAnErasedPatient_IsNotFound()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var app = await ErasureApplication.StartAsync(fixture.ConnectionString, cancellationToken);
        var patientId = await RegisterAsync(app, "Grace Hopper");
        Assert.True((await app.ErasePatientAsync(patientId, cancellationToken)).IsSuccess);

        var recorded = await app.RecordReadingAsync(patientId, 80, cancellationToken);

        Assert.False(recorded.IsSuccess);
        Assert.Equal(FailureCategory.NotFound, Assert.Single(recorded.Failures).Category);
    }

    [Fact]
    public async Task ErasingAPatient_Twice_Succeeds()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var app = await ErasureApplication.StartAsync(fixture.ConnectionString, cancellationToken);
        var patientId = await RegisterAsync(app, "Katherine Johnson");

        Assert.True((await app.ErasePatientAsync(patientId, cancellationToken)).IsSuccess);
        Assert.True((await app.ErasePatientAsync(patientId, cancellationToken)).IsSuccess);
    }

    [Fact]
    public async Task RecordingANonPositiveReading_IsAValidationFailure()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var app = await ErasureApplication.StartAsync(fixture.ConnectionString, cancellationToken);
        var patientId = await RegisterAsync(app, "Hedy Lamarr");

        var recorded = await app.RecordReadingAsync(patientId, 0, cancellationToken);

        Assert.False(recorded.IsSuccess);
        Assert.Equal("reading.value.not-positive", Assert.Single(recorded.Failures).Code);
    }

    [Fact]
    public async Task ARestart_RebuildsTheReadModels_WithoutTheErasedData()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var cancellationToken = TestContext.Current.CancellationToken;

        Guid kept;
        Guid keptReading;
        Guid erased;
        Guid erasedReading;
        await using (var app = await ErasureApplication.StartAsync(fixture.ConnectionString, cancellationToken))
        {
            kept = await RegisterAsync(app, "Margaret Hamilton");
            keptReading = await RecordAsync(app, kept, 64);
            erased = await RegisterAsync(app, "Annie Easley");
            erasedReading = await RecordAsync(app, erased, 68);
            await WaitUntilAsync(async () => await app.ReadingIsStoredAsync(keptReading, cancellationToken) && await app.ReadingIsStoredAsync(erasedReading, cancellationToken), "both reading streams to be written");

            Assert.True((await app.ErasePatientAsync(erased, cancellationToken)).IsSuccess);
            await WaitUntilAsync(async () => !await app.ReadingIsStoredAsync(erasedReading, cancellationToken), "the erased patient's reading stream to be deleted");
        }

        await using var restarted = await ErasureApplication.StartAsync(fixture.ConnectionString, cancellationToken);

        var patients = await PatientIdsAsync(restarted);
        var readings = await ReadingIdsAsync(restarted);
        Assert.Contains(kept, patients);
        Assert.DoesNotContain(erased, patients);
        Assert.Contains(keptReading, readings);
        Assert.DoesNotContain(erasedReading, readings);
    }

    [Fact]
    public async Task ARebuild_KeepsServingTheOldPatientList_ParksItsProjections_AndAppliesThemAfterTheSwap()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var app = await ErasureApplication.StartAsync(fixture.ConnectionString, cancellationToken);
        var existing = await RegisterAsync(app, "Mary Jackson");
        var firstReading = await RecordAsync(app, existing, 70);
        await WaitUntilAsync(async () => (await PatientsAsync(app)).Any(patient => patient.Id == existing && patient.ReadingIds.Contains(firstReading)), "the first reading to reach the patient list");

        var added = Guid.Empty;
        var secondReading = Guid.Empty;
        await app.RebuildReadModelsAsync(async _ =>
        {
            added = await RegisterAsync(app, "Dorothy Vaughan");
            secondReading = await RecordAsync(app, existing, 71);
            await WaitUntilAsync(async () => await app.CountParkedProjectionsAsync(cancellationToken) >= 2, "the patient projections to be parked");
            await WaitUntilAsync(async () => (await ReadingIdsAsync(app)).Contains(secondReading), "the reading, another aggregate, to be projected right away");

            var stale = await PatientsAsync(app);
            Assert.DoesNotContain(stale, patient => patient.Id == added);
            Assert.Equal([firstReading], Assert.Single(stale, patient => patient.Id == existing).ReadingIds);
        }, cancellationToken);

        Assert.Equal(0, await app.CountParkedProjectionsAsync(cancellationToken));
        var patients = await PatientsAsync(app);
        Assert.Contains(patients, patient => patient.Id == added);
        Assert.Equal([firstReading, secondReading], Assert.Single(patients, patient => patient.Id == existing).ReadingIds);
        Assert.Contains(secondReading, await ReadingIdsAsync(app));
    }

    private static async Task<Guid> RegisterAsync(ErasureApplication app, string name)
    {
        var registered = await app.RegisterPatientAsync(name, TestContext.Current.CancellationToken);
        Assert.True(registered.IsSuccess);
        return registered.Value.Id;
    }

    private static async Task<Guid> RecordAsync(ErasureApplication app, Guid patientId, int value)
    {
        var recorded = await app.RecordReadingAsync(patientId, value, TestContext.Current.CancellationToken);
        Assert.True(recorded.IsSuccess);
        return recorded.Value.Id;
    }

    private static async Task<IReadOnlyList<PatientView>> PatientsAsync(ErasureApplication app) =>
        (await app.ListPatientsAsync(TestContext.Current.CancellationToken)).Value;

    private static async Task<IReadOnlyList<Guid>> PatientIdsAsync(ErasureApplication app) =>
        [.. (await PatientsAsync(app)).Select(patient => patient.Id)];

    private static async Task<IReadOnlyList<Guid>> ReadingIdsAsync(ErasureApplication app)
    {
        var readings = await app.ListReadingsAsync(TestContext.Current.CancellationToken);
        return [.. readings.Value.Select(reading => reading.Id)];
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string description)
    {
        var deadline = DateTimeOffset.UtcNow + Timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        Assert.Fail($"Timed out after {Timeout} waiting for {description}.");
    }
}
