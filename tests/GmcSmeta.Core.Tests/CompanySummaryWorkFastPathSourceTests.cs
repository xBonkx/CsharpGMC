namespace GmcSmeta.Core.Tests;

public sealed class CompanySummaryWorkFastPathSourceTests
{
    private static string Read(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }

    [Fact]
    public void CompanyWorkUsesPositiveNativeCurrentWitnessInsteadOfVacantPurchaseKey()
    {
        var source=Read("EstimateView.CostSummary.cs");
        var proof=source.Split("private CostSummaryRow? CurrentCompanyWorkRoot(")[1].Split("private bool SummaryWorkDisplayOwnerCurrent(")[0];
        foreach(var guard in new[]{"_summaryMode!=\"kp\"", "_summarySort!=\"kp\"", "!ScopedSummaryUnfiltered", "!OrdinaryEstimateMoneyOwner",
            "_doc.CompanyId is not >0", "_estimate is not {SmrMode:\"sum\"}", "IsWork:false,HasKids:false,IsFact:false",
            "cursor.IsSameCompletedCheckpoint(floor)", "ReferenceEquals(_scopedSummaryOwner,floor)", "ReferenceEquals(_summaryFeedBasis,cursor)",
            "identity.Owner!=financial.Original.Identity", "_scopedStructureIdentity!=identity.Owner", "!SqlNoteWriteBaseline.IsIndependentNumericOwner(identity.Owner)",
            "root is not {Parent:null,StageSource:null,Outside:false}", "identity.HasChildren(id)", "cost.Identity.NumericOwner!=identity.Owner",
            "SqlPlainPositionRead.SameIdentity(cost.Identity,sell.Identity)", "cost.FormulaEvidence.Value is not null", "NativeProcurementId:>0",
            "ProcurementId:>0,SupplierId:>0,SupplierName:{Length:>0},NativeInvoiceFact:null", "supplier.MatchesPublishedRow(native)",
            "raw.MatchesBefore(\"work_cost\",cost.Value)", "raw.MatchesBefore(\"work_sell\",sell.Value)", "graphCost.Equals(cost.Value)", "graphSell.Equals(sell.Value)"})
            Assert.Contains(guard,proof);
        var gate=source.Split("private bool SummaryBurstScalarReady(")[1].Split("private static bool IsDirectCostBurstScalarCommand(")[0];
        Assert.Contains("var companyWork=planning && CurrentCompanyWorkRoot(row,field) is not null;",gate);
        Assert.Contains("!companyWork && (!estimateCells.Numbers.TryGetValue",gate);
        Assert.Contains("IsProcurementAbsent: false",gate);
        Assert.Contains("company.Accepted.Any(a=>a.Id==id)",gate);
        Assert.Contains("CostRowPriceInputReady(burst,source)",gate);
        Assert.Contains("ScopedInputLaneReady(document, \"summary\")",gate);
    }

    [Fact]
    public void ExactCompanyWorkPostimageUsesSameOrdinaryWorkLabelAndAggregatePrefix()
    {
        var source=Read("EstimateView.CostSummary.cs");
        var proof=source.Split("private bool SummaryWorkDisplayOwnerCurrent(")[1].Split("private bool SummaryBurstScalarReady(")[0];
        Assert.Contains("SummarySupplierSelectionDocument ? ScopedSummaryUnfiltered && post.NativeProcurementId is null",proof);
        Assert.Contains("CurrentCompanyWorkRoot(row,field) is {} before",proof);
        Assert.Contains("post.NativeProcurementId==before.NativeProcurementId",proof);
        Assert.Contains("post.Supplier==before.Supplier",proof);
        var aggregate=Read("EstimateView.CostSummary.Aggregates.cs");
        var label=aggregate.Split("private SummarySingleWorkDisplay? PrepareSingleSummaryWorkDisplay(")[1].Split("private void UpdateSummaryCombinedPrice(")[0];
        Assert.Contains("SummaryWorkDisplayOwnerCurrent(row,ScopedSummaryNumericField(edit.Field)!,post)",label);
        Assert.Contains("FullSummaryMoneyLabel(row,post,SummaryMoneyDisplay.ActiveMarkKinds(_summaryMissingOn,marks),raw)",label);
        var paint=aggregate.Split("private bool PaintOrdinaryWorkOnEnter(")[1].Split("internal static CostSummaryData? OverlaySummaryDraftRows(")[0];
        Assert.Contains("SummaryWorkDisplayOwnerCurrent(row,last.Field,post)",paint);
        Assert.Contains("AdvanceFixedSummaryWork(",paint);
        Assert.Contains("PublishCrossSummaryMoney(",paint);
    }

    [Fact]
    public void CompanyWorkSingleSystemRequiresExactStablePublishedMembershipAndKeepsFullNativeAmounts()
    {
        var source=Read("EstimateView.CostSummary.cs");
        var proof=source.Split("private CostSummaryRow? CurrentCompanyWorkRoot(")[1].Split("private bool SummaryWorkDisplayOwnerCurrent(")[0];
        Assert.Contains("!ScopedSummaryUnfiltered && (!SummaryRowMounted(row)",proof);
        Assert.Contains("CurrentCompanyWorkFilteredGroup(row.SystemId)?.Contains(native)!=true",proof);
        Assert.Contains("groupIdentity || groupRate || filteredCompanyWork ? _summaryTransportFilterVersion : null",source);
        Assert.Contains("edit.TransportFilterVersion == _summaryTransportFilterVersion",source);
        var financial=Read("EstimateView.CostSummary.FinancialRoot.cs");
        var membership=financial.Split("private CostSummaryGroupDelta? CurrentCompanyWorkFilteredGroup(")[1].Split("private static bool StableSummaryNumberView(")[0];
        foreach(var guard in new[]{"_doc.CompanyId is not >0", "_summaryMode!=\"kp\"", "_summarySort!=\"kp\"", "_summaryMissingOn",
            "!string.IsNullOrWhiteSpace(SummarySearch.Text)","_summarySelectedSystems.Count!=1","_summarySelectedSystems.Contains(system)",
            "SummaryDisplayOwnerCurrent", "_summaryProjection.IsPending", "_summarySearchProjection.IsPending", "_summaryDeferredRows is not null",
            "ReferenceEquals(baseline.AmountSnapshot.Data,data)","ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot)",
            "SummaryFinancialIndex(baseline,data) is not {Exact:true}","_summaryPublishedKpGroups is not {Count:1}",
            "ReferenceEquals(member.Groups,groups)","member.Shown!=baseline.Shown","ExactFilteredWorkAmounts(baseline,delta)",
            "SummaryOptionsStillCurrent(options)","options.CollapsedSystems.Contains(system)","input.SystemIds is {Count:1}","member.Matches(input)"})
            Assert.Contains(guard,membership);
        var advance=financial.Split("internal static CrossSummarySparse? PrepareCrossSummarySparse(")[1].Split("private static bool ExactFilteredWorkAmounts(")[0];
        foreach(var guard in new[]{"previous.Filtered!=filteredWorkSystem.HasValue","CostSummaryAmounts.TryUpdateSnapshot(previous.AmountSnapshot,next,token)",
            "system!=scope.SystemId", "delta is null", "scope.MountedGroups.Count!=1", "ReferenceEquals(scope.MountedMembership?.Groups,scope.MountedGroups)",
            "ReferenceEquals(mountedDelta,scope.Delta)", "ExactFilteredWorkAmounts(previous,delta)", "delta.TryAdvance(before,after)",
            "missing.TryAdvance(delta,before,after)","filteredWorkSystem.HasValue?delta!.Amounts", "visible.HasValue?mc+wc:a.TotalCost",
            "visible.HasValue?ms+ws:a.PositionSell", "AmountSnapshot=amounts,MCost=mc,MSell=ms,WCost=wc,WSell=ws"})
            Assert.Contains(guard,advance);
        var paint=Read("EstimateView.CostSummary.Aggregates.cs").Split("private bool PaintOrdinaryWorkOnEnter(")[1].Split("internal static CostSummaryData? OverlaySummaryDraftRows(")[0];
        Assert.Contains("CurrentCompanyWorkFilteredGroup(system,options) is null",paint);
        Assert.Contains("prior.FilterVersion!=filterVersion || prior.FilteredSystem!=filteredSystem",paint);
        Assert.Contains("filterVersion==_summaryTransportFilterVersion",paint);
        Assert.Contains("SummaryOptionsStillCurrent(options)",paint);
    }
}
