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

    private SqlTotalsArticle? PlainTotalsClientArticle(string key, string column) => column == "sell"
        ? key switch
        {
            "trans" => SqlTotalsArticle.TransportAmount,
            "pnr" => SqlTotalsArticle.PnrAmount,
            "smr" when _scopedTotalsGridOriginal?.SmrMode.Value is "sum" => SqlTotalsArticle.SmrAmount,
            _ => null
        }
        : null;

    private static string? PlainTotalsClientKey(string field) => field switch
    {
        "transport_amount" => "trans",
        "pnr_amount" => "pnr",
        "smr_amount" => "smr",
        _ => null
    };

    private bool IsPlainTotalsClientAmount(TotalsRow row, string column) =>
        PlainTotalsClientArticle(row.Key, column) is not null && _scopedReadNonce is not null &&
        _doc is { Kind: "kp", IsStage: false } && _scopedTotalsGridOriginal is { LegalOwner: null, StageGroup: false };

    private TotalsTransportInput? CaptureTotalsTransportInput(DataGrid grid, TotalsRow row, DataGridColumn column)
    {
        if (!IsPlainTotalsClientAmount(row, column.SortMemberPath) || _scopedTotalsGridOriginal is not { } original ||
            PlainTotalsClientArticle(row.Key, column.SortMemberPath) is not { } article) return null;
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
            ReferenceEquals(row, grid.CurrentCell.Item) && ReferenceEquals(column, grid.CurrentCell.Column));
    }

    private Task TotalsCommitAsync(string key, string column, string field, decimal? value, string input,
        TotalsTransportInput? transport)
    {
        if (!TotalsSnapshotReady || _costTotalsData is not { } data) return Task.CompletedTask;
        if (transport is not null)
        {
            try
            {
                var command = SqlTotalsArticleCommand.CreateOwnedSchema32(_scopedReadNonce!, transport.Original,
                    Guid.NewGuid(), _scopedSession, new Dictionary<SqlTotalsArticle, decimal?> { [transport.Article] = value });
                return SubmitScopedCellAsync(SqlWriteExecutor.Prepare(command.Intent, command), [], "Итоги", field, input,
                    ownerBeforeAdmission: () => ReferenceEquals(transport, _totalsTransportInput) && transport.Current());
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
        command.Intent.Changes is [{ Target: { Entity: SqlWriteEntity.Contract, Field: "transport_amount" or "pnr_amount" or "smr_amount" } change }] &&
        PlainTotalsClientKey(change.Field) is { } key && PlainTotalsClientArticle(key, "sell") is not null;

    // The parent ACK did not publish the Totals grid. Use the native article from the
    // completed bind, not a formatted row, the selection, or the parent's readback.
    private bool TotalsTransportHistoryPublished((SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step) =>
        IsVisibleTotalsTransportHistory(step.Command) && !_detached && IsLoaded && IsVisible && IsEnabled &&
        TotalsPanel.IsVisible && !_totalsLoading && !_totalsBindingIncomplete && !_totalsProjection.IsPending &&
        !_serverConflict && !_saveAwaitingReadback && _saveError is null && !_refreshing &&
        !string.IsNullOrEmpty(_totalsRevision) && _totalsRevision == _serverRevision &&
        _costTotalsData is not null && _scopedTotalsGridOriginal is { } original && original.ContractId == _contractId && original.Locked.Value is false &&
        ReferenceEquals(_totalsFeedOwner, _scopedCursor) && _totalsPublishedCursor is { } published &&
        published.IsCompletedContinuationOf(_scopedCursor) && _totalsFeedObserved?.IsCompletedContinuationOf(published) == true &&
        _totalsFeedKinds?.Contains(step.Command.Adapter.Kind) == true &&
        step.Command.Adapter is SqlTotalsArticleCommand article && article.MatchesReadbackOwner(original) &&
        step.Result.Receipt?.Changes is [var change] && change.Target.Id == original.ContractId &&
        SqlTotalsArticlePolicy.TryFind(change.Target.Field, out var changedArticle) &&
        changedArticle is SqlTotalsArticle.TransportAmount or SqlTotalsArticle.PnrAmount or SqlTotalsArticle.SmrAmount &&
        (changedArticle != SqlTotalsArticle.SmrAmount || original.SmrMode.Value is "sum") &&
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

        internal void ApplyPresentation(TotalsRow next)
        {
            GridPresentationPatch.Apply(this, next, PresentationProperties,
                property => PropertyChanged?.Invoke(this, new(property)));
        }
    }
}
