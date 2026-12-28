using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsMergeTests
{
    private static CostMaterialsPosition Row(long id, string name, string unit, decimal qty, decimal price,
        decimal? plan, decimal? fact = null, string supplier = "", string note = "") =>
        new(id, 1, null, name, unit, qty, price, plan, fact, supplier, "", note, false);

    [Fact]
    public void FullMembershipUsesOnlyOpeningRootsAndPreservesSupplierCase()
    {
        var roots = new[] { Row(4," Valve "," ШТ ",1,100,30,supplier:"A"),
            Row(2,"valve","шт",1,100,30,supplier:"a"),
            Row(7,"Valve","шт",1,100,30,supplier:"A") with { ParentId = 4 } };
        var key = MaterialsMerge.IdentityKey("Valve","шт");
        var index = CostViewGroups.MaterialsSame;
        Assert.Null(index.Existing(roots, key));
        var members = index.Members(roots, key);
        Assert.Equal(new long[] {4,2}, members.Select(r => r.Id));
        Assert.Same(members, index.Members(roots, key));
        Assert.Equal(4L, Assert.Single(CostViewGroups.MaterialsSupplierSame.Members(roots,
            (key.Name,"A",key.Unit))).Id);
        var renamed = roots.ToArray();
        renamed[0] = roots[0] with { Name = "Pipe" };
        Assert.Null(index.Existing(renamed, key));
        Assert.Equal(2L, Assert.Single(index.Members(renamed, key)).Id);
    }

    [Fact]
    public void SummaryMembershipKeepsFullOrderAcrossIndependentSelectors()
    {
        var row = new CostSummaryRow(1,2,"Valve","м",1,"A",0,0,0,0,
            false,false,false,false,null,0,null,null,false,null,false,false);
        var rows = new[] {row, row with {Id=3, Supplier="a"}, row with {Id=2, SystemId=3, Name="Pipe"}};
        Assert.Equal(new long[] {1,3}, CostViewGroups.SummarySystem.Members(rows,2).Select(r=>r.Id));
        Assert.Equal(new long[] {1,2}, CostViewGroups.SummarySupplier.Members(rows,"A").Select(r=>r.Id));
        var same = CostViewGroups.SummarySame.Members(rows,MaterialsMerge.IdentityKey(" VALVE ","М"));
        Assert.Equal(new long[] {1,3}, same.Select(r=>r.Id));
        Assert.Empty(CostViewGroups.SummarySame.Members(rows,("valve","шт")));
        var replaced = rows.Select(r=>r with {Supplier="B"}).ToArray();
        Assert.Empty(CostViewGroups.SummarySupplier.Members(replaced,"A"));
    }

    [Fact]
    public void NormalizedKeysPreserveFirstSeenGroupAndMemberOrder()
    {
        var groups = MaterialsMerge.Groups(new[]
        {
            Row(4," Valve "," ШТ ",1,100,30), Row(2,"Pipe","м",1,100,30),
            Row(7,"valve","шт",1,100,30), Row(8,"Valve","м",1,100,30)
        }).ToArray();
        Assert.Equal(3,groups.Length);
        Assert.Equal(new long[]{4,7},groups[0].Select(p=>p.Id));
        Assert.Equal(2L,groups[1].Single().Id);
        Assert.Equal(8L,groups[2].Single().Id);

        // Independent legacy oracle with large, interleaved groups and
        // repeated native IDs. Grouping must not deduplicate constituents.
        string[] names = [" Valve ", "Pipe", "valve", "В1", "в1 ", ""];
        string[] units = [" ШТ ", "м", "шт", ""];
        var input = Enumerable.Range(0, 2500).Select(i => Row(i % 1250,
            names[i % names.Length], units[i % units.Length], i % 3 - 1, 100m, 30m)).ToArray();
        var expected = input.GroupBy(p => ((p.Name ?? "").Trim().ToLowerInvariant(),
            (p.Unit ?? "").Trim().ToLowerInvariant())).ToArray();
        var enumerations = 0;
        IEnumerable<CostMaterialsPosition> Source()
        {
            Assert.Equal(1, ++enumerations);
            foreach (var row in input) yield return row;
        }
        var query = MaterialsMerge.Groups(Source());
        Assert.Equal(0, enumerations);
        var actual = query.ToArray();
        Assert.Equal(1, enumerations);
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i].AsEnumerable(), actual[i].AsEnumerable());
        Assert.Equal(input.Length, actual.Sum(g => g.Count));
        Assert.Empty(MaterialsMerge.Groups(Array.Empty<CostMaterialsPosition>()));
    }

    [Fact]
    public void FirstSeenFoldConsumesEachMatchImmediatelyWithoutBufferingOrSorting()
    {
        var processed = 0;
        IEnumerable<int> Source()
        {
            foreach (var value in new[] {2, 1, 2, 3})
            {
                var before = processed;
                yield return value;
                Assert.Equal(before + 1, processed);
            }
        }
        var groups = CostViewGroups.FoldInFirstSeenOrder(Source(), x => x,
            (key, x) => { processed++; return new List<int> { x }; },
            (group, x) => { processed++; group.Add(x); }, default);
        Assert.Equal(new[] {2, 2, 1, 3}, groups.SelectMany(group => group));
    }

    [Fact]
    public void EffectiveFactMissingCostsAndMixedFieldsRemainDistinct()
    {
        var result=MaterialsMerge.Summarize(new[]
        {
            Row(1,"A","шт",2,100,20,40,"S1","N1"),
            Row(2,"A","шт",3,80,null,supplier:"S2",note:"N2")
        });
        Assert.Equal(5m,result.Qty);
        Assert.Equal(440m,result.Sum);
        Assert.Equal(80m,result.CostSum);
        Assert.Equal(200m,result.Covered);
        Assert.Equal(2,result.Prices.Count);
        Assert.Contains((decimal?)40m,result.Costs);
        Assert.Contains((decimal?)null,result.Costs);
        Assert.Equal(2,result.Suppliers.Count);
        Assert.Equal(2,result.Notes.Count);
        Assert.Null(result.SingleMarkup);
        Assert.Contains((decimal?)150m,result.Markups);
        Assert.Contains((decimal?)null,result.Markups);
    }

    [Fact]
    public void IdenticalMarkupAndZeroCostFollowOriginalRules()
    {
        var same=MaterialsMerge.Summarize(new[]
        {
            Row(1,"A","шт",1,100,50), Row(2,"A","шт",1,200,100)
        });
        Assert.Equal(100m,same.SingleMarkup);
        var zero=MaterialsMerge.Summarize(new[]{Row(3,"B","шт",1,100,0)});
        Assert.Equal(100m,zero.Covered);
        Assert.Equal(0m,zero.CostSum);
        Assert.Null(zero.SingleMarkup);
    }

    [Fact]
    public void RevenueIsRoundedPerLineBeforeSumming()
    {
        var rows=new[]{Row(1,"A","шт",1,0.006m,0.002m),Row(2,"A","шт",1,0.006m,0.002m)};
        var result=MaterialsMerge.Summarize(rows);
        Assert.Equal(0.02m,result.Sum);
        Assert.Equal(0.02m,result.Covered);
        Assert.Equal(0.004m,result.CostSum);
    }
}
