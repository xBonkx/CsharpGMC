using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryNumericRoundtripTests
{
    [Fact]
    public void SameSnapshotNegativesNeverAdmitAnythingAndSpillBackToNativeProbeAtBudget()
    {
        var proof = new SqlServerCostSummary.PlainProbeExclusions();
        long[] input = [503, 2, 1, 25, 201];
        Assert.Same(input, proof.Remaining(input, "kp"));
        proof.Exclude(2); proof.Exclude(2); proof.Exclude(25);
        Assert.Equal(new long[] { 503, 1, 201 }, proof.Remaining(input, "kp"));
        // Unrecognized kind cannot get the whole-document shortcut.
        Assert.Equal(new long[] { 503, 1, 201 }, proof.Remaining(input, "custom"));
        Assert.Empty(proof.Remaining(input, "main"));
        Assert.Empty(proof.Remaining(input, "dop"));
        for (long id = 1; id <= EstimateDragPlan.MaxPositions + 1; id++) proof.Exclude(id);
        var all = Enumerable.Range(1, EstimateDragPlan.MaxPositions).Select(i => (long)i).ToArray();
        Assert.Empty(proof.Remaining(all, "kp"));
        long[] overflow = [EstimateDragPlan.MaxPositions + 1L];
        Assert.Equal(overflow, proof.Remaining(overflow, "kp")); // omitted evidence isn't an admission
    }

    [Fact]
    public void SkipOnlyImpossibleTargetsFromNativeOpeningAndKeepOwnerAndCandidateLimits()
    {
        var plain = Source("GmcSmeta.Core", "Db/SqlPlainPositionRead.cs");
        Assert.Contains("AND c.kind=N'kp'", plain);
        Assert.Contains("AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)", plain);
        Assert.Contains("WHERE ch.parent_id=p.id OR ch.stage_src=p.id", plain);
        var sql = Source("GmcSmeta.Core", "Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("row.NativeProcurementId is > 0) plainProbe?.Exclude(row.Id)", sql);
        Assert.Contains("(isOutOfKp || cost is null) && !r.IsDBNull(0)", sql);
        Assert.Contains("if (rootIds.Contains(parent)) plainProbe.Exclude(parent)", sql);
        var route = Source("GmcSmeta.App", "EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("source is null && !cursor.IsPartial && !checkpoint.HistoryLost", route);
        var cap = route.IndexOf("ids.Length is < 1 or > EstimateDragPlan.MaxPositions", StringComparison.Ordinal);
        var skip = route.IndexOf("plainProbe?.Remaining(ids, documentKind)", StringComparison.Ordinal);
        Assert.True(cap >= 0 && skip > cap && route.IndexOf("SqlPositionFeedProjection.Read(conn, tx", skip, StringComparison.Ordinal) > skip);
        Assert.Contains("RequireOwnedFixture(conn, tx, nonce, token)", route[cap..skip]);
    }

    [Fact]
    public void SummaryBootstrapCombinesEligibilityAndExactOriginalsPerBoundedChunk()
    {
        var summary = Source("GmcSmeta.App", "EstimateView.ScopedSummaryFeed.cs");
        var read = summary[summary.IndexOf("private static OwnedSummarySnapshot ReadScopedSummarySnapshot", StringComparison.Ordinal)..
            summary.IndexOf("private static decimal? SummaryPlanDisplay", StringComparison.Ordinal)];
        Assert.Contains("ReadScopedSummaryNumbers(conn, tx, nonce, contract", read);
        Assert.Contains("summary.Rows.Where(row => !row.Fact && !row.Kids)", read);
        Assert.Contains("SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, fields, token)", read);
        Assert.Contains("SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce, token)", read);
        Assert.Contains("ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)", read);
        Assert.Contains("ownedRoots: OwnedRootProjection.Summary", read);
        Assert.Contains("n.ProtocolEpoch != expectedEpoch", read);
        Assert.Contains("SqlScopedNumericCell.FromProjection(projection.Numbers, token)", read);
        Assert.DoesNotContain("ReviewSchema32NoteTargets(", read);
        Assert.DoesNotContain("SqlFeedSnapshot.Batches(", read);
    }

    [Fact]
    public void CombinedProjectionKeepsTheSameNativeQueryAndRejectsOtherMasksAndOwners()
    {
        var plain = Source("GmcSmeta.Core", "Db/SqlPlainPositionRead.cs");
        var read = plain[plain.IndexOf("internal static IReadOnlyList<T> ReadProjection<T>", StringComparison.Ordinal)..
            plain.IndexOf("private static IReadOnlyList<T> ReadCore<T>", StringComparison.Ordinal)];
        Assert.Contains("!schema32Fixture || includeManualArea || literalDisplay || !validShape", read);
        Assert.Contains("OwnedRootProjection.Summary => !includeEstimateFields && !includeCostNote",read);
        Assert.Contains("SqlPositionFeedProjection.SummaryPrivateCostFields or SqlPositionFeedProjection.SummaryDraftFields", read);
        Assert.Contains("t.ContractId != targets[0].ContractId", read);
        Assert.Contains("t.Fields != targets[0].Fields", read);
        Assert.Contains("t.PositionId <= 0", read);
        Assert.Contains("tx.IsolationLevel != IsolationLevel.Snapshot", read);
        Assert.Contains("CASE WHEN (requested.mask & 30)<>0 THEN p.formulas END", read);
        Assert.Contains("AND ((requested.mask & 93)=0 OR c.locked=0)", read);
        Assert.Contains("AND ((requested.mask & 96)=0 OR ISNULL(p.out_of_kp,0)=0)", read);
        Assert.Contains("WithSchema32Eligibility(template)", read);
        Assert.Contains("OwnedRootProjection.Summary when !includeCostNote => 19", read);
        Assert.Contains("reader.FieldCount != ordinal + 1 || SqlInteger.ReadInt64(reader, ordinal) != position", read);
        Assert.Contains("reader.GetInt32(16) != (int)fields", read);
        Assert.Contains("allowIneligible: allowIneligible", read);
    }

    [Theory]
    [InlineData(255, false)]
    [InlineData(256, false)]
    [InlineData(257, true)]
    [InlineData(10000, true)]
    [InlineData(10001, false)]
    public void WholeOwnerReadRequiresAllNativeCandidatesWithinTheOriginalBound(int count, bool expected)
    {
        var ids = Enumerable.Range(1, count).Select(i => (long)i).ToArray();
        var raw = ids.ToDictionary(id => id, _ => default(SqlServerCostSummary.NativeRoot));
        Assert.Equal(expected, SqlServerCostSummary.PlainProbeExclusions.Covers(raw, ids));
        raw.Remove(ids[^1]);
        Assert.False(SqlServerCostSummary.PlainProbeExclusions.Covers(raw, ids));
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 5)]
    public void OnlyProvenRootsGetTheirExactStoredFloats(bool locked, int count)
    {
        var raw = new Dictionary<long, SqlServerCostSummary.NativeRoot> {
            [8] = new(-0.0d, Math.BitIncrement(1d), null, 0d, 8.5d), [19] = default };
        var sql = SqlPlainPositionRead.SummaryRootProofSql;
        Assert.Contains("p.formulas", sql);
        Assert.Contains("WHERE c.id=@contract", sql);
        Assert.Contains("ISNULL(p.out_of_kp,0)=0", sql);
        Assert.Contains("c.locked=0", sql);
        Assert.Contains("FROM dbo.procurement pr WHERE pr.position_id=p.id", sql);
        Assert.Contains("JOIN dbo.objects o", sql);
        Assert.Contains("pm.protocol_version=2", sql);
        Assert.Contains("dbo.agreement_migration_links", sql);
        Assert.DoesNotContain("requested.", sql);
        Assert.DoesNotContain("{{", sql);
        Assert.DoesNotContain("p.purchase_price", sql);
        Assert.DoesNotContain("p.work_cost", sql);
        using var rows = ProofRows(8); // id 19 filtered by the reviewed SQL eligibility
        using var reader = rows.CreateDataReader();
        var originals = new List<SqlPurchasePriceOriginal>();
        var fields = locked ? SqlPositionFeedProjection.SummaryPrivateCostFields : SqlPositionFeedProjection.SummaryDraftFields;
        Assert.True(SqlPositionFeedProjection.DecodeOpeningNumbers(reader, 7, fields, raw.Keys.ToHashSet(), raw,
            default, r => originals.AddRange(r.Numbers)));
        Assert.Equal(count, originals.Count);
        Assert.All(originals, o => { Assert.Equal(8L, o.PositionId); Assert.Equal(7L, o.ContractId); });
        Assert.Null(originals.Single(o => o.Field == SqlPositionNumericField.PurchasePrice).Price.Value);
        Assert.True(originals.Single(o => o.Field == SqlPositionNumericField.WorkCost).Price.MatchesNative(0d));
        if (!locked)
        {
            Assert.True(originals.Single(o => o.Field == SqlPositionNumericField.Quantity).Price.MatchesNative(-0.0d));
            Assert.True(originals.Single(o => o.Field == SqlPositionNumericField.SalePrice).Price.MatchesNative(Math.BitIncrement(1d)));
        }
    }

    [Theory]
    [InlineData(8, 8)] // duplicate
    [InlineData(8, 7)] // wrong order
    [InlineData(8, 20)] // foreign key
    public void AContradictoryProofReturnsToTheKeyedPath(long first, long second)
    {
        using var rows = ProofRows(first, second);
        using var reader = rows.CreateDataReader();
        var raw = new Dictionary<long, SqlServerCostSummary.NativeRoot> { [7] = default, [8] = default };
        Assert.False(SqlPositionFeedProjection.DecodeOpeningNumbers(reader, 7, SqlPositionFeedProjection.SummaryDraftFields,
            raw.Keys.ToHashSet(), raw, default, _ => Assert.Fail("Unexpected publication.")));
    }

    private static System.Data.DataTable ProofRows(params long[] ids)
    {
        var rows = new System.Data.DataTable();
        Type[] types = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string),typeof(long),typeof(string)];
        for (var i = 0; i < types.Length; i++) rows.Columns.Add("c" + i, types[i]);
        var epoch = Guid.NewGuid();
        foreach (var id in ids)
            rows.Rows.Add(epoch, 1L, 2L, null, null, null, null, null, null, null, id, null);
        return rows;
    }

    private static string Source(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", project, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }
}
