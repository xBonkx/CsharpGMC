namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryFirstPaintSourceTests
{
    [Fact]
    public void NativeReadAndOneCanonicalFormatterGateTheReadOnlyGridAndItsFinancialPublication()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var load = source.Split("private async Task LoadCostSummaryAsync")[1].Split("private void SummaryFillSystemFilter")[0];
        Assert.Single(load.Split("RunOwnedSchema32OnWorker").Skip(1));
        Assert.Contains("checkpoint.HistoryLost || !checkpoint.Cursor.IsCompletedContinuationOf(displayed)", load);
        Assert.Contains("previewCancel?.Cancel();", load);
        Assert.Contains("if (!ReadCurrent()) return;", load);
        Assert.Contains("if (!ScopedReadCurrent(snapshot.Cursor)) return;", load);
        Assert.Contains("ReferenceEquals(snapshot.Data, opening.Data)", load);
        Assert.Contains("ReferenceEquals(snapshot.Cursor, opening.Cursor)", load);
        Assert.Contains("ReferenceEquals(snapshot.Prepared!.Result.Rows, opening.Rows)", load);
        Assert.Contains("ReferenceEquals(snapshot.Cursor, _scopedSummaryCursor)", load);
        var bind = load.IndexOf("BindOpeningRows(grid, prefix, Live, lease.Undo, Complete", StringComparison.Ordinal);
        var confirmed = load.IndexOf("var snapshot = await read;", bind, StringComparison.Ordinal);
        var publish = load.IndexOf("PublishLoadedSummary(snapshot.Data", confirmed, StringComparison.Ordinal);
        Assert.True(bind >= 0 && confirmed > bind && publish > confirmed);
        Assert.Contains("ClearSummaryOpening();", load[publish..]);
        var show = load[load.IndexOf("SummaryOpening? opening = null;", StringComparison.Ordinal)..confirmed];
        Assert.Contains("ReadCurrent() && OpeningContextCurrent(offered.Cursor)", show);
        Assert.Contains("ReferenceEquals(grid, SummaryGrid) && _costSummaryData is null", show);
        Assert.Contains("nonce is not null ? ScopedReadCurrent(result)", load);
        Assert.Contains("CostFinancialSnapshot.CanReuse(conn, contract, cachedSummary, cachedRevision, before)", load);
        var endFence = load.IndexOf("before != await SqlServerDatabase.RevisionAsync", StringComparison.Ordinal);
        Assert.True(endFence > 0 && load.IndexOf("rows => offer.TrySetResult((data, null, rows))", endFence, StringComparison.Ordinal) > endFence);
        Assert.DoesNotContain("PublishSummaryEvidence", show);
        Assert.DoesNotContain("_summaryRevision =", show);
        Assert.Contains("canPreview ? StartProjection : null", load);
        Assert.Contains("await early.ConfigureAwait(false)", load);
        Assert.Contains("request.IsCurrent && version == currentVersion", AppResourceSource.ReadSource("EstimateView.CostTabQueue.cs"));
        var cancel = source.Split("private void CancelSummaryRead()")[1].Split("private void InvalidateCostSummary()")[0];
        Assert.Contains("_summaryLoadRequest.Cancel();", cancel);
        Assert.Contains("ClearSummaryOpening();", cancel);
        var read = AppResourceSource.ReadSource("EstimateView.ScopedSummaryFeed.cs");
        var borrow = read.IndexOf("retained?.BorrowSummary(conn, nonce, contract, locked, checkpoint)", StringComparison.Ordinal);
        var data = read.IndexOf("var summary = source?.Data ?? SqlServerCostSummary.Summary(", StringComparison.Ordinal);
        var owner = read.IndexOf("document.Id != contract", data, StringComparison.Ordinal);
        var ready = read.IndexOf("displayReady?.Invoke(summary,borrowedAmounts,raw);", owner, StringComparison.Ordinal);
        var proof = read.IndexOf("ReadScopedSummaryNumbers(conn, tx", ready, StringComparison.Ordinal);
        Assert.True(borrow >= 0 && data > borrow && owner > data && ready > owner && proof > ready);
    }

    [Fact]
    public void ExactRangeUsesCanonicalPricedHeadersAndTheSameLiveRowsBeforeIndexing()
    {
        var build = AppResourceSource.ReadSource("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("owned.IsOwner(data)", build);
        Assert.Contains("BuildSummaryProjection(Input(null, labels), token, firstRows, firstPaintRows, aggregateReady,groupWorkLeaves)", build);
        Assert.Contains("options.Mode is \"kp\" or \"sup\" or \"same\"", build);
        Assert.Contains("var checkedPrefix = native is not null", build);
        Assert.Contains("input.SystemIds is null || input.CheckedOpeningPicker", build);
        Assert.Contains("saleRanges || input.SearchIndex?.OwnsOpening(data, input.Labels, token) == true", build);
        Assert.Contains("if (checkedPicker) options = OpeningSummaryOptions(data, options, token)", build);
        Assert.Contains("SummarySystemSelection.ReconcilePicker(data, options.Systems, token)", build);
        Assert.Contains("SameSummaryProjectionOptions(options, original.RequestedOptions)", build);
        Assert.Contains("options.Systems.Count == 0 || checkedPicker && options.Mode == \"kp\" && options.Sort == \"sell\"", build);
        Assert.Contains("!options.MissingOnly && string.IsNullOrWhiteSpace(options.Search)", build);
        Assert.Contains("prefix is not null && input.Mode == \"kp\" && plain ? native : null", build);
        Assert.Contains("group.AppendRows(built, collapsed, ref stripe, token, prefix is not null || headerBuilder is not null || groupWorkLeaves is not null ? CollectFirstRow : null)", build);
        Assert.Contains("opening ?? BuildSummaryProjection", build);
        Assert.Contains("var bySystem = retained is null && ranges is null ? rows.ToLookup", build);
        Assert.Contains("AddRow(SummaryRowFromGroup(", build);
        Assert.Contains("var delta=removable?.Build();", build);
        Assert.Contains("removable?.Add(member);", build);
        Assert.Contains("var groupAmounts = delta?.Amounts ?? AccumulateSummaryGroup(records);", build);
        Assert.Contains("AddRow(SummaryRowFromGroup(id, null, title, records, groupAmounts, collapsed))", build);
        Assert.Contains("AddVisibleTotals(groupAmounts.MaterialCost, groupAmounts.MaterialSell, groupAmounts.WorkCost, groupAmounts.WorkSell);", build);
        Assert.Contains("if (!sumVisible) return;", build);
        Assert.Contains("totMCost += mc; totMSell += ms;", build);
        Assert.Contains("totWCost += wc; totWSell += ws;", build);
        Assert.Contains("built.Add(live);", build);
        Assert.Contains("CollectFirstRow(live);", build);
        Assert.Contains("if (cacheTemplates && retained is null) kpGroups", build);
        Assert.DoesNotContain("SummaryFirstPaintRow", build);
    }

    [Fact]
    public void RealViewportUsesMeasuredHeightAndNeverResetsTheConfirmedCollection()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("OpeningGridRows.MeasuredViewportBudget(grid)", source);
        Assert.Contains("OpeningGridRows.RowHeightBound(grid)", source);
        Assert.Contains("var firstPaintRows = previewView is null ? 0 : MeasuredBudget()", source);
        Assert.Contains("OpeningGridRows.TryTrimToViewport(grid, mounted, Live)", source);
        Assert.Contains("if (!(grid.RowHeight > 0) && Live()", source); // fixed-height path remains measured directly
        var common = AppResourceSource.ReadSource("OpeningGridRows.cs");
        Assert.Contains("TableRowHeightPolicy.Minimum(grid.FontSize)", common);
        Assert.Contains("OpeningViewportRowBudget(viewport.ActualHeight, 0, RowHeightBound(grid))", common);
        Assert.Contains("adaptive && !(grid.RowHeight > 0) && grid.IsVisible && !TryTrimToViewport(grid, visible, Owns)", common);
        Assert.Contains("GridViewportOffsets.VisibleItems(grid).Count()", common);
        Assert.Contains("source.Count > shown + 4", common);
        Assert.Contains("GridViewportOffsets.FindScrollViewer(grid)?.VerticalOffset != 0", common);
        Assert.Contains("if (!Owns()) return false; // ItemsSource notification", common);
        Assert.Contains("SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options)", source);
        Assert.Contains("firstPaintRows, openingPicker: true", source);
        Assert.Contains("SameSummaryProjectionOptions(snapshot.Prepared!.RequestedOptions, CaptureSummaryProjectionOptions())", source);
        Assert.Contains("_summarySystemOptions = SummarySystemSelection.PickerSystems(data)", source);
        Assert.Contains("new EstimateGridRowUpdates.BatchRows<SummaryRow>(rows), measuredPrefix: budget", source);
        Assert.Contains("mounted: source => lease.Source = source", source);
        var mounted = common.IndexOf("mounted?.Invoke(visible);", StringComparison.Ordinal);
        var attach = common.IndexOf("grid.ItemsSource = visible;", StringComparison.Ordinal);
        Assert.True(mounted >= 0 && attach > mounted);
        Assert.Contains("lease.ViewChanged && lease.Source is not null && ReferenceEquals(grid.ItemsSource, lease.Source)", source);
        Assert.Contains("_summaryOpening is { Source: not null } opening", source);
        Assert.Contains("ReferenceEquals(opening.Source, SummaryGrid.ItemsSource)) return true", source);
        Assert.Contains("GridViewportOffsets.KeyedView.Capture(grid, CostViewportKey)", source);
        Assert.Contains("RestoreResolvedAnchor(grid, resolved, Owns)", AppResourceSource.ReadSource("GridViewportOffsets.cs"));
        Assert.DoesNotContain("prefix.Take(budget)", source);
        Assert.Contains("ReferenceEquals(opening.Rows, built) && ReferenceEquals(expectedSource, opening.Source)", source);
        Assert.Contains("new EstimateGridRowUpdates.BatchRows<SummaryRow>(rows)", source);
        var panel = AppResourceSource.ReadSource("EstimateSummaryPanel.xaml");
        Assert.Contains("x:Name=\"SummaryGrid\"", panel);
        Assert.DoesNotContain("SummaryFirstPaintOverlay", panel);
        Assert.DoesNotContain("SummaryFirstPaintItems", panel);
    }
}
