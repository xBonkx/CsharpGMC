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
        Assert.Contains("initialProjection.Matches(index, display.Rows, InitialCollapsedSections(),", filter);
        Assert.Contains("initialProjection.Visible", filter);
        Assert.Contains("index.BuildVisibleDocumentRows(", filter);
        Assert.Single(filter.Split("EstimateGridRowUpdates.PublishFull(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void ColdViewportIsTheRealCheckedEstimateGridUntilCompletePublication()
    {
        var xaml = AppResourceSource.ReadSource("EstimateView.xaml");
        Assert.DoesNotContain("InitialEstimateViewport", xaml);
        var code = AppResourceSource.ReadSource("EstimateView.xaml.cs");
        Assert.Contains("BindOpeningRows(EstimateGrid, rows, Owns", code);
        Assert.Contains("EstimateGridRowUpdates.CreateSource", code);
        Assert.Contains("mounted: source => opening.Source = source", code);
        Assert.Contains("OpeningGridRows.TryTrimToViewport(EstimateGrid, source, Owns)", code);
        Assert.Contains("rowHeight: OpeningGridRows.RowHeightBound(EstimateGrid)", code);
        Assert.Contains("source.Count > shown + 4", AppResourceSource.ReadSource("OpeningGridRows.cs"));
        Assert.Contains("ReferenceEquals(offered.Cursor, loaded.ScopedCursor)", code);
        Assert.Contains("offered.MatchesProjection(initialProjection)", code);
        Assert.Contains("ReferenceEquals(Visible, plan.Visible)", code);
        Assert.Contains("ReferenceEquals(opening.Document, document)", code);
        Assert.Contains("ReferenceEquals(opening.Cursor, cursor)", code);
        int ready = code.IndexOf("_publishedEstimateRevision = identityChanged", StringComparison.Ordinal);
        Assert.True(ready >= 0 && code.IndexOf("CompleteInitialEstimateViewport(request, loaded.Estimate", ready, StringComparison.Ordinal) > ready);
        Assert.Contains("_initialEstimateOpening is not null && IsOneShotEstimateShortcut", AppResourceSource.ReadSource("EstimateView.Undo.cs"));
        Assert.Contains("if (_initialEstimateOpening is not null) { e.Handled = true; return; }", AppResourceSource.ReadSource("EstimateView.TemporaryView.cs"));
    }

    [Fact]
    public void AllPhysicalKpRolesMayPreviewRealBaseRowsButCannotPublishEditableRows()
    {
        var scoped = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        int data = scoped.IndexOf("(document, metadata) = EstimateReader.ReadSqlDocumentAsync", StringComparison.Ordinal);
        int owner = scoped.IndexOf("Workspace.ReadDocumentMetadata", data, StringComparison.Ordinal);
        int preview = scoped.IndexOf("openingReady?.Invoke(document, metadata, cursor)", owner, StringComparison.Ordinal);
        int witness = scoped.IndexOf("SqlContractDiscountCommand.CaptureInSnapshot", owner, StringComparison.Ordinal);
        Assert.True(owner > data && preview > owner && witness > preview);
        Assert.Contains("metadata.Kind == \"kp\"", scoped[owner..preview]);
        Assert.Contains("document.ContractId == _contractId && metadata.Id == _contractId", scoped[owner..preview]);
        Assert.DoesNotContain("IsKpArchived: false", scoped[owner..preview]);
        Assert.Contains("!checkpoint.HistoryLost", scoped[owner..preview]);
        var ui = AppResourceSource.ReadSource("EstimateView.xaml.cs");
        int early = ui.IndexOf("await Task.WhenAny(readTask, opening.Task)", StringComparison.Ordinal);
        int show = ui.IndexOf("ShowInitialEstimateViewportAsync(request, initial, cursor, viewport", early, StringComparison.Ordinal);
        int join = ui.IndexOf("await Task.WhenAll(readTask, PrepareOpeningAsync())", show, StringComparison.Ordinal);
        int publish = ui.IndexOf("rowsPublished = SetDocument", join, StringComparison.Ordinal);
        Assert.True(show > early && join > show && publish > join);
        Assert.Contains("!readTask.IsFaulted && !readTask.IsCanceled", ui[early..show]);
        Assert.Contains("!ReferenceEquals(preparedDocument, loaded.Estimate)", ui[join..publish]);
        Assert.Contains("IsCompletedContinuationOf(attachFloor)", ui[early..show]);
        Assert.Contains("MatchesDocumentIdentity(previewMetadata)", ui[early..show]);
        Assert.Contains("cursor is null && localRevisionAtStart == _serverRevision", ui[early..show]);
        Assert.Contains("readTask.IsCompletedSuccessfully && cursor is null", ui[early..show]);
        Assert.Contains("measuredPrefix: measured", ui[early..join]);
    }

    [Fact]
    public void ColdKpSearchRetainsOnlyTheSameReadOnlyOwnerAndStopsObsoleteTail()
    {
        var code = AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var search = code.Split("private void EstimateSearch_TextChanged", StringSplitOptions.None)[1]
            .Split("internal void FocusPositionFromSearch", StringSplitOptions.None)[0];
        Assert.Contains("ColdEstimateOpeningCurrent(opening)", search);
        Assert.Contains("opening.ViewChanged = true;", search);
        Assert.True(search.IndexOf("return;", StringComparison.Ordinal) < search.IndexOf("ClearInitialEstimateViewport();", StringComparison.Ordinal));
        var opening = code.Split("private bool ColdEstimateOpeningCurrent", StringSplitOptions.None)[1]
            .Split("internal void CompleteInitialEstimateViewport", StringSplitOptions.None)[0];
        Assert.Contains("opening.Visit == _scopedEstimateVisit && _estimate is null && _rows.Count == 0", opening);
        Assert.Contains("ReferenceEquals(opening.Source, EstimateGrid.ItemsSource)", opening);
        Assert.Contains("EstimateGrid.IsReadOnly && opening.OwnerCurrent()", opening);
        Assert.Contains("Active() && !opening.ViewChanged && visitCurrent()", opening);
        Assert.Contains("|| KeepChanged()", opening);
        Assert.Contains("mounted.SequenceEqual(plan.Visible.Take(mounted.Count)", code);
        Assert.Contains("ReferenceEquals(changedOpening.Document, loaded.Estimate) && ReferenceEquals(changedOpening.Cursor, loaded.ScopedCursor)", code);
        Assert.Contains("!loaded.FeedHistoryLost", code);
        Assert.Contains("ViewportOwnerCurrent(allowSearch: true)", code);
        Assert.Contains("allowChangedSearch: offered.ViewChanged", code);
        Assert.Contains("string.Equals(query, EstimateSearch.Text, StringComparison.Ordinal)", code);

        var worker = AppResourceSource.ReadSource("EstimateView.SearchIndex.cs");
        Assert.Contains("!token.IsCancellationRequested && ColdEstimateOpeningCurrent(opening)", worker);
        Assert.Contains("index.Match(query, cancel.Token)", worker);
        Assert.Contains("request.IsCurrent && Current() && string.Equals(query, EstimateSearch.Text", worker);
        Assert.Contains("_estimateSearchIndex = index;", worker);
        Assert.Contains("preserveReferenceAnchor: _initialEstimateOpening is { ViewChanged: true }", code);
        Assert.Contains("RestoreReferenceAnchorDeferred(grid, anchors, canRestore)", AppResourceSource.ReadSource("EstimateGridRowUpdates.cs"));
        Assert.Contains("anchors?.Current?.Item as EditableEstimateRow, anchors?.Top?.Item as EditableEstimateRow", AppResourceSource.ReadSource("EstimateGridRowUpdates.cs"));
        Assert.Contains("Map(currentAnchor), Map(topAnchor)", AppResourceSource.ReadSource("EstimateSelectionRestore.cs"));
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

    [Fact]
    public void LargeKpKeepsIdenticalOpeningObjectsWithoutWorkerNotificationsOrCrossOwnerReuse()
    {
        static EstimateRow Row(int id, RowKind kind) =>
            new(kind, kind == RowKind.System ? 0 : 1, id, id, false, id.ToString(), $"P{id}", "шт",
                2m, 12.31m, 24.62m, null, false, "") { SystemId = 1 };
        EstimateRow[] rows = [Row(1, RowKind.System), ..Enumerable.Range(2, 2600).Select(i => Row(i, RowKind.Position))];
        var entries = EstimateRowViewIndex.PrepareInitialViewport(rows, new HashSet<int>(), new HashSet<int>(), true, 24, default);
        var prefix = new EstimateRowViewIndex.OpeningPrefix(rows, entries, true);
        int changes = 0;
        foreach (var item in prefix.Rows) item.PropertyChanged += (_, _) => changes++;
        var all = EstimateRowViewIndex.PrepareUnpublished(rows, true, default, prefix);
        var plan = EstimateRowViewIndex.PrepareInitialProjection(all, rows, [], [], true, default, prefix);
        Assert.Equal(2601, plan.Visible.Count);
        Assert.True(prefix.Rows.SequenceEqual(plan.Visible.Take(24), ReferenceEqualityComparer.Instance));
        Assert.Same(rows[^1], plan.Visible[^1].Source);
        Assert.Equal(0, changes);
        Assert.NotSame(prefix.Rows[1], EstimateRowViewIndex.PrepareUnpublished(rows.ToArray(), true, default, prefix)[1]);
        Assert.Throws<OperationCanceledException>(() => EstimateRowViewIndex.PrepareUnpublished(rows, true, new(true), prefix));
    }

    [Theory]
    [InlineData(12)]
    [InlineData(44)]
    public void FirstSearchViewportKeepsExactlyTheFilteredNativeRowsAndTheirOriginalOrdinals(int budget)
    {
        EstimateRow Row(int ordinal, int id, int system, string name, RowKind kind = RowKind.Position, int? parent = null, bool area = false) =>
            new(kind, kind == RowKind.System ? 0 : parent.HasValue ? 2 : 1, ordinal, id, parent.HasValue,
                id.ToString(), name, "шт", 1m, 12m, 12m, null, false, "")
            { SystemId = system, ParentPositionId = parent, IsAreaSummary = area };
        var rows = new List<EstimateRow> { Row(0, 1, 1, "Скрытая система", RowKind.System) };
        for (var i = 0; i < 2500; i++) rows.Add(Row(rows.Count, i + 10, 1, i % 2 == 0 ? "Клапан" : "Шумоглушитель"));
        rows.Add(Row(rows.Count, 3000, 2, "Открытая система", RowKind.System));
        rows.Add(Row(rows.Count, 3001, 2, "Воздуховод", area: true));
        rows.Add(Row(rows.Count, 3002, 2, "Клапан комплект", parent: 3001));
        for (var i = 0; i < 150; i++) rows.Add(Row(rows.Count, 3100 + i, 2, i % 2 == 0 ? "Клапан" : "Решётка"));
        var index = new EstimateSearchIndex(rows);
        var matched = index.Match("клапан", default);
        HashSet<int> folded = [1], expanded = [3001];
        var prefix = EstimateRowViewIndex.PrepareSearchOpeningViewport(rows, matched, folded, expanded, true, budget, default);
        Assert.Equal(budget, prefix.Count);
        Assert.All(prefix, row => Assert.Same(rows[row.Ordinal], row.Source));
        var opening = new EstimateRowViewIndex.OpeningPrefix(rows, prefix, false);
        var changes = 0;
        foreach (var row in opening.Rows) row.PropertyChanged += (_, _) => changes++;
        var actual = EstimateRowViewIndex.PrepareUnpublished(rows, false, default, opening);
        var plan = EstimateRowViewIndex.PrepareInitialProjection(actual, rows, folded, expanded, true, default, opening, matched, "клапан", index);
        var baselineRows = EstimateRowViewIndex.PrepareUnpublished(rows, false, default);
        var baseline = new EstimateRowViewIndex(baselineRows).BuildVisibleDocumentRows(
            EstimateViewProjection.Apply(rows, "клапан"), rows, folded.Contains, expanded, true, true, false, false);
        Assert.Equal(baseline.Select(row => row.Source), plan.Visible.Select(row => row.Source));
        Assert.Equal(baseline.Select(row => row.IsCollapsed), plan.Visible.Select(row => row.IsCollapsed));
        Assert.True(opening.Rows.SequenceEqual(plan.Visible.Take(budget), ReferenceEqualityComparer.Instance));
        Assert.Same(index, plan.SearchIndex);
        Assert.Equal(0, changes);
        Assert.True(plan.Matches(plan.Index, rows, folded, expanded, true, "КЛАПАН клапан"));
        Assert.False(plan.Matches(plan.Index, rows, folded, expanded, true, "решётка"));
        Assert.False(plan.Matches(plan.Index, rows, new HashSet<int>(), expanded, true, "клапан"));
        Assert.Empty(EstimateRowViewIndex.PrepareSearchOpeningViewport(rows, matched.Select(r => r with { }).ToArray(),
            folded, expanded, true, budget, default));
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
