using System.Collections.Concurrent;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.ReadModels;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.ReadModels;
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Persistence.Marten.ReadModels;
using GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.Persistence.Durability;

namespace GaWeCodes.Thessera.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class EventSourcedStagedRebuildTests(PostgreSqlFixture fixture)
{
    private const string AggregateName = "rebuild-probe";

    [Fact]
    public async Task ChangeDuringTheRebuild_IsHeldBack_WhileTheLiveModelServesReads_AndLandsInTheSwappedInModel()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        var board = host.Services.GetRequiredService<ProbeBoard>();
        var id = Guid.NewGuid();
        await SendAsync(host, new StartRebuildProbe(id));
        await WaitUntilAsync(() => Task.FromResult(board.Find(id) is not null));
        var readDuringRebuild = default((string Name, long Version)?);

        board.DuringRebuild(id, async () =>
        {
            await SendAsync(host, new RenameRebuildProbe(id, "renamed"));
            await WaitUntilParkedAsync(host);
            readDuringRebuild = board.Find(id);
        });

        await RunRebuildAsync(host);

        Assert.Equal((string.Empty, 1L), readDuringRebuild);
        Assert.Equal(("renamed", 2L), board.Find(id));
        Assert.Empty(await ParkedAsync(host));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task FailedRebuild_KeepsTheLiveModel_AndStillAppliesWhatWasHeldBack()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        var board = host.Services.GetRequiredService<ProbeBoard>();
        var id = Guid.NewGuid();
        await SendAsync(host, new StartRebuildProbe(id));
        await WaitUntilAsync(() => Task.FromResult(board.Find(id) is not null));

        board.DuringRebuild(id, async () =>
        {
            await SendAsync(host, new RenameRebuildProbe(id, "renamed"));
            await WaitUntilParkedAsync(host);
            throw new InvalidOperationException("The shadow could not be written.");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunRebuildAsync(host));

        Assert.Equal(("renamed", 2L), board.Find(id));
        Assert.False(board.HasShadow);
        Assert.Empty(await ParkedAsync(host));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task HeldBackProjectionThatCannotBeApplied_IsDeadLettered_AndLandsOnceReplayed()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var host = await StartHostAsync();
        var board = host.Services.GetRequiredService<ProbeBoard>();
        var id = Guid.NewGuid();
        await SendAsync(host, new StartRebuildProbe(id));
        await WaitUntilAsync(() => Task.FromResult(board.Find(id) is not null));
        var renameEventId = Guid.Empty;
        board.FailRenames = true;

        board.DuringRebuild(id, async () =>
        {
            await SendAsync(host, new RenameRebuildProbe(id, "renamed"));
            await WaitUntilParkedAsync(host);
            renameEventId = Assert.Single(await ParkedAsync(host)).Envelope.EventId;
        });

        await RunRebuildAsync(host);

        var deadLetters = host.Services.GetRequiredService<IMessageStore>().DeadLetters;
        var deadLetter = await deadLetters.DeadLetterEnvelopeByIdAsync(renameEventId);
        Assert.NotNull(deadLetter);
        Assert.Equal(typeof(InvalidOperationException).FullName, deadLetter.ExceptionType);
        Assert.Equal((string.Empty, 1L), board.Find(id));
        Assert.Empty(await ParkedAsync(host));

        board.FailRenames = false;
        await deadLetters.MarkDeadLetterEnvelopesAsReplayableAsync([renameEventId]);
        await WaitUntilAsync(() => Task.FromResult(board.Find(id) == ("renamed", 2L)));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }
    private static Task RunRebuildAsync(IHost host) =>
        host.Services.GetRequiredService<EventSourcedReadModelRebuildRunner>()
            .RebuildWithoutDowntimeAsync<RebuildProbe, RebuildProbeId>(TestContext.Current.CancellationToken);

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
                .AddDomainEventsFrom(typeof(RebuildProbeStarted).Assembly)
                .UseMartenEventStore(fixture.ConnectionString)
                    .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
                .CustomizeWolverine(wolverine =>
                {
                    wolverine.Durability.Mode = DurabilityMode.Solo;
                    wolverine.ApplicationAssembly = typeof(DomainEventEnvelopeHandler).Assembly;
                }));

        builder.Services.AddScoped<ICommandHandler<StartRebuildProbe>, StartRebuildProbeHandler>();
        builder.Services.AddScoped<ICommandHandler<RenameRebuildProbe>, RenameRebuildProbeHandler>();
        builder.Services.AddSingleton<ProbeBoard>();
        builder.Services.AddScoped<IProjectionHandler<RebuildProbeStarted>, ProbeBoardProjection>();
        builder.Services.AddScoped<IProjectionHandler<RebuildProbeRenamed>, ProbeBoardProjection>();
        builder.Services.AddScoped<IStagedReadModelRebuilder<RebuildProbe, RebuildProbeId>, ProbeBoardRebuilder>();

        var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }
}

public sealed class ProbeBoard
{
    private readonly Lock _gate = new();
    private Dictionary<Guid, (string Name, long Version)> _live = [];
    private Dictionary<Guid, (string Name, long Version)>? _shadow;
    private readonly ConcurrentDictionary<Guid, Func<Task>> _duringRebuild = new();

    public bool HasShadow
    {
        get
        {
            lock (_gate)
            {
                return _shadow is not null;
            }
        }
    }

    public bool FailRenames { get; set; }

    public void DuringRebuild(Guid id, Func<Task> action) => _duringRebuild[id] = action;

    public Task RunDuringRebuildAsync(Guid id) =>
        _duringRebuild.TryRemove(id, out var action) ? action() : Task.CompletedTask;

    public (string Name, long Version)? Find(Guid id)
    {
        lock (_gate)
        {
            return _live.TryGetValue(id, out var entry) ? entry : null;
        }
    }

    public void Project(Guid id, string? name, long version)
    {
        lock (_gate)
        {
            var current = _live.TryGetValue(id, out var entry) ? entry : (Name: string.Empty, Version: 0L);

            if (version > current.Version)
            {
                _live[id] = (name ?? current.Name, version);
            }
        }
    }

    public void BeginShadow()
    {
        lock (_gate)
        {
            _shadow = [];
        }
    }

    public void WriteShadow(Guid id, string name, long version)
    {
        lock (_gate)
        {
            _shadow![id] = (name, version);
        }
    }

    public void SwapShadow()
    {
        lock (_gate)
        {
            _live = _shadow!;
            _shadow = null;
        }
    }

    public void DropShadow()
    {
        lock (_gate)
        {
            _shadow = null;
        }
    }
}

public sealed class ProbeBoardProjection(ProbeBoard board)
    : IProjectionHandler<RebuildProbeStarted>, IProjectionHandler<RebuildProbeRenamed>
{
    public Task HandleAsync(RebuildProbeStarted domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(metadata);

        board.Project(domainEvent.ProbeId.Value, null, metadata.Version);
        return Task.CompletedTask;
    }

    public Task HandleAsync(RebuildProbeRenamed domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(metadata);

        if (board.FailRenames)
        {
            throw new InvalidOperationException("The rename cannot be projected.");
        }

        board.Project(domainEvent.ProbeId.Value, domainEvent.Name, metadata.Version);
        return Task.CompletedTask;
    }
}

public sealed class ProbeBoardRebuilder(ProbeBoard board) : IStagedReadModelRebuilder<RebuildProbe, RebuildProbeId>
{
    public Task BeginAsync(CancellationToken cancellationToken)
    {
        board.BeginShadow();
        return Task.CompletedTask;
    }

    public async Task RebuildAsync(RebuildProbe aggregate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(aggregate);

        await board.RunDuringRebuildAsync(aggregate.Id.Value);
        board.WriteShadow(aggregate.Id.Value, aggregate.Name, ((IStateOwner)aggregate).Version);
    }

    public Task SwapAsync(CancellationToken cancellationToken)
    {
        board.SwapShadow();
        return Task.CompletedTask;
    }

    public Task AbortAsync(CancellationToken cancellationToken)
    {
        board.DropShadow();
        return Task.CompletedTask;
    }
}
