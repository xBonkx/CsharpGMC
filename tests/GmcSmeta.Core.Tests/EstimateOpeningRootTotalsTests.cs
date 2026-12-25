using System.Collections;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateOpeningRootTotalsTests
{
    // One ownership proof: the opening already built the exact root lists. The full
    // source still supplies its physical count but must not be reindexed for totals.
    private sealed class CountOnly(int count) : IReadOnlyList<TotalsPosition>
    {
        public int Count => count;
        public TotalsPosition this[int index] => throw new InvalidOperationException("Repeated full source read");
        public IEnumerator<TotalsPosition> GetEnumerator() => throw new InvalidOperationException("Repeated full source scan");
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData("sum", false)]
    [InlineData("systems", false)]
    [InlineData("percent", false)]
    [InlineData("pos", false)]
    [InlineData("sum", true)]
    [InlineData("systems", true)]
    [InlineData("percent", true)]
    [InlineData("pos", true)]
    public void OriginalRootGroupsDoNotRescanChildrenAndPreserveAllCanonicalTotals(string mode, bool roundRows)
    {
        using var ruleTable = new System.Data.DataTable();
        ruleTable.Columns.Add("key", typeof(string)); ruleTable.Columns.Add("rules", typeof(string));
        ruleTable.Rows.Add("qa", roundRows ? "{\"round_rows\":true}" : "{\"round_rows\":false}");
        using var reader = ruleTable.CreateDataReader();
        var rules = TagRules.Read(reader);
        var terms = new TotalsContract(8, "kp", "qa", 20m, mode, 11m, 4.5m, 3.125m, -1.11m, 7m);
        TotalsSystem[] systems = [new(4, 8), new(1, -3), new(9, 0), new(3, 5), new(2, 0)];
        TotalsPosition[] roots = [new(1, 1, 0.015m, 2.5m, false, false),
            new(4, 2, 3.123m, 5.005m, false, false), new(3, -1, 8, 41, true, false),
            new(4, -1, 7, 0.333m, false, false), new(9, 0, 7, 8, false, false)];
        var full = roots.Concat(Enumerable.Range(0, 12000)
            .Select(i => new TotalsPosition(4, i, 2m, 2m, false, true))).ToArray();
        var groups = roots.GroupBy(p => p.SystemId).ToDictionary(g => g.Key, g => g.ToList());
        var canonicalSums = new Dictionary<int, decimal>();
        var newSums = new Dictionary<int, decimal>();
        static bool Included(TotalsPosition p) => !p.OutOfKp && !p.IsChild;
        var expected = Totals.CalculateOneFromRows(rules, terms, systems, full, p => p.SystemId,
            Included, p => p, full.Length, systemMaterials: canonicalSums);
        var source = new CountOnly(full.Length);
        var visited = 0;
        var prepared = new Dictionary<TotalsPosition, decimal>();
        var actual = Totals.CalculateOneFromRows(rules, terms, systems, source, p => p.SystemId,
            p => { visited++; return Included(p); }, p => p, source.Count, systemMaterials: newSums,
            ownedCandidates: id => groups.GetValueOrDefault(id), materialReady: (row, amount) => prepared.Add(row, amount));
        Assert.Equal(expected, actual);
        Assert.Equal(full.Length, actual.Positions);
        Assert.Equal(canonicalSums.ToArray(), newSums.ToArray());
        Assert.False(newSums.ContainsKey(3)); // excluded, not a financial zero
        Assert.False(newSums.ContainsKey(2)); // genuinely empty
        Assert.Equal(0m, newSums[9]);         // an included zero retains its entry
        Assert.Equal(roots.Length, visited);
        Assert.Equal(roots.Count(Included), prepared.Count);
        foreach (var row in roots.Where(Included))
        {
            var raw = row.Qty * row.Price;
            Assert.Equal(roundRows ? GmcSmeta.Core.Money.Round2(raw) : raw, prepared[row]);
            Assert.Equal(GmcSmeta.Core.Money.Amount(row.Qty, row.Price),
                roundRows ? prepared[row] : GmcSmeta.Core.Money.Round2(prepared[row]));
        }
    }

    [Fact]
    public void FullOpeningCalculatesBeforeSortingNormalizedNullOrderForDisplay()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        Database.EnsureSchema(conn);
        var obj = LegacyDocuments.CreateObject(conn, "Opening");
        var contract = (int)LegacyDocuments.CreateContract(conn, obj, "kp");
        var sys = LegacyDocuments.AddSystem(conn, contract, "Раздел");
        var a = LegacyDocuments.AddPosition(conn, sys, "A", qty: 1m);
        var b = LegacyDocuments.AddPosition(conn, sys, "B", qty: 1m);
        var c = LegacyDocuments.AddPosition(conn, sys, "C", qty: 1m);
        // SQL order A,B,C gives (1e28 + .4) - 1e28 == 0 in decimal; display
        // normalizes NULL to 0 so C,A,B gives (-1e28 + 1e28) + .4 == .4.
        Database.Exec(conn, $"""
            CREATE TEMP TABLE positions AS SELECT * FROM main.positions;
            UPDATE temp.positions SET "order"=CASE WHEN id={c} THEN -1 ELSE NULL END,
                price=CASE WHEN id={a} THEN 1e28 WHEN id={b} THEN 0.4 ELSE -1e28 END;
            """);
        var opened = EstimateReader.Load(conn, contract);
        Assert.Equal(new[] { "Раздел", "C", "A", "B" }, opened.Rows.Select(r => r.Name));
        Assert.Equal(0m, opened.Totals.Materials);
        Assert.Equal(0.4m, opened.Rows[0].Amount);
        Assert.Equal(3, opened.Totals.Positions);
        Assert.All(opened.PositionsInOrder, row => Assert.Equal(GmcSmeta.Core.Money.Amount(row.Qty, row.Price), row.Amount));
    }
}
