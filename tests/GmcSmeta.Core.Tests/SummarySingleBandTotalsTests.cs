using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySingleBandTotalsTests
{
    // The positions-index path traverses the supplied IReadOnlyList before
    // calculating the totals. The already ordered concrete band needs no index.
    private sealed class ObservedBand : List<CostSummaryRow>, IReadOnlyList<CostSummaryRow>
    {
        internal int IndexPasses;
        IEnumerator<CostSummaryRow> IEnumerable<CostSummaryRow>.GetEnumerator()
        {
            IndexPasses++;
            return base.GetEnumerator();
        }
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void OneSectionSkipsTheWholeGroupingPassWithoutChangingCentsOrCounts(bool twoSections, bool roundRows)
    {
        using var tagTable = new DataTable();
        tagTable.Columns.Add("key",typeof(string)); tagTable.Columns.Add("rules",typeof(string));
        tagTable.Rows.Add("test",roundRows ? "{\"round_rows\":true,\"vat_top\":true}" : "{}");
        using var reader = tagTable.CreateDataReader();
        var rules = TagRules.Read(reader);
        var terms = new TotalsContract(8,"kp","test",20,"pos",0,0,2.25m,-1m,7.5m);
        var input = new SqlServerCostSummary.OpeningClientInputs();
        TotalsSystem[] systems = twoSections ? [new(10,-2),new(20,5)] : [new(10,-2)];
        foreach (var s in systems) input.System(s.Id,s.SmrAmount);
        var roots = new ObservedBand();
        var canonical = new List<TotalsPosition>();
        for (var i=0;i<2500;i++)
        {
            var system = twoSections && i<1250 ? 20 : 10;
            var qty = i%17==0 ? -1m : 2m;
            var price = i%11==0 ? .125m : .0025m;
            var work = i%7==0 ? 0m : 1.005m;
            var row = new CostSummaryRow(i+1,system,"","",qty,"",0,0,0,0,false,false,false,false,
                null,price,null,999m,false,null,false,false);
            roots.Add(row); input.Root(row,work);
            canonical.Add(new(system,qty,price,work,false,false));
        }
        input.Component(4001);
        var expected = Totals.CalculateOne(rules,terms,systems,canonical,2501);
        Assert.Equal(expected,input.Finish(8,terms,rules,roots,default));
        Assert.Equal(twoSections ? 1 : 0,roots.IndexPasses);
        Assert.Null(input.Finish(9,terms,rules,roots,default));
        input.Root(roots[0] with { SystemId = 9999 },0);
        Assert.Null(input.Finish(8,terms,rules,roots,default));
    }
}
