using System.Collections.Concurrent;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Persistence.EfCore;
using GaWeCodes.Thessera.Persistence.EfCore.StateStored;
using GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Wolverine;

namespace GaWeCodes.Thessera.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class ProcessedCommandTablesInOneDatabaseTests(PostgreSqlFixture fixture)
{
    private const string EfFirstDatabase = "processed_commands_ef_first";
    private const string MartenFirstDatabase = "processed_commands_marten_first";
    private const string RetriedPolicyDatabase = "processed_commands_retried_policy";

    [Fact]
    public async Task EfCoreTablesCreatedFirst_SurviveMartenProvisioningUnchanged()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var connectionString = await CreateDatabaseAsync(EfFirstDatabase);
        using var host = BuildHost(connectionString, new HandlerCalls());

        await CreateEfCoreTablesAsync(host);
        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal("PK_thessera_processed_commands", await PrimaryKeyOfAsync(connectionString, "thessera_processed_commands"));
        Assert.NotNull(await PrimaryKeyOfAsync(connectionString, "thessera_marten_processed_commands"));
    }

    [Fact]
    public async Task MartenProvisionedFirst_LeavesRoomForTheEfCoreTables()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var connectionString = await CreateDatabaseAsync(MartenFirstDatabase);
        using var host = BuildHost(connectionString, new HandlerCalls());

        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
        await CreateEfCoreTablesAsync(host);

        Assert.Equal("PK_thessera_processed_commands", await PrimaryKeyOfAsync(connectionString, "thessera_processed_commands"));
        Assert.NotNull(await PrimaryKeyOfAsync(connectionString, "thessera_marten_processed_commands"));
    }

    [Fact]
    public async Task RetriedPolicyAcrossBothStores_SkipsTheCommittedCommandAndMarksEachInItsOwnTable()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var connectionString = await CreateDatabaseAsync(RetriedPolicyDatabase);
        var calls = new HandlerCalls();
        using var host = BuildHost(connectionString, calls);
        await CreateEfCoreTablesAsync(host);
        await host.StartAsync(TestContext.Current.CancellationToken);
        var domainEvent = new ProbeAndCounterRequested(Guid.NewGuid(), Guid.NewGuid());
        var metadata = new DomainEventMetadata(
            Guid.NewGuid(), "mixed-request", Guid.NewGuid().ToString(), 1, DateTimeOffset.UtcNow);
        calls.FailOnceFor(domainEvent.Counter);

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunPoliciesAsync(host, domainEvent, metadata));
        await RunPoliciesAsync(host, domainEvent, metadata);

        Assert.Equal(1, calls.For(domainEvent.Probe));
        Assert.Equal(2, calls.For(domainEvent.Counter));
        Assert.Equal(1, await CountRowsAsync(connectionString, "thessera_processed_commands"));
        Assert.Equal(1, await CountRowsAsync(connectionString, "thessera_marten_processed_commands"));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private async Task<string> CreateDatabaseAsync(string name)
    {
        var statement = name switch
        {
            EfFirstDatabase => "create database " + EfFirstDatabase,
            MartenFirstDatabase => "create database " + MartenFirstDatabase,
            RetriedPolicyDatabase => "create database " + RetriedPolicyDatabase,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

        await using (var connection = new NpgsqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = new NpgsqlCommand(statement, connection);
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = name }.ConnectionString;
    }

    private static async Task CreateEfCoreTablesAsync(IHost host)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MixedStoreWriteContext>()
            .GetService<IRelationalDatabaseCreator>()
            .CreateTablesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string?> PrimaryKeyOfAsync(string connectionString, string table)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var query = new NpgsqlCommand(
            "select constraint_name from information_schema.table_constraints "
            + "where table_schema = 'public' and table_name = @table and constraint_type = 'PRIMARY KEY'",
            connection);
        query.Parameters.AddWithValue("table", table);
        return (string?)await query.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<long> CountRowsAsync(string connectionString, string table)
    {
        var statement = table switch
        {
            "thessera_processed_commands" => "select count(*) from public.thessera_processed_commands",
            "thessera_marten_processed_commands" => "select count(*) from public.thessera_marten_processed_commands",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
        };

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var query = new NpgsqlCommand(statement, connection);
        return (long)(await query.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static async Task RunPoliciesAsync(IHost host, ProbeAndCounterRequested domainEvent, DomainEventMetadata metadata)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PolicyRunner>()
            .RunAsync(domainEvent, metadata, TestContext.Current.CancellationToken);
    }

    private static IHost BuildHost(string connectionString, HandlerCalls calls)
    {
        var builder = Host.CreateApplicationBuilder();

        builder.AddThessera(
            options => options
                .AddDomainEventsFrom(typeof(FlushProbeStarted).Assembly)
                .AddDomainEventsFrom(typeof(ProbeAndCounterRequested).Assembly)
                .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
                .UseEfCoreStateStore<MixedStoreWriteContext>(connectionString)
                .UseMartenEventStore(connectionString, typeof(Counter))
                .CustomizeWolverine(wolverine =>
                {
                    wolverine.Durability.Mode = DurabilityMode.Solo;
                    wolverine.ApplicationAssembly = typeof(DomainEventEnvelopeHandler).Assembly;
                }));

        builder.Services.AddSingleton(calls);
        builder.Services.AddScoped<ICommandHandler<OpenProbe>, OpenProbeHandler>();
        builder.Services.AddScoped<ICommandHandler<OpenCounter>, OpenCounterHandler>();
        builder.Services.AddScoped<IDomainEventPolicy<ProbeAndCounterRequested>, OpenProbeAndCounterPolicy>();

        return builder.Build();
    }

    [EventName("mixed-store-probe-and-counter-requested-v1")]
    private sealed record ProbeAndCounterRequested(Guid Probe, Guid Counter) : IDomainEvent;

    private sealed record OpenProbe(Guid Id) : ICommand;

    private sealed record OpenCounter(Guid Id) : ICommand;

    private sealed class OpenProbeAndCounterPolicy : IDomainEventPolicy<ProbeAndCounterRequested>
    {
        public IEnumerable<ICommand> Decide(ProbeAndCounterRequested domainEvent, DomainEventMetadata metadata)
        {
            yield return new OpenProbe(domainEvent.Probe);
            yield return new OpenCounter(domainEvent.Counter);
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
            _ = calls.CountAndDecideToFail(command.Id);
            await repository.AddAsync(FlushProbe.Create(new FlushProbeId(command.Id)), cancellationToken);
            return Result.Success();
        }
    }

    private sealed class OpenCounterHandler(HandlerCalls calls, IRepository<Counter, CounterId> repository)
        : ICommandHandler<OpenCounter>
    {
        public async Task<Result> HandleAsync(OpenCounter command, CancellationToken cancellationToken)
        {
            if (calls.CountAndDecideToFail(command.Id))
            {
                return Result.Failed(Failure.BusinessRule("counter.unavailable", "The counter cannot be opened yet."));
            }

            await repository.AddAsync(Counter.Create(new CounterId(command.Id)), cancellationToken);
            return Result.Success();
        }
    }
}

public sealed class MixedStoreWriteContext(DbContextOptions<MixedStoreWriteContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<FlushProbeState>(entity =>
        {
            entity.ToTable("mixed_store_probe_rows");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.Id).HasColumnName("id");
            entity.Property(state => state.Name).HasColumnName("name");
            entity.Property(state => state.Version).HasColumnName("version").IsConcurrencyToken();
        });

        modelBuilder.MapThesseraProcessedCommands();
        modelBuilder.ApplyEntityKeyConversions();
    }
}
