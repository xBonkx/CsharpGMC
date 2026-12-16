using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using static GmcSmeta.Core.Domain.StageSystemMoneyPolicy;

namespace GmcSmeta.Core.Tests;

public sealed class StageSystemMoneyPolicyTests
{
    [Fact]
    public void EqualDisplayedAmountsDoNotHideAChangedStageSystemSource()
    {
        var before = new SqlServerStages.StageSystemMoneyOriginal(11, "Этап", SqlWriteValue.From(30d), 1);
        var relinked = before with { SourceSystemId = 2 };
        var detached = before with { SourceSystemId = null };

        Assert.Equal(before.Presentation, relinked.Presentation);
        Assert.Equal(before.Presentation, detached.Presentation);
        Assert.NotEqual(before, relinked);
        Assert.NotEqual(before, detached);
        Assert.NotEqual(SqlActSignatureCommand.Digest(before), SqlActSignatureCommand.Digest(relinked));
        Assert.NotEqual(SqlActSignatureCommand.Digest(before), SqlActSignatureCommand.Digest(detached));
    }

    [Fact]
    public void UsesEachLinkedSectionNotWholeDocument()
    {
        var result=Calculate(new Source[]{new(1,100m),new(2,600m),new(3,50m)},
            new Destination[]{new(11,1),new(12,2),new(13,3),new(14,null),new(15,999)},
            new Row[]{new(1,10m,20m,false),new(11,3m,20m,false),
                new(2,5m,100m,false),new(12,1m,100m,false),new(13,1m,100m,false)});
        Assert.Equal(30m,result[11]);
        Assert.Equal(120m,result[12]);
        Assert.Equal(0m,result[13]);
        Assert.False(result.ContainsKey(14));
        Assert.False(result.ContainsKey(15));
    }

    [Fact]
    public void RespectsPerRowRoundingAndKeepsExactProductsOtherwise()
    {
        var sources=new Source[]{new(1,100m)};
        var destinations=new Destination[]{new(2,1)};
        Assert.Equal(50.75m,Calculate(sources,destinations,new Row[]{
            new(1,2m,.335m,false),new(2,1m,.335m,true)})[2]);
        Assert.Equal(50m,Calculate(sources,destinations,new Row[]{
            new(1,2m,.335m,false),new(2,1m,.335m,false)})[2]);
    }
    [Fact]
    public void StreamedSystemTotalsMatchRowPolicyAcrossLargeGroups()
    {
        var sources = new Source[] { new(1, 120m), new(2, 55m) };
        var destinations = new Destination[] { new(3, 1), new(4, 2), new(5, null) };
        var rows = Enumerable.Range(0, 10000).Select(i =>
            new Row(i % 4 + 1, 1m, .335m, i % 3 == 0)).ToArray();
        var material = rows.GroupBy(r => r.SystemId).ToDictionary(g => g.Key,
            g => g.Sum(r => StageMoneyAllocation.MaterialLine(r.Quantity, r.Price, r.RoundRows)));
        Assert.Equal(Calculate(sources, destinations, rows).OrderBy(x => x.Key),
            CalculateFromMaterials(sources, destinations, material).OrderBy(x => x.Key));
        // Sharing a source/material read across stages must not mix destinations.
        var left = destinations.Take(1).ToArray();
        var right = destinations.Skip(1).ToArray();
        var split = CalculateFromMaterials(sources,left,material)
            .Concat(CalculateFromMaterials(sources,right,material)).OrderBy(x => x.Key);
        Assert.Equal(Calculate(sources,destinations,rows).OrderBy(x => x.Key), split);
    }

}
