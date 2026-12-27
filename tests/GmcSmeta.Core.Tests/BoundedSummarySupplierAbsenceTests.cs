using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class BoundedSummarySupplierAbsenceTests
{
    [Fact]
    public void LargeOpeningRetainsBoundedExactAbsencesAndAllMembershipIncludingLateHiddenChildren()
    {
        const int roots=2508;
        var positions=Enumerable.Range(1,roots).Select(i=>
        {
            long id=i;
            var system=SystemFor(id);
            bool existing=id==3;
            return new object?[]{id,system,id==2?null:"Material "+id,"m",2d,10d,5d,3d,4d,false,null,
                null,existing?"Supplier":null,"sum","","",existing?501L:null,existing?17L:null,
                existing?"manual":null,9L,"kp",id%2==0?44L:null,id is 1 or 4?0:1};
        }).ToArray();
        using var reader=ScriptedReader.Of(
            (Enumerable.Range(0,23).Select(i=>"p"+i).ToArray(),positions),
            (Enumerable.Range(0,9).Select(i=>"c"+i).ToArray(),new object?[][]
            {
                // Both hidden/outside and unpriced in-KP rows must exclude
                // their root even though neither contributes to displayed Kids.
                [5L,SystemFor(5),1d,2509L,null,true,null,null,null],
                [2504L,SystemFor(2504),1d,2510L,null,false,null,null,null],
                [2507L,SystemFor(2507),1d,2511L,null,true,null,null,null]
            }));
        var absences=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>();
        var existingWitnesses=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>();
        var budget=new SqlFeedProjectionBudget();
        var rows=new List<CostSummaryRow>();
        while(reader.Read())
        {
            var row=SqlServerCostSummary.MapSummaryPosition(reader,supplierIdOrdinal:17);
            rows.Add(row);
            Assert.True(SqlServerCostSummary.CaptureExistingSupplierWitness(reader,row,existingWitnesses,budget));
            SqlServerCostSummary.CaptureSupplierAbsence(reader,row,absences);
        }
        Assert.Equal(roots,rows.Count);
        Assert.Equal(SqlFeedSnapshot.MaxLargeRows,absences.Count);
        Assert.Equal(Enumerable.Range(5,2500).Select(i=>(long)i),absences.Keys.OrderBy(i=>i));
        Assert.False(absences.ContainsKey(1)); // signed/ineligible native reader bit
        Assert.False(absences.ContainsKey(2)); // native NULL, not a display ""
        Assert.False(absences.ContainsKey(4)); // linked/ineligible native reader bit
        Assert.Equal(501L,existingWitnesses[3].ProcurementId);

        Assert.True(reader.NextResult());
        var components=new SqlServerCostSummary.SummaryComponentCosts(captureNative:true);
        int componentCount=0;
        while(reader.Read())
        {
            componentCount++;
            components.ObserveNative(reader,reader.GetInt64(0));
            SqlServerCostSummary.RemoveSupplierWitnessForComponent(reader,existingWitnesses,absences);
        }
        Assert.Equal(3,componentCount);
        Assert.Equal(2498,absences.Count);
        Assert.False(absences.ContainsKey(5));
        Assert.False(absences.ContainsKey(2504));
        Assert.False(absences.ContainsKey(2507));
        foreach(var missing in absences)existingWitnesses.Add(missing.Key,missing.Value);
        var opening=SqlServerCostSummary.FinalizePrivateSummaryRows(rows,default,components,openingBounds:true);
        Assert.NotNull(opening);
        Assert.Equal(roots,opening.Count);
        Assert.Equal((19,6),opening.For(7));
        Assert.Equal((2502,6),opening.For(9));
        Assert.Equal(501L,existingWitnesses[3].ProcurementId);
        foreach(long id in new[]{5L,2504L,2507L})
        {
            Assert.True(rows[(int)id-1].NativeComponents is {Complete:true,Count:1});
            Assert.False(rows[(int)id-1].Kids);
            Assert.False(existingWitnesses.ContainsKey(id));
        }

        // Mirrors the group's per-ID witness requirement, NOT a proof of WPF
        // admission. All six physical members of one selected system fit the
        // retained cap; another system remains visible but cannot use the
        // exact vacant-supplier route on this opening.
        bool CompleteVacantSystem(long system)=>rows.Where(r=>r.SystemId==system).All(r=>
            existingWitnesses.TryGetValue(r.Id,out var w) && w.IsProcurementAbsent && w.MatchesPublishedRow(r));
        Assert.True(CompleteVacantSystem(7));
        Assert.False(CompleteVacantSystem(9));
        Assert.False(existingWitnesses.ContainsKey(2508));
        Assert.True(rows[^1].ProcurementIdentityKnown); // display evidence is not a writer witness
        Assert.Null(rows[^1].NativeProcurementId);
    }

    private static long SystemFor(long id)=>id<=19?2L:id<=25?7L:id<=2502?8L:9L;
}
