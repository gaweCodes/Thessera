using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Gdpr;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Tests;

public sealed class DataSubjectKeyCheckTests
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    [Fact]
    public async Task HasKeyAsync_IsTrueForASubjectWithAKey()
    {
        var store = new InMemoryKeyStore();
        var patient = NewPatient();
        store.GetOrCreateKey(patient.Value.ToString());
        using var provider = OwningProvider(store);

        Assert.True(await Check(provider).HasKeyAsync(patient, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task HasKeyAsync_IsFalseForASubjectThatNeverHadAKey()
    {
        using var provider = OwningProvider(new InMemoryKeyStore());

        Assert.False(await Check(provider).HasKeyAsync(NewPatient(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task HasKeyAsync_SeesAnErasureAtOnce_EvenWhileSerializationStillCachesTheKey()
    {
        var store = new InMemoryKeyStore();
        var patient = NewPatient();
        var subjectId = patient.Value.ToString();
        using var provider = OwningProvider(store);
        var check = Check(provider);
        provider.GetRequiredService<DomainEventEnvelopeSerializer>().Wrap(
            new PatientRegistered(patient, "Ada Lovelace", null), Guid.NewGuid(), "patient", subjectId, 1, DateTimeOffset.UtcNow);
        Assert.True(await check.HasKeyAsync(subjectId, TestContext.Current.CancellationToken));

        await store.EraseAsync(subjectId, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);

        Assert.False(await check.HasKeyAsync(subjectId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task HasKeyAsync_OnAReadOnlyHost_AnswersFromTheOwnersKeys()
    {
        var owner = new InMemoryKeyStore();
        var patient = NewPatient();
        var subjectId = patient.Value.ToString();
        owner.GetOrCreateKey(subjectId);
        using var provider = ReadOnlyProvider(owner);
        var check = Check(provider);
        Assert.True(await check.HasKeyAsync(patient, TestContext.Current.CancellationToken));

        await owner.EraseAsync(subjectId, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);

        Assert.False(await check.HasKeyAsync(patient, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task HasKeyAsync_AsksTheReadersAsynchronousLookup()
    {
        var services = new ServiceCollection();
        services.AddThessera(options => options
            .AddDomainEventsFrom(typeof(PatientRegistered).Assembly)
            .UseGdprReadOnly(_ => new AsynchronousOnlyReader()));
        using var provider = services.BuildServiceProvider();

        Assert.True(await Check(provider).HasKeyAsync(NewPatient(), TestContext.Current.CancellationToken));
    }

    private static PatientId NewPatient() => new(Guid.NewGuid());

    private static IDataSubjectKeyCheck Check(IServiceProvider provider) =>
        provider.GetRequiredService<IDataSubjectKeyCheck>();

    private static ServiceProvider OwningProvider(InMemoryKeyStore store)
    {
        var services = new ServiceCollection();
        services.AddThessera(options => options
            .AddDomainEventsFrom(typeof(PatientRegistered).Assembly)
            .UseGdpr(_ => store, Retention, subjectId => new ForgetPatient(subjectId)));
        return services.BuildServiceProvider();
    }

    private static ServiceProvider ReadOnlyProvider(InMemoryKeyStore owner)
    {
        var services = new ServiceCollection();
        services.AddThessera(options => options
            .AddDomainEventsFrom(typeof(PatientRegistered).Assembly)
            .UseGdprReadOnly(_ => owner));
        return services.BuildServiceProvider();
    }

    private sealed record ForgetPatient(string SubjectId) : ICommand;

    private sealed class AsynchronousOnlyReader : IDataSubjectKeyReader
    {
        public byte[]? FindKey(string subjectId) =>
            throw new InvalidOperationException("The check must not block on the synchronous lookup.");

        public ValueTask<byte[]?> FindKeyAsync(string subjectId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<byte[]?>(new byte[32]);
    }
}
