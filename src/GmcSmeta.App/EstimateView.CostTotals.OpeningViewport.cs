using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed class CheckedTotalsOpening(int version, CostTotalsData data, SqlWriteFeedCursor cursor)
    {
        internal readonly int Version = version;
        internal readonly CostTotalsData Data = data;
        internal readonly SqlWriteFeedCursor Cursor = cursor;
        internal readonly Stack<Action> Undo = new();
        internal ObservableCollection<TotalsRow>? Source;
        internal (decimal Cost, decimal Sell) Subtotals;
        internal bool Complete, Retain;
        internal Func<bool>? FiguresCurrent;
        internal IReadOnlyList<TotalsRow>? PaintedRows;
    }

    private CheckedTotalsOpening? _totalsOpening;

    // Totals scrolls its whole page, rather than a bounded vertical grid.
    // The grid's internal viewport may not be clipped to the actual window.
    private static int TotalsOpeningBudget(EstimateTotalsPanel view)
    {
        var grid = view.TotalsGrid;
        var outer = GridViewportOffsets.FindViewport(view.TotalsScroll);
        var inner = GridViewportOffsets.FindViewport(GridViewportOffsets.FindScrollViewer(grid));
        if (outer is { ActualHeight: > 0 } && inner is not null && outer.IsAncestorOf(inner))
        {
            var top = Math.Max(0, inner.TranslatePoint(new Point(), outer).Y);
            return Math.Max(4, EstimateRowViewIndex.OpeningViewportRowBudget(outer.ActualHeight, top,
                OpeningGridRows.RowHeightBound(grid)));
        }
        return OpeningGridRows.MeasuredViewportBudget(grid);
    }

    private async Task<SqlServerCostTotals.OwnedTotals> ReadTotalsWithOpeningAsync(
        Task<SqlServerCostTotals.OwnedTotals> read, Task<(CostTotalsData Data, SqlWriteFeedCursor Cursor)> offer,
        EstimateTotalsPanel view, Func<bool> owner, SqlWriteFeedCursor floor, int version, CancellationToken token)
    {
        try
        {
            await Task.WhenAny(read, offer);
            if (!offer.IsCompletedSuccessfully || read.IsCompleted) return await read;
            var (data, cursor) = offer.Result;
            var grid = view.TotalsGrid;
            bool Current() => !token.IsCancellationRequested && owner() && !read.IsFaulted && !read.IsCanceled &&
                cursor.IsCompletedContinuationOf(floor) &&
                (!read.IsCompletedSuccessfully || !read.Result.HistoryLost &&
                    ReferenceEquals(data, read.Result.Totals) && ReferenceEquals(cursor, read.Result.Cursor));
            if (!Current() || grid.ItemsSource is not null) return await read;
            if (TotalsOpeningBudget(view) == 0)
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded, token);
            var budget = TotalsOpeningBudget(view);
            if (!Current() || grid.ItemsSource is not null || budget <= 0) return await read;

            // The producer has a scoped visit with no writer original. Build
            // the same real rows as TotalsShow, with no editable original.
            var (cost, sell) = data.ArticleSubtotals();
            var rows = BuildTotalsRows(data, cost, sell);
            if (rows.Any(row => row.CostEditable || row.SellEditable)) return await read;
            var opening = _totalsOpening = new(version, data, cursor) { Subtotals = (cost, sell) };
            bool Live() => ReferenceEquals(opening, _totalsOpening) && Current();
            var paint = BindOpeningRows(grid, rows, Live, opening.Undo,
                () => Task.FromResult<IReadOnlyList<TotalsRow>>(rows), () => opening.Retain,
                measuredPrefix: budget, mounted: source => opening.Source = source,
                interacted: () => SupersedeAcceptedColdView("totals", grid));

            bool SameSource() => ReferenceEquals(grid.ItemsSource, opening.Source) &&
                opening.Source is not null && ReferenceEquals(view, TotalsView);
            bool Painting() => Live() && SameSource();
            if (Painting())
            {
                // These are exact totals, not a financial preview from an
                // unconfirmed local edit. Roll them back if the read fails.
                var held = (Cost: view.TotalsTileCostValue.Text, Caption: view.TotalsTileSellCaption.Text,
                    Sell: view.TotalsTileSellValue.Text, Margin: view.TotalsTileMarginValue.Text, Color: view.TotalsTileMarginValue.Foreground);
                opening.Undo.Push(() =>
                {
                    if (opening.Retain) return;
                    if (SameSource()) view.TotalsTileCostValue.Text = held.Cost;
                    if (SameSource()) view.TotalsTileSellCaption.Text = held.Caption;
                    if (SameSource()) view.TotalsTileSellValue.Text = held.Sell;
                    if (SameSource()) view.TotalsTileMarginValue.Text = held.Margin;
                    if (SameSource()) view.TotalsTileMarginValue.Foreground = held.Color;
                });
                if (RenderTotalsTiles(data, view, cost, sell, Painting))
                {
                    var painted = TileImage();
                    opening.PaintedRows = rows;
                    opening.FiguresCurrent = () => SameSource() && TileImage() == painted;
                }
                (string, string, string, string, System.Windows.Media.Brush) TileImage() =>
                    (view.TotalsTileCostValue.Text, view.TotalsTileSellCaption.Text, view.TotalsTileSellValue.Text,
                        view.TotalsTileMarginValue.Text, view.TotalsTileMarginValue.Foreground);
            }
            opening.Complete = await paint;
            return await read;
        }
        catch
        {
            // The SQL worker keeps its physical read slot until it has exited.
            try { await read; } catch { }
            throw;
        }
    }

    // The checked producer supplied the same immutable monetary image twice:
    // first without write authority, now with the SQL article original. Only
    // input permissions/raw edit strings can change on this exact mounted grid.
    private bool TryConfirmTotalsOpening(SqlServerCostTotals.OwnedTotals read, Func<bool> owner)
    {
        if (_totalsOpening is not { Complete: true, Source: { } source, PaintedRows: { } rows,
                FiguresCurrent: { } figures } opening || opening.Version != _totalsLoadVersion || read.HistoryLost ||
            !ReferenceEquals(read.Cursor, opening.Cursor) || !ReferenceEquals(read.Totals, opening.Data) ||
            _totalsPendingDisplay is not null || _totalsProjection.IsPending || TotalsGrid is not { } grid ||
            !owner() || !figures() || !source.SequenceEqual(rows, ReferenceEqualityComparer.Instance)) return false;
        bool Current() => ReferenceEquals(opening, _totalsOpening) && owner() && figures() && source.Count == rows.Count;
        var lines = opening.Data.Lines;
        _totalsShownData = null;
        for (int i = 0; i < lines.Count; i++)
        {
            if (!Current() || !ReferenceEquals(source[i], rows[i])) return false;
            var line = lines[i];
            var (cost, sell, raw) = TotalsArticleInputs(line);
            source[i].ApplyOpeningInputs(cost, sell, raw, TotalsSellInput(line, sell));
        }
        if (!Current() || !source.SequenceEqual(rows, ReferenceEqualityComparer.Instance)) return false;
        _totalsShownSubtotals = opening.Subtotals;
        _totalsShownData = opening.Data;
        TakeAcceptedColdView("totals", grid)?.Restore(grid, CostViewportKey, Current);
        return true;
    }

    public sealed partial class TotalsRow
    {
        private static readonly System.Reflection.PropertyInfo[] OpeningInputProperties =
            typeof(TotalsRow).GetProperties().Where(p => p.Name is nameof(CostEditable) or nameof(SellEditable)
                or nameof(CostRaw) or nameof(SellRaw)).ToArray();

        internal void ApplyOpeningInputs(bool cost, bool sell, string costRaw, string sellRaw)
        {
            if (CostEditable == cost && SellEditable == sell && CostRaw == costRaw && SellRaw == sellRaw) return;
            GridPresentationPatch.Apply(this, new TotalsRow
            {
                CostEditable = cost, SellEditable = sell, CostRaw = costRaw, SellRaw = sellRaw
            }, OpeningInputProperties, property => PropertyChanged?.Invoke(this, new(property)));
        }
    }

    private void ClearTotalsOpening(int version)
    {
        if (_totalsOpening is not { } opening || opening.Version != version) return;
        _totalsOpening = null;
        while (opening.Undo.TryPop(out var release)) release();
    }
}
