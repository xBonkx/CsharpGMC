namespace GmcSmeta.Core.Tests;

public sealed class TrashSelectionButtonsSourceTests
{
    [Fact]
    public void SelectionReloadAndMutationEndRefreshBothModesWithoutChangingWriteRoutes()
    {
        var source = AppResourceSource.ReadSource("TrashWindow.xaml.cs");
        var ctor = source[source.IndexOf("internal TrashWindow(", StringComparison.Ordinal)..
            source.IndexOf("private async Task SafeReloadAsync()", StringComparison.Ordinal)];
        var initial = ctor.IndexOf("TrashGrid.SelectionChanged += (_, _) => RefreshSelectionButtons();", StringComparison.Ordinal);
        var scoped = ctor.IndexOf("System.Windows.Controls.ToolTipService.SetShowOnDisabled(RestoreButton, true);", StringComparison.Ordinal);
        Assert.True(scoped >= 0 && initial > scoped);
        Assert.Contains("}\n        TrashGrid.SelectionChanged", ctor.ReplaceLineEndings("\n"));
        var reload = source[source.IndexOf("private async Task SafeReloadAsync()", StringComparison.Ordinal)..
            source.IndexOf("private void RefreshSelectionButtons()", StringComparison.Ordinal)];
        Assert.Contains("_revision = snapshot.Revision;", reload);
        Assert.Contains("_loadCancellation = null;\n            RefreshSelectionButtons();", reload.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("IsEnabled = _scopedNonce is null && hasData", reload);
        var end = source[source.IndexOf("private void EndMutation()", StringComparison.Ordinal)..
            source.IndexOf("private async void Restore_Click(", StringComparison.Ordinal)];
        Assert.Contains("_mutationBusy = false;\n        TrashGrid.IsEnabled = true;\n        RefreshSelectionButtons();", end.ReplaceLineEndings("\n"));
        Assert.Equal(4, source.Split("if (!LegacyAdmissionCurrent || !_canWrite || !IsLoaded", StringSplitOptions.None).Length - 1);
        Assert.Contains("BlockUncertainCommit()", source);
        Assert.Contains("SqlServerTrash.Restore(_connectionString, id, revision)", source);
        Assert.Contains("SqlServerTrash.Forget(_connectionString, id, revision)", source);
    }

    [Fact]
    public void ButtonsUseTheSameReadinessAndSelectionAsExistingClickGuards()
    {
        var source = AppResourceSource.ReadSource("TrashWindow.xaml.cs");
        var refresh = source[source.IndexOf("private void RefreshSelectionButtons()", StringComparison.Ordinal)..
            source.IndexOf("private bool CanSelectBatch(", StringComparison.Ordinal)].ReplaceLineEndings("\n");
        Assert.Contains("var ready = _canWrite && IsLoaded && ScopedReadCurrent && _loadCancellation is null && !_mutationBusy &&\n            !_commitUncertain;", refresh);
        Assert.Contains("ApplySelectionButtons(ready);", refresh);
        Assert.Contains("RestoreButton.IsEnabled = ForgetButton.IsEnabled = ready && LegacyAdmissionCurrent &&\n                !string.IsNullOrWhiteSpace(_revision) && TrashGrid.SelectedItems.Count == 1 &&\n                TrashGrid.SelectedItem is Row;", refresh);
        var cursor = refresh.IndexOf("ready = ready && _scopedDisplayedCursor is { IsPartial: false };", StringComparison.Ordinal);
        var restore = refresh.IndexOf("CanSelectScoped(row, forget: false) || CanSelectRestoreBatch(selected)", StringComparison.Ordinal);
        var forget = refresh.IndexOf("CanSelectScoped(row, forget: true) || CanSelectBatch(selected)", StringComparison.Ordinal);
        Assert.True(cursor >= 0 && restore > cursor && forget > cursor);
        Assert.Contains("_scopedDisplayedCursor is not { IsPartial: false } shown", source);
        Assert.Contains("_scopedDisplayedCursor is not { IsPartial:false } shown", source);
        Assert.Contains("if(forget?!CanSelectBatch(selected):!CanSelectRestoreBatch(selected)) return;", source);
    }

    [Fact]
    public void ScopedPresentationNeverCopiesAnUnboundedOrUnusableSelection()
    {
        var source = AppResourceSource.ReadSource("TrashWindow.xaml.cs");
        var present = source[source.IndexOf("private void PresentScopedSelection(bool ready)", StringComparison.Ordinal)..
            source.IndexOf("private bool CanSelectBatch(", StringComparison.Ordinal)].ReplaceLineEndings("\n");
        Assert.Contains("items.Count == 1 && items[0] is Row only && IsProtected(only)", present);
        Assert.Contains("if (items.Count > 1)", present);
        Assert.Contains("Math.Max(SqlTrashForgetCommand.OrdinaryBatchLimit,", present);
        Assert.Contains("Math.Max(SqlServerTrash.StageForgetChainLimit, SqlStageRestoreCommand.RestoreBatchLimit)", present);
        Assert.Contains("var canCheckBatch = ready && _scopedFullId == 0 &&\n                (items.Count <= limit || !rows.Skip(limit).Any());", present);
        Assert.Equal(1, present.Split("ToArray()", StringSplitOptions.None).Length - 1);
        Assert.Contains("if (canCheckBatch) selected = rows.ToArray();", present);
        Assert.Contains("multiple = canCheckBatch ? selected.Length > 1 : rows.Skip(1).Any();", present);
        Assert.Contains("hasProtected = canCheckBatch ? selected.Any(IsProtected) : rows.Any(IsProtected);", present);
        Assert.DoesNotContain("Take(", present);
    }
}