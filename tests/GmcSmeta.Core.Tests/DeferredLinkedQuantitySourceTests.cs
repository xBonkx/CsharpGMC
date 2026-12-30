namespace GmcSmeta.Core.Tests;

public sealed class DeferredLinkedQuantitySourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }

    [Fact]
    public void CopiedQuantityTailHasExactDisjointNativeAdmissionAndOneExistingWriter()
    {
        var qty=Source("EstimateView.DeferredLinkedQuantity.cs");
        foreach(var guard in new[]{"Running:true,CompanyRows:{Count:1}","origin.Reservation is not {Offer.FixedRootOnly:false}",
            "!ReferenceEquals(parent.LinkedQuantities,series)","!ScopedCellBurstCurrent(burst)","!NeedsIdentityQuantity(row.Id)",
            "!series.HasRestCopy(row.Id)","!series.CanReserve(original,parent.Original,document,parent.Cursor,row.Source)",
            "topology.Incoming(row.Id) is not [var child]", "row.Id==anchorCopy", "child==anchorCopy",
            "t.Source.Id==row.Id||t.Source.Id==child||t.Copy==row.Id||t.Copy==child",
            "origin.Following.Count+1>=MaxDeferredFinancialLiterals", "series.TryLiteral(identity!,basis.Original,document,basis.Cursor,row.Source,input,out var change)",
            "CaptureDeferredPositionPair(row.Id,copy)", "head.Following.Add(tail)",
            "series.Prepare(identity,basis.Original,document,basis.Cursor,source,reservation.Input,Guid.NewGuid(),session)",
            "SqlWriteExecutor.Prepare(writer.Intent,writer)", "deferredQuantityOwner:reservation"})Assert.Contains(guard,qty);
        Assert.DoesNotContain("new ContractCellSaveQueue",qty);
        Assert.DoesNotContain("SqlFinancialGraphCommand.CreateCells",qty);
        Assert.DoesNotContain("ExecutePrepared",qty);
        var navigation=Source("EstimateView.DeferredLinkedNavigation.cs");
        Assert.DoesNotContain("origin.Ordered().All(e=>e.Quantity is null)",navigation);
        Assert.Contains("e.Session==origin.Session&&e.Visit==origin.Visit&&ReferenceEquals(e.Items,origin.Items)",navigation);
        Assert.Contains("(requireTicket?DeferredLinkedAnchorTicketCurrent(origin,burst):burst.Accepted.Count==0)&&",navigation);
        Assert.Contains("burst.Accepted is [var prior]&&prior.Id==head.Offer.PriorRoot&&prior.Field==\"qty\"",navigation);
        Assert.Contains("!prior.Completion.IsCompleted&&prior.ConfirmedReceipt is null",navigation);
        Assert.Contains("series.MatchesForwardCommand(writer,identity,prior.Id)",navigation);
        Assert.Contains("ScopedQueueIntentCurrent(prior.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch)",navigation);
        Assert.Contains("e.PriceToken is {} token&&e.Row.OwnsPendingNumericEdit(e.Field,token)",navigation);
        Assert.Contains("returned_parent_qty_lease_refused_",qty);
        Assert.Contains("returned_parent_qty_anchor_ticket_flags",qty);
        Assert.Contains("nav.Origin.Ordered().Select(t=>t.Change)",navigation);
        Assert.Contains("nav.Origin.Ordered().Select(t=>t.Change)",Source("EstimateView.DeferredLinkedSummary.cs"));
        Assert.Contains("borrowedNavigation is null?returnedNavigation is not null&&!DeferredReturnedParentQuantityCurrent(returnedNavigation):",qty);
        Assert.Contains("_deferredFinancialReadback is not null||_deferredFinancialDrain is not null)return Refuse(\"navigation_or_drain\");",qty);
    }

    [Fact]
    public void BorrowedSummaryQuantityUsesOnlyExactUntouchedPhysicalCostProjectionAndExistingTail()
    {
        var qty=Source("EstimateView.DeferredLinkedQuantity.cs");
        foreach(var guard in new[]{"ReferenceEquals(_deferredLinkedNavigation,nav)&&nav.Mode==mode&&(mode switch",
            "\"summary\"=>DeferredSummaryActiveCurrent(nav)", "\"materials\"=>DeferredMaterialsActiveCurrent(nav)",
            "!DeferredBorrowedQuantityNavigationCurrent(borrowedNavigation,borrowedMode)",
            "(borrowedNavigation is null)!=(borrowedMode is null)",
            "borrowedNavigation is not null&&!ReferenceEquals(borrowedNavigation.Origin,origin)",
            "borrowedNavigation is null&&returnedNavigation is null?origin.Visit!=_scopedEstimateVisit:!DeferredOriginVisitCurrent(origin)",
            "linkedCost:borrowedNavigation is not null", "(borrowedNavigation is null)!=(borrowedPaint is null)",
            "row.BeginNumericPreview(\"qty\",EstimateVisualPolicy.Quantity(value),value,capturePriceEdit:edit=>tail.PriceToken=edit)",
            "!row.OwnsPendingNumericEdit(\"qty\",token)", "borrowedPaint?.Invoke(change)!=true", "RejectDeferredFinancial(tail,ex.Message)"})
            Assert.Contains(guard,qty);
        var summary=Source("EstimateView.DeferredLinkedSummary.cs");
        var from=summary.IndexOf("private CostSummaryRow? DeferredSummaryQuantityRoot",StringComparison.Ordinal);
        var to=summary.IndexOf("private bool TryBeginDeferredSummaryDraft",StringComparison.Ordinal);
        Assert.True(from>=0&&to>from);
        var root=summary[from..to];
        foreach(var guard in new[]{"!DeferredSummaryActiveCurrent(nav)","SummaryGrid is not {IsReadOnly:false}","!SummaryRowMounted(row)",
            "IsTransport:false,IsWork:false,HasKids:false,IsFact:false,SupplierMixed:false", "SupplierGroupKey:null,SupplierRaw.Length:0,MemberIds:[var id]",
            "SummaryKnownDerivedArea(row,\"qty\")", "SummaryCommandPolicy.CanEdit(row.Kind,\"qty\",false,false,1,id,false)",
            "TryDeferredLinkedQuantity(parent,out _,out var basis,out _,out var copy,nav,\"summary\")","CaptureDeferredPositionPair(id,copy)",
            "rawPair.All(p=>cost.Original.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value))",
            "!ReferenceEquals(source.Row,row)||!ReferenceEquals(source.Parent,parent)","NativeProcurementId:null,FactPrice:null,Fact:false,Kids:false,Work:false,Supplier.Length:0",
            "nativeRead.MatchesSaleBefore(\"qty\",before)","nativeRead.MatchesSaleBefore(\"price\",price)",
            "parentRead.MatchesSaleBefore(\"qty\",before)","parentRead.MatchesSaleBefore(\"price\",price)",
            "native.NativeCostValues is not {SupplierKnown:true,SupplierId:null}","costs.MatchesBefore(\"purchase_price\",plan)",
            "costs.MatchesBefore(\"work_cost\",workCost)","costs.MatchesBefore(\"work_sell\",workSell)","costs.MatchesBefore(\"cost_price\",SqlWriteValue.From(null))",
            "native.NativeComponents!=NativeSummaryComponents.Empty||native.ComponentCost!=0m", "native.UCost!=SqlServerCostSummary.EffectiveUnitCost(native.FactPrice,native.Plan)"})
            Assert.Contains(guard,root);
        Assert.Contains("ReferenceEquals(DeferredSummaryQuantityRoot(nav,draft.Row,draft.Parent),draft.Native)",summary);
        Assert.Contains("ReserveDeferredLinkedQuantity(draft.Parent,input,Owner,Accepted,nav,\"summary\",PaintQuantity)",summary);
        Assert.Contains("PrepareDeferredSummaryStep(nav,change) is {} step",summary);
        Assert.Contains("PrepareCrossSummarySparse(f.Image.Projection,next,scope",summary);
        Assert.Contains("PaintDeferredSummaryStep(nav,step)",summary);
        Assert.DoesNotContain("ExecutePrepared",summary);
        Assert.DoesNotContain("new ContractCellSaveQueue",summary);
        var navigation=Source("EstimateView.DeferredLinkedNavigation.cs");
        Assert.Contains("ReserveDeferredLinkedQuantity(draft.Parent,input,Owner,Accepted,nav,\"materials\",PaintChange)",navigation);
        Assert.Contains("ReferenceEquals(nav.Origin,tail)&&nav.SourceVisit==tail.Visit",navigation);
        Assert.Contains("DeferredLinkedNavigationCurrent(tail.Burst)",navigation);
    }

    [Fact]
    public void BorrowedMaterialsQuantityRequiresItsOwnNativePhysicalSingletonAndExactAggregate()
    {
        var nav=Source("EstimateView.DeferredLinkedNavigation.cs");
        var from=nav.IndexOf("private CostMaterialsPosition? DeferredMaterialsQuantityRoot",StringComparison.Ordinal);
        var to=nav.IndexOf("private bool TryBeginDeferredMaterialsDraft",StringComparison.Ordinal);
        Assert.True(from>=0&&to>from);
        var root=nav[from..to];
        foreach(var guard in new[]{"!DeferredMaterialsActiveCurrent(nav)","MaterialsGrid is not {IsReadOnly:false}","GridSelectionScope.IsCurrentRow(grid,row)",
            "nav.Data is not {Locked:false}","!ReferenceEquals(data,_materialsKpPublished)","_materialsKpCounts is not {ExactDeltaSafe:true}",
            "IsGroup:false,IsSub:false,IsWork:false,IsSystemHeader:false,HasChildren:false,HasFact:false",
            "ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:null,Supplier.Length:0",
            "!ReferenceEquals(confirmed,source)","_materialsKpRowIndex.Position(source.Id)",
            "nav.Paints.Any(p=>p.Batch.Before.ContainsKey(source.Id)||p.Batch.After.ContainsKey(source.Id))",
            "TryDeferredLinkedQuantity(parent,out _,out var basis,out var identity,out var copy,nav,\"materials\")",
            "identity.HasChildren(source.Id)","FinancialBasisCurrent(cost,cursor)","cursor.IsSameCompletedCheckpoint(basis.Cursor)",
            "CaptureDeferredPositionPair(source.Id,copy)","rawPair.All(p=>cost.Original.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value))",
            "row.QtyRaw!=source.Qty.ToString", "row.Plan!=source.Plan", "row.UnitCost!=source.UnitCost", "row.PreviewQtyText!=row.QtyText",
            "nativeRead.MatchesSaleBefore(\"qty\",before)","nativeRead.MatchesSaleBefore(\"price\",price)",
            "parentRead.MatchesSaleBefore(\"qty\",before)","parentRead.MatchesSaleBefore(\"price\",price)",
            "source.NativeCostValues is not {SupplierKnown:true,SupplierId:null}","costs.MatchesBefore(\"purchase_price\",plan)",
            "costs.MatchesBefore(\"cost_price\",SqlWriteValue.From(null))","Displayed(plan,source.Plan)",
            "source.UnitCost!=SqlServerCostSummary.EffectiveUnitCost(source.Fact,source.Plan)"})Assert.Contains(guard,root);
        Assert.Contains("ReferenceEquals(DeferredMaterialsQuantityRoot(nav,draft.Row,draft.Parent),draft.Native)",nav);
        Assert.Contains("ReserveDeferredLinkedQuantity(draft.Parent,input,Owner,Accepted,nav,\"materials\",PaintChange)",nav);
        Assert.Contains("DeferredMaterialsPaint(change) is not {} next",nav);
        Assert.Contains("DeferredMaterialsAggregate(nav,nav.Paints.Select(p=>p.Batch).Append(next.Batch))",nav);
        Assert.Contains("PaintDeferredMaterials(nav,next,aggregate)",nav);
        Assert.DoesNotContain("new ContractCellSaveQueue",nav);
        Assert.DoesNotContain("ExecutePrepared",nav);
    }

    [Fact]
    public void ReturnedParentQuantityRequiresTheOnceObservedCurrentVisitAndExactExistingPrefix()
    {
        var qty=Source("EstimateView.DeferredLinkedQuantity.cs");
        foreach(var guard in new[]{"Mode:\"estimate\",Active:false,ReturnFromVisit:{} from,Draft:null,SummaryDraft:null",
            "ReferenceEquals(_deferredLinkedNavigation,nav)||!DeferredLinkedNavigationCurrent(nav.Origin.Burst)",
            "from!=unchecked(nav.SourceVisit+1)||_scopedEstimateVisit!=unchecked(from+1)",
            "_financialRootPassiveCover is not null||_financialRootPassive is not null",
            "nav.Paints.Count!=0||nav.FrozenControls.Count!=0", "EstimateGrid.GetValue(WaitingTextProperty) is not null",
            "HasCellRecovery||_deferredFinancialReadback is not null||_deferredFinancialDrain is not null",
            "nav.SourceVisit!=origin.Visit||!DeferredOriginVisitCurrent(origin)",
            "if(!DeferredLinkedAnchorTicketCurrent(origin,burst))",
            "prior.PricePreview is null", "anchor.PreviewQtyText!=EstimateVisualPolicy.Quantity(Money.FromDouble(amount))",
            "e.Visit==nav.SourceVisit||e.Visit==from||e.Visit==_scopedEstimateVisit",
            "e.Row.OwnsPendingNumericEdit(e.Field,token)",
            "returnedNavigation is not null&&!ReferenceEquals(returnedNavigation.Origin,origin)",
            "returnedNavigation is null?_deferredLinkedNavigation is null:DeferredReturnedParentQuantityCurrent(returnedNavigation,tail)",
            "ReferenceEquals(tail.Items,EstimateGrid.ItemsSource)&&tail.Visit==_scopedEstimateVisit",
            "returned_parent_qty_reserve_exact"})
            Assert.Contains(guard,qty);
        foreach(var guard in new[]{"TryDiscardUntouchedReturnedParentQuantity",
            "HandedOffInput:null,OtherRoute:false,Committing:false,PreserveUntouched:true,GroupFifo:null",
            "box.Text!=edit.InitialInput", "ReferenceEquals(edit.Cursor,_scopedCursor)", "edit.Originals is not [var original]",
            "original.SameOwner(current)", "original.Value.Equals(current.Value)", "original.Formula.Equals(current.Formula)",
            "ReferenceEquals(head,nav.Origin)", "binding.ParentBinding.UpdateSourceTrigger!=System.Windows.Data.UpdateSourceTrigger.Explicit",
            "returned_parent_qty_untouched_cancel_exact"})Assert.Contains(guard,qty);
        Assert.Contains("if(TryDiscardUntouchedReturnedParentQuantity(e,endingBox))return;",Source("EstimateView.Cells.cs"));
        Assert.DoesNotContain("ExecutePrepared",qty);
        Assert.DoesNotContain("new ContractCellSaveQueue",qty);
    }

    [Fact]
    public void CopiedQuantityTailRechecksFreshNativeSeriesAndOwnReceiptBeforeFollowingSlot()
    {
        var qty=Source("EstimateView.DeferredLinkedQuantity.cs");
        foreach(var guard in new[]{"currentIdentity.Owner!=identity.Owner", "!current.Cursor.IsCompletedContinuationOf(opening.Cursor)",
            "raw.All(p=>current.Original.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value))",
            "current.LinkedQuantities is not {} series||!series.HasRestCopy(row.Id)",
            "!series.TryLiteral(currentIdentity,current.Original,document,current.Cursor,row,input,out var checkedChange)||checkedChange!=change",
            "prepared.Adapter is SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true}",
            "series.MatchesForwardCommand(writer,beforeIdentity,Source.Id)", "linked_qty_rest_copy",
            "OwnReceipt((SqlEstimateIdentityCommand)prepared.Adapter,receipt,session,beforeIdentity!)",
            "own.Before.Equals(change.Expected)&&own.After.Equals(change.Desired)",
            "SqlLinkedFinancialGraph.IsExactCellChange(before.Original.Graph,after.Original.Graph,change)"})Assert.Contains(guard,qty);
        var drain=Source("EstimateView.DeferredFinancialCell.cs");
        Assert.Contains("entry.MatchesReceipt(basis!,drain.BeforeIdentity,_scopedUndo[^1].Command,_scopedUndo[^1].Result.Receipt!,entry.Session)",drain);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(entry.Session,_scopedUndo[^1].Command.Intent,_scopedUndo[^1].Result)",drain);
        Assert.Contains("entry.MatchesReadback(basis!,after,_scopedUndo[^1].Command)",drain);
        Assert.Contains("foreach(var unsent in drain.Entries.Skip(i+1))RejectDeferredFinancial",drain);
        var submit=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("!OwnsDeferredQuantityDrain(deferredQuantityOwner)",submit);
        Assert.Contains("!deferredQuantityOwner.MatchesPrepared(qtyBasis,_scopedEstimateIdentity,prepared)",submit);
        Assert.Contains("qtyDrain.Remaining.Any(e=>e.Quantity is not null)",submit);
        Assert.Contains("qtyDrain.Active.MatchesPrepared(qtyBefore,displayedIdentity,qtyPredecessor.Command)",submit);
        Assert.Contains("ReferenceEquals(_scopedUndo[^1].Result.Receipt,qtyPredecessor.Receipt)",submit);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(literalSession,qtyPredecessor.Command.Intent,_scopedUndo[^1].Result)",submit);
        Assert.Contains("if(deferredQuantityNeedsNativeBasis)",submit);
        Assert.Contains("deferred_qty_fresh_native_graph",submit);
    }
}
