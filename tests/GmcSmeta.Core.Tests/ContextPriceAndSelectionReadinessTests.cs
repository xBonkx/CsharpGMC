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
        Assert.True(start >= 0);
        var command = code[start..];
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
    public void ScopedMaterialsMenuProjectsSupplierFromImmediatelyCapturedRowsAndKeepsFreshGuards()
    {
        var code = Source("GmcSmeta.App", "EstimateView.Materials.cs");
        var opening = code[code.IndexOf("private void MaterialsGrid_ContextMenuOpening(", StringComparison.Ordinal)..
            code.IndexOf("private static (string Field, string Label)? MaterialsClearField(", StringComparison.Ordinal)]
            .Replace("\r\n", "\n");
        Assert.Contains("var selection = GridSelectionScope.Rows(MaterialsGrid).OfType<MaterialsRow>().ToArray();\n" +
            "        var supplierIds = scoped ? MaterialsEditPolicy.ClearIds(\"supplier\", selection.Select(SelectionRow)) : [];", opening);
        Assert.DoesNotContain("ScopedMaterialsSupplierSelectedIds()", opening);
        Assert.Equal(1, opening.Split("GridSelectionScope.Rows(MaterialsGrid)", StringSplitOptions.None).Length - 1);
        Assert.Contains("MaterialsClearIds(clearField.Value.Field, cell.Column)", opening);
        Assert.Contains("ScopedMaterialsSupplierActionSelection(supplierIds)", opening);
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(MaterialsGrid, selection, hit)", opening);
        Assert.Contains("MaterialsSelectedIds().OrderBy(id => id).SequenceEqual(selectedIds)", opening);
        Assert.Contains("MaterialsClearIds(clear.Field, cell.Column).SequenceEqual(clearIds)", opening);
        Assert.Contains("MaterialsSupplier_Click, \"Building\", supplierCurrent", opening);
    }

    [Fact]
    public void SupplierProjectionKeepsExplicitGroupAndComponentIdsButNeverHeadersOrNonpositiveIds()
    {
        MaterialsSelectionRow[] captured =
        [
            new(true, false, false, false, 1, 100, []),
            new(false, true, false, false, 1, 0, [8, 3, 0, -1, 3]),
            new(false, false, true, false, 1, 7, []),
            new(false, false, false, true, 1, 5, []),
            new(false, false, false, false, 1, 3, []),
            new(false, false, false, false, 1, -3, [])
        ];
        Assert.Equal(new long[] { 3, 5, 7, 8 }, MaterialsEditPolicy.ClearIds("supplier", captured));
        Assert.Empty(MaterialsEditPolicy.ClearIds("supplier", Array.Empty<MaterialsSelectionRow>()));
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
