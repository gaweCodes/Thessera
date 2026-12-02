using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Events;

namespace GaWeCodes.Thessera.Tests;

public sealed class AggregateTrackerRemovalTests
{
    [Fact]
    public void MarkRemoved_OnATrackedAggregateThatAnnouncedItsRemoval_MarksOnlyThatEntry()
    {
        var tracker = new StubTracker();
        var removed = Counter.Create(new CounterId(Guid.NewGuid()));
        var kept = Counter.Create(new CounterId(Guid.NewGuid()));
        tracker.Track(removed);
        tracker.Track(kept);

        removed.Remove();
        tracker.MarkRemoved(removed);

        Assert.True(tracker.IsRemoved(tracker.Entries[0]));
        Assert.False(tracker.IsRemoved(tracker.Entries[1]));
    }

    [Fact]
    public void MarkRemoved_WithoutAnyDomainEvent_Throws()
    {
        var tracker = new StubTracker();
        var counter = Counter.Create(new CounterId(Guid.NewGuid()));
        tracker.Track(counter);
        ((IDomainEventOwner)counter).ClearDomainEvents();

        var exception = Assert.Throws<InvalidOperationException>(() => tracker.MarkRemoved(counter));

        Assert.Contains("raised no domain event", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkRemoved_OnAnUntrackedAggregate_Throws()
    {
        var tracker = new StubTracker();
        var counter = Counter.Create(new CounterId(Guid.NewGuid()));

        var exception = Assert.Throws<InvalidOperationException>(() => tracker.MarkRemoved(counter));

        Assert.Contains("is not tracked", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ClearDomainEvents_ForgetsTheRemoval()
    {
        var tracker = new StubTracker();
        var counter = Counter.Create(new CounterId(Guid.NewGuid()));
        tracker.Track(counter);
        tracker.MarkRemoved(counter);

        tracker.ClearDomainEvents();
        counter.Remove();
        tracker.Track(counter);

        Assert.False(tracker.IsRemoved(tracker.Entries[0]));
    }

    private sealed class StubTracker : AggregateTracker<StubEntry>
    {
        public void Track(Counter counter) =>
            Add(new StubEntry(counter, "counter", counter.Id.Value.ToString(), 1));
    }

    private sealed record StubEntry(
        IDomainEventOwner Aggregate,
        string AggregateName,
        string AggregateId,
        long CurrentVersion) : ITrackedAggregate;
}
