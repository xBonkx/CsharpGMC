namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryNumericRoundtripTests
{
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
        Assert.Contains("allowOwnedSummaryIneligible: true", read);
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
        Assert.Contains("includeEstimateFields || includeCostNote || includeManualArea", read);
        Assert.Contains("SqlPositionFeedProjection.SummaryPrivateCostFields or SqlPositionFeedProjection.SummaryDraftFields", read);
        Assert.Contains("t.ContractId != targets[0].ContractId", read);
        Assert.Contains("t.Fields != targets[0].Fields", read);
        Assert.Contains("t.PositionId <= 0", read);
        Assert.Contains("tx.IsolationLevel != IsolationLevel.Snapshot", read);
        Assert.Contains("CASE WHEN (requested.mask & 30)<>0 THEN p.formulas END", read);
        Assert.Contains("AND ((requested.mask & 93)=0 OR c.locked=0)", read);
        Assert.Contains("AND ((requested.mask & 96)=0 OR ISNULL(p.out_of_kp,0)=0)", read);
        Assert.Contains("WithSchema32Eligibility(template)", read);
        Assert.Contains("SqlInteger.ReadInt64(reader, 19) != position", read);
        Assert.Contains("reader.GetInt32(16) != (int)targets[0].Fields", read);
        Assert.Contains("allowIneligible: allowOwnedSummaryIneligible", read);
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
