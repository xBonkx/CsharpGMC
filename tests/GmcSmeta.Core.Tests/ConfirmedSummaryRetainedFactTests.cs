using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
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

    private static SqlProcurementFieldOriginal FactOriginal(long id,long procurement,Guid epoch,double? value)
    {
        var baseline=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property,object raw)=>typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(baseline,raw);
        Set(nameof(baseline.Schema32Fixture),true);Set(nameof(baseline.ProtocolEpoch),epoch);
        Set(nameof(baseline.ContractId),42L);Set(nameof(baseline.ObjectId),9L);Set(nameof(baseline.SystemId),2L);
        Set(nameof(baseline.PositionId),id);Set(nameof(baseline.Field),"note");
        Set(nameof(baseline.Name),SqlWriteValue.From("QA"));Set(nameof(baseline.Unit),SqlWriteValue.From("m"));
        Set(nameof(baseline.CatalogId),SqlWriteValue.From(null));Set(nameof(baseline.Form),SqlWriteValue.From("kp"));
        Set(nameof(baseline.OriginalNote),SqlWriteValue.From(null));
        return new(baseline,procurement,SqlProcurementField.FactCost,SqlWriteValue.From(value),null);
    }

    [Theory]
    [InlineData(null,0d)]
    [InlineData(0d,2.67500049d)]
    [InlineData(2.67500049d,null)]
    [InlineData(2.67500049d,2.67500048d)]
    public void ActualFactReceiptAndInversePatchOnlyOwnedRootUsingExactRawOperands(double? initial,double? desired)
    {
        const long id=1,procurement=54;
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var original=FactOriginal(id,procurement,epoch,initial);
        var witness=new SqlServerCostSummary.SummarySupplierWitness(procurement,10,"buy","A",2,9,"QA","m","kp",null)
            {NativeInvoiceFact=initial};
        var nextWitness=witness with {NativeInvoiceFact=desired};
        var command=SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFact(Guid.NewGuid().ToString("N"),original,Guid.NewGuid(),
            session,desired?.ToString("R",CultureInfo.InvariantCulture)??"");
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var change=Assert.Single(receipt.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Procurement,procurement,"cost_price"),change.Target);
        Assert.True(change.Before.MatchesNative(initial));Assert.True(change.After.MatchesNative(desired));
        var afterFact=original.WithConfirmed(change.After,null);
        Assert.True(witness.MatchesFact(original,epoch,42,id));
        Assert.False(nextWitness.MatchesFact(original,epoch,42,id));
        Assert.True(nextWitness.MatchesFact(afterFact,epoch,42,id));
        Assert.False(nextWitness.MatchesFact(FactOriginal(id,55,epoch,desired),epoch,42,id));
        Assert.False(nextWitness.MatchesFact(afterFact,Guid.NewGuid(),42,id));
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var reverse=Assert.Single(inverse.Intent.Changes);
        Assert.Equal(change.After,reverse.Expected);Assert.Equal(change.Before,reverse.Desired);

        var old=Read(id,procurement,10,"A",initial);
        var next=Read(id,procurement,10,"A",desired);
        Assert.True(witness.MatchesPublishedRow(old));Assert.True(nextWitness.MatchesPublishedRow(next));
        var unrelated=Read(2,55,10,"A",null);
        var baseline=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([old,unrelated],default),[],[],0m);
        var fields=new Dictionary<long,SqlPositionFeedFields>{{id,SqlPositionFeedFields.FactCost}};
        var changed=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[next],out _));
        Assert.Same(next,changed.Rows[0]);Assert.Same(unrelated,changed.Rows[1]);
        var restored=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(changed,fields,[old],out _));
        Assert.Same(old,restored.Rows[0]);Assert.Same(unrelated,restored.Rows[1]);
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[Read(id,procurement,20,"A",desired)],out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[Read(id,procurement,10,"A",desired,plan:Math.BitIncrement(5d))],out _));
    }

    [Fact]
    public void ActualMaterialsFactReceiptUsesSharedSummaryMapperAndRoleRebuildOnPresenceChange()
    {
        var app=AppResourceSource.AppDirectory();
        var src=File.ReadAllText(Path.Combine(app,"EstimateView.ScopedSummaryAckReadback.cs"));
        var proof=src.Split("private static AddressedCostReadback? PrepareConfirmedSummaryFactRead(")[1]
            .Split("private static AddressedCostReadback? PrepareConfirmedSummarySupplierRead(")[0];
        foreach(var fragment in new[]{"IsMaterialInvoiceFact:true","ExactSummaryProcurementReceipt","MatchesFact(before",
            "next.MatchesFact(after","SqlProcurementField.Supplier","SummaryProcurementRowMatches","SqlPositionFeedFields.FactCost",
            "RebuildSummaryProcurementRoles","if(presenceChanged)","CarrySummaryPlanningSales"})
            Assert.Contains(fragment,proof);
        Assert.DoesNotContain("SqlServerCostSummary.Summary(",proof);
        Assert.Contains("PrepareConfirmedSummaryFactRead(conn,tx,nonce,summaryPlanning,planningTerminal,document,page,enabled,summarySupplierNative,ct)",
            File.ReadAllText(Path.Combine(app,"EstimateView.ScopedDiscount.cs")));
        Assert.Contains("summary_scoped_own_fact_sparse",File.ReadAllText(Path.Combine(app,"EstimateView.AddressedPurchaseCostReadback.cs")));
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