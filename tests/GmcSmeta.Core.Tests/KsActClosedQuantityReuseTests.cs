using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class KsActClosedQuantityReuseTests
{
    private static SqlServerActs.ActSheetRow Row(long positionId, long? lineId, decimal qty) =>
        new(positionId, 1, "", "", "", 0m, 0m, 0m, false, "",
            lineId, qty, "", 0m, 0m, 0m, 0m, false);

    private static Dictionary<long, decimal> OldClosed(
        IReadOnlyList<(long ActId, long PositionId, decimal Qty)> lines, long selectedActId)
    {
        var map = new Dictionary<long, decimal>();
        foreach (var line in lines)
            if (line.ActId != selectedActId)
                map[line.PositionId] = map.GetValueOrDefault(line.PositionId) + line.Qty;
        return map;
    }

    private static Dictionary<long, decimal> NewClosed(
        IReadOnlyList<(long ActId, long PositionId, decimal Qty)> lines, long selectedActId)
    {
        var totals = new Dictionary<long, decimal>();
        foreach (var line in lines)
            totals[line.PositionId] = totals.GetValueOrDefault(line.PositionId) + line.Qty;
        var rows = new List<SqlServerActs.ActSheetRow>();
        var projection = new SqlServerActs.ClosedByOthersFromPositionTotals(totals, rows);
        foreach (var group in lines.GroupBy(l => l.PositionId))
        {
            var selected = group.Where(l => l.ActId == selectedActId).ToArray();
            if (selected.Length == 0)
                projection.Add(Row(group.Key, null, 0m) with { ClosedByOthers = totals[group.Key] });
            for (int i = 0; i < selected.Length; i++)
                projection.Add(Row(group.Key, i + 1, selected[i].Qty) with { ClosedByOthers = totals[group.Key] });
        }
        projection.Finish();
        return rows.DistinctBy(r => r.PositionId).ToDictionary(r => r.PositionId, r => r.ClosedByOthers);
    }

    private static void AssertSameClosed(IReadOnlyList<(long ActId, long PositionId, decimal Qty)> lines,
        long selectedActId)
    {
        var oldMap = OldClosed(lines, selectedActId);
        var newMap = NewClosed(lines, selectedActId);
        foreach (var positionId in oldMap.Keys.Concat(newMap.Keys).Distinct())
            Assert.Equal(oldMap.GetValueOrDefault(positionId), newMap.GetValueOrDefault(positionId));
    }

    [Fact]
    public void OneActHasNoEarlierVolumes()
    {
        var lines = new[] { (1L, 10L, 5m) };
        AssertSameClosed(lines, 1);
        Assert.Equal(0m, NewClosed(lines, 1).GetValueOrDefault(10));
    }

    [Fact]
    public void SeveralActsAndFractionalQuantitiesMatchOldSum()
    {
        var lines = new[]
        {
            (1L, 10L, 2.5m), (2L, 10L, 1.25m), (3L, 10L, 0.125m),
            (1L, 11L, 0.333333m), (2L, 11L, 0.666667m)
        };
        AssertSameClosed(lines, 1);
        Assert.Equal(1.375m, NewClosed(lines, 1)[10]);
        Assert.Equal(0.666667m, NewClosed(lines, 1)[11]);
    }

    [Fact]
    public void MultipleLinesOfOnePositionInSelectedActAreExcludedTogether()
    {
        var lines = new[]
        {
            (1L, 10L, 1.5m), (1L, 10L, 2.25m),
            (2L, 10L, 0.5m), (3L, 10L, 0.75m), (3L, 10L, 1.0m)
        };
        AssertSameClosed(lines, 1);
        Assert.Equal(2.25m, NewClosed(lines, 1)[10]);
    }

    [Fact]
    public void NegativeAndZeroQuantitiesKeepOldResult()
    {
        var lines = new[]
        {
            (1L, 10L, 0m), (1L, 10L, -1.25m),
            (2L, 10L, -2.5m), (2L, 10L, 0m), (3L, 10L, 3.25m)
        };
        AssertSameClosed(lines, 1);
        Assert.Equal(0.75m, NewClosed(lines, 1)[10]);
    }

    [Fact]
    public void NoPreviousVolumesWithOwnLinesStillZero()
    {
        var lines = new[] { (3L, 10L, 4.75m), (3L, 10L, -0.25m), (3L, 11L, 0m) };
        AssertSameClosed(lines, 3);
        Assert.Equal(0m, NewClosed(lines, 3).GetValueOrDefault(10));
        Assert.Equal(0m, NewClosed(lines, 3).GetValueOrDefault(11));
        Assert.Empty(NewClosed(Array.Empty<(long, long, decimal)>(), 3));
    }

    [Fact]
    public void SelectedActExclusionMatchesOldCalculationForEveryAct()
    {
        var lines = new[]
        {
            (1L, 10L, 1.234567m), (1L, 11L, 2m), (1L, 12L, -0.5m),
            (2L, 10L, 0.765433m), (2L, 12L, 0m),
            (3L, 10L, 3.000001m), (3L, 12L, 1.25m), (3L, 13L, 4m)
        };
        foreach (var selected in new[] { 1L, 2L, 3L })
        {
            AssertSameClosed(lines, selected);
            Assert.Equal(oldValue(lines, selected, 10L), NewClosed(lines, selected).GetValueOrDefault(10));
        }

        static decimal oldValue(IReadOnlyList<(long ActId, long PositionId, decimal Qty)> source,
            long selected, long position) =>
            OldClosed(source, selected).GetValueOrDefault(position);
    }

    [Fact]
    public void KnownActExclusionPreservesNativePeerQuantityScaleAndKeepsMissingRowsAbsent()
    {
        var all = new Dictionary<long, decimal>();
        var others = new Dictionary<long, decimal>();
        foreach (var (act, position, qty) in new[] {
            (1L, 10L, 0.000123d), (2L, 10L, 0.5d), (1L, 11L, 99d), (2L, 12L, 0d), (3L, 10L, -0.2d) })
        {
            SqlServerActs.AddActPositionQuantity(all, null, act, position, qty);
            SqlServerActs.AddActPositionQuantity(others, 1, act, position, qty);
        }
        Assert.Equal(decimal.GetBits(0.3m), decimal.GetBits(others[10]));
        Assert.False(others.ContainsKey(11));
        Assert.Equal(0m, others[12]);
        Assert.Equal(0.300123m, all[10]);
        Assert.Equal(99m, all[11]);
    }

    [Fact]
    public void GroupedSheetPreservesOrderNativeLineBitsAndDecimalScaleWithoutScanningUnrelatedTotals()
    {
        var totals = new LookupOnlyTotals();
        var result = new List<SqlServerActs.ActSheetRow>();
        var group = new SqlServerActs.ClosedByOthersFromPositionTotals(totals, result);
        var sparse = Enumerable.Range(100, 2000).Select(i => Row(i, null, 0m)).ToList();
        foreach (var row in sparse) group.Add(row);
        var a = Row(9, 31, 0.000123m) with { ClosedByOthers = 0.800123m, NativeLineBits = (11L,22L,33L) };
        var b = Row(9, 30, 0.5m) with { ClosedByOthers = 0.800123m, LineFormula = "=1/2" };
        var cancel = Row(8, 41, 1.25m) with { ClosedByOthers = 0.00m };
        var inverse = Row(8, 40, -1.25m) with { ClosedByOthers = 0.00m };
        var absent = Row(7, 42, 3m);
        foreach (var row in new[] { a, b, cancel, inverse, absent }) group.Add(row);
        group.Finish();

        Assert.Equal(new long[] { 9, 7 }, totals.Reads);
        Assert.Equal(sparse.Count + 5, result.Count);
        for (int i = 0; i < sparse.Count; i++) Assert.Same(sparse[i], result[i]);
        Assert.Equal(a with { ClosedByOthers = 0.300000m }, result[^5]);
        Assert.Equal(b with { ClosedByOthers = 0.300000m }, result[^4]);
        Assert.Equal(decimal.GetBits(0.300000m), decimal.GetBits(result[^4].ClosedByOthers));
        Assert.Same(cancel, result[^3]);
        Assert.Same(inverse, result[^2]);
        Assert.Same(absent, result[^1]);
    }

    private sealed class LookupOnlyTotals : IReadOnlyDictionary<long, decimal>
    {
        internal List<long> Reads { get; } = new();
        public bool TryGetValue(long key, out decimal value)
        {
            Reads.Add(key);
            value = key == 9 ? 0.800123m : 0m;
            return key == 9;
        }
        public decimal this[long key] => throw new NotSupportedException();
        public IEnumerable<long> Keys => throw new NotSupportedException();
        public IEnumerable<decimal> Values => throw new NotSupportedException();
        public int Count => throw new NotSupportedException();
        public bool ContainsKey(long key) => throw new NotSupportedException();
        public IEnumerator<KeyValuePair<long, decimal>> GetEnumerator() => throw new NotSupportedException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => throw new NotSupportedException();
    }

    [Fact]
    public void MainOpeningRouteReusesActQuantitiesAndKeepsLegacyFallback()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        var actList = File.ReadAllText(Path.Combine(db, "SqlServerActs.ActList.cs"));
        Assert.Contains("al.act_id,al.position_id,al.qty,al.price", actList);
        Assert.Contains("Money.FromDouble(qtyRaw)", actList);
        Assert.Contains("al.act_id,al.qty,al.price", actList);
        var grid = File.ReadAllText(Path.Combine(db, "SqlServerActs.Grid.cs"));
        Assert.Contains("ClosedByOthersFromPositionTotals", grid);
        Assert.Contains("ORDER BY sy.[order], sy.id, p.[order], p.id", SqlServerActs.ActSheetPositionsQuery());
        Assert.Contains("// Act lines were already read with their position IDs for the", grid);
        Assert.Contains("systemsQuery + \"; \" + ActSheetPositionsQuery()", grid);
        Assert.Contains("ClosedByActs(conn, contractId, actId, transaction, token)", grid);
        var loading = File.ReadAllText(Path.Combine(app, "ActsEditorView.Loading.cs"));
        Assert.Contains("positionTotals: positionTotals", loading);
        Assert.Contains("ActsOfVersion(conn,contractId,tx,32,ct,positionTotals,openingTags:openingTags)", loading);
        Assert.Contains("new SqlKsReadModel.OpeningTags(conn,tx,contractId)",loading);
        Assert.Contains("openingTags.TakeForTotals(conn,tx,contractId)",loading);
        Assert.Contains("transaction:tx,knownSnapshotRules:knownRules",loading);
        Assert.Contains("Totals.ReadOneWithRules(conn,contractId,ct,tx,32)",loading);
        Assert.Contains("ReadActProjection(conn,contractId,id,totals,rules,ct,tx,32,positionTotals)", loading);
    }
}
