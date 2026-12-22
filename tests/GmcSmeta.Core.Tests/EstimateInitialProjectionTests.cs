using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateInitialProjectionTests
{
    [Fact]
    public void ColdOpenPreparesBeforeBindingAndKeepsOneCompletePublication()
    {
        var view = AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var preparation = view.IndexOf("EstimateRowViewIndex.PrepareInitialProjection", StringComparison.Ordinal);
        var publication = view.IndexOf("rowsPublished = SetDocument", StringComparison.Ordinal);
        Assert.True(preparation >= 0 && publication > preparation);
        var publish = view.Split("private bool SetDocument(", StringSplitOptions.None)[1]
            .Split("private void PublishEstimateMoney(", StringSplitOptions.None)[0];
        Assert.Contains("!token.IsCancellationRequested && visit == _scopedEstimateVisit", publish);
        Assert.Contains("initialProjection: initialOwnerCurrent ? initialProjection : null", publish);
        var filter = view.Split("private bool ApplyFilterCore(", StringSplitOptions.None)[1]
            .Split("private void ShowPendingKpPriceReadback()", StringSplitOptions.None)[0];
        Assert.Contains("CanPrepareInitialEstimateProjection()", filter);
        Assert.Contains("initialProjection.Matches(index, display.Rows, _collapsedSectionIds,", filter);
        Assert.Contains("initialProjection.Visible", filter);
        Assert.Contains("index.BuildVisibleDocumentRows(", filter);
        Assert.Single(filter.Split("EstimateGridRowUpdates.PublishFull(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void ColdViewportIsAnIndependentPassiveLayerUntilCompletePublication()
    {
        var xaml = AppResourceSource.ReadSource("EstimateView.xaml");
        var layer = xaml.Split("x:Name=\"InitialEstimateViewport\"", StringSplitOptions.None);
        Assert.Equal(2, layer.Length);
        var viewport = layer[1].Split("/>", StringSplitOptions.None)[0];
        Assert.Contains("IsHitTestVisible=\"False\"", viewport);
        Assert.Contains("IsEnabled=\"False\"", viewport);
        Assert.Contains("IsReadOnly=\"True\"", viewport);
        Assert.Contains("EnableRowVirtualization=\"True\"", viewport);
        Assert.Contains("EnableColumnVirtualization=\"True\"", viewport);
        Assert.DoesNotContain("Первые строки · смета загружается", xaml);
        var columns = AppResourceSource.ReadSource("EstimateView.OpeningViewport.cs");
        Assert.Contains("EstimateGrid.Columns.Where(IsVisible).OrderBy(column => column.DisplayIndex)", columns);
        Assert.Contains("CellTemplate = template.CellTemplate", columns);
        Assert.Contains("Binding = text.Binding, ElementStyle = text.ElementStyle", columns);
        Assert.Contains("FitEstimateColumnWidths(visible", columns);
        var code = AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var worker = code.IndexOf("EstimateRowViewIndex.PrepareInitialViewport(initial.Rows", StringComparison.Ordinal);
        var full = code.IndexOf("EstimateRowViewIndex.PrepareUnpublished(initial.Rows", StringComparison.Ordinal);
        Assert.True(worker >= 0 && full > worker);
        Assert.Contains("!preparation.IsCompleted", code);
        Assert.Contains("GridViewportOffsets.FindViewport(EstimateScrollViewer())", code);
        Assert.Contains("TableRowHeightPolicy.Minimum(EstimateGrid.FontSize)", code);
        Assert.Contains("ClearInitialEstimateViewport(request)", code);
        var clear = code.Split("private void ClearInitialEstimateViewport(", StringSplitOptions.None)[1]
            .Split("private bool CanPrepareInitialEstimateProjection()", StringSplitOptions.None)[0];
        Assert.Contains("request is not null && request != _initialEstimateViewportRequest", clear);
        var unbind = clear.IndexOf("InitialEstimateViewport.ItemsSource = null", StringComparison.Ordinal);
        var stillCleared = clear.IndexOf("if (_initialEstimateViewportRequest is null)", StringComparison.Ordinal);
        Assert.True(unbind >= 0 && stillCleared > unbind); // the bind can reenter UI callbacks
        var show = code.Split("private void ShowInitialEstimateViewport(", StringSplitOptions.None)[1]
            .Split("private void ClearInitialEstimateViewport(", StringSplitOptions.None)[0];
        Assert.Contains("InitialEstimateViewport.ItemsSource", show);
        Assert.DoesNotContain("EstimateGrid.ItemsSource", show);
        Assert.DoesNotContain("_estimate =", show);
        Assert.DoesNotContain("_publishedEstimateRevision", show);
    }

    [Fact]
    public void OrdinaryColdKpMayPreviewBeforeWriteWitnessesButCannotPublishEditableRows()
    {
        var scoped = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        int data = scoped.IndexOf("(document, metadata) = EstimateReader.ReadSqlDocumentAsync", StringComparison.Ordinal);
        int owner = scoped.IndexOf("Workspace.ReadDocumentMetadata", data, StringComparison.Ordinal);
        int preview = scoped.IndexOf("openingReady?.Invoke(document, metadata, cursor)", owner, StringComparison.Ordinal);
        int witness = scoped.IndexOf("SqlContractDiscountCommand.CaptureInSnapshot", owner, StringComparison.Ordinal);
        Assert.True(owner > data && preview > owner && witness > preview);
        Assert.Contains("IsStage: false, StageRest: false, IsKpArchived: false", scoped[owner..preview]);
        var ui = AppResourceSource.ReadSource("EstimateView.xaml.cs");
        int early = ui.IndexOf("await Task.WhenAny(readTask, opening.Task)", StringComparison.Ordinal);
        int show = ui.IndexOf("ShowInitialEstimateViewport(request, initial, viewport)", early, StringComparison.Ordinal);
        int join = ui.IndexOf("await Task.WhenAll(readTask, PrepareOpeningAsync())", show, StringComparison.Ordinal);
        int publish = ui.IndexOf("rowsPublished = SetDocument", join, StringComparison.Ordinal);
        Assert.True(show > early && join > show && publish > join);
        Assert.Contains("!readTask.IsFaulted && !readTask.IsCanceled", ui[early..show]);
        Assert.Contains("!ReferenceEquals(preparedDocument, loaded.Estimate)", ui[join..publish]);
        Assert.Contains("IsCompletedContinuationOf(attachFloor)", ui[early..show]);
    }

    [Theory]
    [InlineData(0, 38, 0)]
    [InlineData(30, 38, 0)]
    [InlineData(308, 38, 14)]
    [InlineData(309, 38, 15)]
    [InlineData(1118, 38, 44)]
    public void OpeningViewportUsesVisibleRowsAndFourSpare(double height, double chrome, int rows) =>
        Assert.Equal(rows, EstimateRowViewIndex.OpeningViewportRowBudget(height, chrome));

    [Fact]
    public void OpeningViewportUsesTheActualActTreeRowHeight()
    {
        Assert.Equal(15, EstimateRowViewIndex.OpeningViewportRowBudget(311, 0, 31));
        Assert.Equal(0, EstimateRowViewIndex.OpeningViewportRowBudget(311, 0, 0));
    }

    [Theory]
    [InlineData(12)]
    [InlineData(44)]
    public void ColdViewportMatchesTheFirstFullVisibleRowsButKeepsItsOwnSmallPrefix(int rowBudget)
    {
        static EstimateRow Row(int id, int system, RowKind kind, int depth, int? parent = null, bool area = false) =>
            new(kind, depth, id, id, parent is not null, id.ToString(), $"text{id}", "шт",
                1m, 10m, 10m, null, false, "")
            { SystemId = system, ParentPositionId = parent, IsAreaSummary = area };
        EstimateRow[] rows =
        [
            Row(1, 1, RowKind.System, 0), Row(2, 1, RowKind.Position, 1),
            Row(3, 3, RowKind.System, 0) with { Amount = 123456m },
            Row(4, 3, RowKind.Position, 1, area: true) with
                { PurchasePrice = 4m, WorkPrice = 5m, Note = "Примечание", Basis = "Код", AreaManual = 2.5 },
            Row(5, 3, RowKind.Position, 2, parent: 4), Row(6, 3, RowKind.Position, 1),
            Row(7, 3, RowKind.Position, 2, parent: 6),
            ..Enumerable.Range(8, 200).Select(id => Row(id, 3, RowKind.Position, 1))
        ];
        var folded = new HashSet<int> { 1 };
        var expanded = new HashSet<int> { 4 };
        var unpublished = EstimateRowViewIndex.PrepareUnpublished(rows, true, default);
        var full = EstimateRowViewIndex.PrepareInitialProjection(unpublished, rows, new(folded), new(expanded), true, default);
        var preview = EstimateRowViewIndex.PrepareInitialViewport(rows, folded, expanded, true, rowBudget, default);
        Assert.Equal(rowBudget, preview.Count);
        static string[] Cells(EditableEstimateRow row) =>
            [row.DisplayNum, row.Name, row.Unit, row.PreviewQtyText, row.PreviewPriceText, row.DisplayAmountText,
             row.PreviewPurchaseText, row.PreviewWorkText, row.DisplayWorkAmountText, row.Note, row.Basis,
             row.AreaUnitDisplay, row.AreaTotalDisplay];
        var display = preview.Select(row => row.CreateDisplay(true)).ToArray();
        Assert.Equal(full.Visible.Take(rowBudget).SelectMany(Cells), display.SelectMany(Cells));
        Assert.True(display.Single(row => row.Name == "text5").IsSub);
        Assert.DoesNotContain(display, row => row.Name is "text2" or "text7");
        Assert.Empty(EstimateRowViewIndex.PrepareInitialViewport(rows.Skip(4).ToArray(), folded, expanded, true, rowBudget, default));
        Assert.Throws<OperationCanceledException>(() => EstimateRowViewIndex.PrepareInitialViewport(
            rows, folded, expanded, true, rowBudget, new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(2500)]
    [InlineData(10000)]
    public void ColdViewportCrossesLargeCollapsedSectionWithoutFormattingHiddenRows(int hiddenRows)
    {
        static EstimateRow Row(int id, int system, RowKind kind) =>
            new(kind, kind == RowKind.System ? 0 : 1, id, id, false, id.ToString(), $"text{id}", "шт",
                1m, 10m, 10m, null, false, "") { SystemId = system };
        var next = hiddenRows + 2;
        EstimateRow[] rows =
        [
            Row(1, 1, RowKind.System),
            ..Enumerable.Range(2, hiddenRows).Select(id => Row(id, 1, RowKind.Position)),
            Row(next, next, RowKind.System),
            ..Enumerable.Range(next + 1, 100).Select(id => Row(id, next, RowKind.Position))
        ];
        var folded = new HashSet<int> { 1 };
        const int budget = 24;
        var preview = EstimateRowViewIndex.PrepareInitialViewport(rows, folded, new HashSet<int>(), true, budget, default);
        Assert.Equal(budget, preview.Count);
        Assert.Equal("text1", preview[0].Source.Name);
        Assert.Equal($"text{next}", preview[1].Source.Name);
        Assert.Equal(Enumerable.Range(next + 1, budget - 2).Select(id => $"text{id}"),
            preview.Skip(2).Select(row => row.Source.Name));
    }

    [Fact]
    public void FullFoldedProjectionKeepsAuthoritativeIndicesAndRejectsChangedOptions()
    {
        static EstimateRow Row(int id, int system, RowKind kind, int depth, int? parent = null, bool area = false) =>
            new(kind, depth, id, id, parent is not null, id.ToString(), $"text{id}", "шт",
                1m, 10m, 10m, null, false, "")
            { SystemId = system, ParentPositionId = parent, IsAreaSummary = area };
        EstimateRow[] rows =
        [
            Row(1, 1, RowKind.System, 0), Row(2, 1, RowKind.Position, 1),
            Row(3, 3, RowKind.System, 0), Row(4, 3, RowKind.Position, 1, area: true),
            Row(5, 3, RowKind.Position, 2, parent: 4), Row(6, 3, RowKind.Position, 1),
            Row(7, 3, RowKind.Position, 2, parent: 6)
        ];
        var folded = new HashSet<int> { 1 };
        var expanded = new HashSet<int> { 4 };
        var unpublished = EstimateRowViewIndex.PrepareUnpublished(rows, false, default);
        var plan = EstimateRowViewIndex.PrepareInitialProjection(unpublished, rows, new(folded), new(expanded), true, default);

        Assert.Equal([1, 3, 4, 5, 6], plan.Visible.Select(r => r.Id));
        Assert.True(plan.Visible[0].IsCollapsed);
        Assert.False(plan.Visible[1].IsCollapsed);
        Assert.Same(unpublished[1], plan.Index.ByPositionId[2]);
        Assert.Same(unpublished[6], plan.Index.ByPositionId[7]);
        Assert.Same(rows[4], plan.Visible[3].Source);
        Assert.True(plan.Matches(plan.Index, rows, folded, expanded, true));
        Assert.False(plan.Matches(plan.Index, rows.ToArray(), folded, expanded, true));
        Assert.False(plan.Matches(new(unpublished), rows, folded, expanded, true));
        Assert.False(plan.Matches(plan.Index, rows, folded, expanded, false));
        Assert.False(plan.Matches(plan.Index, rows, folded, new HashSet<int>(), true));
        folded.Clear();
        Assert.False(plan.Matches(plan.Index, rows, folded, expanded, true));
        Assert.Throws<OperationCanceledException>(() => EstimateRowViewIndex.PrepareInitialProjection(
            unpublished, rows, folded, expanded, true, new CancellationToken(canceled: true)));
    }
}
