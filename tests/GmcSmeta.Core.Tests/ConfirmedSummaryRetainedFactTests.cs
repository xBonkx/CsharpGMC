using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ConfirmedSummaryRetainedFactTests
{
    private static CostSummaryRow Read(long id,long procurement,long? supplier,string name,double? fact,
        double plan=5d,double qty=2d,bool supplierKnown=true) =>
        SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(id,2,"QA","m",qty,10d,
            plan,3d,4d,fact,name,"","",true,procurement,supplierKnown,supplier))
            .CaptureNativeComponents(NativeSummaryComponents.Empty);

    [Theory]
    [InlineData(null,0d)]
    [InlineData(0d,null)]
    [InlineData(2.67500049d,2.67500048d)]
    public void OwnSupplierChangePreservesExactRetainedFactAndOtherNativeOperands(double? fact,double? wrongFact)
    {
        const long id=1,procurement=54;
        var witness=new SqlServerCostSummary.SummarySupplierWitness(procurement,10,"buy","A",2,9,"QA","m","kp",null)
            {NativeInvoiceFact=fact};
        var chosen=witness with {SupplierId=20}; // same display name, different native directory ID
        var cleared=witness with {SupplierId=null,SupplierName=null};
        var original=Read(id,procurement,10,"A",fact);
        var assigned=Read(id,procurement,20,"A",fact);
        var removed=Read(id,procurement,null,"",fact);
        Assert.True(witness.MatchesPublishedRow(original));
        Assert.True(chosen.MatchesPublishedRow(assigned));
        Assert.True(cleared.MatchesPublishedRow(removed));
        Assert.False(chosen.MatchesPublishedRow(original));
        Assert.False(chosen.MatchesPublishedRow(Read(id,procurement,20,"A",wrongFact)));
        Assert.False(chosen.MatchesPublishedRow(Read(id,procurement+1,20,"A",fact)));
        Assert.False(chosen.MatchesPublishedRow(Read(id,procurement,20,"A",fact,supplierKnown:false)));
        Assert.False(chosen.MatchesPublishedRow(assigned with {})); // copied display, no reader-bound proof

        var unrelated=Read(2,55,10,"A",null);
        var baseline=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([original,unrelated],default),[],[],0m);
        var fields=new Dictionary<long,SqlPositionFeedFields>{{id,SqlPositionFeedFields.Supplier}};
        var changed=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[assigned],out _));
        Assert.Same(assigned,changed.Rows[0]);
        Assert.Same(unrelated,changed.Rows[1]);
        var restored=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(changed,fields,[original],out _));
        Assert.Same(original,restored.Rows[0]);
        Assert.Same(unrelated,restored.Rows[1]);
        Assert.NotNull(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[removed],out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[Read(id,procurement,20,"A",wrongFact)],out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[Read(id,procurement,20,"A",fact,plan:Math.BitIncrement(5d))],out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[Read(id,procurement,20,"A",fact,qty:Math.BitIncrement(2d))],out _));
    }

    [Fact]
    public void ActiveSupplierReadbackUsesSamePublishedRowProofBeforeAndAfterWithoutNewSummaryReader()
    {
        var app=AppResourceSource.AppDirectory();
        var src=File.ReadAllText(Path.Combine(app,"EstimateView.ScopedSummaryAckReadback.cs"));
        var proof=src.Split("private static AddressedCostReadback? PrepareConfirmedSummarySupplierRead(")[1]
            .Split("private static bool AppendExactRegroupedSummaryWork(")[0];
        Assert.Contains("!SummaryProcurementRowMatches(row,witness)",proof);
        Assert.Contains("!SummaryProcurementRowMatches(r,w)",proof);
        Assert.Contains("!before.SameOwnership(after)",proof);
        Assert.Contains("SqlPositionFeedFields.Supplier",proof);
        Assert.Contains("SummarySupplierWorkTargets(projected,suppliers",proof);
        Assert.DoesNotContain("witness.NativeInvoiceFact is not null",proof);
        Assert.DoesNotContain("SqlServerCostSummary.Summary(",proof);
        Assert.Contains("witness.MatchesPublishedRow(row)",src);
    }
}