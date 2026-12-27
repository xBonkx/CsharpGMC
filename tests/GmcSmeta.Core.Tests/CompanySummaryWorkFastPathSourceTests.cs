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
        Assert.Contains("SummarySupplierSelectionDocument ? post.NativeProcurementId is null",proof);
        Assert.Contains("CurrentCompanyWorkRoot(row,field) is {} before",proof);
        Assert.Contains("post.NativeProcurementId==before.NativeProcurementId",proof);
        Assert.Contains("post.Supplier==before.Supplier",proof);
        var aggregate=Read("EstimateView.CostSummary.Aggregates.cs");
        var label=aggregate.Split("private SummarySingleWorkDisplay? PrepareSingleSummaryWorkDisplay(")[1].Split("private void UpdateSummaryCombinedPrice(")[0];
        Assert.Contains("SummaryWorkDisplayOwnerCurrent(row,ScopedSummaryNumericField(edit.Field)!,post)",label);
        Assert.Contains("FullSummaryMoneyLabel(row,post,marks,raw)",label);
        var paint=aggregate.Split("private bool PaintOrdinaryWorkOnEnter(")[1].Split("internal static CostSummaryData? OverlaySummaryDraftRows(")[0];
        Assert.Contains("SummaryWorkDisplayOwnerCurrent(row,last.Field,post)",paint);
        Assert.Contains("AdvanceFixedSummaryWork(",paint);
        Assert.Contains("PublishCrossSummaryMoney(",paint);
    }
}
