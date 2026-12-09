using System.Collections.Concurrent;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Core.Startup;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace GaWeCodes.Thessera.Tests;

public sealed class PolicyCommandDeduplicationTests
{
    [Fact]
    public async Task RunAsync_RetriedAfterAPartialFailure_SkipsTheCommandsThatAlreadyCommitted()
    {
        await using var provider = BuildProvider(failOnceFor: "b");
        var metadata = NewMetadata();

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunPoliciesAsync(provider, metadata));
        await RunPoliciesAsync(provider, metadata);

        var calls = provider.GetRequiredService<HandlerCalls>();
        Assert.Equal(1, calls.For("a"));
        Assert.Equal(2, calls.For("b"));
        Assert.Equal(1, calls.For("forget"));
    }

    [Fact]
    public async Task RunAsync_DeliveredTwice_RunsEveryCommandOnceUnderItsOwnMark()
    {
        await using var provider = BuildProvider();
        var metadata = NewMetadata();

        await RunPoliciesAsync(provider, metadata);
        await RunPoliciesAsync(provider, metadata);

        var calls = provider.GetRequiredService<HandlerCalls>();
        Assert.Equal(1, calls.For("a"));
        Assert.Equal(1, calls.For("b"));
        Assert.Equal(1, calls.For("forget"));
        Assert.Equal(3, provider.GetRequiredService<CommittedMarks>().Count);
    }

    [Fact]
    public async Task RunAsync_ForAnotherEvent_RunsTheCommandsAgain()
    {
        await using var provider = BuildProvider();

        await RunPoliciesAsync(provider, NewMetadata());
        await RunPoliciesAsync(provider, NewMetadata());

        Assert.Equal(2, provider.GetRequiredService<HandlerCalls>().For("a"));
        Assert.Equal(6, provider.GetRequiredService<CommittedMarks>().Count);
    }

    [Fact]
    public async Task Send_OutsideAPolicy_IsNeitherCheckedNorRecorded()
    {
        await using var provider = BuildProvider();

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var scope = provider.CreateAsyncScope();
            await using (scope)
            {
                var result = await scope.ServiceProvider.GetRequiredService<ISender>()
                    .SendAsync(new CloseAccount("member-1", "a"), TestContext.Current.CancellationToken);
                Assert.True(result.IsSuccess);
            }
        }

        Assert.Equal(2, provider.GetRequiredService<HandlerCalls>().For("a"));
        Assert.Equal(0, provider.GetRequiredService<CommittedMarks>().Count);
    }

    [Fact]
    public async Task RunAsync_DeliveredAgain_RefreshesTheMarksSoAPurgeKeepsThem()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddYears(56));
        await using var provider = BuildProvider(time: time);
        var metadata = NewMetadata();

        await RunPoliciesAsync(provider, metadata);
        time.Advance(TimeSpan.FromDays(2));
        await RunPoliciesAsync(provider, metadata);
        await PurgeAsync(provider, time.GetUtcNow().AddDays(-1));
        await RunPoliciesAsync(provider, metadata);

        var calls = provider.GetRequiredService<HandlerCalls>();
        Assert.Equal(1, calls.For("a"));
        Assert.Equal(1, calls.For("b"));
        Assert.Equal(1, calls.For("forget"));
    }

    [Fact]
    public async Task ProcessedCommandLogPresenceCheck_PolicyAndUnitOfWorkWithoutALog_FailsAtStartup()
    {
        var services = new ServiceCollection();
        services.AddScoped<IUnitOfWork, MarkCommittingUnitOfWork>();
        services.AddScoped<IDomainEventPolicy<MemberLeft>, CloseAccountsPolicy>();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RunPresenceCheckAsync(services));

        Assert.Contains(nameof(IProcessedCommandLog), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProcessedCommandLogPresenceCheck_KeyedUnitOfWorkWithoutALogUnderItsKey_FailsNamingTheKey()
    {
        var services = new ServiceCollection();
        services.AddScoped<IUnitOfWork, MarkCommittingUnitOfWork>();
        services.AddScoped<IProcessedCommandLog, InMemoryProcessedCommandLog>();
        services.AddKeyedScoped<IUnitOfWork, MarkCommittingUnitOfWork>("billing");
        services.AddScoped<IDomainEventPolicy<MemberLeft>, CloseAccountsPolicy>();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RunPresenceCheckAsync(services));

        Assert.Contains("'billing'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProcessedCommandLogPresenceCheck_EveryUnitOfWorkWithItsLog_Passes()
    {
        var services = new ServiceCollection();
        services.AddScoped<IUnitOfWork, MarkCommittingUnitOfWork>();
        services.AddScoped<IProcessedCommandLog, InMemoryProcessedCommandLog>();
        services.AddKeyedScoped<IUnitOfWork, MarkCommittingUnitOfWork>("billing");
        services.AddKeyedScoped<IProcessedCommandLog, InMemoryProcessedCommandLog>("billing");
        services.AddScoped<IDomainEventPolicy<MemberLeft>, CloseAccountsPolicy>();

        await RunPresenceCheckAsync(services);
    }

    [Fact]
    public async Task ProcessedCommandLogPresenceCheck_PolicyWithoutAStore_Passes()
    {
        var services = new ServiceCollection();
        services.AddScoped<IDomainEventPolicy<MemberLeft>, CloseAccountsPolicy>();

        await RunPresenceCheckAsync(services);
    }

    [Fact]
    public async Task ProcessedCommandLogPresenceCheck_UnitOfWorkWithoutAPolicy_Passes()
    {
        var services = new ServiceCollection();
        services.AddScoped<IUnitOfWork, MarkCommittingUnitOfWork>();

        await RunPresenceCheckAsync(services);
    }

    private static async Task RunPresenceCheckAsync(ServiceCollection services)
    {
        services.AddLogging();
        services.AddThessera(_ => { });
        await using var provider = services.BuildServiceProvider();
        var check = Assert.Single(
            provider.GetServices<IStartupCheck>(),
            check => check.GetType().Name == "ProcessedCommandLogPresenceCheck");
        await check.RunAsync(TestContext.Current.CancellationToken);
    }

    private static async Task PurgeAsync(ServiceProvider provider, DateTimeOffset processedBefore)
    {
        var scope = provider.CreateAsyncScope();
        await using (scope)
        {
            await scope.ServiceProvider.GetRequiredService<IProcessedCommandLog>()
                .PurgeAsync(processedBefore, TestContext.Current.CancellationToken);
        }
    }

    private static DomainEventMetadata NewMetadata() =>
        new(Guid.NewGuid(), "member", "member-1", 3, DateTimeOffset.UnixEpoch);

    private static async Task RunPoliciesAsync(ServiceProvider provider, DomainEventMetadata metadata)
    {
        var scope = provider.CreateAsyncScope();
        await using (scope)
        {
            await scope.ServiceProvider.GetRequiredService<PolicyRunner>()
                .RunAsync(new MemberLeft("member-1"), metadata, TestContext.Current.CancellationToken);
        }
    }

    private static ServiceProvider BuildProvider(string? failOnceFor = null, TimeProvider? time = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(time ?? TimeProvider.System);
        services.AddSingleton(new HandlerCalls(failOnceFor));
        services.AddSingleton<CommittedMarks>();
        services.AddScoped<StagedMarks>();
        services.AddScoped<IProcessedCommandLog, InMemoryProcessedCommandLog>();
        services.AddScoped<IUnitOfWork, MarkCommittingUnitOfWork>();
        services.AddScoped<ICommandHandler<CloseAccount>, CloseAccountHandler>();
        services.AddScoped<ICommandHandler<ForgetPreferences>, ForgetPreferencesHandler>();
        services.AddScoped<IDomainEventPolicy<MemberLeft>, CloseAccountsPolicy>();
        services.AddScoped<IDomainEventPolicy<MemberLeft>, ForgetPreferencesPolicy>();
        services.AddScoped<PolicyRunner>();
        services.AddThessera(_ => { });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [EventName("policy-dedup-member-left-v1")]
    private sealed record MemberLeft(string MemberId) : IDomainEvent;

    private sealed record CloseAccount(string MemberId, string Account) : ICommand;

    private sealed record ForgetPreferences(string MemberId) : ICommand;

    private sealed class CloseAccountsPolicy : IDomainEventPolicy<MemberLeft>
    {
        public IEnumerable<ICommand> Decide(MemberLeft domainEvent, DomainEventMetadata metadata)
        {
            yield return new CloseAccount(domainEvent.MemberId, "a");
            yield return new CloseAccount(domainEvent.MemberId, "b");
        }
    }

    private sealed class ForgetPreferencesPolicy : IDomainEventPolicy<MemberLeft>
    {
        public IEnumerable<ICommand> Decide(MemberLeft domainEvent, DomainEventMetadata metadata)
            => [new ForgetPreferences(domainEvent.MemberId)];
    }

    private sealed class HandlerCalls(string? failOnceFor)
    {
        private readonly ConcurrentDictionary<string, int> _calls = new(StringComparer.Ordinal);

        public int For(string key) => _calls.GetValueOrDefault(key);

        public bool CountAndDecideToFail(string key) =>
            _calls.AddOrUpdate(key, 1, static (_, count) => count + 1) == 1 && key == failOnceFor;
    }

    private sealed class CloseAccountHandler(HandlerCalls calls) : ICommandHandler<CloseAccount>
    {
        public Task<Result> HandleAsync(CloseAccount command, CancellationToken cancellationToken) =>
            Task.FromResult(calls.CountAndDecideToFail(command.Account)
                ? Result.Failed(Failure.BusinessRule("account.locked", "The account is locked."))
                : Result.Success());
    }

    private sealed class ForgetPreferencesHandler(HandlerCalls calls) : ICommandHandler<ForgetPreferences>
    {
        public Task<Result> HandleAsync(ForgetPreferences command, CancellationToken cancellationToken)
        {
            calls.CountAndDecideToFail("forget");
            return Task.FromResult(Result.Success());
        }
    }

    private sealed class CommittedMarks
    {
        private readonly ConcurrentDictionary<Guid, DateTimeOffset> _marks = new();

        public int Count => _marks.Count;

        public bool Contains(Guid commandId) => _marks.ContainsKey(commandId);

        public void Add(Guid commandId, DateTimeOffset processedAt) =>
            Assert.True(_marks.TryAdd(commandId, processedAt), "A mark must never be committed twice.");

        public void Refresh(Guid commandId, DateTimeOffset processedAt) =>
            _marks.AddOrUpdate(
                commandId,
                static (_, _) => throw new InvalidOperationException("Only a committed mark is refreshed."),
                static (_, current, latest) => current < latest ? latest : current,
                processedAt);

        public void RemoveBefore(DateTimeOffset processedBefore)
        {
            foreach (var mark in _marks.Where(mark => mark.Value < processedBefore))
            {
                _marks.TryRemove(mark.Key, out _);
            }
        }
    }

    private sealed class StagedMarks
    {
        public List<(Guid CommandId, DateTimeOffset ProcessedAt)> Pending { get; } = [];
    }

    private sealed class InMemoryProcessedCommandLog(CommittedMarks committed, StagedMarks staged) : IProcessedCommandLog
    {
        public Task<bool> ContainsAsync(Guid commandId, CancellationToken cancellationToken) =>
            Task.FromResult(committed.Contains(commandId));

        public void Record(Guid commandId, DateTimeOffset processedAt) =>
            staged.Pending.Add((commandId, processedAt));

        public Task RefreshAsync(Guid commandId, DateTimeOffset processedAt, CancellationToken cancellationToken)
        {
            committed.Refresh(commandId, processedAt);
            return Task.CompletedTask;
        }

        public Task PurgeAsync(DateTimeOffset processedBefore, CancellationToken cancellationToken)
        {
            committed.RemoveBefore(processedBefore);
            return Task.CompletedTask;
        }
    }

    private sealed class MarkCommittingUnitOfWork(CommittedMarks committed, StagedMarks staged) : IUnitOfWork
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            foreach (var (commandId, processedAt) in staged.Pending)
            {
                committed.Add(commandId, processedAt);
            }

            staged.Pending.Clear();
            return Task.CompletedTask;
        }
    }
}
