namespace GmcSmeta.Core.Tests;

public sealed class ScopedMaterialsMarkupOwnerTests
{
    private static string Source()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.cs");
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        throw new FileNotFoundException("EstimateView.Materials.cs");
    }

    [Fact]
    public void MenuAndDialogKeepTheirOriginalMaterialsVisitAndDisplayedFilter()
    {
        var source = Source();
        Assert.Contains("scopedMarkup ? CaptureMaterialsMarkupView() : null", source);
        Assert.Contains("MaterialsMarkup_Click, \"List\", markupView", source);
        var capture = source.Split("private Func<bool> CaptureMaterialsMarkupView()")[1]
            .Split("private (MaterialsRow[] Rows")[0];
        foreach (var guard in new[] { "visit == _materialsFeedVisit", "session == _scopedSession",
            "ReferenceEquals(source, MaterialsGrid?.ItemsSource)", "filter == ExportFilter()" })
            Assert.Contains(guard, capture);
        Assert.DoesNotContain("LoadMaterials", capture);
        Assert.DoesNotContain("Rebuild", capture);
        Assert.DoesNotContain("Sql", capture);
        var apply = source.Split("private async Task ApplyScopedMaterialsMarkupAsync()")[1]
            .Split("private async void MaterialsMarkup_Click")[0];
        var dialog = apply.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        Assert.InRange(apply.IndexOf("var viewCurrent = CaptureMaterialsMarkupView();", StringComparison.Ordinal), 0, dialog);
        Assert.InRange(apply.IndexOf("var session = _scopedSession;", StringComparison.Ordinal), 0, dialog);
        Assert.Contains("bool Current() => viewCurrent()", apply);
        Assert.Contains("ownerBeforeAdmission: () => Current() && ScopedMaterialsMarkupSelection()", apply);
        Assert.True(apply.LastIndexOf("_materialsBusy = false", StringComparison.Ordinal) < apply.IndexOf("await Task.Run", StringComparison.Ordinal));
    }

    [Fact]
    public void PendingFilterCannotUseTheStillSelectedRowsBeforeOrDuringSubmission()
    {
        var source = Source();
        var selection = source.Split("private (MaterialsRow[] Rows, long[] Ids)? ScopedMaterialsMarkupSelection(")[1]
            .Split("private async Task ApplyScopedMaterialsMarkupAsync()")[0];
        var chooseRows = selection.IndexOf("var selected = captured ?? GridSelectionScope.Rows", StringComparison.Ordinal);
        Assert.True(chooseRows > 0);
        Assert.Contains("var ids = captured is not null && capturedIds is not null ? capturedIds : MaterialsSelectedIds(selected);", selection);
        Assert.Contains("ReferenceEquals(basis.Cursor, cursor)", selection);
        Assert.Contains("ids.All(id => MatchesScopedMaterialsMarkup(id, basis))", selection);
        foreach (var obsolete in new[] { "_materialsSearchDirty", "_materialsFilterDeferred",
            "_materialsSearchProjection.IsPending", "_materialsViewProjection.IsPending",
            "_materialsProjection.IsPending", "HasGridEdit(grid)" })
            Assert.Contains(obsolete, selection[..chooseRows]);
        // The last call runs after the shared writer marks its own pending ticket.
        Assert.DoesNotContain("ScopedEstimateReady(", selection);
        Assert.DoesNotContain("_pendingWrites", selection);
        Assert.DoesNotContain("MaterialsSearch.Text", selection); // a settled non-empty search remains usable
        var apply = source.Split("private async Task ApplyScopedMaterialsMarkupAsync()")[1]
            .Split("private async void MaterialsMarkup_Click")[0];
        Assert.Equal(4, apply.Split("ScopedMaterialsMarkupSelection()").Length - 1);
        // Only menu construction may use the freshly captured selection.
        // Confirm, worker return and FIFO admission all re-read the live owner.
        Assert.Contains("ScopedMaterialsMarkupSelection(selection,ids)", source);
        Assert.Contains("!current.Rows.SequenceEqual(rows) || !current.Ids.SequenceEqual(markup.Ids)", apply);
        Assert.Contains("!latestSelection.Rows.SequenceEqual(rows) || !latestSelection.Ids.SequenceEqual(markup.Ids)", apply);
        Assert.Contains("ownerBeforeAdmission: () => Current() && ScopedMaterialsMarkupSelection() is { } latest", apply);
        Assert.Contains("latest.Rows.SequenceEqual(rows) && latest.Ids.SequenceEqual(markup.Ids)", apply);
    }
}
