using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinarySummaryWorkFifoDeltaTests
{
    private static CostSummaryRow Native(long id,double? workCost,double? workSell,double plan=5d,double qty=2d,double price=10d)
    {
        var row=SqlServerCostSummary.MapNativeSummaryPosition(id,2,"QA","m",qty,price,
            plan,workCost,workSell,null,"","","",true,null);
        var roots=new List<CostSummaryRow>{row};
        SqlServerCostSummary.FinalizePrivateSummaryRows(roots,default,
            new SqlServerCostSummary.SummaryComponentCosts(captureNative:true));
        return roots.Single();
    }

    private static SqlWriteAppliedChange Work(long id,string field,double? before,double? after) =>
        new(new(SqlWriteEntity.Position,id,field),SqlWriteValue.From(before),SqlWriteValue.From(after));

    [Fact]
    public void ThirtyNativeWorkReceiptsAdvanceOneExactIndexedSnapshotAndOwnInverse()
    {
        var raw=Enumerable.Range(1,31).Select(i=>SqlServerCostSummary.MapNativeSummaryPosition(i,2,"QA","m",2d,10d,
            5d,i%2==0?null:3d,i%2==0?4d:null,null,"","","",true,null)).ToList();
        var original=SqlServerCostSummary.FinalizePrivateSummaryRows(raw,default,
            new SqlServerCostSummary.SummaryComponentCosts(captureNative:true),openingBounds:true)!
            .Attach(new([(2L,"system",false)],raw,[],[],0m));
        var opening=CostSummaryAmounts.PrepareSnapshot(original);
        var seed=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryPrepareIndexedSnapshot(opening));
        Assert.NotSame(original,seed.Data);
        Assert.Same(opening.Amounts,seed.Amounts);
        Assert.Same(seed,CostSummaryAmounts.TryPrepareIndexedSnapshot(opening));
        Assert.True(seed.Exact);
        Assert.Same(seed,CostSummaryAmounts.TryPrepareIndexedSnapshot(seed));
        Assert.All(original.Rows.Zip(seed.Data.Rows),pair=>Assert.Same(pair.First,pair.Second));
        Assert.Null(CostSummaryAmounts.TryPrepareIndexedSnapshot(CostSummaryAmounts.PrepareSnapshot(original with {})));

        var changes=Enumerable.Range(1,30).Select(i=>i%2==0
            ? Work(i,"work_cost",null,7d+i) : Work(i,"work_sell",null,8d+i)).ToArray();
        var mask=changes.ToDictionary(c=>c.Target.Id,c=>SqlPositionFeedProjection.GroupFor(c.Target.Field));
        var ids=mask.Keys.ToHashSet();
        var selected=Assert.IsAssignableFrom<IReadOnlyDictionary<long,CostSummaryRow>>(SqlServerCostSummary.SelectUniqueSummaryRows(seed.Data,ids,default));
        Assert.Equal(30,selected.Count);
        Assert.Equal(30,SqlServerCostSummary.SelectUniqueSummaryRows(original,ids,default)!.Count);
        Assert.All(selected,pair=>Assert.Same(original.Rows[(int)pair.Key-1],pair.Value));
        Assert.Null(SqlServerCostSummary.SelectUniqueSummaryRows(seed.Data,new HashSet<long>{1,32},default));
        var duplicate=original with {Rows=SqlServerCostSummary.OwnFinancialRows([..original.Rows,original.Rows[0]],default)};
        Assert.Null(SqlServerCostSummary.SelectUniqueSummaryRows(duplicate,ids,default));
        var observed=changes.Select(c=>c.Target.Field=="work_cost"
            ? Native(c.Target.Id,(double?)c.After.Value,4d)
            : Native(c.Target.Id,3d,(double?)c.After.Value)).ToArray();
        for(int i=0;i<changes.Length;i++)
        {
            Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(original.Rows[i],changes[i],before:true));
            Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(observed[i],changes[i],before:false));
            Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(observed[i] with {},changes[i],before:false));
        }
        var projected=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(seed.Data,mask,observed,out _));
        Assert.Same(original.Rows[30],projected.Rows[30]);
        Assert.Equal(30,CostRowPreview.TryGetChangedIndices(seed.Data.Rows,projected.Rows)!.Count);
        var terminal=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(seed,projected));
        Assert.True(terminal.Exact);
        Assert.Equal(CostSummaryAmounts.Calculate(projected),terminal.Amounts);
        Assert.Equal(opening.Amounts.MaterialCost,terminal.Amounts.MaterialCost);
        Assert.Equal(opening.Amounts.MaterialSell,terminal.Amounts.MaterialSell);
        Assert.True(terminal.Amounts.WorkCost>opening.Amounts.WorkCost);
        Assert.True(terminal.Amounts.WorkSell>opening.Amounts.WorkSell);

        // Only the exact native same roots may restore their old raw NULLs.
        var restored=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(projected,mask,original.Rows.Take(30).ToArray(),out _));
        var inverse=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(terminal,restored));
        Assert.True(inverse.Exact);
        Assert.Equal(opening.Amounts,inverse.Amounts);
        Assert.All(original.Rows.Zip(restored.Rows),pair=>Assert.Same(pair.First,pair.Second));
    }

    [Fact]
    public void SamePhysicalWorkPairUsesOneSelectedRootAndIndependentFieldInverse()
    {
        var a=Native(1,null,4d);var b=Native(2,2d,null);var untouched=Native(3,3d,5d);
        var data=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([a,b,untouched],default),[],[],0m);
        var opening=CostSummaryAmounts.PrepareSnapshot(data);
        var cost=Work(1,"work_cost",null,0d);var sell=Work(1,"work_sell",4d,7d);
        var next=Work(2,"work_sell",null,8d);
        var actualA=Native(1,0d,7d);var actualB=Native(2,2d,8d);
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(a,cost,true));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(a,sell,true));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(actualA,cost,false));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(actualA,sell,false));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(actualB,next,false));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(Native(1,null,7d),cost,false));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(Native(1,0d,4d),sell,false));
        var masks=new Dictionary<long,SqlPositionFeedFields>
        { [1]=SqlPositionFeedFields.WorkCost|SqlPositionFeedFields.WorkSell,[2]=SqlPositionFeedFields.WorkSell };
        var terminal=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data,masks,[actualA,actualB],out _));
        Assert.Equal(2,CostRowPreview.TryGetChangedIndices(data.Rows,terminal.Rows)!.Count);
        Assert.Same(actualA,terminal.Rows[0]);Assert.Same(actualB,terminal.Rows[1]);Assert.Same(untouched,terminal.Rows[2]);
        var amounts=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(opening,terminal));
        Assert.True(amounts.Exact);
        Assert.Equal(CostSummaryAmounts.Calculate(terminal),amounts.Amounts);
        // Own Undo of sell leaves the confirmed sibling field's native ZERO
        // intact (distinct from NULL), plus every other root.
        var inverseSell=Work(1,"work_sell",7d,4d);var actualInverse=Native(1,0d,4d);
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(actualA,inverseSell,true));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(actualInverse,inverseSell,false));
        var sellOnly=new Dictionary<long,SqlPositionFeedFields>{{1,SqlPositionFeedFields.WorkSell}};
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(terminal,sellOnly,[Native(1,null,4d)],out _));
        var undo=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(terminal,sellOnly,[actualInverse],out _));
        Assert.Same(actualInverse,undo.Rows[0]);Assert.Same(actualB,undo.Rows[1]);Assert.Same(untouched,undo.Rows[2]);
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(undo.Rows[0],cost,false));
        Assert.Equal(CostSummaryAmounts.Calculate(undo),CostSummaryAmounts.TryUpdateSnapshot(amounts,undo)!.Amounts);
    }

    [Fact]
    public void OwnWorkReusesInsertionMembershipOnlyWithCurrentTreeArticlesAndSameParentFrame()
    {
        var app=AppResourceSource.ReadSource("EstimateView.ScopedSummaryAckReadback.cs");
        Assert.Contains("ReferenceEquals(_scopedIdentityCursor,floor)",app);
        Assert.Contains("identity.Nonce==nonce && identity.Owner==parent.Original.Identity",app);
        Assert.Contains("_scopedPositionInsertOriginals is {Count:>0} inserts",app);
        Assert.Contains("writes.All(w=>w.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true})",app);
        Assert.Contains("new ScalarStructure(floor,identity,inserts)",app);
        var parent=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        int selected=parent.IndexOf("Source.Readback.Structure:{} retainedWork",StringComparison.Ordinal);
        int confirm=parent.IndexOf("retainedWork.ConfirmInserts(systemCreateOriginal,articles)",selected,StringComparison.Ordinal);
        int read=parent.IndexOf("SqlRootPositionInsertCommand.ReadDisplayedSections",confirm,StringComparison.Ordinal);
        Assert.True(selected>=0 && confirm>selected && read>confirm);
        var owner=parent[selected..confirm];
        Assert.Contains("ReferenceEquals(selectedWork.Parent,parentWork.Financial)",owner);
        Assert.Contains("ReferenceEquals(selectedWork.Source.Readback.Document,document)",owner);
        Assert.Contains("ReferenceEquals(parentWork.Identity,retainedWork.Identity)",owner);
        Assert.Contains("ReferenceEquals(retainedWork.Cursor,selectedWork.Source.Parent.Cursor)",owner);
        Assert.Contains("ReferenceEquals(parentWork.Financial.Cursor,cursor)",owner);
        Assert.Contains("if(positionInserts is null)",parent[confirm..read]);
        Assert.Contains("estimate_scoped_summary_work_insert_originals_reused",parent[confirm..read]);
        var shared=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        var proof=shared.Split("ConfirmInserts(")[1].Split("// Freeze the displayed owner")[0];
        Assert.Contains("tree.Identity == Identity.Owner",proof);
        Assert.Contains("tree.Sections.Count == Inserts.Count",proof);
        Assert.Contains("prior.RequiresProtectedIdentity && prior.Identity == tree.Identity",proof);
        Assert.Contains("prior.ParentSystemId == s.ParentId",proof);
        Assert.Contains("prior.Name == s.Native?.Name && prior.ContractName == tree.Title.Name",proof);
        Assert.Contains("prior.Smr.Equals(money.Value(SqlTotalsArticle.SmrAmount))",proof);
        Assert.Contains("prior.Transport.Equals(money.Value(SqlTotalsArticle.TransportAmount))",proof);
        Assert.Contains("prior.Pnr.Equals(money.Value(SqlTotalsArticle.PnrAmount))",proof);
    }

    [Fact]
    public void OrdinaryWorkHistoryKeepsCurrentGraphAndSelectedNativePublication()
    {
        var cost=new SqlWriteTarget(SqlWriteEntity.Position,1,"work_cost");
        var opposite=new SqlWriteTarget(SqlWriteEntity.Position,1,"work_sell");
        var peer=new SqlWriteTarget(SqlWriteEntity.Position,2,"work_cost");
        var form=new SqlWriteTarget(SqlWriteEntity.Position,1,"formulas");
        var graph=new SqlLinkedFinancialGraph.Snapshot(10,new Dictionary<SqlWriteTarget,SqlWriteValue>
        { [cost]=SqlWriteValue.From(7d),[opposite]=SqlWriteValue.From(12d),[peer]=SqlWriteValue.From(42d),[form]=SqlWriteValue.From("{}") });
        var inverse=new SqlWriteChange(cost,SqlWriteValue.From(7d),SqlWriteValue.From(null));
        var after=graph.ProjectCell(inverse);
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChange(graph,after,inverse));
        Assert.True(after.Cells[cost].MatchesNative(null));
        Assert.True(after.Cells[opposite].MatchesNative(12d));
        Assert.True(after.Cells[peer].MatchesNative(42d));
        Assert.True(after.Cells[form].MatchesNative("{}"));
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChange(graph,
            after.ProjectCell(new(peer,SqlWriteValue.From(42d),SqlWriteValue.From(0d))),inverse));

        var app=AppResourceSource.ReadSource("EstimateView.ScopedSummaryAckReadback.cs");
        var history=app.Split("TryReadOwnOrdinarySummaryWork(")[1].Split("private static AddressedCostReadback? PrepareConfirmedSummaryWorkRead(")[0];
        Assert.Contains("page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true)",history);
        Assert.Contains("OrdinarySalePublication<EstimateRow>.OpeningPublicationFor(document,floor) is not null",history);
        Assert.Contains("ReadSummaryWorkCells(conn,tx,nonce,source.Readback,cursor.ProtocolEpoch,source.Session,token,out var ids,out var independentlyVerified)",history);
        Assert.Contains("cells is null || !ids.SetEquals(roots.Keys)",history);
        Assert.Contains("!independentlyVerified && (!source.Readback.Cells.Numbers.TryGetValue((root.Id,\"purchase_price\"),out var oldCell)",history);
        var workCells=app.Split("private ScopedCells? ReadSummaryWorkCells(")[1].Split("private (ScopedCells Cells,SummaryGroupReceiptProof Proof)? ReadSummaryGroupReceipts(")[0];
        Assert.Contains("HasPlainSummaryWorkParents(basis.Cells,basis.Writes)",workCells);
        Assert.Contains("ReadCellOriginals(conn,tx,nonce,basis,epoch,token,out ids,out _) is {} plain",workCells);
        Assert.Contains("adapter is not SqlPurchasePriceKeyCommand writer",workCells);
        Assert.Contains("!(writer.IsIndependentSummaryWork || writer.IsOwnedSummarySupplierWorkCost)",workCells);
        Assert.Contains("target.Field!=SqlPositionNumericPolicy.Column(writer.Field)",workCells);
        Assert.Contains("writer.FixtureNonce!=nonce || writer.Intent.ProtocolEpoch!=epoch || writer.Intent.ClientSessionId!=session",workCells);
        Assert.Contains("receipt.GeneratedIdentity is not null || !receipt.Changes.SequenceEqual(writer.Intent.Changes.Select(c=>",workCells);
        Assert.Contains("!writer.MatchesSummaryWorkReadback(conn,tx,receipt,token,out var native) || native is null",workCells);
        Assert.Contains("cell.ContractId!=basis.Document.ContractId",workCells);
        Assert.Contains("cell.Identity.ProtocolEpoch!=epoch || !updates.TryAdd((target.Id,target.Field),cell)",workCells);
        Assert.Contains("SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,before.Graph,token)",history);
        Assert.Contains("if(roots.Count==1 && ordered.Count==2)graph=graph.ProjectCells(ordered)",history);
        Assert.Contains("else foreach(var delta in ordered)graph=graph.ProjectCell(delta)",history);
        Assert.Contains("before with {Graph=graph}",history);
        Assert.Contains("!targets.Add(actual.Target)",history);
        Assert.Contains("requireNoProcurement:true",history);
        Assert.DoesNotContain("ReadSparseSqlAsync",history);
        Assert.DoesNotContain("ReadSparseSqlAsync",workCells);
        Assert.Contains("SqlLinkedFinancialGraph.IsExactCellChange(before.Graph,after.Graph",app);
        var parent=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("addressedCost=selected.Summary",parent);
        Assert.Contains("estimate_scoped_summary_work_history_sparse_exact",parent);
        Assert.Contains("estimate_scoped_summary_work_history_sparse_refused",parent);
        Assert.Contains("estimate_scoped_summary_work_series_sparse_exact",parent);
        Assert.Contains("estimate_scoped_summary_work_series_sparse_refused",parent);
    }

    [Fact]
    public void WorkReceiptRejectsRoundEqualWrongBitsNullZeroOtherRoleAndUntouchedPlanDrift()
    {
        var old=Native(1,null,4d);
        var current=Native(1,2.67500049d,4d);
        var receipt=Work(1,"work_cost",null,2.67500049d);
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(old,receipt,true));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(Native(1,0d,4d),receipt,true));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(current,receipt,false));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(Native(1,2.67499951d,4d),receipt,false));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(Native(2,2.67500049d,4d),receipt,false));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(current,Work(1,"purchase_price",null,2.67500049d),false));
        var changedPlan=Native(1,2.67500049d,4d,Math.BitIncrement(5d));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(changedPlan,receipt,false));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(old,changedPlan,SqlPositionFeedFields.WorkCost));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(current with {NativeProcurementId=9},receipt,false));
    }

    [Fact]
    public void SingleWorkReceiptOnlyReplacesItsRootAndChecksRawQuantityAndPrice()
    {
        var old = Native(1, null, 4d);
        var untouched = Native(2, 3d, 5d);
        var data = new CostSummaryData([], SqlServerCostSummary.OwnFinancialRows([old, untouched], default),
            [], [], 0m);
        var mask = new Dictionary<long, SqlPositionFeedFields> { [1] = SqlPositionFeedFields.WorkCost };
        var selected = Native(1, 7d, 4d);
        var delta = Work(1, "work_cost", null, 7d);
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(old, delta, before: true));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(selected, delta, before: false));
        var projected = Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data,
            mask, [selected], out _));
        Assert.Same(selected, projected.Rows[0]);
        Assert.Same(untouched, projected.Rows[1]);
        Assert.Equal(0, Assert.Single(CostRowPreview.TryGetChangedIndices(data.Rows, projected.Rows)!));

        // A rounded-equal quantity/price is not a native equality proof.
        foreach (var drift in new[] {
            Native(1, 7d, 4d, qty: Math.BitIncrement(2d)),
            Native(1, 7d, 4d, price: Math.BitIncrement(10d))
        })
        {
            Assert.Equal(selected.Qty, drift.Qty);
            Assert.Equal(selected.UPrice, drift.UPrice);
            Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(drift, delta, before: false));
            Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data, mask, [drift], out _));
        }
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data, mask, [selected, untouched], out _));
    }

    [Fact]
    public void WorkAcknowledgementUsesOnlyReceiptRootsAndTheirNativeChildren()
    {
        var app = AppResourceSource.AppDirectory();
        var source = AppResourceSource.ReadSource("EstimateView.ScopedSummaryAckReadback.cs");
        var proof = source.Split("private static AddressedCostReadback? PrepareConfirmedSummaryWorkRead(")[1]
            .Split("private static (string,OrdinarySalePublication<CostSummaryRow>)? CarrySummaryPlanningSales(")[0];
        Assert.Contains("page.ProvesCellWrites", proof);
        Assert.Contains("ExactSummaryPlanningOwner(conn,nonce,source,terminal,document)", proof);
        Assert.Contains("var ids=fields.Keys.ToHashSet()", proof);
        Assert.Contains("SqlNoteFeedView.ForFinancialRows(owner.ContractId,ids,procurement)", proof);
        Assert.Contains("ReadFinancialRootRows(conn,tx,view,ids,token", proof);
        Assert.Contains("TryPatchPlanningRows(baseline,fields,observed", proof);
        Assert.DoesNotContain("SqlServerCostSummary.Summary(", proof);
        // Legal/contract terms remain independently revalidated, not confused
        // with a second full positions reader.
        Assert.DoesNotContain("dbo.positions", SqlLinkedFinancialGraph.LiteralTermsSql);
        var core = Path.Combine(Directory.GetParent(app)!.FullName, "GmcSmeta.Core", "Db");
        var reader = File.ReadAllText(Path.Combine(core, "SqlServerCostSummary.Delta.cs"));
        Assert.Contains("ids.Any(id => !view.FinancialRows.Contains(id))", reader);
        Assert.Contains("AND p.id IN ", reader);
        Assert.Contains("AND p.parent_id IN ", reader);
        Assert.Contains("old.UnchangedOutside(current,fields)", reader);
        Assert.Contains("oldCosts.UnchangedOutside(newCosts,fields)", reader);
    }
}
