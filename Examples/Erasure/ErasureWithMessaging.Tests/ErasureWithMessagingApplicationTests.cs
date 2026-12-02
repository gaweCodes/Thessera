using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Tests;

namespace ErasureWithMessaging.Tests;

[Collection(BrokerAndDatabaseCollection.Name)]
public sealed class ErasureWithMessagingApplicationTests(PostgreSqlFixture postgres, RabbitMqFixture rabbit)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ErasingAPatient_ErasesTheCarePlanInTheOtherContextToo()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Ada Lovelace");
        await WaitUntilAsync(async () => await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken) is not null, "the care context to open a care plan");
        Assert.True((await app.WriteCareNoteAsync(patientId, "Prefers morning appointments.", TestContext.Current.CancellationToken)).IsSuccess);
        var reading = await RecordAsync(app, patientId, 72);
        await WaitUntilAsync(async () => await app.ReadingIsStoredAsync(reading, TestContext.Current.CancellationToken), "the reading stream to be written");

        Assert.True((await app.ErasePatientAsync(patientId, TestContext.Current.CancellationToken)).IsSuccess);

        Assert.False(await app.PatientIsStoredAsync(patientId, TestContext.Current.CancellationToken));
        await WaitUntilAsync(async () => !await app.ReadingIsStoredAsync(reading, TestContext.Current.CancellationToken), "the reading stream to be deleted");
        await WaitUntilAsync(async () => await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken) is null, "the care context to erase its care plan");
    }

    [Fact]
    public async Task WritingACareNote_AfterTheErasureReachedTheCareContext_IsNotFound()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Grace Hopper");
        await WaitUntilAsync(async () => await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken) is not null, "the care context to open a care plan");
        Assert.True((await app.ErasePatientAsync(patientId, TestContext.Current.CancellationToken)).IsSuccess);
        await WaitUntilAsync(async () => await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken) is null, "the care context to erase its care plan");

        var written = await app.WriteCareNoteAsync(patientId, "Too late.", TestContext.Current.CancellationToken);

        Assert.False(written.IsSuccess);
        Assert.Equal("care-plan.not_found", Assert.Single(written.Failures).Code);
    }

    [Fact]
    public async Task WritingAnEmptyCareNote_IsAValidationFailure()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Hedy Lamarr");
        await WaitUntilAsync(async () => await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken) is not null, "the care context to open a care plan");

        var written = await app.WriteCareNoteAsync(patientId, " ", TestContext.Current.CancellationToken);

        Assert.False(written.IsSuccess);
        Assert.Equal(FailureCategory.Validation, Assert.Single(written.Failures).Category);
    }

    private async Task<ErasureWithMessagingApplication> StartAsync()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);
        return await ErasureWithMessagingApplication.StartAsync(postgres.ConnectionString, rabbit.ConnectionUri, TestContext.Current.CancellationToken);
    }

    private static async Task<Guid> RegisterAsync(ErasureWithMessagingApplication app, string name)
    {
        var registered = await app.RegisterPatientAsync(name, TestContext.Current.CancellationToken);
        Assert.True(registered.IsSuccess);
        return registered.Value.Id;
    }

    private static async Task<Guid> RecordAsync(ErasureWithMessagingApplication app, Guid patientId, int value)
    {
        var recorded = await app.RecordReadingAsync(patientId, value, TestContext.Current.CancellationToken);
        Assert.True(recorded.IsSuccess);
        return recorded.Value.Id;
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
