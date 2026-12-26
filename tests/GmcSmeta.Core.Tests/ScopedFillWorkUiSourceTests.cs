using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedFillWorkUiSourceTests
{
    [Fact]
    public void FillWorkUsesOneOwnerBoundSnapshotAndTheExistingScopedCellQueue()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
        var work = Read("EstimateView.Work.cs");
        var entry = work[work.IndexOf("private async void FillWork_Click(", StringComparison.Ordinal)..];
        Assert.Contains("await FillScopedWorkAsync(snapshot);", entry);
        Assert.True(entry.IndexOf("await FillScopedWorkAsync(snapshot);", StringComparison.Ordinal) <
            entry.IndexOf("SqlServerCatalog.FillWorkFromCatalogWithReceipt(", StringComparison.Ordinal));
        var menu = Read("EstimateView.DocumentActions.cs");
        Assert.Contains("nav => ScopedFillWorkUnavailableReason(snapshot, nav) is null", menu);
        Assert.Contains("if (!CanStartScopedFillWork(snapshot)", Read("EstimateView.ScopedFillWork.cs"));
        var scoped = Read("EstimateView.ScopedFillWork.cs");
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async", scoped);
        Assert.Contains("SqlFinancialGraphOriginal.Capture(conn, tx, contractId, nonce,", scoped);
        Assert.Contains("estimateCells: shown.Original.Identity.Kind == \"main\"", scoped);
        Assert.Contains("SqlFinancialGraphCommand.SupportsFillWork(_scopedEstimateFinancial.Original)", scoped);
        Assert.Contains("ScopedFillWorkUnavailableReason(snapshot, actionMode !=", menu);
        Assert.Contains("SqlCatalogFillWorkSource.Read(conn, tx, contractId)", scoped);
        Assert.Contains("SqlLinkedFinancialGraph.Same(shown.Original.Graph, original.Graph)", scoped);
        Assert.Contains("SubmitScopedCellAsync", scoped);
        Assert.Contains("ownerBeforeAdmission: OwnerCurrent", scoped);
        Assert.DoesNotContain("SqlServerCatalog.FillWorkFromCatalogWithReceipt", scoped);
    }
}
