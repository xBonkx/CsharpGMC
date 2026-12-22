using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;
using System.Runtime.CompilerServices;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private static SummaryGroupAccumulator AccumulateSummaryGroup(IEnumerable<SummaryRec> rows)
    {
        var amounts = new SummaryGroupAccumulator();
        foreach (var row in rows)
            amounts.Add(row.MCost, row.MSell, row.WCost, row.WSell,
                row.UCost, row.UPrice, row.UWcost, row.UWsell,
                row.UCostDiff, row.UPriceDiff, row.UWcostDiff, row.UWsellDiff,
                row.NoCost, row.NoPrice, row.NowCost, row.NowSell);
        return amounts;
    }
    private sealed record SummaryMoneyDraft(IReadOnlyDictionary<long, CostSummaryRow> Rows, bool Complete, bool FixedDocument);
    // Each admitted burst member owns its own entry; a rejected/late reply may only remove that entry.
    private readonly Dictionary<Guid, SummaryMoneyDraft> _summaryMoneyDrafts = new();
    private readonly GridSearchRequestSlot _summaryMoneyRequest = new();
    private static readonly ConditionalWeakTable<SummaryRow, SummaryRow> SummaryAggregateLabels = new();
    private readonly List<SummaryRow> _summaryPaintedGroups = new();
    private SummaryProjection? _summaryAggregateBaseline;
    private CostMissingPriceIndex? _summaryDisplayMissing;

    private Action<PendingCellOutcome>? WithSummaryAggregate(Action<PendingCellOutcome>? cell,
        SqlWritePreparedCommand prepared, IReadOnlyDictionary<long, CostSummaryRow>? rows)
    {
        if (_summaryAggregateBaseline is not { } baseline || !ReferenceEquals(baseline.AmountSnapshot.Data, _costSummaryData))
            return cell;
        var id = prepared.Intent.OperationId;
        rows ??= new Dictionary<long, CostSummaryRow>();
        var complete = SqlServerCostSummary.CompleteSummaryMoneyScope(prepared.Intent.Changes, rows, out var fixedDocument);
        if (!_summaryMoneyDrafts.TryAdd(id, new(rows, complete, fixedDocument))) return cell;
        RefreshSummaryMoneyDrafts(baseline);
        return outcome =>
        {
            try { cell?.Invoke(outcome); }
            finally
            {
                // Publication/revoke drops the whole batch. Unknown commit stays provisional; never replay.
                if (outcome == PendingCellOutcome.Rejected && _summaryMoneyDrafts.Remove(id) &&
                    ReferenceEquals(baseline, _summaryAggregateBaseline))
                    RefreshSummaryMoneyDrafts(baseline, discardPrevious: true);
            }
        };
    }

    private void ClearSummaryAggregateLabels()
    {
        // Detach first, so a reentrant publication cannot clear a later set of labels.
        var painted = _summaryPaintedGroups.ToArray();
        _summaryPaintedGroups.Clear();
        foreach (var row in painted) SummaryAggregateLabels.Remove(row);
        _summaryDisplayMissing = null;
        foreach (var row in painted) row.NotifyAggregateMoney();
    }

    private void ResetSummaryMoneyDrafts()
    {
        _summaryMoneyRequest.Cancel();
        _summaryMoneyDrafts.Clear();
        _summaryAggregateBaseline = null;
        ClearSummaryAggregateLabels();
    }

    private void PaintSummaryTileValues(SummaryProjection result, CostMissingPriceIndex missing)
    {
        SummaryFillTiles(result.MCost, result.MSell, result.WCost, result.WSell, result.AmountSnapshot.Data,
            result.Amounts, result.Filtered, missing.CountAny(CostMissingPrice.MaterialCost),
            result.Shown, result.AmountSnapshot.Data.Rows.Count);
    }

    private void ShowSummaryMissingCaption() => SummaryUpdateMissingCounts(SummaryMissingSelected().Aggregate(
        CostMissingPrice.None, (mask, key) => mask | SummaryFlag(key)));

    private async void RefreshSummaryMoneyDrafts(SummaryProjection baseline, bool discardPrevious = false)
    {
        using var request = _summaryMoneyRequest.Begin();
        var token = request.Token;
        var data = baseline.AmountSnapshot.Data;
        var grid = SummaryGrid;
        var source = grid?.ItemsSource;
        var visit = _summaryFeedVisit;
        var filter = _summaryTransportFilterVersion;
        var observed = _summaryFeedObserved;
        bool Current() => request.IsCurrent && !_detached && source is not null &&
            _visibleEstimateMode == "summary" && visit == _summaryFeedVisit && filter == _summaryTransportFilterVersion &&
            ReferenceEquals(grid, SummaryGrid) && ReferenceEquals(source, grid!.ItemsSource) &&
            ReferenceEquals(observed, _summaryFeedObserved) && ReferenceEquals(data, _costSummaryData) &&
            ReferenceEquals(baseline, _summaryAggregateBaseline) && _summaryDeferredRows is null;

        if (!Current()) return;
        try
        {
            var drafts = _summaryMoneyDrafts.Values.ToArray();
            var cannotProject = drafts.Length == 0 || drafts.Any(d => !d.Complete);
            if (discardPrevious || cannotProject)
            {
                ClearSummaryAggregateLabels();
                if (Current()) PaintSummaryTileValues(baseline, _summaryMissingIndex);
                if (Current()) ShowSummaryMissingCaption();
                if (cannotProject || !Current()) return;
            }
            var options = CaptureSummaryProjectionOptions();
            var cache = CaptureSummaryPreparationCache();
            var computed = await Task.Run<(PreparedSummaryProjection? View, Dictionary<string, SummaryRow>? Groups, bool SameMembers)>(() =>
            {
                var next = SqlServerCostSummary.OverlaySummaryMoney(data, drafts.Select(d => d.Rows), options.MissingMask,
                    out var sameMembers, token);
                if (next is null) return default;
                var projected = PrepareSummaryProjection(next, options, token, cache);
                // Only monetary labels from the detached projection; never publish its editors, positions or cursors.
                var touched = drafts.SelectMany(d => d.Rows.Keys).ToHashSet();
                var groups = projected.Result.Rows.Where(r => r.IsTotalRow ||
                    (r.IsSystemHeader || r.IsMerged) && r.MemberIds.Any(touched.Contains))
                    .ToDictionary(SummaryRowSequence.Identity, StringComparer.Ordinal);
                return (View: projected, Groups: groups, SameMembers: sameMembers);
            }, token);
            if (!Current() || !SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options)) return;
            ClearSummaryAggregateLabels();
            if (!Current()) return;
            var showTotal = computed.View is not null && computed.SameMembers &&
                (computed.View.Result.Filtered || drafts.All(d => d.FixedDocument));
            if (computed.Groups is not null)
                foreach (var row in grid!.Items.OfType<SummaryRow>())
                {
                    if (!Current()) return;
                    if (!(row.IsSystemHeader || row.IsMerged || row.IsTotalRow && showTotal) ||
                        !computed.Groups.TryGetValue(SummaryRowSequence.Identity(row), out var label)) continue;
                    SummaryAggregateLabels.Add(row, label);
                    _summaryPaintedGroups.Add(row);
                    row.NotifyAggregateMoney();
                }
            if (!Current()) return;
            var missing = _summaryDisplayMissing = computed.View?.Missing ?? _summaryMissingIndex;
            // Under a changing filter, the grid still shows the confirmed cohort until readback.
            // Never quote totals for a different cohort or a guessed contractual sale/SMR.
            if (showTotal && drafts.All(d => d.FixedDocument)) PaintSummaryTileValues(computed.View!.Result, missing);
            else PaintSummaryTileValues(baseline, _summaryMissingIndex);
            if (Current()) ShowSummaryMissingCaption();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            if (!Current()) return;
            ClearSummaryAggregateLabels();
            if (Current()) PaintSummaryTileValues(baseline, _summaryMissingIndex);
            if (Current()) ShowSummaryMissingCaption();
        }
    }

    public sealed partial record SummaryRow
    {
        internal void NotifyAggregateMoney() => NotifyMoneyPreview();
    }

}
