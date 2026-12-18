namespace Removexa.Tests.Core;

public class SessionTests
{
    private static Session Two() => new([Samples.App("a"), Samples.App("b")]);

    [Fact]
    public void Uninstalling_is_only_reachable_through_the_recovery_point()
    {
        var all = Enum.GetValues<Phase>();
        Phase[] Before(Phase next) => [.. all.Where(phase => phase.CanBecome(next))];
        Assert.Equal([Phase.CreatingRecoveryPoint], Before(Phase.Uninstalling));
        Assert.Equal([Phase.AwaitingUserReview], Before(Phase.Quarantining));
        foreach (var phase in all.Where(phase => phase.IsFinal()))
        {
            Assert.All(all, next => Assert.False(phase.CanBecome(next), $"{phase} is final"));
        }
    }

    [Fact]
    public void Invalid_transitions_change_nothing()
    {
        var session = Two();
        Assert.Throws<InvalidTransitionException>(() => session.Advance(Phase.Uninstalling));
        Assert.Equal(Phase.Idle, session.Phase);
    }

    [Fact]
    public void Reconcile_trusts_the_inventory_and_not_the_journal()
    {
        var session = Two();
        session.Phase = Phase.Uninstalling;
        session.Items[0].Status = ItemStatus.Uninstalling;
        session.Items[1].Status = ItemStatus.Uninstalled;
        session.Items[1].Removed = true;
        Assert.True(session.Reconcile(app => app.PackageId == "b"));
        Assert.Equal(Phase.Interrupted, session.Phase);
        Assert.True(session.Items[0].Removed);
        Assert.False(session.Items[1].Removed);
        Assert.Equal(ItemStatus.Failed, session.Items[1].Status);
    }

    [Fact]
    public void Reconcile_keeps_a_pending_review()
    {
        var session = Two();
        session.Phase = Phase.AwaitingUserReview;
        Assert.False(session.Reconcile(_ => true));
        Assert.Equal(Phase.AwaitingUserReview, session.Phase);
    }

    [Fact]
    public void Outcome_reports_partial_success()
    {
        var session = Two();
        Assert.Equal(Phase.Failed, session.Outcome());
        session.Items[0].Removed = true;
        Assert.Equal(Phase.PartiallyCompleted, session.Outcome());
        session.Items[1].Removed = true;
        Assert.Equal(Phase.Completed, session.Outcome());
        session.Cleanup.Add(new CleanupOutcome(1, 5, "locked"));
        Assert.Equal(Phase.PartiallyCompleted, session.Outcome());
    }

    [Fact]
    public void A_copy_is_not_changed_by_the_engine_going_on()
    {
        var session = Two();
        var copy = session.Clone();
        session.Items[0].Status = ItemStatus.Failed;
        session.Items[0].Leftovers.Add(Samples.Leftover(1, session.Items[0].App.Id, Confidence.Low));
        session.Cleanup.Add(new CleanupOutcome(1, 5, null));
        Assert.Equal(ItemStatus.Queued, copy.Items[0].Status);
        Assert.Empty(copy.Items[0].Leftovers);
        Assert.Empty(copy.Cleanup);
    }
}
