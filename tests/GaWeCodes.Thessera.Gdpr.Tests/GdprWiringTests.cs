using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.Startup;
using GaWeCodes.Thessera.Gdpr;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PersonalDataGapFixture;

namespace GaWeCodes.Thessera.Tests;

public sealed class GdprWiringTests
{
    private const string ConnectionString = "Host=localhost;Database=keys";
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    [Theory]
    [InlineData("not base64")]
    [InlineData("AAECAwQFBgcICQoLDA0ODw==")]
    public void ADevelopmentMasterKey_RefusesAKeyThatIsNot32Base64EncodedBytes(string masterKey)
    {
        Assert.Throws<ArgumentException>(() =>
            new DevelopmentMasterKey(masterKey, new TestEnvironment(Environments.Development)));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void ADevelopmentMasterKey_RefusesAnEnvironmentOtherThanDevelopment(string environment)
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            new DevelopmentMasterKey(GdprTestSupport.MasterKey, new TestEnvironment(environment)));

        Assert.Contains(environment, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UseGdpr_RefusesATombstoneRetentionThatIsNotPositive()
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddThessera(options =>
            options.UseGdpr(ConnectionString, GdprTestSupport.DevelopmentKey(GdprTestSupport.MasterKey), TimeSpan.Zero, ForgetPatient.For)));
    }

    [Fact]
    public void UseGdpr_AndUseGdprReadOnly_CannotBothBeWired()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddThessera(options => options
            .UseGdpr(_ => new InMemoryKeyStore(), Retention, ForgetPatient.For)
            .UseGdprReadOnly(_ => new InMemoryKeyStore())));
    }

    [Fact]
    public async Task Startup_FailsForPersonalDataWithoutADataSubject()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => GdprTestSupport.BuildAndStartAsync(options => options
            .AddDomainEventsFrom(typeof(SubjectlessNoteWritten).Assembly)
            .UseGdprReadOnly(_ => new InMemoryKeyStore())));

        Assert.Contains(nameof(SubjectlessNoteWritten), failure.Message, StringComparison.Ordinal);
        Assert.Contains("[DataSubject]", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Startup_FailsWhenAHostOwnsKeysWithoutAStore()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => GdprTestSupport.BuildAndStartAsync(options => options
            .AddDomainEventsFrom(typeof(PatientRegistered).Assembly)
            .UseGdpr(_ => new InMemoryKeyStore(), Retention, ForgetPatient.For)));

        Assert.Contains("UseGdprReadOnly", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMaintenanceJob_LeavesRetainedErasuresToItsService()
    {
        var store = new InMemoryKeyStore();
        await store.EraseAsync("erased-subject", DateTimeOffset.UtcNow - (Retention * 2), TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddThessera(options => options
            .UseGdpr(_ => store, Retention, ForgetPatient.For)
            .RunAsMaintenanceJob());
        await using var provider = services.BuildServiceProvider();

        var reapplication = Assert.Single(
            provider.GetServices<IStartupCheck>(),
            check => check.GetType().Name == "TombstoneReapplication");
        await reapplication.RunAsync(TestContext.Current.CancellationToken);

        Assert.Single(await store.GetTombstonesAsync(TestContext.Current.CancellationToken));
    }

    private sealed record ForgetPatient(string SubjectId) : ICommand
    {
        public static ForgetPatient For(string subjectId) => new(subjectId);
    }
}
