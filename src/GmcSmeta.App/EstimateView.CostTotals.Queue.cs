using System.ComponentModel;
using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private readonly GridProjectionSlot _totalsProjection = new();
    private CellWriteBaseline? _totalsCellBaseline;
    private string _totalsCellBaselineRevision = "";

    private sealed record TotalsTransportInput(TotalsRow Row, DataGridColumn Column, SqlTotalsArticleOriginal Original,
        SqlTotalsArticle Article, Func<bool> Current);
    private TotalsTransportInput? _totalsTransportInput;

    // This is a label, never a Totals input, SQL preimage or computed total.
    private sealed record TotalsPendingDisplay(TotalsRow Row);
    private TotalsPendingDisplay? _totalsPendingDisplay;

    private void ClearTotalsPendingDisplay(TotalsPendingDisplay? pending)
    {
        if (!ReferenceEquals(_totalsPendingDisplay, pending)) return;
        _totalsPendingDisplay = null;
        pending?.Row.SetPendingDisplay(null, "");
    }

    private async Task ShowTotalsPendingAsync(Task save, TotalsTransportInput transport, string column,
        decimal? value)
    {
        TotalsPendingDisplay? pending = null;
        // Submit validates the original editor and admits the FIFO before its
        // first suspension. Do not mark an already refused or retired edit.
        if (!save.IsCompleted && transport.Current() && _totalsPendingDisplay is null)
        {
            _totalsPendingDisplay = pending = new(transport.Row);
            transport.Row.SetPendingDisplay(column, (value is decimal amount ? GmcSmeta.Core.Money.Format(amount) : "—") + "  ⏳");
        }
        try { await save; }
        finally
        {
            // Keep the label across the confirmed document reload if the
            // separate Totals read is already in flight. Its bind retires it.
            if (!_totalsLoading || _serverConflict || _saveError is not null)
                ClearTotalsPendingDisplay(pending);
        }
    }

    private SqlTotalsArticle? PlainTotalsArticle(string key, string column) => (key, column) switch
    {
        ("trans", "sell") => SqlTotalsArticle.TransportAmount,
        ("pnr", "sell") => SqlTotalsArticle.PnrAmount,
        ("smr", "sell") when _scopedTotalsGridOriginal?.SmrMode.Value is "sum" => SqlTotalsArticle.SmrAmount,
        ("pnr", "cost") => SqlTotalsArticle.PnrCost,
        ("trans", "cost") => SqlTotalsArticle.TransportCost,
        ("consumables", "cost") => SqlTotalsArticle.ConsumablesCost,
        ("other", "cost") => SqlTotalsArticle.OtherCost,
        ("reserve", "cost") => SqlTotalsArticle.ReserveCost,
        _ => null
    };

    private static (string Key, string Column)? PlainTotalsCell(string field) => field switch
    {
        "transport_amount" => ("trans", "sell"),
        "pnr_amount" => ("pnr", "sell"),
        "smr_amount" => ("smr", "sell"),
        "pnr_cost" => ("pnr", "cost"),
        "transport_cost" => ("trans", "cost"),
        "consumables_cost" => ("consumables", "cost"),
        "other_cost" => ("other", "cost"),
        "reserve_cost" => ("reserve", "cost"),
        _ => null
    };

    private bool IsPlainTotalsAmount(TotalsRow row, string column) =>
        PlainTotalsArticle(row, column) is not null;

    private SqlTotalsArticle? PlainTotalsArticle(TotalsRow row, string column) =>
        _scopedReadNonce is not null && _doc is { Kind: "kp", IsStage: false } &&
        _scopedTotalsGridOriginal is { LegalOwner: null, StageGroup: false } ? PlainTotalsArticle(row.Key, column) : null;

    private TotalsTransportInput? CaptureTotalsTransportInput(DataGrid grid, TotalsRow row, DataGridColumn column)
    {
        if (PlainTotalsArticle(row, column.SortMemberPath) is not { } article ||
            _scopedTotalsGridOriginal is not { } original ||
            !ReferenceEquals(row, grid.CurrentCell.Item) || !ReferenceEquals(column, grid.CurrentCell.Column) ||
            VisualAncestor<DataGridCell>(column.GetCellContent(row)) is not { } cell) return null;
        var source = grid.ItemsSource;
        var document = _estimate;
        var cursor = _scopedCursor;
        var nonce = _scopedReadNonce;
        var session = _scopedSession;
        var visit = _totalsFeedVisit;
        var load = _totalsLoadVersion;
        // Submit sets its own pending flag before calling the admission guard.
        return new(row, column, original, article, () => !_detached && IsLoaded && IsVisible && IsEnabled &&
            TotalsPanel.IsVisible && _visibleEstimateMode == "totals" && !_totalsLoading && !_totalsBindingIncomplete && !_totalsProjection.IsPending &&
            !_serverConflict && !_saveAwaitingReadback && _saveError is null && !_refreshing &&
            visit == _totalsFeedVisit && load == _totalsLoadVersion &&
            _totalsRevision.Length != 0 && _totalsRevision == _serverRevision && _publishedEstimateRevision == _serverRevision &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(cursor, _totalsFeedOwner) &&
            _totalsPublishedCursor is { } published && published.IsCompletedContinuationOf(cursor) &&
            _totalsFeedObserved?.IsCompletedContinuationOf(published) == true &&
            nonce == _scopedReadNonce && session == _scopedSession && original.ContractId == _contractId &&
            ReferenceEquals(original, _scopedTotalsGridOriginal) && _totalsFeedKinds?.Contains(SqlTotalsArticleCommand.FixtureKind) == true &&
            ReferenceEquals(grid, TotalsGrid) && grid.Items.Contains(row) &&
            // WPF can select the destination before it raises CellEditEnding on this cell.
            ReferenceEquals(source, grid.ItemsSource) && cell.IsEditing && ReferenceEquals(cell.DataContext, row) &&
            ReferenceEquals(cell.Column, column) && ReferenceEquals(VisualAncestor<DataGrid>(cell), grid) &&
            cell.Content is System.Windows.FrameworkElement editor && _totalsTransportInput is { } input &&
            ReferenceEquals(editor.Tag, input));
    }

    private Task TotalsCommitAsync(string key, string column, string field, decimal? value, string input,
        TotalsTransportInput? transport)
    {
        if (!TotalsSnapshotReady || _costTotalsData is not { } data) return Task.CompletedTask;
        if (transport is not null)
        {
            try
            {
                var grid = TotalsGrid!;
                var destination = grid.CurrentCell;
                var command = SqlTotalsArticleCommand.CreateOwnedSchema32(_scopedReadNonce!, transport.Original,
                    Guid.NewGuid(), _scopedSession, new Dictionary<SqlTotalsArticle, decimal?> { [transport.Article] = value });
                var save = SubmitScopedCellAsync(SqlWriteExecutor.Prepare(command.Intent, command), [], "Итоги", field, input,
                    ownerBeforeAdmission: () => ReferenceEquals(transport, _totalsTransportInput) && transport.Current() &&
                        grid.CurrentCell.Equals(destination));
                return ShowTotalsPendingAsync(save, transport, column, value);
            }
            catch (Exception ex)
            {
                _cellRecovery.RecordFailure(_cellRecovery.BeginContract(_contractId, field, input, "Итоги"), false, ex.Message);
                SetStatus("Итоги: " + ex.Message, true);
                ScheduleCellRecoveryReport();
                return Task.CompletedTask;
            }
        }
        if (_scopedReadNonce is not null)
            return ApplyScopedArticleAsync(_scopedTotalsGridOriginal, field, value, "Итоги", input);
        return QueueCostTabEdit("totals", "Итоги", _totalEdits, data,
            snapshot => snapshot.PreviewLine(key, column, value),
            (connection, contract, revision) => RequireCostTabSaved(
                SqlServerCostTotals.SaveTotalsField(connection, contract, field, value, revision)),
            _cellRecovery.BeginContract(_contractId, field, input, "Итоги"),
            PublishTotalsCellProjection, revision => _totalsRevision = revision,
            (conn, contract) => SqlServerCostTotals.SummaryAndTotals(conn, contract).Totals,
            (connection, contract, revision, baseline) => new CostTabScopedReceipt(
                SqlServerCostTotals.SaveTotalsField(connection, contract, field, value, revision, baseline)));
    }

    private void PublishTotalsCellProjection(CostTotalsData data)
    {
        _costTotalsData = data;
        _totalsSourceSummary = null;
        _totalsProjection.Schedule(Dispatcher, () =>
        {
            if (!_detached) TotalsShow(preserveRows: true);
        });
    }

    private bool IsVisibleTotalsTransportHistory(SqlWritePreparedCommand command) =>
        _visibleEstimateMode == "totals" && _doc is { Kind: "kp", IsStage: false } &&
        command.Adapter is SqlTotalsArticleCommand && command.Intent.AtomicGroupId is null &&
        command.Intent.Changes is [{ Target: { Entity: SqlWriteEntity.Contract } change }] &&
        PlainTotalsCell(change.Field) is { } cell && PlainTotalsArticle(cell.Key, cell.Column) is not null;

    // The parent ACK did not publish the Totals grid. Use the native article from the
    // completed bind, not a formatted row, the selection, or the parent's readback.
    private bool TotalsTransportHistoryPublished((SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step) =>
        IsVisibleTotalsTransportHistory(step.Command) && !_detached && IsLoaded && IsVisible && IsEnabled &&
        TotalsPanel.IsVisible && !_totalsLoading && !_totalsBindingIncomplete && !_totalsProjection.IsPending &&
        !_serverConflict && !_saveAwaitingReadback && _saveError is null && !_refreshing &&
        !string.IsNullOrEmpty(_totalsRevision) && _totalsRevision == _serverRevision &&
        _costTotalsData is not null && _scopedTotalsGridOriginal is { } original && original.ContractId == _contractId &&
        ReferenceEquals(_totalsFeedOwner, _scopedCursor) && _totalsPublishedCursor is { } published &&
        published.IsCompletedContinuationOf(_scopedCursor) && _totalsFeedObserved?.IsCompletedContinuationOf(published) == true &&
        _totalsFeedKinds?.Contains(step.Command.Adapter.Kind) == true &&
        step.Command.Adapter is SqlTotalsArticleCommand article && article.MatchesReadbackOwner(original) &&
        step.Result.Receipt?.Changes is [var change] && change.Target.Id == original.ContractId &&
        SqlTotalsArticlePolicy.TryFind(change.Target.Field, out var changedArticle) &&
        changedArticle is SqlTotalsArticle.TransportAmount or SqlTotalsArticle.PnrAmount or SqlTotalsArticle.SmrAmount or
            SqlTotalsArticle.PnrCost or SqlTotalsArticle.TransportCost or SqlTotalsArticle.ConsumablesCost or
            SqlTotalsArticle.OtherCost or SqlTotalsArticle.ReserveCost &&
        (changedArticle != SqlTotalsArticle.SmrAmount || original.SmrMode.Value is "sum") &&
        (original.Locked.Value is false || !SqlTotalsArticlePolicy.IsClient(changedArticle)) &&
        change.After.Equals(original.Value(changedArticle));

    private Func<bool> CaptureTotalsTransportHistoryOwner(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step)
    {
        var steps = undo ? _scopedUndo : _scopedRedo;
        var original = _scopedTotalsGridOriginal;
        var owner = _scopedCursor;
        var document = _estimate;
        var visit = _totalsFeedVisit;
        var load = _totalsLoadVersion;
        return () => TotalsTransportHistoryPublished(step) && visit == _totalsFeedVisit && load == _totalsLoadVersion &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor) &&
            ReferenceEquals(original, _scopedTotalsGridOriginal) && steps.Count != 0 &&
            ReferenceEquals(steps[^1].Command, step.Command) && ReferenceEquals(steps[^1].Result, step.Result) &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity;
    }

    public sealed partial class TotalsRow
    {
        private static readonly PropertyInfo[] PresentationProperties =
            typeof(TotalsRow).GetProperties();

        public event PropertyChangedEventHandler? PropertyChanged;

        private string? _pendingColumn;
        private string _pendingDisplay = "";
        public string CostDisplay => _pendingColumn == "cost" ? _pendingDisplay : CostText;
        public string SellDisplay => _pendingColumn == "sell" ? _pendingDisplay : SellText;

        internal void SetPendingDisplay(string? column, string display)
        {
            var previous = _pendingColumn;
            _pendingColumn = column;
            _pendingDisplay = display;
            if (previous == "cost" || column == "cost")
                PropertyChanged?.Invoke(this, new(nameof(CostDisplay)));
            if (previous == "sell" || column == "sell")
                PropertyChanged?.Invoke(this, new(nameof(SellDisplay)));
        }

        internal void ApplyPresentation(TotalsRow next)
        {
            GridPresentationPatch.Apply(this, next, PresentationProperties,
                property => PropertyChanged?.Invoke(this, new(property)));
        }
    }
}
