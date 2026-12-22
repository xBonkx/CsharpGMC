using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSystemCopyRedoDisplayTests
{
    [Fact]
    public void RedoLayoutPinsOriginalLeafAndItsExactDirectMembers()
    {
        Entry[] order = [new(1, null, 0), new(7, 1, 1), new(9, null, 2)];
        SqlSystemCopyCommand.Position[] positions = [new(10, null, 0), new(12, 10, 0)];
        var basis = new SqlSystemCopyCommand.Basis(new(44, 21, Guid.NewGuid(), "", "kp",
            null, null, null, "", null, null, null, false, true), 7, order, positions, "digest");
        var shown = new SqlSystemCopyCommand.DisplayedShape(7, order, positions);

        Assert.True(shown.Matches(basis));
        Assert.False((shown with { Source = 9 }).Matches(basis));
        Assert.False((shown with { Order = [order[0], order[1] with { ParentId = null }, order[2]] }).Matches(basis));
        Assert.False((shown with { Order = [..order, new(99, null, 3)] }).Matches(basis));
        Assert.False((shown with { Positions = [positions[0]] }).Matches(basis));
        Assert.False((shown with { Positions = [positions[0], positions[1] with { ParentId = null }] }).Matches(basis));
        Assert.False((shown with { Positions = [positions[0], positions[1] with { Order = 1 }] }).Matches(basis));
    }

    [Fact]
    public void ConfirmedForwardCopyIsNotARepeatableRemovalReceipt()
    {
        var session = Guid.NewGuid();
        var copy = SqlSystemCopyCommand.Create("11111111111111111111111111111111",
            new(new(44, 21, Guid.NewGuid(), "", "kp", null, null, null, "", null, null, null, false, true),
                7, [new Entry(7, null, 0)], [], "digest"), "Copy", Guid.NewGuid(), session);
        var receipt = new SqlWriteReceipt(copy.Intent, copy.Intent.Changes
            .Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var snapshot = new EstimateDocument(44,"","","","","",0,false,false,"",1,0,[],[],
            new(44,"","",0,0,0,0,0,0,0));
        Assert.Null(copy.DisplayedRedo(snapshot, session, new(SqlWriteExecutionState.ConfirmedApplied, receipt)));
    }

    [Fact]
    public void RedoUsesOnlyFreshDraftsBeforeHistorySqlAndSettlesNonAdmission()
    {
        var route = AppResourceSource.ReadSource("EstimateView.ScopedSystemCopy.cs")
            .Split("private async Task<bool> TryRunScopedSystemCopyHistoryAsync", 2)[1];
        var layout = route.IndexOf("command.DisplayedRedo(snapshot, session, previous.Result)", StringComparison.Ordinal);
        var rows = route.IndexOf("SystemCopyDraftRows(snapshot.Rows", StringComparison.Ordinal);
        var paint = route.IndexOf("try { display.Begin();", StringComparison.Ordinal);
        var proof = route.IndexOf("await RunHistoryAsync();", StringComparison.Ordinal);
        Assert.True(layout >= 0 && rows > layout && paint > rows && proof > paint);
        Assert.Contains("return command.CreateHistory(conn, tx, session, previous.Result", route);
        Assert.Contains("NotifyPendingCellOutcome(redoSettle, result)", route);
        Assert.Contains("NotifyPendingCellOutcome(redoSettle, PendingCellOutcome.Rejected)", route);
    }
}
