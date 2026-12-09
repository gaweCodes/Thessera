using System.Collections.Concurrent;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Persistence.EfCore;
using GaWeCodes.Thessera.Persistence.EfCore.StateStored;
using GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;
using Microsoft.EntityFrameworkCore;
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
        using var host = await StartHostAsync<DedupProbeContext>(calls);
        var domainEvent = new ProbesRequested(Guid.NewGuid(), Guid.NewGuid());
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
        using var host = await StartHostAsync<DedupProbeContext>(calls);
        var domainEvent = new ProbesRequested(Guid.NewGuid(), Guid.NewGuid());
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
    public async Task HostWithAPolicy_RefusesToStartWithoutTheProcessedCommandMapping()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => StartHostAsync<FlushProbeContext>(new HandlerCalls()));

        Assert.Contains(nameof(FlushProbeContext), thrown.Message, StringComparison.Ordinal);
        Assert.Contains(
            nameof(ProcessedCommandModelBuilderExtensions.MapThesseraProcessedCommands),
            thrown.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefreshedMark_OutlivesAPurgeOfItsFirstTimeButNeverMovesBack()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync<DedupProbeContext>(new HandlerCalls());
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

    private static async Task WithLogAsync(IHost host, Func<IProcessedCommandLog, IServiceProvider, Task> action)
    {
        using var scope = host.Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<IProcessedCommandLog>(), scope.ServiceProvider);
    }
    private static DomainEventMetadata NewMetadata() =>
        new(Guid.NewGuid(), "probe-request", Guid.NewGuid().ToString(), 1, DateTimeOffset.UtcNow);

    private static async Task RunPoliciesAsync(IHost host, ProbesRequested domainEvent, DomainEventMetadata metadata)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PolicyRunner>()
            .RunAsync(domainEvent, metadata, TestContext.Current.CancellationToken);
    }

    private static async Task<bool> ExistsAsync(IHost host, Guid id)
    {
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<FlushProbe, FlushProbeId>>();
        return await repository.GetByIdAsync(new FlushProbeId(id), TestContext.Current.CancellationToken) is not null;
    }

    private async Task<IHost> StartHostAsync<TContext>(HandlerCalls calls)
        where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();

        builder.AddThessera(
            options => options
                .AddDomainEventsFrom(typeof(FlushProbeStarted).Assembly)
                .AddDomainEventsFrom(typeof(ProbesRequested).Assembly)
                .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
                .UseEfCoreStateStore<TContext>(fixture.ConnectionString)
                .CustomizeWolverine(wolverine =>
                {
                    wolverine.Durability.Mode = DurabilityMode.Solo;
                    wolverine.ApplicationAssembly = typeof(DomainEventEnvelopeHandler).Assembly;
                }));

        builder.Services.AddSingleton(calls);
        builder.Services.AddScoped<ICommandHandler<OpenProbe>, OpenProbeHandler>();
        builder.Services.AddScoped<IDomainEventPolicy<ProbesRequested>, OpenRequestedProbesPolicy>();

        var host = builder.Build();

        try
        {
            await host.StartAsync(TestContext.Current.CancellationToken);

            using var scope = host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<TContext>().Database.ExecuteSqlRawAsync(
                "create table if not exists flush_probe_rows (id uuid primary key, name text not null, version bigint not null);"
                + "create table if not exists thessera_processed_commands "
                + "(command_id uuid primary key, processed_at timestamp with time zone not null)",
                TestContext.Current.CancellationToken);

            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    [EventName("policy-dedup-probes-requested-v1")]
    private sealed record ProbesRequested(Guid First, Guid Second) : IDomainEvent;

    private sealed record OpenProbe(Guid Id) : ICommand;

    private sealed class OpenRequestedProbesPolicy : IDomainEventPolicy<ProbesRequested>
    {
        public IEnumerable<ICommand> Decide(ProbesRequested domainEvent, DomainEventMetadata metadata)
        {
            yield return new OpenProbe(domainEvent.First);
            yield return new OpenProbe(domainEvent.Second);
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

    private sealed class OpenProbeHandler(HandlerCalls calls, IRepository<FlushProbe, FlushProbeId> repository)
        : ICommandHandler<OpenProbe>
    {
        public async Task<Result> HandleAsync(OpenProbe command, CancellationToken cancellationToken)
        {
            if (calls.CountAndDecideToFail(command.Id))
            {
                return Result.Failed(Failure.BusinessRule("probe.unavailable", "The probe cannot be opened yet."));
            }

            if (await repository.GetByIdAsync(new FlushProbeId(command.Id), cancellationToken) is null)
            {
                await repository.AddAsync(FlushProbe.Create(new FlushProbeId(command.Id)), cancellationToken);
            }

            return Result.Success();
        }
    }
}

public sealed class DedupProbeContext(DbContextOptions<DedupProbeContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<FlushProbeState>(entity =>
        {
            entity.ToTable("flush_probe_rows");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.Id).HasColumnName("id");
            entity.Property(state => state.Name).HasColumnName("name");
            entity.Property(state => state.Version).HasColumnName("version").IsConcurrencyToken();
        });

        modelBuilder.MapThesseraProcessedCommands();
        modelBuilder.ApplyEntityKeyConversions();
    }
}
