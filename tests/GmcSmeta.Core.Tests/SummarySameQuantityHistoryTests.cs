using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySameQuantityHistoryTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);

    private static (SqlFinancialGraphOriginal Basis,SqlMaterialMarkupOriginal Qty) Opening(string? formulas="{}",bool retained=false)
    {
        var epoch=Guid.NewGuid();
        var identity=new SqlSectionIdentity(10,19,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void C(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        C(SqlWriteEntity.Object,19,"archived",false);C(SqlWriteEntity.Contract,10,"name","KP");
        C(SqlWriteEntity.Contract,10,"kind","kp");C(SqlWriteEntity.Contract,10,"stage_of",null);
        C(SqlWriteEntity.System,22,"contract_id",10L);C(SqlWriteEntity.System,22,"stage_sys_src",null);
        C(SqlWriteEntity.System,22,"name","system");
        foreach(long id in new[]{3L,4L,5L})
        {
            void Put(string f,object? value)=>C(SqlWriteEntity.Position,id,f,value);
            Put("system_id",22L);Put("parent_id",null);Put("stage_src",null);Put("out_of_kp",false);
            Put("name",id==5?"valve":"panel");Put("unit","m");Put("price",12d);Put("purchase_price",4d);
            Put("qty",8d);Put("formulas",id==5?formulas:"{}");
        }
        // The same native typed root constructor used by the financial series tests.
        using var table=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(double),typeof(string),typeof(string),typeof(string),typeof(double),typeof(string),
            typeof(long),typeof(double),typeof(long)];
        for(int i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
        table.Rows.Add(epoch,22L,19L,"valve","m",DBNull.Value,12d,"KP","system","",4d,
            (object?)formulas??DBNull.Value,505L,DBNull.Value,5L);
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var root=new SqlNoteWriteBaseline(reader,10,5,schema32Fixture:true);
        var operand=new SqlMaterialMarkupOriginal(
            new SqlPurchasePriceOriginal(root,V(12d),V(formulas),SqlPositionNumericField.SalePrice),
            new SqlPurchasePriceOriginal(root,V(4d),V(formulas),SqlPositionNumericField.PurchasePrice),
            505L,V(null)) with {Quantity=V(8d),ProcurementId=retained?505L:null};
        return (new(Guid.NewGuid().ToString("N"),identity,new(10,cells)){EstimateCells=false,
            IndependentCompanyQuantities=retained?new HashSet<long>{3,4}:new HashSet<long>{3,4,5}},operand);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" { \"src\" : \"legacy\" } ")]
    public void OwnRetainedQuantityHistoryBindsActualTwoCellEdgeAndExactNativeMetadata(string? extra)
    {
        var (opening,native)=Opening(retained:true);
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(opening,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,native}})!;
        var raw=new SqlEstimateIdentityOriginal.Row(5,22,null,null,false,V("valve"),V("m"),V(null),V(8d),V(null),V(extra),V("{}"));
        SqlEstimateIdentityOriginal Identity(SqlEstimateIdentityOriginal.Row row,SqlSectionIdentity? owner=null,string? nonce=null)=>
            new(nonce??opening.FixtureNonce,owner??opening.Identity,[row]){EstimateCells=true};
        var identity=Identity(raw);
        var witness=new SqlServerCostSummary.SummarySupplierWitness(505,91,"buy","A",22,19,"valve","m","",null){NativeInvoiceFact=null};
        var display=SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(5,22,"valve","m",8d,12d,4d,
            null,null,null,"A","","",true,505L,true,91L)).CaptureNativeComponents(NativeSummaryComponents.Empty);
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? ticket;
        if(extra is {Length:>0})Assert.True(series.TryProjectSummarySourceQuantity(opening,identity,5,"9",display,witness,out ticket));
        else Assert.True(series.TryProject(opening,5,"qty","9",null,out ticket));
        var session=Guid.NewGuid();var epoch=opening.Identity.ProtocolEpoch;
        SqlWriteReceipt Receipt(SqlFinancialGraphCommand command)=>new(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand command)=>new(SqlWriteExecutionState.ConfirmedApplied,Receipt(command));
        SqlWriteNotification Event(SqlWriteReceipt receipt,long version)=>SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(receipt,epoch),
            receipt.OperationId,receipt.ClientSessionId,epoch,receipt.RequestFingerprint,version);
        var forward=series.Prepare(opening,ticket!,Guid.NewGuid(),session);var written=Receipt(forward);
        var inverse=forward.CreateInverse(session,Confirm(forward),Guid.NewGuid());var receipt=Receipt(inverse);
        Assert.Null(forward.OwnFinancialSummarySameQuantityHistoryValue(written,session));
        Assert.Null(inverse.OwnFinancialSelectedHistoryValue(receipt,session)); // no generic history allowance
        var change=inverse.OwnFinancialSummarySameQuantityHistoryValue(receipt,session);
        Assert.NotNull(change);Assert.Equal(V(9d),change.Before);Assert.Equal(V(8d),change.After);
        Assert.Equal(new[]{P(5,"formulas"),P(5,"qty")},receipt.Changes.Select(c=>c.Target));
        Assert.Equal(V("{}"),receipt.Changes[0].Before);Assert.Equal(receipt.Changes[0].Before,receipt.Changes[0].After);
        var before=new SqlWriteFeedCursor(epoch,10,1,7);var floor=new SqlWriteFeedCursor(epoch,11,1,7);
        var changed=native with {Quantity=V(9d)};
        var parentOpening=opening with {EstimateCells=true};
        var parent=SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(parentOpening,[(forward,written)],
            new Dictionary<long,SqlMaterialMarkupOriginal>{{5,changed}},session,before,new(floor,[Event(written,11)]),floor,()=>true,_=>true)!;
        Assert.NotNull(parent);
        var rawChanged=raw with {Quantity=V(9d)};
        var currentIdentity=Identity(rawChanged); // actual ACK can replace the source identity publication
        Assert.True(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,currentIdentity,rawChanged,raw));
        Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,currentIdentity,rawChanged with {},raw));
        Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,currentIdentity,rawChanged,raw with {Extra=V(extra is null?"":null)}));
        Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,currentIdentity,rawChanged,raw with {Manual=V(0d)}));
        Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,currentIdentity,rawChanged,raw with {Formulas=V(" { } ")}));
        Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,currentIdentity,rawChanged,rawChanged));
        Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,Identity(rawChanged,opening.Identity with {ObjectId=20}),rawChanged,raw));
        Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,Identity(rawChanged,nonce:Guid.NewGuid().ToString("N")),rawChanged,raw));
        var duplicate=new SqlEstimateIdentityOriginal(opening.FixtureNonce,opening.Identity,[rawChanged,rawChanged with {Id=6}]){EstimateCells=true};
        Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,duplicate,rawChanged,raw));
        var manual=rawChanged with {Manual=V(0d)};
        Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,Identity(manual),manual));
        var linked=rawChanged with {StageSource=6,SourceOwner=8};
        Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,Identity(linked),linked));
        if(extra is {Length:>0})
        {
            var equivalent=rawChanged with {Extra=V("{\"src\":\"legacy\"}")};
            Assert.False(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,Identity(equivalent),equivalent));
            var unsealed=series.Prepare(opening,5,"qty","9",Guid.NewGuid(),session);
            var undoUnsealed=unsealed.CreateInverse(session,Confirm(unsealed),Guid.NewGuid());
            Assert.False(undoUnsealed.MatchesSummarySameQuantityHistoryIdentity(Receipt(undoUnsealed),session,currentIdentity,rawChanged));
        }
        // Independent, value-equal parent/tab bases still require EACH actual
        // structural edge, not a cloned terminal or scalar-only witness.
        var tab=parent with {EstimateCells=false,Graph=new(10,parent.Graph.Cells.ToDictionary())};
        var tabSeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(tab,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,changed}})!;
        var parentSeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(parent,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,changed}})!;
        var end=new SqlWriteFeedCursor(epoch,12,1,7);var ev=Event(receipt,12);var page=new SqlWriteFeedPage(end,[ev]);
        int terms=0,ranges=0;
        SqlFinancialGraphOriginal? Verify(SqlFinancialGraphOriginal basis,SqlMaterialMarkupOriginal actual,
            SqlEstimateIdentityOriginal? owner=null,SqlWriteReceipt? evidence=null,Guid? actualSession=null,SqlWriteFeedPage? window=null) =>
            SqlFinancialGraphCommand.AfterOwnSummarySameQuantityHistory(basis,inverse,evidence??receipt,actual,owner??currentIdentity,
                actualSession??session,floor,window??page,end,()=>{terms++;return true;},ids=>{ranges++;return ids.SequenceEqual(new[]{(5L,(long?)505L)});});
        var terminal=Verify(parent,native);Assert.NotNull(terminal);Assert.Equal(1,terms);Assert.Equal(1,ranges);
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChanges(parent.Graph,terminal.Graph,inverse.Intent.Changes));
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChange(parent.Graph,terminal.Graph,inverse.Intent.Changes[1]));
        var retainedParent=parentSeries.AdvanceOwnSummarySameQuantityHistory(parent,terminal,inverse,receipt,native,currentIdentity,session,floor,page,end);
        var terminalTab=tab with {Graph=terminal.Graph};
        SqlFinancialGraphCommand.FinancialRootSeries? Advance(SqlFinancialGraphCommand.FinancialRootSeries mounted,SqlFinancialGraphOriginal target,
            SqlMaterialMarkupOriginal actual,SqlWriteReceipt? evidence=null,Guid? actualSession=null,SqlWriteFeedPage? window=null)=>
            mounted.AdvanceOwnSummarySameQuantityHistory(parent,target,inverse,evidence??receipt,actual,currentIdentity,actualSession??session,floor,window??page,end);
        var retainedTab=Advance(tabSeries,terminalTab,native);Assert.NotNull(retainedParent);Assert.NotNull(retainedTab);
        Assert.True(retainedTab.CanReserve(terminalTab,5,"qty"));Assert.Same(native,retainedTab.Operands[5]);
        Assert.Equal(V(9d),tabSeries.Operands[5].Quantity);Assert.Equal(V(8d),retainedTab.Operands[5].Quantity);
        Assert.Null(Verify(parent,native,evidence:written));Assert.Null(Verify(parent,native,actualSession:Guid.NewGuid()));
        Assert.Null(Verify(parent,native,window:new(end,[ev],silentJournalEntries:true)));
        Assert.Null(Verify(parent,native with {ProcurementId=null}));Assert.Null(Verify(parent,native with {ProcurementId=999L}));
        Assert.Null(Verify(parent,native with {Fact=V(0d)}));Assert.Null(Verify(parent,native with {Quantity=V(9d)}));
        Assert.Null(Verify(parent,native with {WorkCost=V(0d),WorkSell=V(null)}));
        Assert.Null(Verify(parent,native with {WorkPrice=V(0d)}));
        Assert.Null(Advance(tabSeries,terminalTab with {Graph=new(10,terminal.Graph.Cells.ToDictionary())},native));
        Assert.Null(Advance(tabSeries,terminalTab with {Graph=parent.Graph.ProjectCell(inverse.Intent.Changes[1])},native));
        Assert.Null(Advance(tabSeries,terminalTab,native,evidence:written));Assert.Null(Advance(tabSeries,terminalTab,native with {Fact=V(0d)}));
        Assert.Null(Advance(tabSeries,terminalTab,native,actualSession:Guid.NewGuid()));
        Assert.Null(Advance(tabSeries,terminalTab,native,window:new(end,[ev],silentJournalEntries:true)));
        var stale=tab with {Graph=tab.Graph.ProjectCell(new(P(4,"price"),V(12d),V(13d)))};
        var staleSeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(stale,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,changed}})!;
        Assert.Null(Advance(staleSeries,stale with {Graph=terminal.Graph},native));
        var redo=inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid());var redoReceipt=Receipt(redo);
        var redEnd=new SqlWriteFeedCursor(epoch,13,1,7);var redPage=new SqlWriteFeedPage(redEnd,[Event(redoReceipt,13)]);
        Assert.True(redo.MatchesSummarySameQuantityHistoryIdentity(redoReceipt,session,identity,raw,rawChanged));
        var redParent=SqlFinancialGraphCommand.AfterOwnSummarySameQuantityHistory(terminal,redo,redoReceipt,changed,identity,
            session,end,redPage,redEnd,()=>true,_=>true)!;
        Assert.NotNull(redParent);
        var redTab=retainedTab.AdvanceOwnSummarySameQuantityHistory(terminal,terminalTab with {Graph=redParent.Graph},redo,redoReceipt,
            changed,identity,session,end,redPage,redEnd);
        Assert.NotNull(redTab);Assert.Equal(V(9d),redTab.Operands[5].Quantity);
    }

    [Theory]
    [InlineData("",null)]
    [InlineData(" { \"src\" : \"legacy\" } ",500d)]
    public void ConfirmedSameQuantityNativeDecoderKeepsSupplierEvidenceForOppositeOwnHistory(string extra,double? workCost)
    {
        var (opening,native)=Opening(retained:true);
        var cells=opening.Graph.Cells.ToDictionary();
        cells[P(5,"work_cost")]=V(workCost);cells[P(5,"work_sell")]=V(null);
        opening=opening with {Graph=new(10,cells)};
        native=native with {WorkCost=V(workCost),WorkSell=V(null)};
        var changed=native with {Quantity=V(9d)};
        var raw=new SqlEstimateIdentityOriginal.Row(5,22,null,null,false,V("valve"),V("m"),V(null),V(8d),V(null),V(extra),V("{}"));
        SqlEstimateIdentityOriginal Identity(SqlEstimateIdentityOriginal.Row row)=>new(opening.FixtureNonce,opening.Identity,[row]){EstimateCells=true};
        var original=Identity(raw);var afterForwardIdentity=Identity(raw with {Quantity=V(9d)});
        var witness=new SqlServerCostSummary.SummarySupplierWitness(505,91,"buy","A",22,19,"valve","m","",null){NativeInvoiceFact=null};
        var suppliers=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{{5,witness}};
        // The same native Map/Finalize/empty-component route used by the shared
        // PrepareConfirmedSummaryNativeNumbers ACK. The typed operands are
        // supplied by the actual command edge, not copied from rounded display.
        CostSummaryRow Decode(SqlMaterialMarkupOriginal operand)=>SqlServerCostSummary.FinalizeRow(
            SqlServerCostSummary.MapNativeSummaryPosition(5,22,"valve","m",operand.Quantity!.Value,operand.Sale.Price.Value,
                operand.Plan.Price.Value,operand.WorkCost!.Value,operand.WorkSell!.Value,operand.Fact.Value,"A","","",true,
                operand.ProcurementId,true,91L)).CaptureNativeComponents(NativeSummaryComponents.Empty);
        CostSummaryData Data(CostSummaryRow row)=>new([], [row], [], [], 0m){Origin=new CostSummaryOrigin(10,"fixture","fixture","",true)};
        bool Complete(CostSummaryRow row,SqlEstimateIdentityOriginal identity)=>SqlSummarySameNumericSelection.CompleteRetainedMembers(
            identity,Data(row),[5],"valve","m","A",suppliers,sourceOnlyQuantity:extra.Length>0) is [var member]&&ReferenceEquals(row,member);
        var before=Decode(native);var written=Decode(changed);
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(opening,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,native}})!;
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? ticket;
        if(extra.Length>0)Assert.True(series.TryProjectSummarySourceQuantity(opening,original,5,"9",before,witness,out ticket));
        else Assert.True(series.TryProject(opening,5,"qty","9",null,out ticket));
        var session=Guid.NewGuid();
        SqlWriteReceipt Receipt(SqlFinancialGraphCommand command)=>new(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand command)=>new(SqlWriteExecutionState.ConfirmedApplied,Receipt(command));
        var forward=series.Prepare(opening,ticket!,Guid.NewGuid(),session);
        var inverse=forward.CreateInverse(session,Confirm(forward),Guid.NewGuid());var receipt=Receipt(inverse);
        var undo=inverse.OwnFinancialSummarySameQuantityHistoryValue(receipt,session);Assert.NotNull(undo);
        // This was the exact sparse Undo regression: a detached money clone
        // and ConfirmSaleReadback keep correct amounts and sale native bits,
        // but the source-specific cost sidecar belongs to a different object.
        var preview=SqlServerCostSummary.PreparedMoneyRows(Data(written),[5],[new(undo.Target,undo.Before,undo.After)],
            confirmedReadback:(old,next)=>next.ConfirmSaleReadback(old,written.NativeSaleValues!.Value,before.NativeSaleValues!.Value,
                confirmedEmptyComponents:true))[5];
        Assert.Equal(before.Qty,preview.Qty);Assert.Equal(before.MCost,preview.MCost);Assert.Equal(before.MSell,preview.MSell);
        Assert.Equal(before.WCost,preview.WCost);Assert.Equal(before.WSell,preview.WSell);
        Assert.Equal(before.NativeSaleValues,preview.NativeSaleValues);Assert.Null(preview.NativeCostValues);
        Assert.False(witness.MatchesPublishedRow(preview));Assert.False(Complete(preview,original));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(written,preview,SqlPositionFeedFields.Quantity));
        // Re-decoding strictly proved actual native qty/price/plan/work/fact
        // retains the actual supplier and all unaddressed bits on the new row.
        Assert.True(witness.MatchesPublishedRow(written));Assert.True(witness.MatchesPublishedRow(before));
        Assert.Equal(written.NativeCostValues,before.NativeCostValues);Assert.True(Complete(written,afterForwardIdentity));Assert.True(Complete(before,original));
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(written,before,SqlPositionFeedFields.Quantity));
        Assert.True(inverse.MatchesSummarySameQuantityHistoryIdentity(receipt,session,afterForwardIdentity,
            afterForwardIdentity.Rows[5],original.Rows[5]));
        var redo=inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid());var redoReceipt=Receipt(redo);
        var opposite=redo.OwnFinancialSummarySameQuantityHistoryValue(redoReceipt,session);Assert.NotNull(opposite);
        Assert.Equal(undo.After,opposite.Before);Assert.Equal(undo.Before,opposite.After);
        Assert.True(redo.MatchesSummarySameQuantityHistoryIdentity(redoReceipt,session,original,original.Rows[5],afterForwardIdentity.Rows[5]));
        var restored=Decode(changed);
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before,restored,SqlPositionFeedFields.Quantity));
        Assert.True(witness.MatchesPublishedRow(restored));Assert.True(Complete(restored,afterForwardIdentity));
        Assert.Equal(written.NativeCostValues,restored.NativeCostValues);
    }

    [Fact]
    public void SelectedSameQuantityHistoryUsesActualNativeDecoderNotDetachedMoneyClone()
    {
        var source=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseCostReadback.cs");
        Assert.Contains("if(mixed is not null || group is not null || source.SummarySameQuantityHistory)",source);
        Assert.Contains("PrepareConfirmedSummaryNativeNumbers(baseline,nativeBefore,planOperands,",source);
        Assert.Contains("!historySupplier.MatchesPublishedRow(nativeBefore![id]) || !historySupplier.MatchesPublishedRow(money[id])",source);
        Assert.Contains("else money=SqlServerCostSummary.PreparedMoneyRows(old.Data,ids,changes,confirmedReadback:ConfirmSummary);",source);
    }

    [Fact]
    public void FormulaChangingAndVacantHistoryDoNotAcquireSameRetainedQuantityProof()
    {
        foreach(var retained in new[]{true,false})
        {
            var (basis,operand)=Opening(retained?"{\"qty\":\"=2*4\"}":"{}",retained);
            var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,operand}})!;
            var session=Guid.NewGuid();var forward=series.Prepare(basis,5,"qty","9",Guid.NewGuid(),session);
            SqlWriteReceipt Receipt(SqlFinancialGraphCommand c)=>new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
            var inverse=forward.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(forward)),Guid.NewGuid());
            Assert.Null(inverse.OwnFinancialSummarySameQuantityHistoryValue(Receipt(inverse),session));
        }
    }
}
