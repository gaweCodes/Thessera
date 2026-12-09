using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GaWeCodes.Thessera.Tests;

public sealed class PolicyRunnerTests
{
    private static readonly DomainEventMetadata Metadata =
        new(Guid.NewGuid(), "member", "member-1", 3, DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task RunAsync_SendsEveryDecidedCommandInAScopeOfItsOwn()
    {
        await using var provider = BuildProvider(services =>
        {
            services.AddScoped<IDomainEventPolicy<MemberLeft>, CloseAccountsPolicy>();
            services.AddScoped<IDomainEventPolicy<MemberLeft>, ForgetPreferencesPolicy>();
        });

        await RunPoliciesAsync(provider);

        var log = provider.GetRequiredService<SendLog>();
        Assert.Equal(
            ["close member-1/a", "close member-1/b", "forget member-1"],
            log.Sent.Select(sent => sent.Command.ToString()).Order(StringComparer.Ordinal));
        Assert.Equal(3, log.Sent.Select(sent => sent.Sender).Distinct().Count());
    }

    [Fact]
    public async Task RunAsync_WithoutAPolicyForTheEvent_SendsNothing()
    {
        await using var provider = BuildProvider(_ => { });

        await RunPoliciesAsync(provider);

        Assert.Empty(provider.GetRequiredService<SendLog>().Sent);
    }

    [Fact]
    public async Task RunAsync_WhenACommandFails_StillSendsTheOthersAndThenThrows()
    {
        await using var provider = BuildProvider(services =>
        {
            services.AddScoped<IDomainEventPolicy<MemberLeft>, CloseAccountsPolicy>();
            services.AddSingleton(new SendOutcome { FailingAccount = "a" });
        });

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => RunPoliciesAsync(provider));

        Assert.Contains("account.locked", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(2, provider.GetRequiredService<SendLog>().Sent.Count);
    }

    [Fact]
    public async Task RunAsync_WhenOnlyOneCommandThrows_RethrowsItsExceptionUnchanged()
    {
        await using var provider = BuildProvider(services =>
        {
            services.AddScoped<IDomainEventPolicy<MemberLeft>, CloseAccountsPolicy>();
            services.AddSingleton(new SendOutcome { ThrowingAccount = "b" });
        });

        await Assert.ThrowsAsync<TimeoutException>(() => RunPoliciesAsync(provider));

        Assert.Equal(2, provider.GetRequiredService<SendLog>().Sent.Count);
    }

    [Fact]
    public async Task RunAsync_WhenACommandOnlyHitsAnErasedSubject_SucceedsWithoutARetry()
    {
        await using var provider = BuildProvider(services =>
        {
            services.AddScoped<IDomainEventPolicy<MemberLeft>, CloseAccountsPolicy>();
            services.AddSingleton(new SendOutcome { ErasedAccount = "a" });
        });

        await RunPoliciesAsync(provider);

        Assert.Equal(2, provider.GetRequiredService<SendLog>().Sent.Count);
    }

    [Fact]
    public async Task RunAsync_WhenAnotherCommandFailsAsWell_ThrowsForThatOneOnly()
    {
        await using var provider = BuildProvider(services =>
        {
            services.AddScoped<IDomainEventPolicy<MemberLeft>, CloseAccountsPolicy>();
            services.AddSingleton(new SendOutcome { ErasedAccount = "a", FailingAccount = "b" });
        });

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => RunPoliciesAsync(provider));

        Assert.Contains("account.locked", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(DataSubjectErasedException.FailureCode, thrown.Message, StringComparison.Ordinal);
    }

    private static async Task RunPoliciesAsync(ServiceProvider provider)
    {
        var scope = provider.CreateAsyncScope();
        await using (scope)
        {
            await scope.ServiceProvider.GetRequiredService<PolicyRunner>()
                .RunAsync(new MemberLeft("member-1"), Metadata, TestContext.Current.CancellationToken);
        }
    }

    private static ServiceProvider BuildProvider(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton<SendLog>();
        services.AddScoped<ISender, RecordingSender>();
        services.AddScoped<PolicyRunner>();
        configure(services);
        services.TryAddSingleton(new SendOutcome());
        services.AddLogging();
        services.AddThessera(_ => { });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [EventName("policy-runner-member-left-v1")]
    private sealed record MemberLeft(string MemberId) : IDomainEvent;

    private sealed record CloseAccount(string MemberId, string Account) : ICommand
    {
        public override string ToString() => $"close {MemberId}/{Account}";
    }

    private sealed record ForgetPreferences(string MemberId) : ICommand
    {
        public override string ToString() => $"forget {MemberId}";
    }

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

    private sealed class SendOutcome
    {
        public string? FailingAccount { get; init; }

        public string? ThrowingAccount { get; init; }

        public string? ErasedAccount { get; init; }
    }

    private sealed class SendLog
    {
        private readonly List<(ICommand Command, ISender Sender)> _sent = [];

        public IReadOnlyList<(ICommand Command, ISender Sender)> Sent
        {
            get
            {
                lock (_sent)
                {
                    return [.. _sent];
                }
            }
        }

        public void Record(ICommand command, ISender sender)
        {
            lock (_sent)
            {
                _sent.Add((command, sender));
            }
        }
    }

    private sealed class RecordingSender(SendLog log, SendOutcome outcome) : ISender
    {
        public Task<Result> SendAsync(ICommand command, CancellationToken cancellationToken)
        {
            log.Record(command, this);

            return command switch
            {
                CloseAccount close when close.Account == outcome.ThrowingAccount =>
                    throw new TimeoutException("The account store did not answer."),
                CloseAccount close when close.Account == outcome.FailingAccount =>
                    Task.FromResult(Result.Failed(Failure.BusinessRule("account.locked", "The account is locked."))),
                CloseAccount close when close.Account == outcome.ErasedAccount =>
                    Task.FromResult(Result.Failed(Failure.NotFound(DataSubjectErasedException.FailureCode, "The member was erased."))),
                _ => Task.FromResult(Result.Success()),
            };
        }

        public Task<Result<TResult>> SendAsync<TResult>(ICommand<TResult> command, CancellationToken cancellationToken)
            where TResult : notnull
            => throw new NotSupportedException();

        public Task<Result<TResult>> SendAsync<TResult>(IQuery<TResult> query, CancellationToken cancellationToken)
            where TResult : notnull
            => throw new NotSupportedException();
    }
}
