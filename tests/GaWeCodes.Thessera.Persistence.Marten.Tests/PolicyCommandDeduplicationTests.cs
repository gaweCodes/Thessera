using System.Collections.Concurrent;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;
using Marten;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;

namespace GaWeCodes.Thessera.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class PolicyCommandDeduplicationTests(PostgreSqlFixture fixture)
{
    [Fact]
    public async Task RetriedPolicy_SkipsTheCommandThatAlreadyCommitted()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var calls = new HandlerCalls();
        using var host = await StartHostAsync(calls);
        var domainEvent = new CountersRequested(Guid.NewGuid(), Guid.NewGuid());
        var metadata = NewMetadata();
        calls.FailOnceFor(domainEvent.Second);

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunPoliciesAsync(host, domainEvent, metadata));
        await RunPoliciesAsync(host, domainEvent, metadata);

        Assert.Equal(1, calls.For(domainEvent.First));
        Assert.Equal(2, calls.For(domainEvent.Second));
        Assert.True(await ExistsAsync(host, domainEvent.First));
        Assert.True(await ExistsAsync(host, domainEvent.Second));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PurgedMarks_NoLongerSkipTheirCommands()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var calls = new HandlerCalls();
        using var host = await StartHostAsync(calls);
        var domainEvent = new CountersRequested(Guid.NewGuid(), Guid.NewGuid());
        var metadata = NewMetadata();

        await RunPoliciesAsync(host, domainEvent, metadata);

        using (var scope = host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IProcessedCommandLog>()
                .PurgeAsync(DateTimeOffset.UtcNow.AddMinutes(1), TestContext.Current.CancellationToken);
        }

        await RunPoliciesAsync(host, domainEvent, metadata);

        Assert.Equal(2, calls.For(domainEvent.First));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheHost_PurgesMarksOnceTheDeadLetterRetentionHasPassed()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var calls = new HandlerCalls();
        var domainEvent = new CountersRequested(Guid.NewGuid(), Guid.NewGuid());
        var metadata = NewMetadata();

        using (var host = await StartHostAsync(calls))
        {
            await RunPoliciesAsync(host, domainEvent, metadata);
            await host.StopAsync(TestContext.Current.CancellationToken);
        }

        using (var host = await StartHostAsync(calls, new ShiftedClock(TimeSpan.FromDays(32))))
        {
            await WaitUntilNoMarkIsLeftAsync(host);
            await RunPoliciesAsync(host, domainEvent, metadata);
            await host.StopAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, calls.For(domainEvent.First));
    }

    private static async Task WaitUntilNoMarkIsLeftAsync(IHost host)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);

        while (DateTimeOffset.UtcNow < deadline)
        {
            using var scope = host.Services.CreateScope();
            var marks = await scope.ServiceProvider.GetRequiredService<IDocumentSession>().AdvancedSql.QueryAsync<long>(
                "select count(*) from public.thessera_marten_processed_commands",
                TestContext.Current.CancellationToken);

            if (marks[0] == 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        Assert.Fail("The host did not purge the expired processed-command marks.");
    }

    [Fact]
    public async Task RefreshedMark_OutlivesAPurgeOfItsFirstTimeButNeverMovesBack()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync(new HandlerCalls());
        var commandId = Guid.NewGuid();
        var recordedAt = DateTimeOffset.UtcNow.AddDays(-3);

        await WithLogAsync(host, async (log, services) =>
        {
            log.Record(commandId, recordedAt);
            await services.GetRequiredService<IUnitOfWork>().CommitAsync(TestContext.Current.CancellationToken);
        });
        await WithLogAsync(host, (log, _) => log.RefreshAsync(commandId, recordedAt.AddDays(2), TestContext.Current.CancellationToken));
        await WithLogAsync(host, (log, _) => log.RefreshAsync(commandId, recordedAt, TestContext.Current.CancellationToken));
        await WithLogAsync(host, (log, _) => log.PurgeAsync(recordedAt.AddDays(1), TestContext.Current.CancellationToken));
        await WithLogAsync(host, async (log, _) => Assert.True(await log.ContainsAsync(commandId, TestContext.Current.CancellationToken)));
        await WithLogAsync(host, (log, _) => log.PurgeAsync(recordedAt.AddDays(3), TestContext.Current.CancellationToken));
        await WithLogAsync(host, async (log, _) => Assert.False(await log.ContainsAsync(commandId, TestContext.Current.CancellationToken)));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AHostWithoutAPolicy_DeclaresNoProcessedCommandTable()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync(new HandlerCalls(), registerPolicy: false);
        var store = (DocumentStore)host.Services.GetRequiredService<IDocumentStore>();

        Assert.DoesNotContain(
            store.Options.Storage.ExtendedSchemaObjects,
            static schemaObject => schemaObject.Identifier.Name == "thessera_marten_processed_commands");

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static async Task WithLogAsync(IHost host, Func<IProcessedCommandLog, IServiceProvider, Task> action)
    {
        using var scope = host.Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<IProcessedCommandLog>(), scope.ServiceProvider);
    }
    private static DomainEventMetadata NewMetadata() =>
        new(Guid.NewGuid(), "counter-request", Guid.NewGuid().ToString(), 1, DateTimeOffset.UtcNow);

    private static async Task RunPoliciesAsync(IHost host, CountersRequested domainEvent, DomainEventMetadata metadata)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PolicyRunner>()
            .RunAsync(domainEvent, metadata, TestContext.Current.CancellationToken);
    }

    private static async Task<bool> ExistsAsync(IHost host, Guid id)
    {
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
        return await repository.GetByIdAsync(new CounterId(id), TestContext.Current.CancellationToken) is not null;
    }

    private async Task<IHost> StartHostAsync(HandlerCalls calls, IClock? clock = null, bool registerPolicy = true) =>
        await Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                if (clock is not null)
                {
                    services.AddSingleton(clock);
                }

                services.AddThessera(options =>
                {
                    options.AddDomainEventsFrom(typeof(CounterCreated).Assembly);
                    options.AddDomainEventsFrom(typeof(CountersRequested).Assembly);
                    options.UseMartenEventStore(fixture.ConnectionString)
                        .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup);
                });
                services.AddSingleton(calls);
                services.AddScoped<ICommandHandler<OpenCounter>, OpenCounterHandler>();

                if (registerPolicy)
                {
                    services.AddScoped<IDomainEventPolicy<CountersRequested>, OpenRequestedCountersPolicy>();
                }
            })
            .UseWolverine(options =>
            {
                options.Durability.Mode = DurabilityMode.Solo;
                options.ApplicationAssembly = typeof(DomainEventEnvelopeHandler).Assembly;
            })
            .StartAsync(TestContext.Current.CancellationToken);

    [EventName("policy-dedup-counters-requested-v1")]
    private sealed record CountersRequested(Guid First, Guid Second) : IDomainEvent;

    private sealed record OpenCounter(Guid Id) : ICommand;

    private sealed class OpenRequestedCountersPolicy : IDomainEventPolicy<CountersRequested>
    {
        public IEnumerable<ICommand> Decide(CountersRequested domainEvent, DomainEventMetadata metadata)
        {
            yield return new OpenCounter(domainEvent.First);
            yield return new OpenCounter(domainEvent.Second);
        }
    }

    private sealed class HandlerCalls
    {
        private readonly ConcurrentDictionary<Guid, int> _calls = new();
        private Guid _failOnceFor;

        public void FailOnceFor(Guid id) => _failOnceFor = id;

        public int For(Guid id) => _calls.GetValueOrDefault(id);

        public bool CountAndDecideToFail(Guid id) =>
            _calls.AddOrUpdate(id, 1, static (_, count) => count + 1) == 1 && id == _failOnceFor;
    }

    private sealed class ShiftedClock(TimeSpan shift) : IClock
    {
        public DateTimeOffset Now => DateTimeOffset.UtcNow + shift;
    }

    private sealed class OpenCounterHandler(
        HandlerCalls calls,
        IRepository<Counter, CounterId> repository,
        IUnitOfWork unitOfWork) : ICommandHandler<OpenCounter>
    {
        public async Task<Result> HandleAsync(OpenCounter command, CancellationToken cancellationToken)
        {
            if (calls.CountAndDecideToFail(command.Id))
            {
                return Result.Failed(Failure.BusinessRule("counter.unavailable", "The counter cannot be opened yet."));
            }

            if (await repository.GetByIdAsync(new CounterId(command.Id), cancellationToken) is not null)
            {
                return Result.Success();
            }

            await repository.AddAsync(Counter.Create(new CounterId(command.Id)), cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);
            return Result.Success();
        }
    }
}
