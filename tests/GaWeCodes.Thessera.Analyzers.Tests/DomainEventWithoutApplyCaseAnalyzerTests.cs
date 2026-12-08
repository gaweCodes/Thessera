using System.Globalization;
using GaWeCodes.Thessera.Analyzers;

namespace GaWeCodes.Thessera.Tests;

public sealed class DomainEventWithoutApplyCaseAnalyzerTests
{
    private const string Prelude = """
        using System;
        using System.Collections.Generic;
        using GaWeCodes.Thessera.Domain.Aggregates;
        using GaWeCodes.Thessera.Domain.Entities;
        using GaWeCodes.Thessera.Domain.Events;
        using GaWeCodes.Thessera.Domain.Naming;

        namespace Snippet;

        public readonly record struct SampleId(Guid Value) : IEntityKey<Guid>
        {
            public bool IsEmpty => Value == Guid.Empty;
        }

        public interface ISampleNote : IDomainEvent;

        [EventName("sample-opened")]
        public sealed record SampleOpened(SampleId SampleId) : DomainEvent;

        [EventName("sample-renamed")]
        public sealed record SampleRenamed(string Name) : DomainEvent;

        [EventName("sample-noted")]
        public sealed record SampleNoted(string Text) : DomainEvent, ISampleNote;

        [EventName("child-renamed")]
        public sealed record ChildRenamed(string Name) : DomainEvent;

        public sealed record ChildState(SampleId Id) : EntityState<ChildState, SampleId>
        {
            public override ChildState Apply(IDomainEvent domainEvent) => this;
        }
        """;

    [Fact]
    public async Task RaisingAnEventWithoutACase_IsFlagged()
    {
        var source = Prelude + """

            public sealed record SampleState(SampleId Id) : AggregateState<SampleState, SampleId>
            {
                public override SampleState Apply(IDomainEvent domainEvent) => domainEvent switch
                {
                    SampleOpened opened => this with { Id = opened.SampleId },
                    _ => this,
                };
            }

            [AggregateName("sample")]
            public sealed class Sample : AggregateRoot<SampleId, SampleState>
            {
                private Sample(SampleState state) : base(state) { }

                public void Rename(string name) => RaiseEvent(new SampleRenamed(name));
            }
            """;

        var diagnostics = await AnalyzerTestHarness.GetDiagnosticsAsync(new DomainEventWithoutApplyCaseAnalyzer(), source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DomainEventWithoutApplyCaseAnalyzer.DiagnosticId, diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'SampleRenamed'", message, StringComparison.Ordinal);
        Assert.Contains("'SampleState.Apply'", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RaisingAnEventWithAnExplicitOrABaseTypeCase_IsNotFlagged()
    {
        var source = Prelude + """

            public sealed record SampleState(SampleId Id) : AggregateState<SampleState, SampleId>
            {
                public override SampleState Apply(IDomainEvent domainEvent)
                {
                    if (domainEvent is ISampleNote)
                    {
                        return this;
                    }

                    switch (domainEvent)
                    {
                        case SampleOpened opened:
                            return this with { Id = opened.SampleId };
                        case SampleRenamed:
                        default:
                            return this;
                    }
                }
            }

            [AggregateName("sample")]
            public sealed class Sample : AggregateRoot<SampleId, SampleState>
            {
                private Sample(SampleState state) : base(state) { }

                public void Open(SampleId id) => RaiseEvent(new SampleOpened(id));

                public void Rename(string name) => RaiseEvent(new SampleRenamed(name));

                public void Note(string text) => RaiseEvent(new SampleNoted(text));
            }
            """;

        var diagnostics = await AnalyzerTestHarness.GetDiagnosticsAsync(new DomainEventWithoutApplyCaseAnalyzer(), source);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task AnApplyThatPassesItsParameterOnOrRaisingAnUntypedEvent_IsNotFlagged()
    {
        var source = Prelude + """

            public sealed record SampleState(SampleId Id) : AggregateState<SampleState, SampleId>
            {
                public override SampleState Apply(IDomainEvent domainEvent) => Fold(domainEvent);

                private SampleState Fold(IDomainEvent domainEvent) => this;
            }

            public sealed record OtherState(SampleId Id) : AggregateState<OtherState, SampleId>
            {
                public override OtherState Apply(IDomainEvent domainEvent) => this;
            }

            [AggregateName("sample")]
            public sealed class Sample : AggregateRoot<SampleId, SampleState>
            {
                private Sample(SampleState state) : base(state) { }

                public void Rename(string name) => RaiseEvent(new SampleRenamed(name));
            }

            [AggregateName("other")]
            public sealed class Other : AggregateRoot<SampleId, OtherState>
            {
                private Other(OtherState state) : base(state) { }

                public void Raise(IDomainEvent domainEvent) => RaiseEvent(domainEvent);
            }
            """;

        var diagnostics = await AnalyzerTestHarness.GetDiagnosticsAsync(new DomainEventWithoutApplyCaseAnalyzer(), source);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task RaisingAChildEventItsOwnersStateHasNoCaseFor_IsFlagged()
    {
        var source = Prelude + """

            public sealed record SampleState(SampleId Id) : AggregateState<SampleState, SampleId>
            {
                public override SampleState Apply(IDomainEvent domainEvent) => domainEvent switch
                {
                    SampleOpened opened => this with { Id = opened.SampleId },
                    _ => this,
                };
            }

            public sealed class Child : Entity<SampleId, ChildState>
            {
                internal Child(IChildOwner<SampleId, ChildState> owner, SampleId id) : base(owner, id) { }

                public void Rename(string name) => RaiseEvent(new ChildRenamed(name));
            }

            [AggregateName("sample")]
            public sealed class Sample : AggregateRoot<SampleId, SampleState>, IChildOwner<SampleId, ChildState>
            {
                private Sample(SampleState state) : base(state) { }

                ChildState? IChildOwner<SampleId, ChildState>.FindChild(SampleId childId) => null;
            }
            """;

        var diagnostics = await AnalyzerTestHarness.GetDiagnosticsAsync(new DomainEventWithoutApplyCaseAnalyzer(), source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains("'SampleState.Apply'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RaisingAChildEventItsOwnersStateFoldsOrWithoutAnOwner_IsNotFlagged()
    {
        var source = Prelude + """

            public sealed record OrphanState(SampleId Id) : EntityState<OrphanState, SampleId>
            {
                public override OrphanState Apply(IDomainEvent domainEvent) => this;
            }

            public sealed record SampleState(SampleId Id) : AggregateState<SampleState, SampleId>
            {
                public override SampleState Apply(IDomainEvent domainEvent) => domainEvent switch
                {
                    ChildRenamed => this,
                    _ => this,
                };
            }

            public sealed class Child : Entity<SampleId, ChildState>
            {
                internal Child(IChildOwner<SampleId, ChildState> owner, SampleId id) : base(owner, id) { }

                public void Rename(string name) => RaiseEvent(new ChildRenamed(name));
            }

            public sealed class Orphan : Entity<SampleId, OrphanState>
            {
                internal Orphan(IChildOwner<SampleId, OrphanState> owner, SampleId id) : base(owner, id) { }

                public void Rename(string name) => RaiseEvent(new SampleRenamed(name));
            }

            [AggregateName("sample")]
            public sealed class Sample : AggregateRoot<SampleId, SampleState>, IChildOwner<SampleId, ChildState>
            {
                private Sample(SampleState state) : base(state) { }

                ChildState? IChildOwner<SampleId, ChildState>.FindChild(SampleId childId) => null;
            }
            """;

        var diagnostics = await AnalyzerTestHarness.GetDiagnosticsAsync(new DomainEventWithoutApplyCaseAnalyzer(), source);

        Assert.Empty(diagnostics);
    }
}
