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
        Assert.Contains("(_financialRootPassive is null || CrossFinancialRootTargetAvailable(basis,id,field))",roots);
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
        Assert.Contains("if(passive.Target.Mode==\"materials\")await LoadMaterialsAsync(force:true)",nav);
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
        Assert.Contains("PrepareCrossFinancialRootPaint(cross.Burst,cross.Target.Basis,cross.Target.Mode)",roots);
        Assert.Contains("!paint.Current())return",roots);
        Assert.Contains("cross.Active=true",roots);
        Assert.Contains("FinancialReservations:[var first]} && first.Position!=id",roots);
        Assert.Contains("SqlFinancialGraphCommand.SameFinancialRootOperands(a,b)",roots);
        Assert.Contains("SqlFormulaKeyEvidence.Read(a.Sale.Formulas,\"qty\").Value is null",roots);
        Assert.Contains("ReferenceEquals(first,prefix) && first.Position!=second.Position",roots);
        Assert.Contains("cross.TargetWriterOwner=Owner",queue);
        Assert.Contains("commandBasis!.FinancialRoots!.Prepare(original!,financialReservation!",queue);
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
