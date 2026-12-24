namespace GmcSmeta.Core.Tests;

public sealed class FinancialRootPassiveNavigationTests
{
    [Fact]
    public void ReservedParentCanSelectOnlyItsExactWarmPassiveSibling()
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
        Assert.Contains("_financialRootPassive is null && _visibleEstimateMode==mode",roots);
        Assert.Contains("(_financialRootPassive is null || !ReferenceEquals(_financialRootPassive.Burst,burst))",burst);
    }

    [Fact]
    public void CoveredDestinationCannotShowCachedMoneyOrAuthorizeAnEditorBeforeVerifiedReadback()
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
}
