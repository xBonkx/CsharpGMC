using GmcSmeta.Core.Domain;
using static GmcSmeta.Core.Db.SqlServerActs;

namespace GmcSmeta.Core.Tests;

public sealed class KsProgressProjectionTests
{
    private static ActInfo Act(long id, bool signed) =>
        new(id, "KS-" + id, new DateTime(2026, 1, 1), null, null, signed, 1, 0m);

    [Theory]
    [InlineData(false, "1", "5")]
    [InlineData(true, "A-1", "B-2")]
    public void SummaryKeepsOrderNegativeRemainderAndPerActAmounts(bool manual, string first, string second)
    {
        var acts = new[] { Act(11, true), Act(12, false) };
        var systems = new (long, string, string, long)[]
        { (1, "Без системы", "", 0), (2, "Parent", "Heading", 0), (4, "Empty", "", 0), (3, "Child", "", 2) };
        var positions = new (long, long, string, string, string, decimal, decimal)[]
        { (1, 1, "A-1", "First", "pcs", 5m, 10m), (2, 3, "B-2", "Second", "pcs", 2m, 3m) };
        var qty = new Dictionary<(long, long), decimal> { [(1, 11)] = 6m, [(1, 12)] = 1m, [(2, 99)] = 100m };
        var sum = new Dictionary<(long, long), decimal> { [(1, 11)] = 60.005m, [(1, 12)] = 10m };
        var issued = new Dictionary<long, decimal> { [1] = 4m };
        var result = KsProgressProjection.Summary(acts, systems, positions, qty, sum, issued, manual);
        Assert.Equal(new long[] { 1, 2, 3 }, result.Systems.Select(s => s.System.SystemId));
        Assert.True(result.Systems[1].SectionHeader);
        Assert.Equal("Heading", result.Systems[1].System.Name);
        Assert.Equal(first, result.Positions[0].NumText);
        Assert.Equal(second, result.Positions[1].NumText);
        Assert.Equal(7m, result.Positions[0].Done);
        Assert.Equal(70m, result.Positions[0].DoneSum);
        Assert.Equal(-2m, result.Positions[0].Left);
        Assert.Equal(-20m, result.Positions[0].LeftSum);
        Assert.Equal(4m, result.Positions[0].Issued);
        Assert.Equal(1m, result.Positions[0].PerAct[12]);
        Assert.Equal(0m, result.Positions[1].Done);
        Assert.Equal(2, result.Positions[1].PerAct.Count);
        Assert.Equal(0m, result.Positions[1].PerAct[11]);
        Assert.Equal(0m, result.Positions[1].PerAct[12]);
    }

    [Fact]
    public void SelectedRemainingMoneyCountsUniquePhysicalRowsAndKeepsNegativeAndZero()
    {
        Assert.Null(KsWorkspaceProjection.SelectedRemainderSum([]));
        Assert.Null(KsWorkspaceProjection.SelectedRemainderSum([(0, 100m),(-1,500m)]));
        Assert.Equal(0m,KsWorkspaceProjection.SelectedRemainderSum([(3,0m)]));
        Assert.Equal(-2.341m,KsWorkspaceProjection.SelectedRemainderSum([
            (0,10000m),(1,10.004m),(1,10.004m),(2,-12.345m),(3,0m)]));
    }

    [Fact]
    public void MissingAggregatesShareImmutableZeroColumnsButExplicitZeroKeepsItsScale()
    {
        var acts = new[] { Act(5, true), Act(7, false) };
        var systems = new[] { (1L, "Система", "", 0L) };
        var positions = Enumerable.Range(1, 1000)
            .Select(i => ((long)i, 1L, "", "Позиция", "шт", 3m, 7m)).ToArray();
        var qty = new Dictionary<(long, long), decimal> { [(2, 5)] = 0.000m, [(2, 7)] = -1.25m };
        var sum = new Dictionary<(long, long), decimal> { [(2, 5)] = 4.500m, [(2, 7)] = -0.003m };
        var issued = new Dictionary<long, decimal> { [1] = 2m };
        var expected = KsProgressProjection.Summary(acts, systems, positions, qty, sum, issued, false);
        var calls = 0;
        var actual = KsProgressProjection.Summary(acts, systems, positions,
            (p, a) => { ++calls; return (qty.GetValueOrDefault((p, a)), sum.GetValueOrDefault((p, a))); },
            issued, false, default, new HashSet<long> { 2 });
        Assert.Equal(2, calls);
        var shared = actual.Positions[0].PerAct;
        Assert.Throws<NotSupportedException>(() => ((IDictionary<long, decimal>)shared)[5] = 1m);
        Assert.Equal(decimal.GetBits(0.000m), decimal.GetBits(actual.Positions[1].PerAct[5]));
        for (var i = 0; i < expected.Positions.Count; ++i)
        {
            var a = actual.Positions[i];
            var e = expected.Positions[i];
            if (i != 1) Assert.Same(shared, a.PerAct);
            Assert.Equal(e.PerAct.ToArray(), a.PerAct.ToArray());
            Assert.Equal(e, a with { PerAct = e.PerAct });
        }
    }

    [Fact]
    public void ExtrasKeepSignedDraftUnknownAndMixedPricesSeparate()
    {
        var acts = new[] { Act(11, true), Act(12, false) }.ToDictionary(a => a.Id);
        var groups = new Dictionary<long, List<(long, decimal, decimal, decimal)>>
        { [5] = new() { (11, 2m, 10m, 20m), (12, -1m, 15m, -15m), (99, 1m, 15m, 15m) },
          [6] = new() { (11, 1m, 1.1234561m, 1.12m), (12, 1m, 1.1234562m, 1.12m) },
          [7] = new(), [8] = new() { (11, 1m, 0m, 0m), (12, 2m, 0m, 0m) } };
        var meta = new Dictionary<long, (string, string, string)> { [5] = ("S", "N", "pcs") };
        var rows = KsProgressProjection.Extras(acts, groups, meta);
        Assert.Equal(new long[] { 5, 6, 7, 8 }, rows.Select(x => x.PositionId));
        Assert.Equal(2m, rows[0].SignedQty);
        Assert.Equal(0m, rows[0].DraftQty);
        Assert.Equal(20m, rows[0].Amount);
        Assert.Equal(20m, rows[0].SignedSum);
        Assert.Equal(0m, rows[0].DraftSum);
        Assert.Null(rows[0].Price);
        Assert.False(rows[0].Lines[2].Signed);
        Assert.Equal("", rows[0].Lines[2].Act);
        Assert.Equal(1.123456m, rows[1].Price);
        Assert.Equal("", rows[1].Name);
        Assert.Equal(new[] { "KS-11", "KS-12", "" }, rows[0].Acts);
        Assert.Equal(new long[] { 11, 12, 99 }, rows[0].Lines.Select(l => l.ActId));
        Assert.Null(rows[2].Price);
        Assert.Empty(rows[2].Acts);
        Assert.Empty(rows[2].Lines);
        Assert.Equal(0m, rows[2].Amount);
        Assert.Equal(0m, rows[3].Price);
        Assert.Equal(1m, rows[3].SignedQty);
        Assert.Equal(2m, rows[3].DraftQty);
    }

    [Fact]
    public void EmptyAndCancelledProjectionsDoNotRequireSql()
    {
        var acts = Array.Empty<ActInfo>();
        var systems = Array.Empty<(long, string, string, long)>();
        var positions = Array.Empty<(long, long, string, string, string, decimal, decimal)>();
        var amounts = new Dictionary<(long, long), decimal>();
        var issued = new Dictionary<long, decimal>();
        var groups = new Dictionary<long, List<(long, decimal, decimal, decimal)>>();
        var meta = new Dictionary<long, (string, string, string)>();
        Assert.Empty(KsProgressProjection.Summary(acts, systems, positions, amounts, amounts, issued, false).Positions);
        Assert.Empty(KsProgressProjection.Extras(new Dictionary<long, ActInfo>(), groups, meta));
        var token = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => KsProgressProjection.Summary(acts, systems, positions, amounts, amounts, issued, false, token));
        Assert.Throws<OperationCanceledException>(() => KsProgressProjection.Extras(new Dictionary<long, ActInfo>(), groups, meta, token));
    }
}
