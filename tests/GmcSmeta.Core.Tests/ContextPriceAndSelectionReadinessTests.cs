using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ContextPriceAndSelectionReadinessTests
{
    [Theory]
    [InlineData(false, false, false, false, "rev", true)]
    [InlineData(true, false, false, false, "rev", false)]
    [InlineData(null, false, false, false, "rev", false)]
    [InlineData(false, true, false, false, "rev", false)]
    [InlineData(false, false, true, false, "rev", false)]
    [InlineData(false, false, false, true, "rev", false)]
    [InlineData(false, false, false, false, "", false)]
    [InlineData(false, false, false, false, " ", false)]
    public void PriceLikeRequiresWritableSettledSnapshot(bool? locked, bool conflict,
        bool unsettled, bool detached, string revision, bool expected) =>
        Assert.Equal(expected, PriceLikeBatchPlan.CanStart(locked, conflict, unsettled, detached, revision));

    private static string Source(string directory, string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", directory, file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", directory, file));
    }

    [Fact]
    public void PriceLikeWriterKeepsOriginalRevisionAfterQueueWait()
    {
        var code = Source("GmcSmeta.App", "EstimateView.Cells.cs");
        var start = code.IndexOf("private async Task SavePriceLikeAsync", StringComparison.Ordinal);
        var end = code.IndexOf("private static TextBox? FindTextBox", start, StringComparison.Ordinal);
        var command = code[start..end];
        Assert.Contains("if (!CanStartPriceLike()", command);
        Assert.Contains("var revision = _serverRevision;", command);
        Assert.Contains("AttachSaveCloseGuard();", command);
        // Ревизия и снимок сверяются общей политикой CommandWriteCurrent
        // (revision == _serverRevision && revision == _publishedEstimateRevision).
        Assert.Contains("CommandWriteCurrent(snapshot, revision) || _saveAwaitingReadback", command);
        Assert.Contains("sourceId, field, revision, expectedPlan));", command);
        Assert.Contains("!selectionCurrent() || HasActiveEstimateEdit()", command);
        Assert.Contains("_saveAwaitingReadback = true;", command);
        var sql = Source("GmcSmeta.Core", "Db/SqlServerPriceLike.cs");
        Assert.Contains("if (locked)", sql);
        Assert.Contains("SqlSchemaCompatibility.IsWritablePilot", sql);
        Assert.Contains("IsolationLevel.Serializable", sql);
        Assert.Contains("string.Equals(revision, expectedRevision", sql);
        Assert.Contains("!PriceLikeBatchPlan.PositivePrice(plan.Price)", sql);
        Assert.Contains("!PriceLikeBatchPlan.Matches(expectedPlan, plan)", sql);
        Assert.Contains("o.archived", sql);
    }

    [Fact]
    public void ProcurementMenuRequiresCurrentRealRowsAndAttachment()
    {
        var code = Source("GmcSmeta.App", "ProcurementPane.xaml.cs");
        Assert.Contains("ContextMenuTarget.SelectCellRow<ProcurementPreviewRow>", code);
        Assert.Contains("if (row is null || !CurrentBuyingRow(row))", code);
        Assert.Contains("attachment == _attachmentGeneration", code);
        Assert.Contains("CurrentBuyingRow(row) && CurrentBuyingSelection(selection)", code);
        Assert.Contains("ids.Contains(row.PositionId)", code);
        Assert.Contains("_historyRevision != _revision", code);
        var movement = Source("GmcSmeta.App", "ProcurementPane.MovementFlows.cs");
        Assert.Contains("if (!CurrentBuyingRow(clicked))", movement);
        Assert.Contains("!CurrentBuyingSelection(chosen) || !chosen.Contains(clicked, ReferenceEqualityComparer.Instance)", movement);
        Assert.Contains("operation.BeginWrite()", movement);
    }

    [Fact]
    public void MaterialsMenuPreservesActualSelectionAndExplicitGroupExpansion()
    {
        var code = Source("GmcSmeta.App", "EstimateView.Materials.cs");
        Assert.Contains("ContextMenuTarget.SelectCellRow<MaterialsRow>", code);
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(MaterialsGrid, selection, hit)", code);
        var shared = Source("GmcSmeta.App", "ContextMenuTarget.cs");
        Assert.Contains("GridSelectionScope.IsCurrentRow(grid, hit)", shared);
        Assert.Contains("GridSelectionScope.MatchesRows(grid, selection)", shared);
        // Сбор идентификаторов вынесен в чистую политику MaterialsEditPolicy.
        var policy = Source("GmcSmeta.Core", "Domain/MaterialsEditPolicy.cs");
        Assert.Contains("if (row.IsSystemHeader && !row.IsGroup)", policy);
        Assert.Contains("foreach (var id in row.MemberIds) Add(id);", policy);
        Assert.Contains("row.PositionId > 0 && !row.IsSub", policy);
    }
}
