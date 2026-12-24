using System.Data;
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

    [Fact]
    public void ExplicitColorOrderUsesTheDisplayedSortAndKeepsItsOwnSectionReceiptAndInverse()
    {
        var before=Document(false);
        // Turning the old child into a plain root also advances the reader's
        // automatic numbering for that row and every following row/heading.
        var rows=before.Rows.Select(r=>r.IsSystem ? r with {Num=(r.SortKey+1).ToString()} :
            r with {IsSub=false,ParentPositionId=null,Level=1,Formulas="",Num=(r.SortKey+1).ToString(),
                CostColor=r.Id is 20 or 21 ? RowColorPalette.Colors[0].Hex : ""}).ToArray();
        before=before with {Rows=rows,PositionsInOrder=rows.Where(r=>!r.IsSystem).ToArray(),
            NativePositionOrders=before.NativePositionOrders!.ToDictionary(p=>p.Key,p=>(p.Value.SystemId,
                (int?)null,p.Value.Order,p.Value.StageSource,p.Value.Outside))};
        var selected=SqlPositionOrderCommand.PlanColorOrder(Nonce,Owner,before,7,Session)!.Value;
        var cmd=selected.Command;
        Assert.True(cmd.IsPlainColorOrder);
        Assert.Equal(new[]{20,21,10,30},selected.Preview.Rows.Where(r=>!r.IsSystem).Select(r=>r.Id));
        Assert.Same(before.Totals,selected.Preview.Totals);
        Assert.All(cmd.Intent.Changes,c=>Assert.Equal("order",c.Target.Field));
        Assert.DoesNotContain(cmd.Intent.Changes,c=>c.Target.Id==30);
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.System,7,"plain_color_order"));
        _=SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        var inverse=cmd.CreateInverse(Session,Confirm(cmd),Guid.NewGuid());
        Assert.True(inverse.IsPlainColorOrder);
        Assert.All(inverse.Intent.Changes,c=>Assert.Equal(
            before.NativePositionOrders![(int)c.Target.Id].Order,c.Desired.Value));
        Assert.True(inverse.CreateInverse(Session,Confirm(inverse),Guid.NewGuid()).IsPlainColorOrder);
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),Confirm(cmd),Guid.NewGuid()));
        Assert.False(cmd.RequiresColorOrderNativeProof);
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,Owner with {CompanyId=0},before,7,Session));
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,Owner,Document(false),7,Session)); // formula/child
        var formula=rows.Select(r=>r.Id==10 ? r with {Formulas="qty=1"} : r).ToArray();
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,Owner,before with {Rows=formula},7,Session));
        Assert.Contains("act_lines",SqlPositionOrderOriginal.PlainColorOrderFilterSql);
        Assert.Contains("p.formulas",SqlPositionOrderOriginal.PlainColorOrderFilterSql);
        Assert.Contains("p.extra_json",SqlPositionOrderOriginal.PlainColorOrderFilterSql);
        Assert.Contains("dbo.movements",SqlPositionOrderOriginal.PlainColorOrderFilterSql);
        Assert.Contains("dbo.procurement",SqlPositionOrderOriginal.PlainColorOrderFilterSql);
    }

    [Fact]
    public void ColorOrderMovesACompleteDirectFamilyByTheRootColorAndRestoresItsNativeOrder()
    {
        var before=Document(false);
        var rows=before.Rows.Select(r=>r.IsSystem ? r : r with {Formulas="",
            CostColor=r.Id==20 ? RowColorPalette.Colors[0].Hex :
                r.Id==21 ? RowColorPalette.Colors[2].Hex : ""}).ToArray();
        before=before with {Rows=rows,PositionsInOrder=rows.Where(r=>!r.IsSystem).ToArray()};
        var planned=SqlPositionOrderCommand.PlanColorOrder(Nonce,Owner,before,7,Session)!.Value;
        var cmd=planned.Command;
        Assert.True(cmd.IsPlainColorOrder);
        Assert.Equal(new[]{20,21,10,30},planned.Preview.Rows.Where(r=>!r.IsSystem).Select(r=>r.Id));
        Assert.Equal(20,planned.Preview.Rows.Single(r=>r.Id==21).ParentPositionId);
        Assert.Same(before.Totals,planned.Preview.Totals);
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,21,"parent_id") &&
            e.Expected.MatchesNative(20L));
        Assert.All(cmd.Intent.Changes,c=>Assert.Equal("order",c.Target.Field));
        Assert.DoesNotContain(cmd.Intent.Changes,c=>c.Target.Id==30);
        _=SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        var inverse=cmd.CreateInverse(Session,Confirm(cmd),Guid.NewGuid());
        Assert.True(inverse.IsPlainColorOrder);
        Assert.All(inverse.Intent.Changes,c=>Assert.Equal(before.NativePositionOrders![(int)c.Target.Id].Order,c.Desired.Value));
        Assert.True(inverse.CreateInverse(Session,Confirm(inverse),Guid.NewGuid()).IsPlainColorOrder);
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),Confirm(cmd),Guid.NewGuid()));

        // The child's own color cannot split it from its root; formulas/area
        // and a second child level never become eligible for saved sorting.
        var onlyChild=rows.Select(r=>r.Id==20 ? r with {CostColor=""} : r).ToArray();
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,Owner,before with {Rows=onlyChild},7,Session));
        var area=rows.Select(r=>r.Id==21 ? r with {IsAreaSummary=true} : r).ToArray();
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,Owner,before with {Rows=area},7,Session));
        var formula=rows.Select(r=>r.Id==21 ? r with {Formulas="qty=1"} : r).ToArray();
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,Owner,before with {Rows=formula},7,Session));
        Assert.Contains("ch.parent_id=p.id AND (p.parent_id IS NOT NULL OR ch.system_id<>p.system_id OR ch.stage_src IS NOT NULL)",
            SqlPositionOrderOriginal.PlainColorOrderFilterSql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.procurement",SqlPositionOrderOriginal.PlainColorOrderFilterSql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.shipment_lines",SqlPositionOrderOriginal.PlainColorOrderFilterSql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.movements",SqlPositionOrderOriginal.PlainColorOrderFilterSql);
    }

    [Fact]
    public void ColorOrderKeepsLocalFormulaFamilyAsOneOrderOnlyReceiptAndExactInverse()
    {
        const string rootFormula="""{ "qty": "=2-1", "price": "=1+1" }""";
        const string childFormula="""{ "qty": "=0,5+0,5", "purchase_price": "=2-1" }""";
        var before=Document(false);
        var rows=before.Rows.Select(r=>r.IsSystem ? r :
            r.Id==20 ? r with {Formulas=rootFormula,CostColor=RowColorPalette.Colors[0].Hex} :
            r.Id==21 ? r with {Formulas=childFormula,Price=0m,Amount=0m} :
            r with {Formulas=""}).ToArray();
        before=before with {Rows=rows,PositionsInOrder=rows.Where(r=>!r.IsSystem).ToArray()};
        var planned=SqlPositionOrderCommand.PlanColorOrder(Nonce,Owner,before,7,Session)!.Value;
        var cmd=planned.Command;
        Assert.True(cmd.IsPlainColorOrder && cmd.HasColorFormulaProof);
        Assert.Equal(new[]{20,21,10,30},planned.Preview.Rows.Where(r=>!r.IsSystem).Select(r=>r.Id));
        Assert.Equal(rootFormula,planned.Preview.Rows.Single(r=>r.Id==20).Formulas);
        Assert.Equal(childFormula,planned.Preview.Rows.Single(r=>r.Id==21).Formulas);
        Assert.All(cmd.Intent.Changes,c=>Assert.Equal("order",c.Target.Field));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.System,7,"plain_color_order_formulas"));
        _=SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        var undo=cmd.CreateInverse(Session,Confirm(cmd),Guid.NewGuid());
        Assert.True(undo.HasColorFormulaProof);
        Assert.All(undo.Intent.Changes,c=>Assert.Equal(before.NativePositionOrders![(int)c.Target.Id].Order,c.Desired.Value));
        Assert.True(undo.CreateInverse(Session,Confirm(undo),Guid.NewGuid()).HasColorFormulaProof);
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),Confirm(cmd),Guid.NewGuid()));

        // Both actual reads use the same common parser plus bit-exact native
        // fingerprint. The journal cannot alter raw JSON spacing, NULL,
        // other literals, or a component's own native arithmetic values.
        SqlPositionOrderOriginal.ColorFormulaNative a=new(20,false,rootFormula,1d,2d,1d,null);
        SqlPositionOrderOriginal.ColorFormulaNative b=new(21,true,childFormula,1d,0d,1d,null);
        SqlPositionOrderOriginal.ColorFormulaNative c=new(10,false,null,1d,2d,null,null);
        var native=SqlPositionOrderOriginal.ColorFormulaEvidence([c,a,b]);
        Assert.Equal(native,SqlPositionOrderOriginal.ColorFormulaEvidence([c,a,b]));
        Assert.NotEqual(native,SqlPositionOrderOriginal.ColorFormulaEvidence([c,a with {Map=rootFormula+" "},b]));
        Assert.NotEqual(native,SqlPositionOrderOriginal.ColorFormulaEvidence([c with {Map=""},a,b]));
        Assert.NotEqual(native,SqlPositionOrderOriginal.ColorFormulaEvidence([c,a with {Plan=Math.BitIncrement(1d)},b]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlPositionOrderOriginal.ColorFormulaEvidence([c,a with {Quantity=Math.BitIncrement(1d)},b]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlPositionOrderOriginal.ColorFormulaEvidence([c,a,b with {Map="""{"price":"=1-1"}"""}]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlPositionOrderOriginal.ColorFormulaEvidence([c,a with {Map="""{"qty":"=A1+1"}"""},b]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlPositionOrderOriginal.ColorFormulaEvidence([c,a with {Map="""{"qty":"=2-1","qty":"=3-2"}"""},b]));
        var bad=rows.Select(r=>r.Id==20 ? r with {Formulas="""{"qty":"=R1+1"}"""} : r).ToArray();
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,Owner,before with {Rows=bad},7,Session));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void CompanyColorOrderAlwaysProvesNativeOwnerAndOnlyLocksItsSection(bool family,bool formula)
    {
        var before=Document(false);
        var rows=before.Rows.Select(r=>r.IsSystem ? r :
            r with {Formulas=formula && r.Id==20 ? """{"qty":"=2-1"}""" : "",
                CostColor=r.Id==20 ? RowColorPalette.Colors[0].Hex : "",
                Price=r.Id==21 && family ? 0m : r.Price,
                Amount=r.Id==21 && family ? 0m : r.Amount}).ToArray();
        if (!family)
            rows=rows.Select(r=>r with {IsSub=false,ParentPositionId=null,
                Level=r.IsSystem?0:1,Num=(r.SortKey+1).ToString()}).ToArray();
        before=before with {Rows=rows,PositionsInOrder=rows.Where(r=>!r.IsSystem).ToArray(),
            NativePositionOrders=before.NativePositionOrders!.ToDictionary(p=>p.Key,p=>(p.Value.SystemId,
                family ? p.Value.ParentId : null,p.Value.Order,p.Value.StageSource,p.Value.Outside))};
        var company=Owner with {CompanyId=30L};
        var plan=SqlPositionOrderCommand.PlanColorOrder(Nonce,company,before,7,Session)!.Value;
        var cmd=plan.Command;
        Assert.True(cmd.IsPlainColorOrder && cmd.RequiresColorOrderNativeProof);
        Assert.Equal(formula,cmd.HasColorFormulaProof);
        Assert.Equal(family ? new[]{20,21,10,30} : new[]{20,10,21,30},
            plan.Preview.Rows.Where(r=>!r.IsSystem).Select(r=>r.Id));
        Assert.Same(before.Totals,plan.Preview.Totals);
        var companyField=new SqlWriteTarget(SqlWriteEntity.Contract,company.ContractId,"company_id");
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target==companyField && e.Expected.MatchesNative(30L));
        var scope=cmd.PrepareScope(cmd.Intent);
        Assert.Contains(SqlPlainPositionRead.FieldScope(companyField,SqlWriteLockMode.Shared),scope.Requests);
        Assert.True(scope.ConflictsWith(new SqlWriteScopePlan([SqlPlainPositionRead.FieldScope(companyField,SqlWriteLockMode.Exclusive)])));
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.System,7,SqlWriteScopeRole.Structure),
            SqlWriteLockMode.Exclusive),scope.Requests);
        Assert.All(scope.Requests.Where(r=>r.Mode==SqlWriteLockMode.Exclusive),r=>
            Assert.Equal(new SqlWriteScopeKey(SqlWriteEntity.System,7,SqlWriteScopeRole.Structure),r.Key));
        _=SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        var undo=cmd.CreateInverse(Session,Confirm(cmd),Guid.NewGuid());
        var redo=undo.CreateInverse(Session,Confirm(undo),Guid.NewGuid());
        foreach (var direction in new[]{undo,redo})
        {
            Assert.True(direction.RequiresColorOrderNativeProof);
            Assert.Equal(formula,direction.HasColorFormulaProof);
            Assert.Contains(direction.Intent.Expectations,e=>e.Target==companyField && e.Expected.MatchesNative(30L));
            Assert.All(direction.Intent.Changes,c=>Assert.Equal("order",c.Target.Field));
        }
        Assert.True(cmd.MatchesReadbackScope(SqlPositionOrderOriginal.FromDisplayed(company,before,7)));
        Assert.False(cmd.MatchesReadbackScope(SqlPositionOrderOriginal.FromDisplayed(company with {CompanyId=31L},before,7)));
        Assert.False(cmd.MatchesReadbackScope(SqlPositionOrderOriginal.FromDisplayed(Owner,before,7)));
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,company with {AgreementId=3},before,7,Session));
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,company with {StageOf=8},before,7,Session));
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,company with {AnnexNumber="1"},before,7,Session));
        Assert.Null(SqlPositionOrderCommand.PlanColorOrder(Nonce,company with {CompanyId=-1L},before,7,Session));
    }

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PhysicalStageMaterialsOrderRetainsExactSourceMembershipAndOwnInverse(bool mixed)
    {
        var owner=Owner with { StageOf=91, ParentKind="kp" };
        var seed=Document(false,manual:true);
        var rows=seed.Rows.Select(r=>r.IsSystem ? r : r with { IsSub=false, ParentPositionId=null, Level=1 }).ToArray();
        var before=seed with { Rows=rows, PositionsInOrder=rows.Where(r=>!r.IsSystem).ToArray(),
            NativeSectionSources=new Dictionary<int,long?> { [7]=456,[8]=null },
            NativePositionOrders=seed.NativePositionOrders!.ToDictionary(p=>p.Key,p=>(p.Value.SystemId,
                (int?)null,p.Value.Order,p.Value.SystemId==7 && !(mixed && p.Key==20) ? (long?)(p.Key+1000) : null,p.Value.Outside)) };
        var original=SqlPositionOrderOriginal.FromDisplayed(owner,before,7);
        Assert.True(original.MatchesMaterialsOrder([10,20,21]));
        Assert.False(original.MatchesMaterialsOrder([10,21,20]));
        Assert.False(original.MatchesMaterialsOrder([10,20]));
        Assert.False(SqlPositionTransferOriginal.SupportsOwner(owner)); // stage cannot transfer between sections
        foreach (var foreign in new[] { owner with {StageOf=owner.ContractId},owner with {ParentKind="dop"},
            owner with {ParentBaseId=999},owner with {AgreementId=3},owner with {Locked=true} })
            Assert.False(SqlPositionOrderOriginal.SupportsMaterialsOrderOwner(foreign));
        var native=before.NativePositionOrders!;
        foreach(var badSource in new long?[]{1010,0,-1})
        {
            var changed=native.ToDictionary(p=>p.Key,p=>p.Value);
            changed[20]=(7,null,22,badSource,false);
            var modified=SqlPositionOrderOriginal.FromDisplayed(owner,before with {NativePositionOrders=changed},7);
            Assert.False(modified.MatchesMaterialsOrder([10,20,21]));
            Assert.False(original.MatchesReadbackScope(modified));
        }
        // Peer can add/remove an otherwise valid allocation on the same
        // physical row. The same visible order is not authority for the old
        // selection or its receipt.
        var relinked=native.ToDictionary(p=>p.Key,p=>p.Value);
        relinked[20]=(7,null,22,mixed ? 1020L : null,false);
        var replacement=SqlPositionOrderOriginal.FromDisplayed(owner,before with {NativePositionOrders=relinked},7);
        Assert.True(replacement.MatchesMaterialsOrder([10,20,21]));
        Assert.False(original.MatchesReadbackScope(replacement));
        var allLocal=native.ToDictionary(p=>p.Key,p=>(p.Value.SystemId,p.Value.ParentId,p.Value.Order,(long?)null,p.Value.Outside));
        Assert.True(SqlPositionOrderOriginal.FromDisplayed(owner,before with {NativePositionOrders=allLocal},7)
            .MatchesMaterialsOrder([10,20,21]));
        var outside=native.ToDictionary(p=>p.Key,p=>p.Value);
        outside[20]=(7,null,22,mixed ? null : 1020L,true);
        Assert.False(SqlPositionOrderOriginal.FromDisplayed(owner,before with {NativePositionOrders=outside},7)
            .MatchesMaterialsOrder([10,20,21]));
        Assert.False(SqlPositionOrderOriginal.FromDisplayed(owner,before with {
            NativeSectionSources=new Dictionary<int,long?>{[7]=null,[8]=null}},7).MatchesMaterialsOrder([10,20,21]));

        var order=MaterialsSectionOrder.Plan([10,20,21],[20,21],null)!;
        Assert.Equal(new long[]{20,21,10},order);
        var plan=SqlPositionOrderCommand.CreateOwnedSchema32(Nonce,original,Guid.NewGuid(),Session,Guid.NewGuid(),order);
        Assert.True(plan.RequiresTerminalJournalProof);
        Assert.All(plan.Intent.Changes,c=>Assert.Equal("order",c.Target.Field));
        Assert.DoesNotContain(plan.Intent.Changes,c=>c.Target.Id==30);
        Assert.Contains(plan.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.System,7,"stage_sys_src") &&
            e.Expected.Equals(SqlWriteValue.From(456L)));
        Assert.Contains(plan.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,20,"stage_src") &&
            e.Expected.Equals(SqlWriteValue.From(mixed ? (long?)null : 1020L)));
        var projected=Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreatePositionOrder(before,7,order));
        var persisted=projected with { NativePositionOrders=native.ToDictionary(p=>p.Key,p=>p.Value.SystemId==7
            ? (p.Value.SystemId,p.Value.ParentId,(int?)Array.IndexOf(order,(long)p.Key),p.Value.StageSource,p.Value.Outside)
            : p.Value) };
        var inverse=plan.CreateInverse(Session,Confirm(plan),Guid.NewGuid());
        var restored=Assert.IsType<EstimateDocument>(inverse.PreviewOrder(persisted,owner));
        Assert.Equal(new[]{10,20,21,30},restored.PositionsInOrder.Select(r=>r.Id));
        Assert.Same(before.Totals,restored.Totals);
        Assert.Same(projected.Rows[^1],restored.Rows[^1]);
        Assert.Equal(plan.Intent.Expectations.Where(e=>e.Target.Field!="order").ToArray(),
            inverse.Intent.Expectations.Where(e=>e.Target.Field!="order").ToArray());
        Assert.True(inverse.RequiresTerminalJournalProof);
        var redo=inverse.CreateInverse(Session,Confirm(inverse),Guid.NewGuid());
        Assert.Equal(new[]{20,21,10,30},Assert.IsType<EstimateDocument>(redo.PreviewOrder(before,owner))
            .PositionsInOrder.Select(r=>r.Id));
        Assert.Throws<InvalidOperationException>(()=>plan.CreateInverse(Guid.NewGuid(),Confirm(plan),Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>plan.CreateInverse(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var stale=persisted.NativePositionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
        stale[20]=(7,null,0,9999,false);
        Assert.Null(inverse.PreviewOrder(persisted with {NativePositionOrders=stale},owner));
        Assert.Null(inverse.PreviewOrder(persisted,owner with {StageOf=92}));
    }

    [Fact]
    public void PhysicalStageMaterialFamiliesMoveWholeDirectBlocksWithExactSourcesAndOwnHistory()
    {
        var owner=Owner with { StageOf=91, ParentKind="kp" };
        var seed=Document(false,manual:true);
        var expanded=seed.Rows.Take(4).Append(seed.Rows[3] with {Id=22,Name="Комплектующее 22"})
            .Concat(seed.Rows.Skip(4)).Select((row,i)=>row with {SortKey=i}).ToArray();
        var positions=expanded.Where(r=>!r.IsSystem).ToArray();
        var before=seed with { Positions=positions.Length,Rows=expanded,PositionsInOrder=positions,
            Totals=seed.Totals with {Positions=positions.Length},
            NativeSectionSources=new Dictionary<int,long?> { [7]=456,[8]=null },
            NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>
            { [10]=(7,null,11,1010,false),[20]=(7,null,22,1020,false),
                [21]=(7,20,33,1021,false),[22]=(7,20,34,null,false),[30]=(8,null,0,null,false) }};
        var original=SqlPositionOrderOriginal.FromDisplayed(owner,before,7);
        Assert.False(original.MatchesMaterialsOrder([10,20,21,22]));
        Assert.True(original.MatchesMaterialsOrder([10,20,21,22],stageMaterialFamilies:true));
        Assert.False(original.MatchesMaterialsOrder([10,20,22,21],stageMaterialFamilies:true));
        Assert.False(original.MatchesMaterialsOrder([10,20,21],stageMaterialFamilies:true));
        var native=before.NativePositionOrders!;
        var bad=native.ToDictionary(p=>p.Key,p=>p.Value);
        bad[22]=(7,20,34,1021,false); // duplicate child source
        Assert.False(SqlPositionOrderOriginal.FromDisplayed(owner,before with {NativePositionOrders=bad},7)
            .MatchesMaterialsOrder([10,20,21,22],stageMaterialFamilies:true));

        var projectedRows=positions.Where(r=>r.SystemId==7).Select((r,i)=>
            new EstimateDragPlan.Position(r.Id,r.SystemId,r.ParentPositionId,i)).ToArray();
        var order=MaterialsSectionOrder.PlanFamilies(projectedRows,[20],null)!;
        Assert.Equal(new long[]{20,21,22,10},order);
        SqlPositionOrderCommand Command(IEnumerable<long> target)=>SqlPositionOrderCommand.CreateOwnedSchema32(Nonce,
            original,Guid.NewGuid(),Session,Guid.NewGuid(),target,stageMaterialFamilies:true);
        Assert.Throws<SqlWriteDependencyException>(()=>Command([20,22,21,10]));
        Assert.Throws<ArgumentException>(()=>Command([20,21,10,22]));
        var cmd=Command(order);
        Assert.True(cmd.HasStageMaterialFamilyProof && cmd.RequiresTerminalJournalProof);
        Assert.All(cmd.Intent.Changes,c=>Assert.Equal("order",c.Target.Field));
        Assert.DoesNotContain(cmd.Intent.Changes,c=>c.Target.Id==30);
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="stage_material_family_order" &&
            e.Expected.Equals(SqlWriteValue.From(true)));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,21,"parent_id") &&
            e.Expected.Equals(SqlWriteValue.From(20L)));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,22,"stage_src") &&
            e.Expected.Equals(SqlWriteValue.From(null)));
        var projected=Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreatePositionOrder(before,7,order));
        var persisted=projected with { NativePositionOrders=native.ToDictionary(p=>p.Key,p=>p.Value.SystemId==7
            ? (p.Value.SystemId,p.Value.ParentId,(int?)Array.IndexOf(order,(long)p.Key),p.Value.StageSource,p.Value.Outside)
            : p.Value) };
        var undo=cmd.CreateInverse(Session,Confirm(cmd),Guid.NewGuid());
        var restored=Assert.IsType<EstimateDocument>(undo.PreviewOrder(persisted,owner));
        Assert.Equal(new[]{10,20,21,22,30},restored.PositionsInOrder.Select(r=>r.Id));
        Assert.Same(before.Totals,restored.Totals);
        Assert.True(undo.HasStageMaterialFamilyProof);
        var redo=undo.CreateInverse(Session,Confirm(undo),Guid.NewGuid());
        Assert.True(redo.HasStageMaterialFamilyProof);
        Assert.Equal(new[]{20,21,22,10,30},Assert.IsType<EstimateDocument>(redo.PreviewOrder(before,owner))
            .PositionsInOrder.Select(r=>r.Id));
        var drift=persisted.NativePositionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
        drift[22]=(7,20,2,1022,false);
        Assert.Null(undo.PreviewOrder(persisted with {NativePositionOrders=drift},owner));
        Assert.Null(undo.PreviewOrder(persisted,owner with {StageOf=92}));
        Assert.Contains("src.parent_id=root.stage_src",SqlPositionOrderOriginal.StageMaterialFamilyFilterSql);
        Assert.Contains(SqlPlainPositionRead.MaterialPlanMarkupProcurementAbsent,SqlPositionOrderOriginal.StageMaterialFamilyFilterSql);
    }

    [Fact]
    public void MixedStageOrderAllocationProofDoesNotConflateNativeNullParentOrQuantity()
    {
        static string Digest(long? localParent, long? source, double qty, long? sourceParent, double? sourceQty)
        {
            // Same native allocation row shape as AppendAllocationsRead:
            // a real SQL NULL source (not a synthetic zero) is independent.
            using var table=new DataTable();
            foreach(var name in new[]{"contract_id","id","system_id","parent_id","stage_src"})
                table.Columns.Add(name,typeof(long));
            table.Columns.Add("qty",typeof(double));
            table.Columns.Add("out_of_kp",typeof(bool));
            table.Columns.Add("source_system",typeof(long));
            table.Columns.Add("source_parent",typeof(long));
            table.Columns.Add("source_qty",typeof(double));
            table.Columns.Add("source_outside",typeof(bool));
            table.Rows.Add(44L,20L,7L,localParent,source,qty,false,source.HasValue ? 456L : null,
                sourceParent,sourceQty,source.HasValue ? false : null);
            using var reader=table.CreateDataReader();
            return SqlStageCreationCommand.ReadRestDigestResults(reader,default);
        }
        var independent=Digest(null,null,3,null,null);
        Assert.NotEqual(independent,Digest(null,0,3,null,null));
        Assert.NotEqual(independent,Digest(null,1020,3,null,9));
        Assert.NotEqual(independent,Digest(null,null,Math.BitIncrement(3d),null,null));
        var linked=Digest(null,1020,3,null,9);
        Assert.NotEqual(linked,Digest(null,1020,3,2000,9));
        Assert.NotEqual(linked,Digest(10,1020,3,null,9));
        Assert.NotEqual(linked,Digest(null,1020,3,null,Math.BitIncrement(9d)));
    }

    private sealed class CountedRows(IReadOnlyList<EstimateRow> rows) : IReadOnlyList<EstimateRow>
    {
        internal int Walks { get; private set; }
        public int Count => rows.Count;
        public EstimateRow this[int index] => rows[index];
        public IEnumerator<EstimateRow> GetEnumerator() { Walks++; return rows.GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void FlatDragUsesOneProjectedWalkAndOneNativeDisplayedTreeFor2500Rows()
    {
        const int n=2500;
        var seed=Document(false,manual:true);
        var roots=Enumerable.Range(1,n).Select(i=>seed.Rows[1] with {Id=i,SortKey=i}).ToArray();
        var rows=new[]{seed.Rows[0]}.Concat(roots).Append(seed.Rows[^2] with {SortKey=n+1})
            .Append(seed.Rows[^1] with {Id=n+1,SortKey=n+2}).ToArray();
        var all=rows.Where(r=>!r.IsSystem).ToArray();
        var original=seed with {Positions=n+1,Rows=rows,PositionsInOrder=all,Totals=seed.Totals with {Positions=n+1},
            NativePositionOrders=all.ToDictionary(r=>r.Id,r=>(r.SystemId,r.ParentPositionId,(int?)r.SortKey,(long?)null,(bool?)false))};
        var next=EstimateMovePreview.TryPlanPositionPlacement(original,[1],7,n)!.Preview;
        var sourceRows=new CountedRows(original.Rows); var projectedRows=new CountedRows(next.Rows);
        SqlPositionOrderCommand Prepare(EstimateDocument basis,EstimateDocument result)=>
            SqlPositionOrderCommand.FromDisplayedPlacement(Nonce,Owner,basis,result,7,Session);
        var command=Prepare(original with {Rows=sourceRows},next with {Rows=projectedRows});
        Assert.Equal(3,sourceRows.Walks); // section header, native/displayed proof, all unaffected members
        Assert.Equal(1,projectedRows.Walks); // requested order and unaffected members together
        Assert.Equal(n,command.Intent.Changes.Count);
        Assert.Equal(n-1,command.Intent.Changes.Single(c=>c.Target.Id==1).Desired.Value);
        Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Id==n+1);
        Assert.Same(original.Totals,next.Totals);
        var peers=next.Rows.ToArray(); peers[^1]=peers[^1] with {SystemId=99}; // same ID, changed ownership
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(original,next with {Rows=peers}));
        var missing=original.Rows.Where(r=>r.IsSystem || r.Id!=17).ToArray();
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(original with {Rows=missing},next));
        var parented=next.Rows.ToArray(); parented[1]=parented[1] with {ParentPositionId=8,IsSub=true};
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(original,next with {Rows=parented}));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }
}
