using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateReloadGateTests
{
    [Fact]
    public void OldNetworkReadCannotReplaceNewerRefresh()
    {
        var gate = new EstimateReloadGate();
        var old = gate.NextRequest();
        var current = gate.NextRequest();
        Assert.False(gate.CanApply(old, 0, "rev-a", "rev-a", "rev-a"));
        Assert.True(gate.CanApply(current, 0, "rev-a", "rev-a", "rev-b"));
    }

    [Fact]
    public async Task DelayedAAndBAfterCAndLocalWriteCannotPublish()
    {
        var gate = new EstimateReloadGate();
        var a = gate.NextRequest();
        var b = gate.NextRequest();
        var c = gate.NextRequest();
        var replyA = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replyB = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replyC = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string published = "";
        string local = "before";
        async Task<bool> Read(long id, Task<string> reply)
        {
            var loaded = await reply.WaitAsync(TimeSpan.FromSeconds(5));
            if (!gate.CanApply(id, 0, "before", local, loaded)) return false;
            published = loaded;
            return true;
        }
        var taskA = Read(a, replyA.Task);
        var taskB = Read(b, replyB.Task);
        var taskC = Read(c, replyC.Task);
        replyC.SetResult("C");
        Assert.True(await taskC);
        local = "after-write";
        replyB.SetResult("B");
        Assert.False(await taskB);
        replyA.SetResult("A");
        Assert.False(await taskA);
        Assert.Equal("C", published);
        var fresh = gate.NextRequest();
        Assert.True(gate.CanApply(fresh, 0, local, local, "after-write"));
    }

    [Fact]
    public void PendingWritesPreventOverwritingOptimisticCell()
    {
        var gate = new EstimateReloadGate();
        var ticket = gate.NextRequest();
        Assert.False(gate.CanApply(ticket, 1, "a", "a", "a"));
        Assert.False(gate.CanApply(ticket, 12, "a", "b", "b"));
    }

    [Theory]
    [InlineData(1, 0, true, true)]
    [InlineData(0, 0, true, false)]
    [InlineData(2, 0, true, false)]
    [InlineData(1, 1, true, false)]
    [InlineData(1, 32, true, false)]
    [InlineData(1, 0, false, false)]
    public void OwnedMoveReadbackAllowsOnlyItsSingleReservation(
        int pending, int queued, bool ownsReadback, bool expected)
    {
        var gate = new EstimateReloadGate();
        var ticket = gate.NextRequest();
        Assert.Equal(expected, gate.CanApplyMoveReadback(ticket, pending, queued,
            ownsReadback, "rev-a", "rev-a", "rev-a"));
        Assert.False(gate.CanApply(ticket, 1, "rev-a", "rev-a", "rev-a"));
    }

    [Fact]
    public void MoveAcceptedDuringReadbackSupersedesMatchingOldSnapshot()
    {
        var gate = new EstimateReloadGate();
        var firstRead = gate.NextRequest();
        // The new move has not yet been dispatched: both SQL revisions match,
        // but the displayed order is already ahead of the old read.
        Assert.False(gate.CanApplyMoveReadback(firstRead, 1, 1, true,
            "rev-a", "rev-a", "rev-a"));
        gate.NextRequest(); // invalidate immediately on acceptance
        Assert.False(gate.CanApplyMoveReadback(firstRead, 1, 0, true,
            "rev-a", "rev-a", "rev-a"));
        var next = gate.NextRequest();
        Assert.False(gate.CanApplyMoveReadback(next, 1, 0, true,
            "rev-a", "rev-b", "rev-b"));
        Assert.True(gate.CanApplyMoveReadback(next, 1, 0, true,
            "rev-b", "rev-b", "rev-b"));
        // A remote revision is still handled as foreign by normal readback.
        Assert.True(gate.CanApplyMoveReadback(next, 1, 0, true,
            "rev-b", "rev-b", "foreign"));
        Assert.False(gate.CanApplyMoveReadback(next, 1, 0, true,
            "rev-b", "rev-b", ""));
    }

    [Fact]
    public void LocalSaveDuringReadInvalidatesOldServerSnapshot()
    {
        var gate = new EstimateReloadGate();
        var ticket = gate.NextRequest();
        Assert.False(gate.CanApply(ticket, 0, "rev-old", "rev-new", "rev-old"));
        Assert.False(gate.CanApply(ticket, 0, "rev-old", "rev-new", "rev-new"));
        var retry = gate.NextRequest();
        Assert.True(gate.CanApply(retry, 0, "rev-new", "rev-new", "rev-new"));
    }

    [Fact]
    public void RemoteChangeWithoutLocalSaveIsAllowed()
    {
        var gate = new EstimateReloadGate();
        var ticket = gate.NextRequest();
        Assert.True(gate.CanApply(ticket, 0, "rev-a", "rev-a", "rev-b"));
    }

    [Theory]
    [InlineData("a", "a", "a", false, true)]
    [InlineData("a", "b", "b", false, false)]
    [InlineData("a", "a", "b", false, false)]
    [InlineData("a", "b", "a", false, false)]
    [InlineData("a", "a", "a", true, false)]
    [InlineData("", "", "", false, false)]
    [InlineData(" ", " ", " ", false, false)]
    [InlineData("a", "a", "", false, false)]
    public void TabReuseRequiresActuallyPublishedCleanRevision(string published,
        string local, string observed, bool readback, bool expected) =>
        Assert.Equal(expected, EstimateReloadGate.CanReusePublishedRevision(
            published, local, observed, readback));

    [Fact]
    public void InvalidTokensNeverApply()
    {
        var gate = new EstimateReloadGate();
        Assert.False(gate.IsLatest(0));
        Assert.False(gate.CanApply(-1, 0, "a", "a", "a"));
    }

    [Theory]
    [InlineData(true, true, false, false, false, true)]
    [InlineData(false, true, false, false, false, false)]
    [InlineData(true, false, false, false, false, false)]
    [InlineData(true, true, true, false, false, false)]
    [InlineData(true, true, false, true, false, false)]
    [InlineData(true, true, false, false, true, false)]
    public void OnlyRedundantCleanReadsCanCoalesce(bool ordinary, bool active,
        bool pending, bool editing, bool attach, bool expected) =>
        Assert.Equal(expected, EstimateReloadGate.CanCoalesceOrdinaryRead(ordinary, active, pending, editing, attach));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void MissingServerRevisionCannotBePublished(string revision)
    {
        var gate = new EstimateReloadGate();
        Assert.False(gate.CanApply(gate.NextRequest(), 0, "a", "a", revision));
    }
}
