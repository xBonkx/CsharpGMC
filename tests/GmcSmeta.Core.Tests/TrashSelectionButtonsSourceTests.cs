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

    [Fact]
    public void ScopedBatchClickRejectsOversizedTypedSelectionBeforeSortOrNativeCapture()
    {
        var source = AppResourceSource.ReadSource("TrashWindow.xaml.cs");
        var click = source[source.IndexOf("private async Task SelectScopedBatchAsync", StringComparison.Ordinal)..
            source.IndexOf("private async Task ForgetAsync", StringComparison.Ordinal)].ReplaceLineEndings("\n");
        Assert.Contains("var batchLimit = forget\n            ? Math.Max(SqlTrashForgetCommand.OrdinaryBatchLimit, SqlServerTrash.StageForgetChainLimit)\n            : SqlStageRestoreCommand.RestoreBatchLimit;", click);
        Assert.Contains("bool FitsBatchLimit(int maxRows) => TrashGrid.SelectedItems.Count <= maxRows ||\n            !TrashGrid.SelectedItems.OfType<Row>().Skip(maxRows).Any();", click);
        var guard = click.IndexOf("if (!FitsBatchLimit(batchLimit)) return;", StringComparison.Ordinal);
        var sort = click.IndexOf("var selected=TrashGrid.SelectedItems.OfType<Row>().OrderBy(row=>row.Id).ToArray();", StringComparison.Ordinal);
        var admissible = click.IndexOf("if(forget?!CanSelectBatch(selected):!CanSelectRestoreBatch(selected)) return;", StringComparison.Ordinal);
        var capture = click.IndexOf("CaptureOwnedEntriesAsync", StringComparison.Ordinal);
        Assert.True(guard >= 0 && sort > guard && admissible > sort && capture > admissible);
        Assert.Contains("ReferenceEquals(_scopedDisplayedCursor,shown) &&\n            FitsBatchLimit(selected.Length) &&\n            selected.SequenceEqual(TrashGrid.SelectedItems.OfType<Row>().OrderBy(row=>row.Id));", click);
        Assert.Contains("if(!SameSelection()) return;", click);
        Assert.Contains("==MessageBoxResult.Yes && SameSelection();", click);
        Assert.Contains("if(accepted && (batch is not null||group is not null) && SameSelection())", click);
    }

    [Theory]
    [InlineData(16, 15, 0, true, 0)]
    [InlineData(16, 16, 0, true, 0)]
    [InlineData(16, 17, 0, false, 17)]
    [InlineData(200, 199, 0, true, 0)]
    [InlineData(200, 200, 0, true, 0)]
    [InlineData(200, 201, 0, false, 201)]
    [InlineData(200, 2500, 0, false, 201)]
    [InlineData(200, 10000, 0, false, 201)]
    [InlineData(200, 200, 3, true, 203)]
    [InlineData(200, 201, 3, false, 204)]
    public void TypedSelectionBoundModelStopsAtFirstExcessRowAndIgnoresPlaceholders(
        int limit, int typedRows, int placeholders, bool fits, int expectedScans)
    {
        // Model the LINQ guard separately from the source assertion; this is not WPF timing.
        var items = Enumerable.Repeat<object>(new object(), placeholders)
            .Concat(Enumerable.Range(0, typedRows).Select(id => (object)id)).ToArray();
        var scans = 0;
        IEnumerable<object> Counted()
        {
            foreach (var item in items)
            {
                scans++;
                yield return item;
            }
        }

        Assert.Equal(fits, items.Length <= limit || !Counted().OfType<int>().Skip(limit).Any());
        Assert.Equal(expectedScans, scans);
    }
}