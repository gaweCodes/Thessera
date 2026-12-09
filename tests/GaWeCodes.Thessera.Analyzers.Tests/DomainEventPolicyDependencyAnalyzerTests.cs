using System.Globalization;
using GaWeCodes.Thessera.Analyzers;

namespace GaWeCodes.Thessera.Tests;

public sealed class DomainEventPolicyDependencyAnalyzerTests
{
    private const string Prelude = """
        using System.Collections.Generic;
        using GaWeCodes.Thessera.Application.Cqrs;
        using GaWeCodes.Thessera.Application.DomainEvents;
        using GaWeCodes.Thessera.Domain.Events;

        namespace Snippet;

        public sealed record MemberLeft : IDomainEvent;

        public sealed record CloseAccount : ICommand;

        public sealed class Directory;
        """;

    [Fact]
    public async Task APolicyWithAConstructorParameter_IsFlaggedNamingPolicyAndDependency()
    {
        var source = Prelude + """

            public sealed class CloseAccountsPolicy : IDomainEventPolicy<MemberLeft>
            {
                public CloseAccountsPolicy(Directory directory) { }

                public IEnumerable<ICommand> Decide(MemberLeft domainEvent, DomainEventMetadata metadata) => [];
            }
            """;

        var diagnostics = await GetDiagnosticsAsync(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DomainEventPolicyDependencyAnalyzer.DiagnosticId, diagnostic.Id);
        Assert.Contains("'CloseAccountsPolicy'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("'Directory'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APolicyWithAPrimaryConstructorParameter_IsFlagged()
    {
        var source = Prelude + """

            public sealed class CloseAccountsPolicy(Directory directory) : IDomainEventPolicy<MemberLeft>
            {
                public IEnumerable<ICommand> Decide(MemberLeft domainEvent, DomainEventMetadata metadata) => [];
            }
            """;

        var diagnostic = Assert.Single(await GetDiagnosticsAsync(source));
        Assert.Equal(DomainEventPolicyDependencyAnalyzer.DiagnosticId, diagnostic.Id);
    }

    [Fact]
    public async Task APolicyWithoutAConstructorParameter_IsNotFlagged()
    {
        var source = Prelude + """

            public sealed class CloseAccountsPolicy : IDomainEventPolicy<MemberLeft>
            {
                public IEnumerable<ICommand> Decide(MemberLeft domainEvent, DomainEventMetadata metadata) => [];
            }
            """;

        Assert.Empty(await GetDiagnosticsAsync(source));
    }

    [Fact]
    public async Task AnAbstractPolicyWithAConstructorParameter_IsNotFlagged()
    {
        var source = Prelude + """

            public abstract class PolicyBase : IDomainEventPolicy<MemberLeft>
            {
                protected PolicyBase(Directory directory) { }

                public abstract IEnumerable<ICommand> Decide(MemberLeft domainEvent, DomainEventMetadata metadata);
            }
            """;

        Assert.Empty(await GetDiagnosticsAsync(source));
    }

    [Fact]
    public async Task AClassThatIsNoPolicy_IsNotFlagged()
    {
        var source = Prelude + """

            public sealed class Notifier(Directory directory);
            """;

        Assert.Empty(await GetDiagnosticsAsync(source));
    }

    private static Task<System.Collections.Immutable.ImmutableArray<Microsoft.CodeAnalysis.Diagnostic>> GetDiagnosticsAsync(string source) =>
        AnalyzerTestHarness.GetDiagnosticsAsync(new DomainEventPolicyDependencyAnalyzer(), source, referenceApplication: true);
}
