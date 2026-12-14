namespace GmcSmeta.Core.Tests;

public sealed class SummarySupplierColumnSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void MixedSuppliersAreNotAnEditableFakeNameOrImplicitClear()
    {
        var source = Source("EstimateView.CostSummary.cs");
        Assert.Contains("m.SupplierMixed |= !string.Equals(m.Supplier, r.Supplier, StringComparison.Ordinal)", source);
        Assert.Contains("row.SupplierMixed && text.Trim().Length == 0", source);
        var rows = Source("EstimateView.CostSummary.Rows.cs");
        Assert.Contains("SupplierRaw = r.SupplierMixed ? \"\" : r.Supplier", rows);
        Assert.Contains("SupplierMixed = supplierMixed", rows);
    }

    [Fact]
    public void SupplierEditUsesDisplayedSnapshotAndSharedBatchWriter()
    {
        var source = Source("EstimateView.CostSummary.cs");
        Assert.Contains("row.MemberIds.Any(id => id <= 0)", source);
        Assert.Contains("private bool SummaryWriteReady => _scopedReadNonce is null && _visibleEstimateMode == \"summary\"", source);
        Assert.Contains("_visibleEstimateMode != \"summary\" || !ActiveEstimateWriter()", source);
        var start = source.IndexOf("private Task SummaryCommitAsync", StringComparison.Ordinal);
        var stop = source.IndexOf("// ------------------------------------------------------------------ markup", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && stop > start);
        var commit = source[start..stop];
        Assert.Contains("QueueSummaryCellAsync(column, ids, text, revision)", commit);
        Assert.Contains("SqlServerCostOperations.SetSupplierBatch(", commit);
        Assert.Contains("_sqlConnectionString, _contractId, ids, text.Trim(), expected", commit);
    }
}
