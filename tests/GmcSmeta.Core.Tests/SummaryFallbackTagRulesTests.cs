using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryFallbackTagRulesTests
{
    [Fact]
    public void SummarySuppliesCapturedRulesOnlyFromItsOwnedOpening()
    {
        const string file = "src/GmcSmeta.Core/Db/SqlServerCostSummary.Read.cs";
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, file))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, file));
        Assert.Contains("var openingRules = openingSummary ? rules : null;", source);
        Assert.Contains("knownSnapshotRules: openingRules", source);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FallbackUsesTheOpeningRulesButStillRequiresAllCanonicalMoneySets(bool round)
    {
        static DataTable Row(params object[] values)
        {
            var table = new DataTable();
            for (var i = 0; i < values.Length; i++) table.Columns.Add($"c{i}", values[i].GetType());
            table.Rows.Add(values);
            return table;
        }
        using var tags = Row("test", round ? "{\"round_rows\":true,\"vat_top\":true}" : "{\"round_rows\":false}");
        using var header = Row(7L, "kp", "test", 20d, "pos", 0d, 0d, 3d, 4d, 6d);
        using var systems = Row(11L, 7L, 0d);
        using var positions = Row(11L, 2d, 1.0025d, .625d);
        using var counts = Row(7L, 1L);
        using var original = new DataTableReader([tags, header, systems, positions, counts]);
        var expected = Assert.Single(Totals.ReadSqlResultSets(original, out _, true, default));
        using var tagReader = tags.CreateDataReader();
        var owned = TagRules.Read(tagReader);
        // A missing physical-header proof forces the fallback independently of valid tag rules.
        Assert.Null(new SqlServerCostSummary.OpeningClientInputs().Finish(7, null, owned, [], default));
        using var fallback = new DataTableReader([header, systems, positions, counts]);
        var actual = Assert.Single(Totals.ReadSqlResultSets(fallback, out var reused, true, default, knownSnapshotRules: owned));
        Assert.Same(owned, reused);
        Assert.Equal(expected, actual);
        using var missing = new DataTableReader([header, systems, positions]);
        Assert.Throws<InvalidOperationException>(() => Totals.ReadSqlResultSets(missing, out _, true, default, knownSnapshotRules: owned));
    }

    [Fact]
    public void LegacyReadCannotBorrowRulesOutsideAnOwnedSnapshot()
    {
        using var conn = new SqlConnection();
        var refusal = Assert.Throws<InvalidOperationException>(() =>
            Totals.ReadSqlBatch(conn, null, out _, rehearsalSchema: 32, knownSnapshotRules: new TagRules()));
        Assert.Contains("same Snapshot transaction", refusal.Message);
    }
}
