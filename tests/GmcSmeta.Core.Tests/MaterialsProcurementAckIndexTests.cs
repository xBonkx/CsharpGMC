using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsProcurementAckIndexTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepeatedProcurementAckVisitsOnlyIndexedCandidatesAndRetainsDuplicateEvidence(bool duplicate)
    {
        var rows=Enumerable.Range(1,2501).Select(i=>new CostMaterialsPosition(
            i,10,null,"Material","ea",2m,7m,4m,6m,"A","","",false)).ToArray();
        if(duplicate)rows[^1]=rows[^1] with {Id=1200};
        var opening=new CostMaterialsData([(10L,"System",false,null)],rows,0m,null,false);
        var selected=new HashSet<long>{1200};
        // An external array has no identity index yet; the exact reader must
        // continue its conservative full enumeration (including duplicates).
        Assert.Equal(rows.Length,CostRowPreview.IndexedCandidatesOrAll(
            opening.Positions,selected,MaterialsProjection.PreviewRowId).Count());
        var first=MaterialsProjection.PreviewRows(opening,new HashSet<long>{11},row=>row with {Fact=8m});
        Assert.True(CostRowPreview.HasMatchingIndex(first.Positions,MaterialsProjection.PreviewRowId));
        var candidates=CostRowPreview.IndexedCandidatesOrAll(first.Positions,selected,MaterialsProjection.PreviewRowId).ToArray();
        Assert.Equal(duplicate?2:1,candidates.Length);
        Assert.Same(first.Positions[1199],candidates[0]);
        if(duplicate)Assert.Same(first.Positions[^1],candidates[1]);
        Assert.Empty(CostRowPreview.IndexedCandidatesOrAll(first.Positions,new HashSet<long>{99999},MaterialsProjection.PreviewRowId));
        if(duplicate)return; // ACK rejects duplicate targets before publishing.
        var second=MaterialsProjection.PreviewRows(first,selected,row=>row with {Supplier="B"});
        Assert.Same(first.Positions[10],second.Positions[10]);
        Assert.Equal((2m,7m,(decimal?)4m,(decimal?)6m,"B"),
            (second.Positions[1199].Qty,second.Positions[1199].Price,second.Positions[1199].Plan,
                second.Positions[1199].Fact,second.Positions[1199].Supplier));
        Assert.Same(second.Positions[1200],Assert.Single(CostRowPreview.IndexedCandidatesOrAll(
            second.Positions,new HashSet<long>{1201},MaterialsProjection.PreviewRowId)));
    }

    [Fact]
    public void ProcurementAckUsesCanonicalIndexSelectorAndStillRejectsAmbiguousOrMissingTargets()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App")))root=root.Parent;
        Assert.NotNull(root);
        var code=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App","EstimateView.ScopedMaterialsAckReadback.cs"));
        Assert.Contains("CostRowPreview.IndexedCandidatesOrAll(old.Data.Positions,ids,MaterialsProjection.PreviewRowId)",code);
        Assert.Contains("if(ids.Contains(row.Id) && !priorRows.TryAdd(row.Id,row))return null;",code);
        Assert.Contains("if(priorRows.Count!=ids.Count)return null;",code);
        Assert.Contains("row.ConfirmProcurementReadback(prior,current,sale,plan)",code);
    }
}
