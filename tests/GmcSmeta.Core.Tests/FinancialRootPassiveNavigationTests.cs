namespace GmcSmeta.Core.Tests;

public sealed class FinancialRootPassiveNavigationTests
{
    [Fact]
    public void ReservedParentCanSelectOnlyItsExactWarmSibling()
    {
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var nav=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var queue=AppResourceSource.ReadSource("EstimateView.CompanyQuantityQueue.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        Assert.Contains("FinancialRootOriginRows=financialRoot && mode==\"estimate\" ? source : null",queue);
        Assert.Contains("ReferenceEquals(burst.FinancialRootOriginRows,EstimateGrid.ItemsSource)",roots);
        Assert.Contains("burst.FinancialRootOriginVisit==_scopedEstimateVisit",roots);
        Assert.Contains("SqlFinancialGraphCommand.SameFinancialRootOperands(a,b)",roots);
        Assert.Contains("SameFinancialRootNativeParent(basis,id)",roots);
        Assert.Contains("AcceptedCostVisits",roots);
        Assert.Contains("state.Visits.Begin(_visibleEstimateMode,mode,state.Owner)",roots);
        Assert.Contains("!CanNavigateFinancialRootPassive(PassiveFinancialMode(target))",nav);
        Assert.Contains("RetainingAcceptedCellTab = accepted is not null || passive",nav);
        Assert.Contains("!FinancialRootWriterBasisCurrent(burst)",roots);
        Assert.Contains("(_financialRootPassive is null || CrossFinancialRootTargetAvailable(basis,id,field) ||",roots);
        Assert.Contains("mode==\"estimate\" && ReturnedFinancialRootTargetAvailable(basis,id,field))",roots);
        Assert.Contains("Active:true,Sealed:true,ReturnedParent:{ } image,Prefix:{} first",roots);
        Assert.Contains("CrossFinancialReservationPrefix(cross.Burst,first,cross.Target.Mode)",roots);
        Assert.Contains("ReferenceEquals(tab,cross.Burst.FinancialRootBasis) && cross.Burst.CompanyRows?.Contains(id)==false",roots);
        Assert.Contains("field is (\"qty\" or \"price\" or \"purchase_price\")",roots);
        Assert.Contains("ticket.Previous is null && source.FinancialRoots is {} series",roots);
        Assert.Contains("series.ReservationScope(source.Original,ticket) is {} scope",roots);
        Assert.Contains("series.ReservationScope(source.Original,previous) is {} prior && !prior.ConflictsWith(scope)",roots);
        Assert.Contains("(_financialRootPassive is null || !ReferenceEquals(_financialRootPassive.Burst,burst) ||",burst);
    }

    [Fact]
    public void CoveredDestinationCannotShowCachedMoneyOrAuthorizeAnEditorWithoutExactProjection()
    {
        var nav=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        Assert.Contains("Name=\"FinancialRootPassiveCover\",Background=Brushes.White,IsHitTestVisible=true",nav);
        Assert.Contains("panel.SetCurrentValue(IsEnabledProperty,false)",nav);
        Assert.Contains("if(PassiveFinancialCovered(mode))return",nav);
        Assert.Contains("!PassiveFinancialCovered(\"materials\")",nav);
        Assert.Contains("!PassiveFinancialCovered(\"summary\")",nav);
        Assert.Contains("_scopedCellReadbacks.Count!=0 || _saveAwaitingReadback",nav);
        Assert.Contains("var mode=_visibleEstimateMode;",nav);
        Assert.Contains("if(mode==\"materials\")await LoadMaterialsAsync(force:true)",nav);
        Assert.Contains("else if(mode==\"totals\")await LoadCostTotalsAsync()",nav);
        Assert.Contains("_visibleEstimateMode==mode && _publishedEstimateRevision==_serverRevision",nav);
        Assert.Contains("if(!ReferenceEquals(passive,_financialRootPassive))return",nav);
        Assert.Contains("bool parent=ParentCurrent(),target=TargetCurrent()",nav);
        Assert.Contains("else await LoadCostSummaryAsync(force:true)",nav);
        Assert.Contains("if(parent && target)ClearFinancialRootPassive()",nav);
    }

    [Fact]
    public void OneDistinctTargetCanReserveOnlyFromExactSourceSeriesAndCanonicalJointPaint()
    {
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var nav=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var queue=AppResourceSource.ReadSource("EstimateView.CompanyQuantityQueue.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        Assert.Contains("cross.Burst.FinancialReservations is not [var prior]",roots);
        Assert.Contains("!prior.Before.Sale.Formulas.Equals(prior.After.Sale.Formulas)",roots);
        Assert.Contains("series.OwnsCommand(command,basis.Original,prior.Position,prior.Field,prior)",roots);
        Assert.Contains("PaintAttempted:false,ColorNavigation:null,Target.Basis:{} targetBasis",roots);
        Assert.Contains("PrepareCrossFinancialRootPaint(cross.Burst,targetBasis,cross.Target.Mode)",roots);
        Assert.Contains("!paint.Current())return",roots);
        Assert.Contains("cross.Active=true",roots);
        Assert.Contains("FinancialReservations:{Count:>0} tickets,CompanyRows:{} roots",roots);
        Assert.Contains("CrossFinancialReservationPrefix(burst,tickets[0],_visibleEstimateMode) && !roots.Contains(id)",roots);
        Assert.Contains("SameFinancialRootNativeParent(tab,id,IsFinancialPlanningField(field))",roots);
        Assert.Contains("SqlFinancialGraphCommand.SameFinancialRootOperands(a,b)",roots);
        Assert.Contains("SqlFormulaKeyEvidence.Read(a.Sale.Formulas,\"qty\").Value is null",roots);
        var cross=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseCostTabs.cs");
        Assert.Contains("!ReferenceEquals(tickets[0],first) || burst.CompanyRows is not {} ids",cross);
        Assert.Contains("ids.Count!=tickets.Count || burst.LastFinancialReservation is not {} latest || latest.Count!=tickets.Count",cross);
        Assert.Contains("tickets.All(t=>ids.Contains(t.Position) && ReferenceEquals(latest.GetValueOrDefault(t.Position),t)",cross);
        Assert.Contains("t.Previous is null && series.OwnsReservation(parent.Original,t,null)",cross);
        Assert.Contains("accepted.Id!=ticket.Position || accepted.Field!=ticket.Field",cross);
        Assert.Contains("!series.OwnsReceipt(graph,accepted.Completion.Result.ScopedResult!.Receipt!,source.Session)",cross);
        Assert.Contains("cross.TargetWriterOwner=Owner",queue);
        // The normal native reservation is unchanged; only the sealed pending
        // label projection may be rebound after the actual first SQL receipt.
        Assert.Contains("var series=commandBasis!.FinancialRoots!;",queue);
        Assert.Contains("var nativeReservation=financialReservation!;",queue);
        Assert.Contains("if(nativeReservation.PendingLabel is not null)",queue);
        Assert.Contains("nativeReservation=bound;",queue);
        Assert.Contains("series.Prepare(original!,nativeReservation,Guid.NewGuid(),session,predecessor,confirmation)",queue);
        // This special local slot cannot lend a cross-tab passive owner.
        Assert.Contains("if(field is not (\"work_cost\" or \"work_sell\") || _visibleEstimateMode!=\"summary\" || _summaryMode!=\"kp\" ||",roots);
        Assert.Contains("_summarySort!=\"kp\" || !ScopedSummaryUnfiltered || _financialRootPassive is not null ||",roots);
        Assert.Contains("!ReferenceEquals(burst,_scopedCellBurst) || !ReferenceEquals(burst.FinancialRootBasis,basis)",roots);
        Assert.Contains("await previous.Completion",queue);
        Assert.Contains("CrossFinancialRootModeCurrent(burst,cross.Target.Mode)",burst);
        Assert.Contains("FenceFailedCrossFinancialRoot(burst,outcome)",burst);
        Assert.Contains("ShowFinancialRootPassiveCover(cross.Target.Panel)",nav);
        Assert.Contains("if(parent && target)ClearFinancialRootPassive()",nav);
    }

    [Fact]
    public void FirstNativeParentProjectionIsSharedWithoutSubstitutingEitherDisplayOwner()
    {
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var queue=AppResourceSource.ReadSource("EstimateView.CompanyQuantityQueue.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        var preview=AppResourceSource.ReadSource("EstimateView.CellMoneyPreview.cs");
        Assert.Contains("FinancialRootParentProof? FinancialParentProof",burst);
        Assert.Contains("burst.FinancialParentProof is not null",roots);
        Assert.Contains("!series.OwnsReservation(basis.Original,ticket,null)",roots);
        Assert.Contains("StartFinancialRootParentProjection(burst,financialReservation!)",queue);
        Assert.Contains("EstimateDeletePreview.RootSaleProjection.Capture(document,CancellationToken.None)?.Append(edit)",roots);
        Assert.Contains("ReferenceEquals(proof.Ticket,ticket)",roots);
        Assert.Contains("ReferenceEquals(proof.Cursor,_scopedCursor)",roots);
        Assert.Contains("proof.Session!=_scopedSession",roots);
        Assert.Contains("FinancialRootBasisCurrent(proof.Basis,\"estimate\")",roots);
        Assert.Contains("return proof.Projection",roots);
        Assert.Contains("TryFinancialRootParentProjection(owner,first) is {} shared",preview);
        Assert.Contains("var initial=await shared.WaitAsync(token)",preview);
        Assert.Contains("if(generation!=_cellMoneyGeneration||!request.IsCurrent)continue",preview);
        Assert.Contains("initial is {Applied:1} && ReferenceEquals(initial.Source,snapshot)",preview);
        Assert.Contains("ExtendRootSales(initial,edits,token)",preview);
        Assert.Contains("if(rootMoney is not null&&RootSaleOwner(snapshot))",preview);
        Assert.Contains("if(HiddenSharedParent())return",preview);
        Assert.Contains("TryFinancialRootParentProjection(passive.Burst,ticket) is null",roots);
        Assert.Contains("passive.Burst.FinancialParentDeferred=true",roots);
        Assert.Contains("if(_cellMoneyPreviewActive && !_cellMoneyUnknown)RequestCellMoneyPreview()",roots);
        Assert.Contains("ResumeHiddenFinancialRootProjection()",AppResourceSource.ReadSource("EstimateView.xaml.cs"));
    }

    [Fact]
    public void OnlyObservedCoveredWarmMoveCanPromoteTheSamePendingFirstRootKickoff()
    {
        // Source fences; real WPF scheduling, held native SQL and own Undo
        // are exercised on a fresh two-branch cross fixture separately.
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var nav=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var queue=AppResourceSource.ReadSource("EstimateView.CompanyQuantityQueue.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        var capture=queue[queue.IndexOf("var precedingPreparation=burst.Preparation;",StringComparison.Ordinal)..
            queue.IndexOf("async Task Prepare(Task prior)",StringComparison.Ordinal)];
        foreach(var fence in new[]{"heldBurst is null && _isKp && financialRoot && !nonMoney && mode==\"estimate\"",
            "field is (\"qty\" or \"price\")", "Previous:null,PendingLabel:null,Label:null,PriceFormulaKey:false",
            "ReferenceEquals(first,ticket)", "precedingPreparation.IsCompletedSuccessfully",
            "ReferenceEquals(burst,_scopedCellBurst) && kickoff.Status==DispatcherOperationStatus.Pending",
            "FinancialRootKickoff=new(ticket,burst.Preparation,kickoff)"}) Assert.Contains(fence,capture);
        Assert.Contains("kickoff=Dispatcher.InvokeAsync(work,DispatcherPriority.Background);",burst);
        Assert.Contains("return kickoff.Task.Unwrap();",burst);
        Assert.Contains("PostCompanyBurstWork(()=>CollectScopedCellReceiptsAsync(burst,queue,afterInput:true))",burst);
        var promote=roots[roots.IndexOf("private void PromotePendingFinancialRootKickoff(",StringComparison.Ordinal)..
            roots.IndexOf("private bool TryStartFinancialRootCrossPaint(",StringComparison.Ordinal)];
        foreach(var fence in new[]{"Active:false,Sealed:false,TargetWriterOwner:null", "!PassiveFinancialCovered(cross.Target.Mode)",
            "!ReferenceEquals(burst,_scopedCellBurst) || burst.Accepted.Count!=0", "!ReferenceEquals(kickoff.Ticket,ticket)",
            "!ReferenceEquals(kickoff.Tail,burst.Preparation)", "!ReferenceEquals(kickoff.Operation.Dispatcher,Dispatcher)",
            "kickoff.Operation.Status!=DispatcherOperationStatus.Pending || kickoff.Operation.Priority!=DispatcherPriority.Background",
            "kickoff.Operation.Priority=DispatcherPriority.Input"}) Assert.Contains(fence,promote);
        foreach(var notAllowed in new[]{"InvokeAsync(","BeginInvoke(","Task.Run(",".Wait(",".Abort(","cross.Active=true","HideFinancialRootPassiveCover("})
            Assert.DoesNotContain(notAllowed,promote);
        var start=roots[roots.IndexOf("private bool TryStartFinancialRootCrossPaint(",StringComparison.Ordinal)..
            roots.IndexOf("private void CrossFinancialRootPaintReady(",StringComparison.Ordinal)];
        Assert.Contains("!cross.Current",start);
        Assert.Contains("!prior.Before.Sale.Formulas.Equals(prior.After.Sale.Formulas))return false",start);
        Assert.Contains("if(observedCrossMove && cross.Burst.Accepted.Count==0)PromotePendingFinancialRootKickoff(cross,prior);",start);
        Assert.Contains("!series.OwnsCommand(command,basis.Original,prior.Position,prior.Field,prior)",start);
        Assert.Contains("!PendingOrConfirmedPrice(first)",start);
        Assert.Contains("TryStartFinancialRootCrossPaint();",queue);
        Assert.Contains("burst.FinancialRootKickoff=null;",queue);
        var apply=nav[nav.IndexOf("private void ApplyEstimateMode(string mode)",StringComparison.Ordinal)..
            nav.IndexOf("// A passive sibling must never pretend",StringComparison.Ordinal)];
        Assert.True(apply.LastIndexOf("passiveFinish?.Invoke();",StringComparison.Ordinal)<
            apply.IndexOf("TryStartFinancialRootCrossPaint(observedCrossMove:true);",StringComparison.Ordinal));
        Assert.Contains("else if(_financialRootPassive?.Sealed!=true)TryStartFinancialRootCrossPaint(observedCrossMove:true);",apply);
    }

    [Fact]
    public void ObservedUnpaintedReturnRetiresOnlyThePassiveDisplayLeaseOfTheExactParent()
    {
        // Source fences only; QuickReturn A/B uses actual native BeginEdit,
        // held SQL and durable inverse on a disposable restore.
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var nav=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var proof=roots[roots.IndexOf("private PassiveFinancialRoot? UnpaintedReturnedFinancialRoot()",StringComparison.Ordinal)..
            roots.IndexOf("private bool TryRetireUnpaintedFinancialRootReturn()",StringComparison.Ordinal)];
        foreach(var fence in new[]{"Active:false,Sealed:false,PaintAttempted:false,Paint:null,Prefix:null",
            "TargetWriterOwner:null,ColorNavigation:null,ReturningParent:null,ReturnedParent:null,ReturnedWriterParent:null",
            "Loading:false,TerminalCost:null", "cross.ReturnedRows.Count!=0", "!cross.Current",
            "cross.Target.Panel.IsVisible", "!ReferenceEquals(_financialRootPassiveCoveredPanel,cross.Target.Panel)",
            "!PassiveFinancialWriterCurrent(burst) || !ScopedCellBurstCurrent(burst)", "burst.SupersededOwnRead is not null",
            "!ReferenceEquals(burst.FinancialRootOriginRows,EstimateGrid.ItemsSource)", "unchecked(origin+2)!=_scopedEstimateVisit",
            "!PhysicalRootMoneyView || !RootSaleOwner(burst.Document)", "!ReferenceEquals(basis,_scopedEstimateFinancial)",
            "burst.FinancialAcceptedParent is not null", "burst.FinancialReservations is not [var ticket]",
            "ticket.Previous is not null", "burst.CompanyRows is not {Count:1}", "burst.FinancialTextReservations is not {Count:0}",
            "!ReferenceEquals(latest.GetValueOrDefault(ticket.Position),ticket)", "!series.OwnsReservation(basis.Original,ticket,null)",
            "!ReferenceEquals(initial,ticket)", "!row.OwnsRootNumberPreview(ticket.Field,Money.FromDouble(desired))",
            "TryFinancialRootParentProjection(burst,ticket) is not {} projection", "burst.Accepted.Count==0",
            "burst.Preparation.IsCompleted || !burst.Pending.Contains((ticket.Position,ticket.Field))",
            "burst.Accepted is not [var first]", "!series.OwnsCommand(command,basis.Original,ticket.Position,ticket.Field,ticket)",
            "!PendingOrConfirmedPrice(first)"}) Assert.Contains(fence,proof);
        var retire=roots[roots.IndexOf("private bool TryRetireUnpaintedFinancialRootReturn()",StringComparison.Ordinal)..
            roots.IndexOf("// The original KP remains the writer basis",StringComparison.Ordinal)];
        var guard=retire.IndexOf("UnpaintedReturnedFinancialRoot() is not {} cross",StringComparison.Ordinal);
        var resume=retire.IndexOf("ResumeHiddenFinancialRootProjection();",StringComparison.Ordinal);
        var recheck=retire.IndexOf("!ReferenceEquals(UnpaintedReturnedFinancialRoot(),cross)",StringComparison.Ordinal);
        var visit=retire.IndexOf("burst.FinancialRootOriginVisit=_scopedEstimateVisit;",StringComparison.Ordinal);
        var clear=retire.IndexOf("ClearFinancialRootPassive();",StringComparison.Ordinal);
        Assert.True(guard>=0&&resume>guard&&recheck>resume&&visit>recheck&&clear>visit);
        foreach(var no in new[]{"_scopedCellBurst=", "_scopedQueue=", "burst.Preparation=", "FinancialParentProof=",
            "cross.Active=true", "Task.Run(", "EnqueueScoped", ".Wait(", "Accept"})
            Assert.DoesNotContain(no,retire);
        var apply=nav[nav.IndexOf("private void ApplyEstimateMode(string mode)",StringComparison.Ordinal)..
            nav.IndexOf("// A passive sibling must never pretend",StringComparison.Ordinal)];
        Assert.Contains("else if(!coverFinancial && TryRetireUnpaintedFinancialRootReturn())",apply);
        Assert.Contains("ResumeHiddenFinancialRootProjection();",apply); // original stale/unsupported fallback remains
        Assert.True(apply.LastIndexOf("passiveFinish?.Invoke();",StringComparison.Ordinal)<
            apply.IndexOf("TryRetireUnpaintedFinancialRootReturn()",StringComparison.Ordinal));
        Assert.Contains("(_financialRootPassive is null || CrossFinancialRootTargetAvailable(basis,id,field) ||",roots);
        Assert.Contains("mode==\"estimate\" && ReturnedFinancialRootTargetAvailable(basis,id,field))",roots);
    }

    [Fact]
    public void WarmProofReuseRequiresTheSameImmutableFirstTicketAndLiveTargetOwner()
    {
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        Assert.Contains("burst.CompanyRows is not {Count:1} ids || !ids.Contains(ticket.Position)",roots);
        Assert.Contains("ReferenceEquals(held.Parent,parent) && ReferenceEquals(held.Ticket,ticket)",roots);
        Assert.Contains("PassiveFinancialTargetCurrent(burst,held.Target)",roots);
        Assert.Contains("ReferenceEquals(current.Rows,target.Rows)",roots);
        Assert.Contains("ReferenceEquals(current.Data,target.Data)",roots);
        Assert.Contains("ExactPassiveFinancialTarget(burst,mode) is not null",roots);
        Assert.Contains("!paint.Current())return",roots);
    }
}
