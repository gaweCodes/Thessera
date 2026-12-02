using System.Reflection;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;
using JasperFx.Events;
using Marten;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;

namespace GaWeCodes.Thessera.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class MartenEventSourcedRepositoryTests(PostgreSqlFixture fixture)
{
    [Fact]
    public async Task SaveThenReload_ReturnsTheFoldedStateAndVersion()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        var id = new CounterId(Guid.NewGuid());

        using (var scope = host.Services.CreateScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var counter = Counter.Create(id);
            counter.Increment(5);

            await repository.AddAsync(counter, TestContext.Current.CancellationToken);
            await unitOfWork.CommitAsync(TestContext.Current.CancellationToken);
        }

        using (var verification = host.Services.CreateScope())
        {
            var repository = verification.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
            var reloaded = await repository.GetByIdAsync(id, TestContext.Current.CancellationToken);

            Assert.NotNull(reloaded);
            Assert.Equal(5, reloaded!.Total);
            Assert.Equal(2, ((IStateOwner)reloaded).Version);
        }

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Reload_ChangeAndCommit_AdvancesTheVersion()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        var id = new CounterId(Guid.NewGuid());

        await SeedAsync(host, id, increments: 5);

        using (var scope = host.Services.CreateScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var counter = await repository.GetByIdAsync(id, TestContext.Current.CancellationToken);

            counter!.Increment(3);
            await unitOfWork.CommitAsync(TestContext.Current.CancellationToken);
        }

        using (var verification = host.Services.CreateScope())
        {
            var repository = verification.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
            var reloaded = await repository.GetByIdAsync(id, TestContext.Current.CancellationToken);

            Assert.NotNull(reloaded);
            Assert.Equal(8, reloaded!.Total);
            Assert.Equal(3, ((IStateOwner)reloaded).Version);
        }

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ConcurrentCommitsOnTheSameStream_RaiseAConcurrencyException()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        var id = new CounterId(Guid.NewGuid());

        await SeedAsync(host, id, increments: 1);

        using var scopeA = host.Services.CreateScope();
        using var scopeB = host.Services.CreateScope();

        var repositoryA = scopeA.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
        var repositoryB = scopeB.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
        var counterA = await repositoryA.GetByIdAsync(id, TestContext.Current.CancellationToken);
        var counterB = await repositoryB.GetByIdAsync(id, TestContext.Current.CancellationToken);

        counterA!.Increment(1);
        await scopeA.ServiceProvider.GetRequiredService<IUnitOfWork>().CommitAsync(TestContext.Current.CancellationToken);

        counterB!.Increment(1);
        var exception = await Record.ExceptionAsync(
            () => scopeB.ServiceProvider.GetRequiredService<IUnitOfWork>()
                .CommitAsync(TestContext.Current.CancellationToken));

        Assert.NotNull(exception);
        Assert.IsAssignableFrom<EventStreamUnexpectedMaxEventIdException>(exception);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AddAsync_WithEmptyIdentity_Throws()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
        var emptyHull = AggregateFactory.CreateEmpty<Counter>();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => repository.AddAsync(emptyHull, TestContext.Current.CancellationToken));

        Assert.Contains("has no identity", exception.Message, StringComparison.Ordinal);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Remove_DeletesTheStream()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        var id = new CounterId(Guid.NewGuid());

        await SeedAsync(host, id, increments: 2);

        using (var scope = host.Services.CreateScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
            var counter = await repository.GetByIdAsync(id, TestContext.Current.CancellationToken);

            counter!.Remove();
            await repository.RemoveAsync(counter, TestContext.Current.CancellationToken);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>()
                .CommitAsync(TestContext.Current.CancellationToken);
        }

        using (var verification = host.Services.CreateScope())
        {
            var session = verification.ServiceProvider.GetRequiredService<IDocumentSession>();
            var streamKey = EntityKeyFormatter.GetStreamKey("counter", EntityKeyFormatter.GetKeyValue(id));
            var events = await session.Events.FetchStreamAsync(streamKey, token: TestContext.Current.CancellationToken);
            var repository = verification.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();

            Assert.Empty(events);
            Assert.Null(await repository.GetByIdAsync(id, TestContext.Current.CancellationToken));
        }

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ACommandThatLoadedTheAggregateBeforeItsRemoval_FailsAsAConcurrencyConflict()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        var id = new CounterId(Guid.NewGuid());

        await SeedAsync(host, id, increments: 1);

        using var stale = host.Services.CreateScope();
        using var removal = host.Services.CreateScope();

        var staleCounter = await stale.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>()
            .GetByIdAsync(id, TestContext.Current.CancellationToken);
        var removalRepository = removal.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
        var removedCounter = await removalRepository.GetByIdAsync(id, TestContext.Current.CancellationToken);

        removedCounter!.Remove();
        await removalRepository.RemoveAsync(removedCounter, TestContext.Current.CancellationToken);
        await removal.ServiceProvider.GetRequiredService<IUnitOfWork>()
            .CommitAsync(TestContext.Current.CancellationToken);

        staleCounter!.Increment(1);
        var exception = await Record.ExceptionAsync(
            () => stale.ServiceProvider.GetRequiredService<IUnitOfWork>()
                .CommitAsync(TestContext.Current.CancellationToken));

        Assert.IsAssignableFrom<EventStreamUnexpectedMaxEventIdException>(exception);

        using var verification = host.Services.CreateScope();
        Assert.Null(await verification.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>()
            .GetByIdAsync(id, TestContext.Current.CancellationToken));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GetByIdAsync_WithEmptyIdentity_ReturnsNull()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();

        var reloaded = await repository.GetByIdAsync(new CounterId(Guid.Empty), TestContext.Current.CancellationToken);

        Assert.Null(reloaded);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GetByIdAsync_ReadsARetiredEventAsItsSuccessor()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync(typeof(RebuildProbeRetitled).Assembly);
        var id = await EventSourcedReadModelRebuildRunnerTests.SeedRetiredStreamAsync(host, "Pasta");

        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<RebuildProbe, RebuildProbeId>>();
        var reloaded = await repository.GetByIdAsync(id, TestContext.Current.CancellationToken);

        Assert.NotNull(reloaded);
        Assert.Equal("Pasta", reloaded!.Name);
        Assert.Equal(2, ((IStateOwner)reloaded).Version);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private Task<IHost> StartHostAsync() => StartHostAsync(typeof(CounterCreated).Assembly);

    private async Task<IHost> StartHostAsync(Assembly domainEvents)
    {
        var builder = Host.CreateApplicationBuilder();

        builder.AddThessera(options => options
            .AddDomainEventsFrom(domainEvents)
            .UseMartenEventStore(fixture.ConnectionString)
            .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
            .CustomizeWolverine(ConfigureDurability));

        var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }

    private static async Task SeedAsync(IHost host, CounterId id, int increments)
    {
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var counter = Counter.Create(id);
        counter.Increment(increments);
        await repository.AddAsync(counter, TestContext.Current.CancellationToken);
        await unitOfWork.CommitAsync(TestContext.Current.CancellationToken);
    }

    private static void ConfigureDurability(WolverineOptions options)
    {
        options.Durability.Mode = DurabilityMode.Solo;
        options.ApplicationAssembly = typeof(DomainEventEnvelopeHandler).Assembly;
    }
}
