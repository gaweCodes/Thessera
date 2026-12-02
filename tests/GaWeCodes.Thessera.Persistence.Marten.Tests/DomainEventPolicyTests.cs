using System.Collections.Concurrent;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;

namespace GaWeCodes.Thessera.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class DomainEventPolicyTests(PostgreSqlFixture fixture)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ARemovalEvent_LetsItsPolicyRemoveADependentAggregate()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var links = new CounterLinks();
        using var host = await StartHostAsync(links);
        var owner = new CounterId(Guid.NewGuid());
        var dependent = new CounterId(Guid.NewGuid());
        links.Link(owner, dependent);

        await SendAsync(host, new CreateCounter(owner));
        await SendAsync(host, new CreateCounter(dependent));
        await SendAsync(host, new RemoveCounter(owner));

        await WaitUntilRemovedAsync(host, dependent);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static async Task SendAsync(IHost host, ICommand command)
    {
        using var scope = host.Services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISender>()
            .SendAsync(command, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
    }

    private static async Task WaitUntilRemovedAsync(IHost host, CounterId id)
    {
        var deadline = DateTimeOffset.UtcNow + Timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            using var scope = host.Services.CreateScope();
            var repository = scope.ServiceProvider.GetRequiredService<IRepository<Counter, CounterId>>();
            if (await repository.GetByIdAsync(id, TestContext.Current.CancellationToken) is null)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        Assert.Fail($"The policy did not remove counter {id.Value} within {Timeout}.");
    }

    private async Task<IHost> StartHostAsync(CounterLinks links) =>
        await Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddThessera(options =>
                {
                    options.AddDomainEventsFrom(typeof(CounterRemoved).Assembly);
                    options.UseMartenEventStore(fixture.ConnectionString)
                        .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup);
                });
                services.AddSingleton(links);
                services.AddScoped<ICommandHandler<CreateCounter>, CreateCounterHandler>();
                services.AddScoped<ICommandHandler<RemoveCounter>, RemoveCounterHandler>();
                services.AddScoped<IDomainEventPolicy<CounterRemoved>, RemoveDependentCountersPolicy>();
            })
            .UseWolverine(options =>
            {
                options.Durability.Mode = DurabilityMode.Solo;
                options.ApplicationAssembly = typeof(DomainEventEnvelopeHandler).Assembly;
            })
            .StartAsync(TestContext.Current.CancellationToken);

    private sealed record CreateCounter(CounterId Id) : ICommand;

    private sealed record RemoveCounter(CounterId Id) : ICommand;

    private sealed class CounterLinks
    {
        private readonly ConcurrentDictionary<CounterId, CounterId> _dependents = new();

        public void Link(CounterId owner, CounterId dependent) => _dependents[owner] = dependent;

        public IEnumerable<CounterId> DependentsOf(CounterId owner) =>
            _dependents.TryGetValue(owner, out var dependent) ? [dependent] : [];
    }

    private sealed class RemoveDependentCountersPolicy(CounterLinks links) : IDomainEventPolicy<CounterRemoved>
    {
        public IEnumerable<ICommand> Decide(CounterRemoved domainEvent, DomainEventMetadata metadata) =>
            links.DependentsOf(domainEvent.CounterId).Select(dependent => new RemoveCounter(dependent));
    }

    private sealed class CreateCounterHandler(IRepository<Counter, CounterId> repository, IUnitOfWork unitOfWork)
        : ICommandHandler<CreateCounter>
    {
        public async Task<Result> HandleAsync(CreateCounter command, CancellationToken cancellationToken)
        {
            await repository.AddAsync(Counter.Create(command.Id), cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);
            return Result.Success();
        }
    }

    private sealed class RemoveCounterHandler(IRepository<Counter, CounterId> repository, IUnitOfWork unitOfWork)
        : ICommandHandler<RemoveCounter>
    {
        public async Task<Result> HandleAsync(RemoveCounter command, CancellationToken cancellationToken)
        {
            if (await repository.GetByIdAsync(command.Id, cancellationToken) is not { } counter)
            {
                return Result.Success();
            }

            counter.Remove();
            await repository.RemoveAsync(counter, cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);
            return Result.Success();
        }
    }
}
