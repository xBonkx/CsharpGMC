using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedPositionOrderHistoryPreviewTests
{
    private static readonly Guid Session = Guid.NewGuid();
    private const string Nonce = "11111111111111111111111111111111";
    private static readonly SqlSectionIdentity Owner = new(44, 21, Guid.NewGuid(), "", "kp",
        null, null, null, "", null, null, null, false, true);

    private static EstimateDocument Document(bool moved, bool manual = false)
    {
        EstimateRow Header(int sys, int index, string num) => new(RowKind.System, 0, index, 0, false, num,
            "Раздел", "", 0, 0, 7m, null, false, "") { SystemId = sys };
        EstimateRow Row(int id, int index, string num, int? parent = null, int sys = 7) =>
            new(RowKind.Position, parent.HasValue ? 2 : 1, index, id, parent.HasValue,
                manual ? $"M{id}" : num, $"Строка {id}", "шт", 1, 2, 2, 1, false, "")
                { SystemId = sys, ParentPositionId = parent, Formulas = "qty=1" };
        var rows = new[] { Header(7, 0, "1"), moved ? Row(20,1,"2") : Row(10,1,"2"),
            moved ? Row(21,2,"",20) : Row(20,2,"3"), moved ? Row(10,3,"3") : Row(21,3,"",20),
            Header(8,4,"4"), Row(30,5,"5",sys:8) };
        return new EstimateDocument(44,"","","","","",0,false,false,"",2,4,rows,rows.Where(r=>!r.IsSystem).ToArray(),
            new(44,"","",0,6,0,6,6,0,4))
        {
            PrintManualNumbering = manual,
            NativeSectionSources = new Dictionary<int,long?> { [7]=null,[8]=null },
            NativePositionOrders = new Dictionary<int,(int,int?,int?,long?,bool?)>
            {
                [10]=(7,null,moved?2:11,null,false), [20]=(7,null,moved?0:22,null,false),
                [21]=(7,20,moved?1:33,null,false), [30]=(8,null,0,null,false)
            }
        };
    }

    private static SqlWriteExecutionResult Confirm(SqlPositionOrderCommand command) =>
        new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(command.Intent, command.Intent.Changes
            .Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OwnUndoAndRedoReorderWholeBlockWithoutReusingOldValuesOrAffectingOtherSections(bool manual)
    {
        var before = Document(false, manual);
        var moved = Document(true, manual);
        var forward = SqlPositionOrderCommand.CreateOwnedSchema32(Nonce,
            SqlPositionOrderOriginal.FromDisplayed(Owner,before,7), Guid.NewGuid(),Session,Guid.NewGuid(),[20,21,10]);
        var undo = forward.CreateInverse(Session, Confirm(forward), Guid.NewGuid());
        var changed = moved.Rows.Select(r=>r.Id==10 ? r with { Name="Позднее имя" } : r).ToArray();
        moved = moved with { Rows=changed, PositionsInOrder=changed.Where(r=>!r.IsSystem).ToArray() };
        var reverted = Assert.IsType<EstimateDocument>(undo.PreviewOrder(moved,Owner));
        Assert.Equal(new[]{10,20,21,30},reverted.PositionsInOrder.Select(r=>r.Id));
        Assert.Equal("Позднее имя",reverted.PositionsInOrder[0].Name);
        Assert.Equal(before.Rows.Select(r=>r.Num),reverted.Rows.Select(r=>r.Num));
        Assert.Same(moved.Totals,reverted.Totals);
        Assert.Same(moved.Rows[^1],reverted.Rows[^1]);
        Assert.Equal(new[]{20,21,10,30},moved.PositionsInOrder.Select(r=>r.Id));
        var redo = undo.CreateInverse(Session,Confirm(undo),Guid.NewGuid());
        var repeated = Assert.IsType<EstimateDocument>(redo.PreviewOrder(before,Owner));
        Assert.Equal(new[]{20,21,10,30},repeated.PositionsInOrder.Select(r=>r.Id));
        Assert.Equal(20,repeated.PositionsInOrder[1].ParentPositionId);
    }

    [Fact]
    public void ForeignOwnerChangedNativeRankOrIncompleteSnapshotCannotBecomeAProjectedUndo()
    {
        var before = Document(false);
        var moved = Document(true);
        var forward = SqlPositionOrderCommand.CreateOwnedSchema32(Nonce,
            SqlPositionOrderOriginal.FromDisplayed(Owner,before,7),Guid.NewGuid(),Session,Guid.NewGuid(),[20,21,10]);
        var undo = forward.CreateInverse(Session,Confirm(forward),Guid.NewGuid());
        Assert.Null(undo.PreviewOrder(moved,Owner with { ObjectId=99 }));
        Assert.Null(undo.PreviewOrder(moved with { Locked=true },Owner));
        var drift = moved.NativePositionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
        drift[10]=(7,null,3,null,false); // Identical displayed order, different SQL original.
        Assert.Null(undo.PreviewOrder(moved with { NativePositionOrders=drift },Owner));
        Assert.Null(undo.PreviewOrder(moved with { Positions=3 },Owner));
        Assert.Throws<InvalidOperationException>(()=>forward.CreateInverse(Guid.NewGuid(),Confirm(forward),Guid.NewGuid()));
    }
}
