using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSectionOrderHistoryPreviewTests
{
    private static readonly Guid Session = Guid.NewGuid();
    private static readonly string Nonce = Guid.NewGuid().ToString("N");
    private static readonly SqlSectionIdentity Owner = new(25, 82, Guid.NewGuid(), "", "kp",
        null, null, null, "", null, null, null, false, true);

    private static EstimateDocument Document(bool moved, bool manual = false)
    {
        var rows = new List<EstimateRow>();
        var label = 1;
        string Num(int id, bool sub) => manual ? $"M{id}" : sub ? "" : (label++).ToString();
        void Header(int system, int? parent = null) =>
            rows.Add(new EstimateRow(RowKind.System, parent is null ? 0 : 1, rows.Count, 0, false,
                Num(system, false), $"Система {system}", "", 0, 0, system, null, false, "")
                { SystemId = system, ParentSystemId = parent });
        void Position(int id, int system, int level, int? parent = null) =>
            rows.Add(new EstimateRow(RowKind.Position, level, rows.Count, id, parent.HasValue,
                Num(id, parent.HasValue), $"Позиция {id}", "шт", 3, 5, 15, 2, false, "")
                { SystemId = system, ParentPositionId = parent });
        void First()
        {
            Header(5);
            Position(101, 5, 1);
            Header(7, 5);
            Position(102, 7, 2);
            Position(103, 7, 3, 102);
        }
        void Second() { Header(30); Position(201, 30, 1); }
        if (moved) { Second(); First(); } else { First(); Second(); }
        var positions = rows.Where(r => !r.IsSystem).ToArray();
        return new EstimateDocument(25, "", "", "", "", "", 0, false, false, "", 3, 4,
            rows, positions, new(25, "", "", 0, 45, 0, 45, 45, 0, 4))
        {
            PrintManualNumbering = manual,
            // Equal native ranks are legal across roots; children have their own ordering space.
            NativeSectionOrders = moved ? new Dictionary<int, int?> { [30]=0, [5]=1, [7]=2 }
                : new Dictionary<int, int?> { [5]=42, [7]=-3, [30]=42 },
            NativeSectionSources = new Dictionary<int, long?> { [5]=null, [7]=null, [30]=null },
            NativePositionOrders = positions.ToDictionary(r => r.Id, r =>
                (r.SystemId, r.ParentPositionId, (int?)r.SortKey, (long?)null, (bool?)false))
        };
    }

    private static SqlSectionOrderCommand Move(EstimateDocument before) =>
        SqlSectionOrderCommand.CreateOwnedSchema32(Nonce, SqlSectionOrderOriginal.FromDisplayed(Owner, before),
            Guid.NewGuid(), Session, Guid.NewGuid(), [30, 5, 7]);

    private static SqlWriteExecutionResult Confirm(SqlSectionOrderCommand c) =>
        new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(c.Intent,
            c.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OwnUndoAndRedoMoveLiveSectionsWithTheirCurrentPositionBlocksAndAmounts(bool manual)
    {
        var before = Document(false, manual);
        var moved = Document(true, manual);
        var fresh = moved.Rows.Select(r => r.Id == 102 || r.IsSystem && r.SystemId == 7
            ? r with { Name = "Обновлено", Note = "Поздняя правка", Amount = 70 } : r).ToArray();
        moved = moved with { Rows = fresh, PositionsInOrder = fresh.Where(r => !r.IsSystem).ToArray() };
        var forward = Move(before);
        var undo = forward.CreateInverse(Session, Confirm(forward), Guid.NewGuid());
        var display = Assert.IsType<EstimateDocument>(undo.PreviewSiblingOrder(moved, Owner));
        Assert.Equal(before.Rows.Select(r => (r.Id,r.SystemId,r.Num)), display.Rows.Select(r => (r.Id,r.SystemId,r.Num)));
        Assert.Equal(new[]{101,102,103,201}, display.PositionsInOrder.Select(r=>r.Id));
        Assert.Equal(102, display.PositionsInOrder[2].ParentPositionId);
        Assert.All(display.Rows.Where(r => r.Id == 102 || r.IsSystem && r.SystemId == 7), r =>
        {
            Assert.Equal(70m, r.Amount);
            Assert.Equal("Поздняя правка", r.Note);
        });
        Assert.Same(moved.Totals, display.Totals);
        Assert.Equal(30, moved.Rows[0].SystemId);
        var redo = undo.CreateInverse(Session, Confirm(undo), Guid.NewGuid());
        var repeated = Assert.IsType<EstimateDocument>(redo.PreviewSiblingOrder(before, Owner));
        Assert.Equal(moved.Rows.Select(r => (r.SystemId,r.Id,r.Num)), repeated.Rows.Select(r => (r.SystemId,r.Id,r.Num)));
    }

    [Fact]
    public void DifferentOwnerNativeRankParentOrIncompleteBlocksCannotPublishAnInverse()
    {
        var before = Document(false);
        var moved = Document(true);
        var forward = Move(before);
        var undo = forward.CreateInverse(Session, Confirm(forward), Guid.NewGuid());
        Assert.Null(undo.PreviewSiblingOrder(moved, Owner with { ObjectId = 99 }));
        Assert.Null(undo.PreviewSiblingOrder(moved with { Locked = true }, Owner));
        var order = moved.NativeSectionOrders!.ToDictionary(p => p.Key, p => p.Value);
        order[7] = 100; // Same displayed tree, wrong native before-value.
        Assert.Null(undo.PreviewSiblingOrder(moved with { NativeSectionOrders = order }, Owner));
        var parent = moved.Rows.Select(r => r.IsSystem && r.SystemId == 7 ? r with { ParentSystemId = 30 } : r).ToArray();
        Assert.Null(undo.PreviewSiblingOrder(moved with { Rows = parent }, Owner));
        var positions = moved.NativePositionOrders!.ToDictionary(e => e.Key, e => e.Value);
        positions.Remove(103);
        Assert.Null(undo.PreviewSiblingOrder(moved with { NativePositionOrders = positions }, Owner));
        Assert.Throws<InvalidOperationException>(() => forward.CreateInverse(Guid.NewGuid(), Confirm(forward), Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => forward.CreateInverse(Session,
            new(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid()));
    }

    [Fact]
    public void PickerReparentUsesTheExistingExactTreeReceiptAndOwnInverse()
    {
        var d=Document(false);
        var sections=d.Rows.Where(r=>r.IsSystem)
            .Select(r=>new EstimateDragPlan.Section(r.SystemId,r.ParentSystemId,r.SortKey,r.Name)).ToArray();
        var target=Assert.Single(EstimateDragPlan.SectionJumpChoices(sections,7,allowReparent:true));
        Assert.Equal(30L,target.PickerId); Assert.Null(target.AfterId);
        var step=Assert.IsType<EstimateMovePreview.SectionArrowStep>(EstimateMovePreview.TryPlanSectionPlacement(d,7,
            target.ParentId,target.AfterId,allowReparent:true));
        Assert.True(step.ChangesMoneyOwner);
        Assert.Same(d.Totals,step.Preview.Totals); // display-only until native money readback
        Assert.Equal(30,step.Preview.Rows.Single(r=>r.IsSystem && r.SystemId==7).ParentSystemId);
        Assert.Equal(102,step.Preview.PositionsInOrder.Single(r=>r.Id==103).ParentPositionId);
        var command=SqlSectionOrderCommand.CreateSubsectionMoveOwnedSchema32(Nonce,
            SqlSectionOrderOriginal.FromDisplayed(Owner,d),Guid.NewGuid(),Session,Guid.NewGuid(),7,target.ParentId!.Value,
            target.AfterId,SqlPositionOrderOriginal.FromDisplayed(Owner,d,7).Entries);
        _=SqlWriteExecutor.Prepare(command.Intent,command);
        var parent=Assert.Single(command.Intent.Changes,c=>c.Target.Field=="parent_id");
        Assert.Equal(7L,parent.Target.Id);
        Assert.True(parent.Expected.MatchesNative(5L)); Assert.True(parent.Desired.MatchesNative(30L));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Id==7 && e.Target.Field=="reparent_members");
        Assert.All(command.Intent.Changes,c=>Assert.Equal(SqlWriteEntity.System,c.Target.Entity));
        var undo=command.CreateInverse(Session,Confirm(command),Guid.NewGuid());
        var inverse=Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="parent_id");
        Assert.Equal(parent.Desired,inverse.Expected); Assert.Equal(parent.Expected,inverse.Desired);
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),Confirm(command),Guid.NewGuid()));
        var redo=undo.CreateInverse(Session,Confirm(undo),Guid.NewGuid());
        Assert.Equal(parent.Desired,Assert.Single(redo.Intent.Changes,c=>c.Target.Field=="parent_id").Desired);

        var route=AppResourceSource.ReadSource("EstimateView.ScopedStructure.cs");
        Assert.Contains("choices.SingleOrDefault(c=>c.PickerId==choice)",route);
        Assert.Contains("moneyPending:step.ChangesMoneyOwner,target:target.ParentId??source.SystemId",route);
        Assert.Contains("step.Preview,ownerBeforeAdmission:Admission",route);
        Assert.Contains("SqlSectionOrderCommand.CreateSubsectionMoveOwnedSchema32",route);
    }

    [Fact]
    public void PickerPlacementKeepsExactOwnerAndSelectionAfterItsOwnReservation()
    {
        var source=AppResourceSource.ReadSource("EstimateView.ScopedStructure.cs");
        var route=source.Split("private async Task MoveScopedSectionToAnchorAsync()")[1].Split("private async Task ApplyScopedOrderAsync(")[0];
        var owner=route.Split("bool OwnerCurrent()")[1].Split("bool Current()")[0];
        Assert.Contains("ScopedSectionOwnerCurrent(context)",owner);
        Assert.Contains("ReferenceEquals(source,row.Source)",owner);
        Assert.Contains("ReferenceEquals(window,Window.GetWindow(this)) && visit==_scopedEstimateVisit",owner);
        Assert.Contains("_scopedStructureIdentity==context.Identity",owner);
        Assert.Contains("_scopedFeedCursor?.IsCompletedContinuationOf(cursor)==true",owner);
        Assert.Contains("_scopedFeedCursor.Version==cursor.Version",owner);
        Assert.Contains("_saveError is null && !_saveAwaitingReadback",owner);
        Assert.Contains("EstimateWriteStateCurrent() && EstimateActionSurface(false)",owner);
        Assert.Contains("!HasActiveEstimateEdit() && !HasNestedCacheActivity && CommandSelectionCurrent([row]",owner);
        Assert.Contains("ScopedOrderViewReady && _scopedFeedKinds?.Contains(SqlSectionOrderCommand.FixtureKind)==true",owner);
        Assert.Contains("bool Current() => OwnerCurrent() && ScopedSectionContextCurrent(context,reorder:true)",route);
        Assert.Contains("bool Ready() => Current() && PlacementCurrent()",route);
        Assert.Contains("if (!Ready()) return;",route);
        Assert.Contains("&& Ready())",route);
        var reservation=route.Split("bool BeforeAdmission()")[1].Split(';')[0];
        Assert.Contains("OwnerCurrent() && PlacementCurrent() && _scopedWritePending",reservation);
        Assert.Contains("Volatile.Read(ref _pendingWrites)==1",reservation);
        Assert.Contains("ScopedQueuePending==0",reservation);
        Assert.Contains("_scopedUnresolved is null && _scopedQueue?.Blocked!=true",reservation);
        Assert.DoesNotContain("ScopedEstimateReady",reservation);
        Assert.DoesNotContain("ScopedSectionContextCurrent",reservation);
        Assert.Contains("bool Admission() => Ready() || BeforeAdmission()",route);
        var apply=source.Split("private async Task ApplyScopedOrderAsync(")[1].Split("private static IReadOnlyDictionary")[0];
        Assert.Equal(2,apply.Split("!ScopedStructureReady(snapshot, selection, reorder: true) || ownerBeforeAdmission?.Invoke() == false",StringSplitOptions.None).Length-1);
        var submit=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs").Split("private async Task SubmitScopedEstimateAsync(")[1];
        var reserve=submit.IndexOf("Interlocked.Increment(ref _pendingWrites)",StringComparison.Ordinal);
        var dispatch=submit.IndexOf("await DispatchScopedEstimateAsync",StringComparison.Ordinal);
        Assert.True(reserve>=0&&dispatch>reserve);
    }

    [Fact]
    public void ASubsectionChangingItsParentDoesNotQualifyForASiblingOrderDisplay()
    {
        var d = Document(false);
        var reparent = SqlSectionOrderCommand.CreateSubsectionMoveOwnedSchema32(Nonce,
            SqlSectionOrderOriginal.FromDisplayed(Owner, d), Guid.NewGuid(), Session, Guid.NewGuid(), 7, 30, null,
            SqlPositionOrderOriginal.FromDisplayed(Owner, d, 7).Entries);
        Assert.False(reparent.IsSiblingOrder);
        Assert.Null(reparent.PreviewSiblingOrder(d, Owner));
    }
}
