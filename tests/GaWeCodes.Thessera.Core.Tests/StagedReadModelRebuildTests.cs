using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.ReadModels;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Core.ReadModels;
using GaWeCodes.Thessera.Core.Startup;
using GaWeCodes.Thessera.Domain.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace GaWeCodes.Thessera.Tests;

public sealed class StagedReadModelRebuildTests
{
    private const string CounterName = "counter";

    [Fact]
    public async Task Rebuild_BuildsTheShadowSwapsItAndOnlyThenReleasesTheMarker()
    {
        await using var provider = BuildProvider(withStaged: true);
        var journal = provider.GetRequiredService<RebuildJournal>();
        var first = Counter.Create(new CounterId(Guid.NewGuid()));
        var second = Counter.Create(new CounterId(Guid.NewGuid()));

        await RebuildAsync(provider, first, second);

        Assert.Equal(
            [
                "gate:begin",
                "rebuilder:begin",
                $"rebuilder:rebuild:{first.Id.Value}",
                $"rebuilder:rebuild:{second.Id.Value}",
                "gate:renew",
                "rebuilder:swap",
                "gate:draining",
                "gate:complete",
            ],
            journal.Entries);
        Assert.False(provider.GetRequiredService<FakeRebuildGate>().HasMarker(CounterName));
    }

    [Fact]
    public async Task Rebuild_AppliesTheParkedProjectionsAfterTheSwap_InTheOrderTheyWereParked()
    {
        await using var provider = BuildProvider(withStaged: true);
        var gate = provider.GetRequiredService<FakeRebuildGate>();
        var journal = provider.GetRequiredService<RebuildJournal>();
        var counterId = new CounterId(Guid.NewGuid());
        gate.ParkWhileBuilding(Increment(provider, counterId, version: 2), Increment(provider, counterId, version: 3));

        await RebuildAsync(provider, Counter.Create(counterId));

        var afterSwap = journal.Entries.SkipWhile(entry => entry != "rebuilder:swap").ToArray();
        Assert.Equal(["projection:2", "projection:3"], afterSwap.Where(entry => entry.StartsWith("projection:", StringComparison.Ordinal)));
        Assert.Empty(gate.Parked);
        Assert.False(gate.HasMarker(CounterName));
    }

    [Fact]
    public async Task Rebuild_WhenWritingFails_DiscardsTheShadowAppliesWhatWasParkedAndRethrows()
    {
        await using var provider = BuildProvider(withStaged: true);
        var gate = provider.GetRequiredService<FakeRebuildGate>();
        var journal = provider.GetRequiredService<RebuildJournal>();
        var counterId = new CounterId(Guid.NewGuid());
        journal.FailRebuild = true;
        gate.ParkWhileBuilding(Increment(provider, counterId, version: 2));

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => RebuildAsync(provider, Counter.Create(counterId)));

        Assert.Equal(RebuildJournal.FailureMessage, exception.Message);
        Assert.DoesNotContain("rebuilder:swap", journal.Entries);
        Assert.Contains("rebuilder:abort", journal.Entries);
        Assert.Contains("projection:2", journal.Entries);
        Assert.False(gate.HasMarker(CounterName));
    }

    [Fact]
    public async Task Rebuild_WhenTheLeaseIsLostBeforeTheSwap_NeitherSwapsNorDiscardsTheShadow()
    {
        await using var provider = BuildProvider(withStaged: true);
        var gate = provider.GetRequiredService<FakeRebuildGate>();
        var journal = provider.GetRequiredService<RebuildJournal>();
        gate.LoseLease = true;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => RebuildAsync(provider, Counter.Create(new CounterId(Guid.NewGuid()))));

        Assert.Contains("lease", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("rebuilder:swap", journal.Entries);
        Assert.DoesNotContain("rebuilder:abort", journal.Entries);
        Assert.True(gate.HasMarker(CounterName));
    }

    [Fact]
    public async Task Rebuild_WhenTheSwapFails_DiscardsTheShadowAppliesWhatWasParkedAndRethrows()
    {
        await using var provider = BuildProvider(withStaged: true);
        var gate = provider.GetRequiredService<FakeRebuildGate>();
        var journal = provider.GetRequiredService<RebuildJournal>();
        var counterId = new CounterId(Guid.NewGuid());
        journal.FailSwap = true;
        gate.ParkWhileBuilding(Increment(provider, counterId, version: 2));

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => RebuildAsync(provider, Counter.Create(counterId)));

        Assert.Equal(RebuildJournal.FailureMessage, exception.Message);
        Assert.Equal(["rebuilder:abort", "projection:2"], journal.Entries.SkipWhile(entry => entry != "rebuilder:abort").Where(entry => !entry.StartsWith("gate:", StringComparison.Ordinal)));
        Assert.False(gate.HasMarker(CounterName));
    }

    [Fact]
    public async Task Rebuild_WhenAParkedProjectionFailsTransientlyAfterTheSwap_RethrowsAndLeavesTheDrainToTheRecovery()
    {
        await using var provider = BuildProvider(withStaged: true, withDeadLetters: true);
        var gate = provider.GetRequiredService<FakeRebuildGate>();
        var journal = provider.GetRequiredService<RebuildJournal>();
        journal.ProjectionFailure = static _ => new TimeoutException(RebuildJournal.FailureMessage);
        gate.ParkWhileBuilding(Increment(provider, new CounterId(Guid.NewGuid()), version: 2));

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => RebuildAsync(provider, Counter.Create(new CounterId(Guid.NewGuid()))));

        Assert.Equal(RebuildJournal.FailureMessage, exception.Message);
        Assert.Contains("rebuilder:swap", journal.Entries);
        Assert.DoesNotContain("rebuilder:abort", journal.Entries);
        Assert.DoesNotContain(journal.Entries, entry => entry.StartsWith("dead-letter:", StringComparison.Ordinal));
        Assert.True(gate.HasMarker(CounterName));
        Assert.Single(gate.Parked);
    }

    [Fact]
    public async Task Rebuild_WhenAParkedProjectionCannotBeApplied_DeadLettersItAndDrainsTheRest()
    {
        await using var provider = BuildProvider(withStaged: true, withDeadLetters: true);
        var gate = provider.GetRequiredService<FakeRebuildGate>();
        var journal = provider.GetRequiredService<RebuildJournal>();
        var counterId = new CounterId(Guid.NewGuid());
        journal.ProjectionFailure = static version => version == 2 ? new InvalidOperationException(RebuildJournal.FailureMessage) : null;
        gate.ParkWhileBuilding(Increment(provider, counterId, version: 2), Increment(provider, counterId, version: 3));

        await RebuildAsync(provider, Counter.Create(counterId));

        var afterSwap = journal.Entries.SkipWhile(entry => entry != "rebuilder:swap").Where(entry => !entry.StartsWith("gate:", StringComparison.Ordinal));
        Assert.Equal(["rebuilder:swap", "dead-letter:2:InvalidOperationException", "projection:3"], afterSwap);
        Assert.Empty(gate.Parked);
        Assert.False(gate.HasMarker(CounterName));
        Assert.Single(
            provider.GetFakeLogCollector().GetSnapshot(),
            record => record.Id.Id == 6 && record.Level == LogLevel.Error && record.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task Rebuild_WhenAParkedProjectionCannotBeAppliedAndNothingTakesDeadLetters_RethrowsAndKeepsItParked()
    {
        await using var provider = BuildProvider(withStaged: true);
        var gate = provider.GetRequiredService<FakeRebuildGate>();
        var journal = provider.GetRequiredService<RebuildJournal>();
        journal.ProjectionFailure = static _ => new InvalidOperationException(RebuildJournal.FailureMessage);
        gate.ParkWhileBuilding(Increment(provider, new CounterId(Guid.NewGuid()), version: 2));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RebuildAsync(provider, Counter.Create(new CounterId(Guid.NewGuid()))));

        Assert.Equal(RebuildJournal.FailureMessage, exception.Message);
        Assert.True(gate.HasMarker(CounterName));
        Assert.Single(gate.Parked);
    }

    [Fact]
    public async Task Rebuild_WhenTheLeaseIsTakenOverWhileDraining_StopsTheDrain()
    {
        await using var provider = BuildProvider(withStaged: true);
        var gate = provider.GetRequiredService<FakeRebuildGate>();
        var journal = provider.GetRequiredService<RebuildJournal>();
        journal.BlockProjections = true;
        gate.ParkWhileBuilding(Increment(provider, new CounterId(Guid.NewGuid()), version: 2));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RebuildWhileAsync(provider, () => gate.LoseLease = true));

        Assert.Contains("lease", exception.Message, StringComparison.Ordinal);
        Assert.IsAssignableFrom<OperationCanceledException>(exception.InnerException);
        Assert.Contains(provider.GetFakeLogCollector().GetSnapshot(), record => record.Id.Id == 5);
    }

    [Fact]
    public async Task Rebuild_WhenTheLeaseCannotBeRenewed_LogsEachFailureAndStopsOnceTheLeaseHasRunOut()
    {
        await using var provider = BuildProvider(withStaged: true);
        var gate = provider.GetRequiredService<FakeRebuildGate>();
        var journal = provider.GetRequiredService<RebuildJournal>();
        journal.BlockProjections = true;
        gate.ParkWhileBuilding(Increment(provider, new CounterId(Guid.NewGuid()), version: 2));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RebuildWhileAsync(provider, () => gate.FailRenewals = true));

        var records = provider.GetFakeLogCollector().GetSnapshot();
        Assert.Contains("lease", exception.Message, StringComparison.Ordinal);
        Assert.Contains(records, record => record.Level == LogLevel.Warning && record.Exception is TimeoutException);
        Assert.Single(records, record => record.Level == LogLevel.Error && record.Exception is TimeoutException);
    }

    [Fact]
    public async Task Rebuild_WithAClearedInPlaceRebuilderForTheSameAggregate_RefusesBeforeSettingTheMarker()
    {
        await using var provider = BuildProvider(withStaged: true, withClassic: true);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => RebuildAsync(provider, Counter.Create(new CounterId(Guid.NewGuid()))));

        Assert.Contains(nameof(IReadModelRebuilder<,>), exception.Message, StringComparison.Ordinal);
        Assert.Empty(provider.GetRequiredService<RebuildJournal>().Entries);
    }

    [Fact]
    public async Task Rebuild_WithoutAStagedRebuilder_RefusesInsteadOfSilentlyDoingNothing()
    {
        await using var provider = BuildProvider(withStaged: false);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => RebuildAsync(provider, Counter.Create(new CounterId(Guid.NewGuid()))));

        Assert.Contains(nameof(Counter), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parking_AsksTheGateOnlyForAggregatesThatRebuildWithoutDowntime()
    {
        await using var provider = BuildProvider(withStaged: true);
        var gate = provider.GetRequiredService<FakeRebuildGate>();
        var parking = provider.GetRequiredService<ProjectionParking>();
        await gate.BeginAsync(CounterName, "owner", TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
        var counterEvent = Increment(provider, new CounterId(Guid.NewGuid()), version: 2);
        var otherEvent = counterEvent with { AggregateName = "elsewhere" };

        Assert.True(await parking.TryParkAsync(counterEvent, TestContext.Current.CancellationToken));
        Assert.False(await parking.TryParkAsync(otherEvent, TestContext.Current.CancellationToken));
        Assert.Equal([counterEvent.EventId], gate.Parked.Select(parked => parked.Envelope.EventId));
    }

    [Fact]
    public async Task Startup_WithAStagedRebuilderButNoGate_FailsNamingTheAggregate()
    {
        await using var provider = BuildProvider(withStaged: true, withGate: false);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RunStartupChecksAsync(provider));

        Assert.Contains(CounterName, exception.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(IReadModelRebuildGate), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Startup_WithAStagedRebuilder_VerifiesTheGateSchemaWithoutProvisioningByDefault()
    {
        await using var provider = BuildProvider(withStaged: true);

        await RunStartupChecksAsync(provider);

        Assert.Equal([false], provider.GetRequiredService<FakeRebuildGate>().SchemaRequests);
    }

    [Fact]
    public async Task Recovery_TakesOverAnExpiredRebuild_DiscardsItsShadowAndAppliesWhatWasParked()
    {
        var builder = Host.CreateApplicationBuilder();
        Configure(builder.Services, withStaged: true, withClassic: false, withGate: true);
        using var host = builder.Build();
        var gate = host.Services.GetRequiredService<FakeRebuildGate>();
        var journal = host.Services.GetRequiredService<RebuildJournal>();
        await gate.BeginAsync(CounterName, "crashed", TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
        await gate.TryParkAsync(Increment(host.Services, new CounterId(Guid.NewGuid()), version: 4), TestContext.Current.CancellationToken);
        gate.ExpireAll();

        await host.StartAsync(TestContext.Current.CancellationToken);
        await gate.Completed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["rebuilder:abort", "projection:4"], journal.Entries.Where(entry => !entry.StartsWith("gate:", StringComparison.Ordinal)));
        Assert.False(gate.HasMarker(CounterName));
    }

    [Fact]
    public async Task Recovery_TakesOverARebuildThatWasAlreadyDraining_WithoutDiscardingTheSwappedReadModels()
    {
        var builder = Host.CreateApplicationBuilder();
        Configure(builder.Services, withStaged: true, withClassic: false, withGate: true);
        using var host = builder.Build();
        var gate = host.Services.GetRequiredService<FakeRebuildGate>();
        var journal = host.Services.GetRequiredService<RebuildJournal>();
        await gate.BeginAsync(CounterName, "crashed", TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
        await gate.MarkDrainingAsync(CounterName, "crashed", TestContext.Current.CancellationToken);
        await gate.TryParkAsync(Increment(host.Services, new CounterId(Guid.NewGuid()), version: 4), TestContext.Current.CancellationToken);
        gate.ExpireAll();

        await host.StartAsync(TestContext.Current.CancellationToken);
        await gate.Completed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["projection:4"], journal.Entries.Where(entry => !entry.StartsWith("gate:", StringComparison.Ordinal)));
        Assert.False(gate.HasMarker(CounterName));
    }

    [Fact]
    public async Task Rebuild_RunsFromAMaintenanceJob()
    {
        await using var provider = BuildProvider(withStaged: true, maintenanceJob: true);

        await RebuildAsync(provider, Counter.Create(new CounterId(Guid.NewGuid())));

        Assert.Contains("rebuilder:swap", provider.GetRequiredService<RebuildJournal>().Entries);
        Assert.False(provider.GetRequiredService<FakeRebuildGate>().HasMarker(CounterName));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Recovery_IsLeftToTheServices_WhenTheHostIsAMaintenanceJob(bool maintenanceJob, bool recovers)
    {
        var builder = Host.CreateApplicationBuilder();
        Configure(builder.Services, withStaged: true, withClassic: false, withGate: true, maintenanceJob: maintenanceJob);
        using var host = builder.Build();

        var recovery = host.Services.GetServices<IHostedService>()
            .Any(service => service.GetType().Name == "ReadModelRebuildRecovery");

        Assert.Equal(recovers, recovery);
    }

    private static DomainEventEnvelope Increment(IServiceProvider provider, CounterId counterId, long version) =>
        provider.GetRequiredService<DomainEventEnvelopeSerializer>().Wrap(
            new CounterIncremented(counterId, 1),
            Guid.NewGuid(),
            CounterName,
            counterId.Value.ToString(),
            version,
            DateTimeOffset.UnixEpoch);

    private static Task RebuildAsync(ServiceProvider provider, params Counter[] counters) =>
        new ReadModelRebuildWriter(provider.GetRequiredService<IServiceScopeFactory>())
            .RebuildWithoutDowntimeAsync<Counter, CounterId>(ToAsync(counters), TestContext.Current.CancellationToken);

    private static async Task RebuildWhileAsync(ServiceProvider provider, Action whileDraining)
    {
        var time = (FakeTimeProvider)provider.GetRequiredService<TimeProvider>();
        var rebuild = RebuildAsync(provider, Counter.Create(new CounterId(Guid.NewGuid())));
        await provider.GetRequiredService<RebuildJournal>().ProjectionEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        whileDraining();

        for (var step = 0; step < 100 && !rebuild.IsCompleted; step++)
        {
            time.Advance(TimeSpan.FromSeconds(5));
            await Task.WhenAny(rebuild, Task.Delay(20, TestContext.Current.CancellationToken));
        }

        await rebuild;
    }

    private static async Task RunStartupChecksAsync(ServiceProvider provider)
    {
        foreach (var check in provider.GetServices<IStartupCheck>())
        {
            if (check.Phase == StartupPhase.BeforeHostedServicesStart)
            {
                await check.RunAsync(TestContext.Current.CancellationToken);
            }
        }
    }

    private static async IAsyncEnumerable<Counter> ToAsync(Counter[] counters)
    {
        foreach (var counter in counters)
        {
            await Task.Yield();
            yield return counter;
        }
    }

    private static ServiceProvider BuildProvider(bool withStaged, bool withClassic = false, bool withGate = true, bool withDeadLetters = false, bool maintenanceJob = false)
    {
        var services = new ServiceCollection();
        Configure(services, withStaged, withClassic, withGate, withDeadLetters, maintenanceJob);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static void Configure(IServiceCollection services, bool withStaged, bool withClassic, bool withGate, bool withDeadLetters = false, bool maintenanceJob = false)
    {
        services.AddLogging(logging => logging.AddFakeLogging());
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(DateTimeOffset.UnixEpoch));
        services.AddSingleton<RebuildJournal>();
        services.AddSingleton<FakeRebuildGate>();
        services.AddScoped<IProjectionHandler<CounterIncremented>, RecordingCounterProjection>();

        if (withGate)
        {
            services.AddSingleton<IReadModelRebuildGate>(provider => provider.GetRequiredService<FakeRebuildGate>());
        }

        if (withStaged)
        {
            services.AddScoped<IStagedReadModelRebuilder<Counter, CounterId>, RecordingStagedRebuilder>();
        }

        if (withClassic)
        {
            services.AddScoped<IReadModelRebuilder<Counter, CounterId>, ClearedInPlaceRebuilder>();
        }

        if (withDeadLetters)
        {
            services.AddScoped<IProjectionDeadLetterChannel, RecordingDeadLetterChannel>();
        }

        services.AddThessera(options =>
        {
            options.AddDomainEventsFrom(typeof(CounterCreated).Assembly);

            if (maintenanceJob)
            {
                options.RunAsMaintenanceJob();
            }
        });
    }

    private sealed class RebuildJournal
    {
        public const string FailureMessage = "The shadow could not be written.";

        private readonly Lock _gate = new();
        private readonly List<string> _entries = [];

        public bool FailRebuild { get; set; }

        public bool FailSwap { get; set; }

        public Func<long, Exception?> ProjectionFailure { get; set; } = static _ => null;

        public bool BlockProjections { get; set; }

        public TaskCompletionSource ProjectionEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<string> Entries
        {
            get
            {
                lock (_gate)
                {
                    return [.. _entries];
                }
            }
        }

        public void Record(string entry)
        {
            lock (_gate)
            {
                _entries.Add(entry);
            }
        }
    }

    private sealed class RecordingStagedRebuilder(RebuildJournal journal, FakeRebuildGate gate)
        : IStagedReadModelRebuilder<Counter, CounterId>
    {
        public Task BeginAsync(CancellationToken cancellationToken)
        {
            journal.Record("rebuilder:begin");
            gate.ParkPending();
            return Task.CompletedTask;
        }

        public Task RebuildAsync(Counter aggregate, CancellationToken cancellationToken)
        {
            if (journal.FailRebuild)
            {
                throw new TimeoutException(RebuildJournal.FailureMessage);
            }

            journal.Record($"rebuilder:rebuild:{aggregate.Id.Value}");
            return Task.CompletedTask;
        }

        public Task SwapAsync(CancellationToken cancellationToken)
        {
            if (journal.FailSwap)
            {
                throw new TimeoutException(RebuildJournal.FailureMessage);
            }

            journal.Record("rebuilder:swap");
            return Task.CompletedTask;
        }

        public Task AbortAsync(CancellationToken cancellationToken)
        {
            journal.Record("rebuilder:abort");
            return Task.CompletedTask;
        }
    }

    private sealed class ClearedInPlaceRebuilder : IReadModelRebuilder<Counter, CounterId>
    {
        public Task ClearAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RebuildAsync(Counter aggregate, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingCounterProjection(RebuildJournal journal) : IProjectionHandler<CounterIncremented>
    {
        public async Task HandleAsync(CounterIncremented domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
        {
            if (journal.ProjectionFailure(metadata.Version) is { } failure)
            {
                throw failure;
            }

            if (journal.BlockProjections)
            {
                journal.ProjectionEntered.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            journal.Record($"projection:{metadata.Version}");
        }
    }

    private sealed class RecordingDeadLetterChannel(RebuildJournal journal) : IProjectionDeadLetterChannel
    {
        public Task DeadLetterAsync(DomainEventEnvelope envelope, Exception exception, CancellationToken cancellationToken)
        {
            journal.Record($"dead-letter:{envelope.Version}:{exception.GetType().Name}");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRebuildGate(RebuildJournal journal, TimeProvider timeProvider) : IReadModelRebuildGate
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, Marker> _markers = new(StringComparer.Ordinal);
        private readonly List<ParkedProjection> _parked = [];
        private readonly List<bool> _schemaRequests = [];
        private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private DomainEventEnvelope[] _pending = [];
        private long _sequence;

        public bool LoseLease { get; set; }

        public bool FailRenewals { get; set; }

        public Task Completed => _completed.Task;

        public IReadOnlyList<ParkedProjection> Parked
        {
            get
            {
                lock (_gate)
                {
                    return [.. _parked];
                }
            }
        }

        public IReadOnlyList<bool> SchemaRequests => _schemaRequests;

        public bool HasMarker(string aggregateName)
        {
            lock (_gate)
            {
                return _markers.ContainsKey(aggregateName);
            }
        }

        public void ParkWhileBuilding(params DomainEventEnvelope[] envelopes) => _pending = envelopes;

        public void ParkPending()
        {
            foreach (var envelope in _pending)
            {
                _ = TryParkAsync(envelope, CancellationToken.None);
            }
        }

        public void ExpireAll()
        {
            lock (_gate)
            {
                foreach (var marker in _markers.Values)
                {
                    marker.LeaseUntil = DateTimeOffset.MinValue;
                }
            }
        }

        public Task EnsureSchemaAsync(bool provision, CancellationToken cancellationToken)
        {
            _schemaRequests.Add(provision);
            return Task.CompletedTask;
        }

        public Task BeginAsync(string aggregateName, string owner, TimeSpan lease, CancellationToken cancellationToken)
        {
            journal.Record("gate:begin");

            lock (_gate)
            {
                if (!_markers.TryAdd(aggregateName, new Marker(owner, timeProvider.GetUtcNow() + lease)))
                {
                    throw new InvalidOperationException("A rebuild is already running.");
                }
            }

            return Task.CompletedTask;
        }

        public Task<bool> RenewAsync(string aggregateName, string owner, TimeSpan lease, CancellationToken cancellationToken)
        {
            journal.Record("gate:renew");

            if (FailRenewals)
            {
                throw new TimeoutException("The database did not answer.");
            }

            lock (_gate)
            {
                return Task.FromResult(!LoseLease && IsOwnedBy(aggregateName, owner));
            }
        }

        public Task<bool> MarkDrainingAsync(string aggregateName, string owner, CancellationToken cancellationToken)
        {
            journal.Record("gate:draining");

            lock (_gate)
            {
                if (!IsOwnedBy(aggregateName, owner))
                {
                    return Task.FromResult(false);
                }

                _markers[aggregateName].IsDraining = true;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryParkAsync(DomainEventEnvelope envelope, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (!_markers.ContainsKey(envelope.AggregateName))
                {
                    return Task.FromResult(false);
                }

                _parked.Add(new ParkedProjection(++_sequence, envelope));
                return Task.FromResult(true);
            }
        }

        public Task<IReadOnlyList<ParkedProjection>> ReadParkedAsync(string aggregateName, int maxCount, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                IReadOnlyList<ParkedProjection> parked =
                    [.. _parked.Where(entry => entry.Envelope.AggregateName == aggregateName).Take(maxCount)];
                return Task.FromResult(parked);
            }
        }

        public Task DeleteParkedAsync(long sequence, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _parked.RemoveAll(entry => entry.Sequence == sequence);
            }

            return Task.CompletedTask;
        }

        public Task<bool> TryCompleteAsync(string aggregateName, string owner, CancellationToken cancellationToken)
        {
            journal.Record("gate:complete");

            lock (_gate)
            {
                if (!IsOwnedBy(aggregateName, owner) || _parked.Any(entry => entry.Envelope.AggregateName == aggregateName))
                {
                    return Task.FromResult(false);
                }

                _markers.Remove(aggregateName);
            }

            _completed.TrySetResult();
            return Task.FromResult(true);
        }

        public Task<ReadModelRebuildClaim?> ClaimExpiredAsync(
            IReadOnlyCollection<string> aggregateNames,
            string owner,
            TimeSpan lease,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                var now = timeProvider.GetUtcNow();

                foreach (var (name, marker) in _markers)
                {
                    if (aggregateNames.Contains(name) && marker.LeaseUntil < now)
                    {
                        marker.Owner = owner;
                        marker.LeaseUntil = now + lease;
                        return Task.FromResult<ReadModelRebuildClaim?>(new ReadModelRebuildClaim(name, marker.IsDraining));
                    }
                }

                return Task.FromResult<ReadModelRebuildClaim?>(null);
            }
        }

        private bool IsOwnedBy(string aggregateName, string owner) =>
            _markers.TryGetValue(aggregateName, out var marker) && marker.Owner == owner;

        private sealed class Marker(string owner, DateTimeOffset leaseUntil)
        {
            public string Owner { get; set; } = owner;

            public DateTimeOffset LeaseUntil { get; set; } = leaseUntil;

            public bool IsDraining { get; set; }
        }
    }
}
