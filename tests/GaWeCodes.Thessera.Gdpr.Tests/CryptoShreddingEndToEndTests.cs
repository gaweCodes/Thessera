using System.Collections.Concurrent;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Gdpr;
using GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Wolverine;

namespace GaWeCodes.Thessera.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class CryptoShreddingEndToEndTests(PostgreSqlFixture fixture)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task PersonalDataIsStoredEncrypted_AndErasingTheSubjectShredsItAndRemovesItsAggregate()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var erasures = new ErasureLog();
        var patient = new PatientId(Guid.NewGuid());
        using var host = await StartHostAsync(erasures);

        await SendAsync(host, new RegisterPatient(patient, "Ada Lovelace", "ada@example.org"));

        var stored = await ReadStoredEventsAsync(patient);
        Assert.NotEmpty(stored);
        Assert.All(stored, data => Assert.DoesNotContain("Ada Lovelace", data, StringComparison.Ordinal));
        Assert.Contains(stored, data => data.Contains("\"$pd\"", StringComparison.Ordinal));
        Assert.Equal("Ada Lovelace", (await LoadAsync(host, patient))?.Name);

        using (var scope = host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDataSubjectEraser>()
                .EraseAsync(patient, TestContext.Current.CancellationToken);
        }

        await erasures.WaitForAsync(patient, 1);
        Assert.Null(host.Services.GetRequiredService<IDataSubjectKeyReader>().FindKey(patient.Value.ToString()));
        Assert.Null(await LoadAsync(host, patient));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ARestart_ReappliesARetainedErasure()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var erasures = new ErasureLog();
        var patient = new PatientId(Guid.NewGuid());

        using (var first = await StartHostAsync(erasures))
        {
            await SendAsync(first, new RegisterPatient(patient, "Grace Hopper", null));
            using (var scope = first.Services.CreateScope())
            {
                await scope.ServiceProvider.GetRequiredService<IDataSubjectEraser>()
                    .EraseAsync(patient, TestContext.Current.CancellationToken);
            }

            await erasures.WaitForAsync(patient, 1);
            await first.StopAsync(TestContext.Current.CancellationToken);
        }

        using var second = await StartHostAsync(erasures);

        await erasures.WaitForAsync(patient, 2);

        await second.StopAsync(TestContext.Current.CancellationToken);
    }

    private static async Task SendAsync(IHost host, ICommand command)
    {
        using var scope = host.Services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISender>()
            .SendAsync(command, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
    }

    private static async Task<Patient?> LoadAsync(IHost host, PatientId id)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IRepository<Patient, PatientId>>()
            .GetByIdAsync(id, TestContext.Current.CancellationToken);
    }

    private async Task<List<string>> ReadStoredEventsAsync(PatientId id)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "select data::text from public.mt_events where stream_id = @stream",
            connection);
        command.Parameters.AddWithValue("stream", "patient/" + id.Value);

        var stored = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            stored.Add(reader.GetString(0));
        }

        return stored;
    }

    private async Task<IHost> StartHostAsync(ErasureLog erasures) =>
        await Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddThessera(options =>
                {
                    options.AddDomainEventsFrom(typeof(PatientRegistered).Assembly);
                    options.UseMartenEventStore(fixture.ConnectionString)
                        .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup);
                    options.UseGdpr(
                        fixture.ConnectionString,
                        GdprTestSupport.DevelopmentKey(GdprTestSupport.MasterKey),
                        TimeSpan.FromDays(30),
                        static subjectId => new ErasePatient(new PatientId(Guid.Parse(subjectId))));
                });
                services.AddSingleton(erasures);
                services.AddScoped<ICommandHandler<RegisterPatient>, RegisterPatientHandler>();
                services.AddScoped<ICommandHandler<ErasePatient>, ErasePatientHandler>();
            })
            .UseWolverine(options =>
            {
                options.Durability.Mode = DurabilityMode.Solo;
                options.ApplicationAssembly = typeof(DomainEventEnvelopeHandler).Assembly;
            })
            .StartAsync(TestContext.Current.CancellationToken);

    private sealed record RegisterPatient(PatientId Id, string Name, string? Email) : ICommand;

    private sealed record ErasePatient(PatientId Id) : ICommand;

    private sealed class ErasureLog
    {
        private readonly ConcurrentDictionary<PatientId, int> _counts = new();

        public void Record(PatientId id) => _counts.AddOrUpdate(id, 1, static (_, count) => count + 1);

        public async Task WaitForAsync(PatientId id, int count)
        {
            var deadline = DateTimeOffset.UtcNow + Timeout;

            while (DateTimeOffset.UtcNow < deadline)
            {
                if (_counts.TryGetValue(id, out var recorded) && recorded >= count)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            }

            Assert.Fail($"The erase command for patient {id.Value} did not run {count} time(s) within {Timeout}.");
        }
    }

    private sealed class RegisterPatientHandler(IRepository<Patient, PatientId> repository, IUnitOfWork unitOfWork)
        : ICommandHandler<RegisterPatient>
    {
        public async Task<Result> HandleAsync(RegisterPatient command, CancellationToken cancellationToken)
        {
            await repository.AddAsync(Patient.Register(command.Id, command.Name, command.Email), cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);
            return Result.Success();
        }
    }

    private sealed class ErasePatientHandler(
        IRepository<Patient, PatientId> repository,
        IUnitOfWork unitOfWork,
        ErasureLog erasures) : ICommandHandler<ErasePatient>
    {
        public async Task<Result> HandleAsync(ErasePatient command, CancellationToken cancellationToken)
        {
            if (await repository.GetByIdAsync(command.Id, cancellationToken) is { } patient)
            {
                patient.Remove();
                await repository.RemoveAsync(patient, cancellationToken);
                await unitOfWork.CommitAsync(cancellationToken);
            }

            erasures.Record(command.Id);
            return Result.Success();
        }
    }
}
