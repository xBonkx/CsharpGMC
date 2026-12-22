using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class FinancialReadRoundtripTests
{
    [Fact]
    public void MetadataProjectionKeepsContractScopeAndAllocatedStagePredicate()
    {
        var sql = SqlServerCostTotals.TotalsMetadataReadSql;
        Assert.Contains("FROM dbo.contracts c WHERE c.id=@id", sql);
        Assert.Contains("stage.stage_of=c.id", sql);
        Assert.Contains("stage.stage_sum IS NOT NULL", sql);
        Assert.Contains("ISNULL(stage.stage_rest,0)=0", sql);
        Assert.Contains("CONVERT(bigint, CASE WHEN EXISTS", sql);
        Assert.DoesNotContain("SELECT *", sql);
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", name));
    }

    [Fact]
    public void ReadTotalsUsesOneMetadataCommandAndPreservesWriteGuard()
    {
        var code = Source("Db/SqlServerCostTotals.cs");
        var writeStart = code.IndexOf("public static SqlServerDatabase.SaveResult SaveTotalsField", StringComparison.Ordinal);
        Assert.True(writeStart > 0);
        var read = code[..writeStart];
        Assert.Contains("new SqlCommand(TotalsMetadataReadSql, conn)", read);
        Assert.Contains("fromStages = SqlFlag.Read(r, 11)", read);
        Assert.Contains("!locked && smrMode == \"sum\" && (stageOf is not null || !fromStages)", read);
        Assert.DoesNotContain("ExecuteScalarAsync", read);
        var write = code[code.IndexOf("public static SqlServerDatabase.SaveResult SaveTotalsField", StringComparison.Ordinal)..];
        Assert.Contains("WITH (UPDLOCK,HOLDLOCK)", write);
        Assert.Contains("SELECT TOP(1) 1 FROM dbo.contracts WHERE stage_of=@id", write);
    }

    [Fact]
    public void OwnedTotalsConsumesItsMetadataFromTheExistingSummaryCommand()
    {
        var totals = Source("Db/SqlServerCostTotals.cs");
        var summary = Source("Db/SqlServerCostSummary.Read.cs");
        var owned = totals[totals.IndexOf("private static OwnedTotals ReadOwnedTotals", StringComparison.Ordinal)..
            totals.IndexOf("// Caller supplies the summary", StringComparison.Ordinal)];
        Assert.Contains("totalsMetadata: capture", owned);
        Assert.Contains("BuildTotalsFromMetadata(summary, document, rules, metadata, ct)", owned);
        Assert.DoesNotContain("BuildTotals(conn, contractId", owned);
        Assert.Contains("stageGroupHint: metadata.StageOf is not null || metadata.FromStages", owned);
        Assert.Contains("SqlServerCostTotals.TotalsMetadataReadSql", summary);
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn, transaction!)", summary);
        Assert.Contains("SqlServerCostTotals.ReadDisplayMetadata(r, token)", summary);
        Assert.Contains("CostArticleProjection.Append", summary);
    }

    [Fact]
    public void ColdTotalsUseOneCostAndClientBatchWithoutReadingSectionsTwice()
    {
        var sql = SqlServerCostSummary.OwnedTotalsSummaryReadBatchSql;
        Assert.EndsWith(Totals.OwnedContractBatchSql, sql);
        Assert.DoesNotContain("SELECT id,name,parent_id", sql);
        var statements = sql.Split(';', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(9, statements.Length); // costs ×4, canonical client projection ×5
        Assert.All(statements.Where(q => !q.Contains("FROM tags")), q => Assert.Contains("@id", q));
        Assert.Contains("ORDER BY p.system_id,p.[order],p.id", statements[^2]);
        var read = Source("Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("if (totalsMetadata is null && (!openingSummary || documentTotals is null) && contractId > 0)", read);
        Assert.Contains("Totals.ReadSqlResultSets(r, out rules, schema31: true, token)", read);
    }

    [Fact]
    public void OpeningSummaryReusesItsOwnedDisplayInputsWithCanonicalFallback()
    {
        var read = Source("Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("openingSummary ? OpeningSummaryBatch(supplierWitnesses is not null", read);
        Assert.Contains("Totals.ReadOwnedContractTerms(r)", read);
        Assert.Contains("else if (totalsMetadata is not null)", read);
        Assert.Contains("if (openingSummary && (transaction is null || rehearsalSchema != 32 || contractId <= 0", read);
        Assert.Contains("clientCapture is not null || totalsMetadata is not null", read);
    }

    [Theory]
    [InlineData("sum", 10)]
    [InlineData("pos", 3)]
    [InlineData("systems", 9)]
    [InlineData("percent", 2)]
    public void AppendedClientProjectionUsesCanonicalFinancialInputs(string mode, int smr)
    {
        static DataTable Table(object[] sample)
        {
            var t = new DataTable();
            for (int i = 0; i < sample.Length; i++) t.Columns.Add("c" + i, sample[i].GetType());
            t.Rows.Add(sample);
            return t;
        }
        var tags = Table(["q", "{\"vat_top\":true,\"round_rows\":true}"]);
        var head = Table([7L, "kp", "q", 20d, mode, 10d, 10d, 0d, 0d, 0d]);
        var systems = Table([10L, 7L, 4d]); systems.Rows.Add(20L, 7L, 5d);
        var positions = Table([10L, 2d, 10.001d, 2d]); positions.Rows.Add(20L, -1d, 0d, 1d);
        var counts = Table([7L, 5L]); // includes components, unlike client position inputs
        var sets = new[] { tags, head, systems, positions, counts };
        using var reader = new DataTableReader(sets);
        var total = Assert.Single(Totals.ReadSqlResultSets(reader, out var rules, true, default));
        Assert.True(rules.Has("q", "vat_top"));
        Assert.Equal(20m, total.Materials); Assert.Equal((decimal)smr, total.Smr);
        Assert.Equal((20m + smr) * 1.2m, total.Total); Assert.Equal(5, total.Positions);
        using var missing = new DataTableReader(sets[..^1]);
        Assert.Throws<InvalidOperationException>(() => Totals.ReadSqlResultSets(missing, out _, true, default));
        using var canceled = new DataTableReader(sets);
        Assert.Throws<OperationCanceledException>(() => Totals.ReadSqlResultSets(canceled, out _, true, new CancellationToken(true)));
    }

    [Fact]
    public void WarmSummaryTotalsUseTheSameStageProofWithoutProbingPlainOriginalFirst()
    {
        var text = Source("Db/SqlServerCostTotals.cs");
        var start = text.IndexOf("private static OwnedTotals ReadOwnedTotalsFromSummary(", StringComparison.Ordinal);
        var end = text.IndexOf("// Shared scalar projection", start, StringComparison.Ordinal);
        var warm = text[start..end];
        Assert.Contains("var summary = source.Summary.Data", warm);
        Assert.Contains("ReadTotalsMetadata(conn, contractId, ct, tx)", warm);
        Assert.Contains("BuildTotalsFromMetadata(summary, document, source.Rules, metadata, ct, source.Summary)", warm);
        Assert.Contains("stageGroupHint: metadata.StageOf is not null || metadata.FromStages", warm);
        Assert.DoesNotContain("new SqlCommand(", warm);
    }

    [Fact]
    public void OwnedTotalsMayBorrowOnlyAfterACompleteUnchangedSummaryFeedWindow()
    {
        var text = Source("Db/SqlServerCostTotals.cs");
        int proof = text.IndexOf("record OwnedSummarySource(", StringComparison.Ordinal);
        int capture = text.IndexOf(" CaptureOwnedTotalsAsync(", StringComparison.Ordinal);
        Assert.True(proof >= 0 && capture > proof);
        Assert.Contains("CostSummaryOrigin.Matches", text[proof..capture]);
        Assert.Contains("Published.IsCompletedContinuationOf(owner)", text[proof..capture]);
        Assert.Contains("Observed.IsCompletedContinuationOf(Published)", text[proof..capture]);
        int probe = text.IndexOf("probeCursor: cached.Observed, probeKinds: cached.EnabledKinds", capture, StringComparison.Ordinal);
        int floor = text.IndexOf("!checkedSummary.Cursor.IsCompletedContinuationOf(cached.Observed)", capture, StringComparison.Ordinal);
        int fast = text.IndexOf("ReadOwnedTotalsFromSummary", capture, StringComparison.Ordinal);
        Assert.True(probe > capture && floor > probe && fast > floor);
        Assert.Contains("retainedDisplayed: displayed", text[probe..floor]);
        Assert.Contains("checkedSummary.Unchanged", text[floor..fast]);
        Assert.Contains(": ReadOwnedTotals(conn, tx, contractId, checkedSummary, ct)", text[fast..]);
    }

    [Fact]
    public void SqlActsWithoutKnownTotalsReusesRulesAndRetainsOtherRoutes()
    {
        var code = Source("Domain/Finance.Acts.cs");
        Assert.Contains("knownTotals is null && conn is Microsoft.Data.SqlClient.SqlConnection", code);
        Assert.Contains("Totals.ReadSqlBatch(conn, null, out var rules)", code);
        Assert.Contains("ReadActsCore(conn, totals, rules, null)", code);
        Assert.Contains("knownTotals ?? Totals.ReadAll(conn), TagRules.Load(conn), null", code);
    }
}
