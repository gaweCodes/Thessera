using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.ReadModels;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.ReadModels;
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Persistence.EfCore.Postgres.ReadModels;
using GaWeCodes.Thessera.Persistence.EfCore.ReadModels;
using GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;

namespace GaWeCodes.Thessera.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class StateStoredStagedRebuildTests(PostgreSqlFixture fixture)
{
    private const string AggregateName = "flush-probe";

    [Fact]
    public async Task ChangeDuringTheRebuild_IsHeldBack_WhileTheLiveModelServesReads_AndLandsInTheSwappedInModel()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        var id = Guid.NewGuid();
        await SendAsync(host, new StartFlushProbe(id));
        await WaitUntilAsync(async () => await ReadRowAsync(host, id) is not null);
        var readDuringRebuild = default(ProbeRow);

        host.Services.GetRequiredService<StagedRebuildHook>().Once(async () =>
        {
            await SendAsync(host, new RenameFlushProbe(id, "renamed"));
            await WaitUntilParkedAsync(host);
            readDuringRebuild = await ReadRowAsync(host, id);
        });

        await RunRebuildAsync(host);

        Assert.Equal(("probe", 1L), (readDuringRebuild!.Name, readDuringRebuild.Version));
        var row = await ReadRowAsync(host, id);
        Assert.Equal(("renamed", 2L), (row!.Name, row.Version));
        Assert.Empty(await ParkedAsync(host));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task FailedRebuild_KeepsTheLiveModel_AndStillAppliesWhatWasHeldBack()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        var id = Guid.NewGuid();
        await SendAsync(host, new StartFlushProbe(id));
        await WaitUntilAsync(async () => await ReadRowAsync(host, id) is not null);

        host.Services.GetRequiredService<StagedRebuildHook>().Once(async () =>
        {
            await SendAsync(host, new RenameFlushProbe(id, "renamed"));
            await WaitUntilParkedAsync(host);
            throw new InvalidOperationException("The shadow could not be written.");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunRebuildAsync(host));

        var row = await ReadRowAsync(host, id);
        Assert.Equal(("renamed", 2L), (row!.Name, row.Version));
        Assert.Empty(await ParkedAsync(host));
        Assert.False(await ShadowExistsAsync(host));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static Task RunRebuildAsync(IHost host) =>
        host.Services.GetRequiredService<StateStoredReadModelRebuildRunner<FlushProbeContext>>()
            .RebuildWithoutDowntimeAsync<FlushProbe, FlushProbeId, FlushProbeState>(TestContext.Current.CancellationToken);

    private static async Task<ProbeRow?> ReadRowAsync(IHost host, Guid id)
    {
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ProbeReadContext>();
        return await context.Rows.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, TestContext.Current.CancellationToken);
    }

    private static async Task<bool> ShadowExistsAsync(IHost host)
    {
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ProbeReadContext>();
        return await context.Database
            .SqlQuery<bool>($"SELECT to_regclass('staged_probe_rows_shadow') IS NOT NULL AS \"Value\"")
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private static Task<IReadOnlyList<ParkedProjection>> ParkedAsync(IHost host) =>
        host.Services.GetRequiredService<IReadModelRebuildGate>().ReadParkedAsync(AggregateName, 10, TestContext.Current.CancellationToken);

    private static Task WaitUntilParkedAsync(IHost host) =>
        WaitUntilAsync(async () => (await ParkedAsync(host)).Count > 0);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        while (!await condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        }
    }

    private static async Task SendAsync(IHost host, ICommand command)
    {
        using var scope = host.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var result = await sender.SendAsync(command, TestContext.Current.CancellationToken);
        Assert.True(result.IsSuccess);
    }

    private async Task<IHost> StartHostAsync()
    {
        var builder = Host.CreateApplicationBuilder();

        builder.AddThessera(
            options => options
                .AddDomainEventsFrom(typeof(FlushProbeStarted).Assembly)
                .UseEfCoreStateStore<FlushProbeContext>(fixture.ConnectionString)
                    .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
                .CustomizeWolverine(wolverine =>
                {
                    wolverine.Durability.Mode = DurabilityMode.Solo;
                    wolverine.ApplicationAssembly = typeof(DomainEventEnvelopeHandler).Assembly;
                }));

        builder.Services.AddScoped<ICommandHandler<StartFlushProbe>, StartFlushProbeHandler>();
        builder.Services.AddScoped<ICommandHandler<RenameFlushProbe>, RenameFlushProbeHandler>();
        builder.Services.AddDbContext<ProbeReadContext>(options => options.UseNpgsql(fixture.ConnectionString));
        builder.Services.AddScoped<IProjectionHandler<FlushProbeStarted>, ProbeRowProjection>();
        builder.Services.AddScoped<IProjectionHandler<FlushProbeRenamed>, ProbeRowProjection>();
        builder.Services.AddScoped<IStagedReadModelRebuilder<FlushProbe, FlushProbeId>, ProbeRowRebuilder>();
        builder.Services.AddSingleton<StagedRebuildHook>();

        var host = builder.Build();

        using (var scope = host.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ProbeReadContext>();

            await context.Database.ExecuteSqlRawAsync(
                "create table if not exists flush_probe_rows (id uuid primary key, name text not null, version bigint not null)",
                TestContext.Current.CancellationToken);

            await context.Database.ExecuteSqlRawAsync(
                "create table if not exists staged_probe_rows (id uuid primary key, name text not null, version bigint not null)",
                TestContext.Current.CancellationToken);

            await context.Database.ExecuteSqlRawAsync(
                "delete from staged_probe_rows",
                TestContext.Current.CancellationToken);
        }

        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }
}

public sealed class StagedRebuildHook
{
    private Func<Task>? _duringRebuild;

    public void Once(Func<Task> duringRebuild) => _duringRebuild = duringRebuild;

    public Task RunAsync() => Interlocked.Exchange(ref _duringRebuild, null)?.Invoke() ?? Task.CompletedTask;
}

public sealed class ProbeRow
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public long Version { get; set; }
}

public sealed class ProbeReadContext(DbContextOptions<ProbeReadContext> options) : DbContext(options)
{
    public DbSet<ProbeRow> Rows => Set<ProbeRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<ProbeRow>(row =>
        {
            row.ToTable("staged_probe_rows");
            row.Property(entity => entity.Id).HasColumnName("id");
            row.Property(entity => entity.Name).HasColumnName("name");
            row.Property(entity => entity.Version).HasColumnName("version");
        });
    }
}

public sealed class ProbeRowProjection(ProbeReadContext context)
    : IProjectionHandler<FlushProbeStarted>, IProjectionHandler<FlushProbeRenamed>
{
    public Task HandleAsync(FlushProbeStarted domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(metadata);

        return UpsertAsync(domainEvent.ProbeId.Value, "probe", metadata.Version, cancellationToken);
    }

    public Task HandleAsync(FlushProbeRenamed domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(metadata);

        return UpsertAsync(domainEvent.ProbeId.Value, domainEvent.Name, metadata.Version, cancellationToken);
    }

    private Task<int> UpsertAsync(Guid id, string name, long version, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO staged_probe_rows (id, name, version) VALUES ({id}, {name}, {version})
            ON CONFLICT (id) DO UPDATE SET name = excluded.name, version = excluded.version
            WHERE staged_probe_rows.version < excluded.version
            """,
            cancellationToken);
}

public sealed class ProbeRowRebuilder(ProbeReadContext context, StagedRebuildHook hook)
    : IStagedReadModelRebuilder<FlushProbe, FlushProbeId>
{
    private readonly PostgresShadowTable<ProbeReadContext, ProbeRow> _table = new(context);

    public Task BeginAsync(CancellationToken cancellationToken) => _table.BeginAsync(cancellationToken);

    public async Task RebuildAsync(FlushProbe aggregate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(aggregate);

        await hook.RunAsync();
        await _table.WriteAsync(
            [new ProbeRow { Id = aggregate.Id.Value, Name = aggregate.Name, Version = ((IStateOwner)aggregate).Version }],
            cancellationToken);
    }

    public Task SwapAsync(CancellationToken cancellationToken) => _table.SwapAsync(cancellationToken);

    public Task AbortAsync(CancellationToken cancellationToken) => _table.AbortAsync(cancellationToken);
}
