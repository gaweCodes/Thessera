using System.Text.Json;
using System.Text.Json.Nodes;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Gdpr;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Tests;

public sealed class PersonalDataSerializationTests
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    [Fact]
    public void Wrap_EncryptsPersonalFields_AndLeavesTheSubjectReadable()
    {
        var patient = NewPatient();
        using var provider = OwningProvider(new InMemoryKeyStore());

        var envelope = Wrap(provider, new PatientRegistered(patient, "Ada Lovelace", "ada@example.org"));

        Assert.DoesNotContain("Ada Lovelace", envelope.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("ada@example.org", envelope.Payload, StringComparison.Ordinal);
        Assert.Contains("\"$pd\"", envelope.Payload, StringComparison.Ordinal);
        Assert.Contains(patient.Value.ToString(), envelope.Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Unwrap_DecryptsWhatWrapEncrypted()
    {
        var registered = new PatientRegistered(NewPatient(), "Ada Lovelace", "ada@example.org");
        using var provider = OwningProvider(new InMemoryKeyStore());

        var read = Unwrap(provider, Wrap(provider, registered));

        Assert.Equal(registered.Name, read.Name);
        Assert.Equal(registered.Email, read.Email);
        Assert.Equal(registered.PatientId, read.PatientId);
    }

    [Fact]
    public void Wrap_LeavesANullPersonalValueNull()
    {
        using var provider = OwningProvider(new InMemoryKeyStore());

        var envelope = Wrap(provider, new PatientRegistered(NewPatient(), "Ada Lovelace", null));

        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(envelope.Payload).RootElement.GetProperty("Email").ValueKind);
        Assert.Null(Unwrap(provider, envelope).Email);
    }

    [Fact]
    public void Unwrap_ReadsAnEncryptedValueWhosePropertiesTheStoreReordered()
    {
        var registered = new PatientRegistered(NewPatient(), "Ada Lovelace", "ada@example.org");
        using var provider = OwningProvider(new InMemoryKeyStore());
        var envelope = Wrap(provider, registered);
        var payload = JsonNode.Parse(envelope.Payload)!.AsObject();
        var name = payload["Name"]!.AsObject();
        payload["Name"] = new JsonObject(name.Reverse().Select(static property =>
            KeyValuePair.Create(property.Key, property.Value?.DeepClone())));

        var read = Unwrap(provider, envelope with { Payload = payload.ToJsonString() });

        Assert.Equal(registered.Name, read.Name);
    }

    [Fact]
    public async Task Unwrap_OfAnErasedSubject_YieldsTheDeclaredFallbackOrTheDefault()
    {
        var patient = NewPatient();
        var store = new InMemoryKeyStore();
        DomainEventEnvelope envelope;

        using (var writer = OwningProvider(store))
        {
            envelope = Wrap(writer, new PatientRegistered(patient, "Ada Lovelace", "ada@example.org"));
        }

        await store.EraseAsync(patient.Value.ToString(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        using var reader = OwningProvider(store);

        var read = Unwrap(reader, envelope);

        Assert.Null(read.Name);
        Assert.Equal("erased", read.Email);
        Assert.Equal(patient, read.PatientId);
    }

    [Fact]
    public async Task BinaryPersonalData_IsEncrypted_ReadBack_AndShreddedToEmpty()
    {
        var patient = NewPatient();
        var store = new InMemoryKeyStore();
        using var provider = OwningProvider(store);
        var serializer = provider.GetRequiredService<DomainEventEnvelopeSerializer>();

        var envelope = serializer.Wrap(
            new PatientPhotographed(patient, new byte[] { 1, 2, 3 }),
            Guid.NewGuid(),
            "patient",
            patient.Value.ToString(),
            1,
            DateTimeOffset.UtcNow);

        Assert.DoesNotContain("AQID", envelope.Payload, StringComparison.Ordinal);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<PatientPhotographed>(serializer.Unwrap(envelope)).Photo.ToArray());

        await store.EraseAsync(patient.Value.ToString(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        using var reader = OwningProvider(store);

        var shredded = Assert.IsType<PatientPhotographed>(reader.GetRequiredService<DomainEventEnvelopeSerializer>().Unwrap(envelope));
        Assert.True(shredded.Photo.IsEmpty);
    }

    [Fact]
    public void Unwrap_ReadsAPlaintextValueWrittenBeforeTheFieldWasEncrypted()
    {
        var registered = new PatientRegistered(NewPatient(), "Ada Lovelace", "ada@example.org");
        var plaintextServices = new ServiceCollection();
        plaintextServices.AddThessera(options => options.AddDomainEventsFrom(typeof(PatientRegistered).Assembly));
        using var plaintext = plaintextServices.BuildServiceProvider();
        using var provider = OwningProvider(new InMemoryKeyStore());

        var envelope = Wrap(plaintext, registered);
        var read = Unwrap(provider, envelope);

        Assert.Contains("Ada Lovelace", envelope.Payload, StringComparison.Ordinal);
        Assert.Equal(registered.Name, read.Name);
        Assert.Equal(registered.Email, read.Email);
    }

    [Fact]
    public async Task Wrap_OfAnErasedSubject_IsRefused()
    {
        var patient = NewPatient();
        var store = new InMemoryKeyStore();
        await store.EraseAsync(patient.Value.ToString(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        using var provider = OwningProvider(store);

        Assert.Throws<DataSubjectErasedException>(() => Wrap(provider, new PatientRegistered(patient, "Ada Lovelace", null)));
    }

    [Fact]
    public void Wrap_OfAnEmptyTypedKeySubject_IsRefused()
    {
        using var provider = OwningProvider(new InMemoryKeyStore());

        var refused = Assert.Throws<InvalidOperationException>(() =>
            Wrap(provider, new PatientRegistered(new PatientId(Guid.Empty), "Ada Lovelace", null)));

        Assert.Contains("is empty", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Wrap_OfAnEmptyGuidSubject_IsRefused()
    {
        using var provider = OwningProvider(new InMemoryKeyStore());

        var refused = Assert.Throws<InvalidOperationException>(() =>
            Wrap(provider, new GuidSubjectNoted(Guid.Empty, "note")));

        Assert.Contains("empty Guid", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Wrap_OfAnEmptyStringSubject_IsRefused()
    {
        using var provider = OwningProvider(new InMemoryKeyStore());

        var refused = Assert.Throws<InvalidOperationException>(() =>
            Wrap(provider, new StringSubjectNoted(string.Empty, "note")));

        Assert.Contains("empty string", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Wrap_OfANegativeNumericSubject_IsRefused()
    {
        using var provider = OwningProvider(new InMemoryKeyStore());

        var refusedInt = Assert.Throws<InvalidOperationException>(() =>
            Wrap(provider, new IntSubjectNoted(-1, "note")));
        var refusedLong = Assert.Throws<InvalidOperationException>(() =>
            Wrap(provider, new LongSubjectNoted(-1L, "note")));

        Assert.Contains("negative id", refusedInt.Message, StringComparison.Ordinal);
        Assert.Contains("negative id", refusedLong.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Wrap_OfAValidNonTypedSubject_EncryptsThePersonalField()
    {
        using var provider = OwningProvider(new InMemoryKeyStore());

        var envelopes = new IDomainEvent[]
        {
            new GuidSubjectNoted(Guid.NewGuid(), "secret note"),
            new StringSubjectNoted("subject-7", "secret note"),
            new IntSubjectNoted(0, "secret note"),
            new LongSubjectNoted(long.MaxValue, "secret note"),
        }.Select(noted => Wrap(provider, noted));

        Assert.All(envelopes, envelope => Assert.DoesNotContain("secret note", envelope.Payload, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("$pd", "2", "format version 2")]
    [InlineData("alg", "\"A512GCM\"", "algorithm 'A512GCM' with key version 1")]
    [InlineData("kv", "2", "algorithm 'A256GCM' with key version 2")]
    public void Unwrap_OfAFieldInAFormatItCannotRead_IsRefused_NamingTheOrderOfTheUpdate(
        string property,
        string json,
        string scheme)
    {
        using var provider = OwningProvider(new InMemoryKeyStore());
        var envelope = Wrap(provider, new PatientRegistered(NewPatient(), "Ada Lovelace", null));

        var refused = Assert.Throws<JsonException>(() => Unwrap(provider, WithName(envelope, name =>
            name[property] = JsonNode.Parse(json))));

        Assert.Contains(scheme, refused.Message, StringComparison.Ordinal);
        Assert.Contains("updated before any service writes it", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("format as text")]
    [InlineData("no algorithm")]
    [InlineData("no subject")]
    [InlineData("nonce not Base64")]
    [InlineData("nonce truncated")]
    [InlineData("tag truncated")]
    public void Unwrap_OfADamagedField_IsAJsonException(string damage)
    {
        using var provider = OwningProvider(new InMemoryKeyStore());
        var envelope = Wrap(provider, new PatientRegistered(NewPatient(), "Ada Lovelace", null));

        Assert.Throws<JsonException>(() => Unwrap(provider, WithName(envelope, name =>
        {
            switch (damage)
            {
                case "format as text":
                    name["$pd"] = "1";
                    break;
                case "no algorithm":
                    name.Remove("alg");
                    break;
                case "no subject":
                    name.Remove("sub");
                    break;
                case "nonce not Base64":
                    name["iv"] = "not base64!";
                    break;
                case "nonce truncated":
                    name["iv"] = Convert.ToBase64String(new byte[8]);
                    break;
                default:
                    name["ct"] = Convert.ToBase64String(new byte[8]);
                    break;
            }
        })));
    }

    [Fact]
    public void AReadOnlyHost_EncryptsWithTheOwnersExistingKey()
    {
        var patient = NewPatient();
        var owner = new InMemoryKeyStore();
        _ = owner.GetOrCreateKey(patient.Value.ToString());
        var registered = new PatientRegistered(patient, "Ada Lovelace", "ada@example.org");
        using var provider = ReadOnlyProvider(owner);

        var envelope = Wrap(provider, registered);

        Assert.DoesNotContain("Ada Lovelace", envelope.Payload, StringComparison.Ordinal);
        Assert.Equal(registered.Name, Unwrap(provider, envelope).Name);
    }

    [Fact]
    public void AReadOnlyHost_RefusesToWriteForASubjectItHasNoKeyFor()
    {
        using var provider = ReadOnlyProvider(new InMemoryKeyStore());
        var patient = NewPatient();

        var refused = Assert.Throws<InvalidOperationException>(() => Wrap(provider, new PatientRegistered(patient, "Ada Lovelace", null)));
        Assert.DoesNotContain(patient.Value.ToString(), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMaintenanceJob_RefusesToCreateAKeyEvenWhereItsServiceOwnsThem()
    {
        var store = new InMemoryKeyStore();
        using var provider = MaintenanceJobProvider(store);
        var patient = NewPatient();

        Assert.Throws<InvalidOperationException>(() => Wrap(provider, new PatientRegistered(patient, "Ada Lovelace", null)));
        Assert.Null(store.FindKey(patient.Value.ToString()));
    }

    [Fact]
    public void AMaintenanceJob_WritesWithAKeyItsServiceCreated()
    {
        var store = new InMemoryKeyStore();
        var patient = NewPatient();
        _ = store.GetOrCreateKey(patient.Value.ToString());
        var registered = new PatientRegistered(patient, "Ada Lovelace", null);
        using var provider = MaintenanceJobProvider(store);

        var envelope = Wrap(provider, registered);

        Assert.DoesNotContain("Ada Lovelace", envelope.Payload, StringComparison.Ordinal);
        Assert.Equal(registered.Name, Unwrap(provider, envelope).Name);
    }

    private static PatientId NewPatient() => new(Guid.NewGuid());

    private static ServiceProvider MaintenanceJobProvider(InMemoryKeyStore store)
    {
        var services = new ServiceCollection();
        services.AddThessera(options => options
            .AddDomainEventsFrom(typeof(PatientRegistered).Assembly)
            .UseGdpr(_ => store, Retention, subjectId => new ForgetPatient(subjectId))
            .RunAsMaintenanceJob());
        return services.BuildServiceProvider();
    }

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

    private static DomainEventEnvelope Wrap(IServiceProvider provider, PatientRegistered registered) =>
        provider.GetRequiredService<DomainEventEnvelopeSerializer>().Wrap(
            registered,
            Guid.NewGuid(),
            "patient",
            registered.PatientId.Value.ToString(),
            1,
            DateTimeOffset.UtcNow);

    private static DomainEventEnvelope Wrap(IServiceProvider provider, IDomainEvent noted) =>
        provider.GetRequiredService<DomainEventEnvelopeSerializer>().Wrap(
            noted,
            Guid.NewGuid(),
            "note",
            "note-1",
            1,
            DateTimeOffset.UtcNow);

    private static PatientRegistered Unwrap(IServiceProvider provider, DomainEventEnvelope envelope) =>
        Assert.IsType<PatientRegistered>(provider.GetRequiredService<DomainEventEnvelopeSerializer>().Unwrap(envelope));

    private static DomainEventEnvelope WithName(DomainEventEnvelope envelope, Action<JsonObject> change)
    {
        var payload = JsonNode.Parse(envelope.Payload)!.AsObject();
        change(payload["Name"]!.AsObject());
        return envelope with { Payload = payload.ToJsonString() };
    }

    private sealed record ForgetPatient(string SubjectId) : ICommand;
}
