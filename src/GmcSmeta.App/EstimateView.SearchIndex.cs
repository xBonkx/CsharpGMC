using System.Threading;
using System.Threading.Tasks;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private EstimateSearchIndex? _estimateSearchIndex;
    private readonly GridSearchRequestSlot _estimateSearchRequest = new();

    // Measured PERF-040 workload: avoid extra dispatcher work for small
    // documents, cached matches and immediate clear/navigation.
    private const int BackgroundSearchRowThreshold = 2500;

    private bool EstimateSearchIsActive() => !_detached && _visibleEstimateMode == "estimate";

    private void UpdateEstimateSearchActivity(string active)
    {
        if (active != "estimate")
        {
            _estimateSearchTimer?.Stop();
            _estimateSearchRequest.Cancel();
        }
        else if (_searchPending && !_detached)
            _estimateSearchTimer?.Start();
    }

    private async void ApplyPendingSearch()
    {
        _estimateSearchTimer?.Stop();
        _estimateSearchRequest.Cancel();
        if (!EstimateSearchIsActive() || !_searchPending ||
            (_deletePreview ?? _movePreview ?? _estimate) is not { } display) return;
        if (HasActiveEstimateEdit())
        {
            _estimateSearchTimer?.Start();
            return;
        }

        var query = EstimateSearch.Text;
        var index = SearchIndexFor(display.Rows);
        if (display.Rows.Count < BackgroundSearchRowThreshold || index.HasCachedMatch(query))
        {
            ApplyFilter();
            return;
        }

        // Only immutable domain rows and the completed structural map enter
        // the worker. EditableEstimateRow, frozen order and WPF stay on UI.
        var revision = _publishedEstimateRevision;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var prepared = index.ForkForWorker();
        using var request = _estimateSearchRequest.Begin();
        var token = request.Token;
        try
        {
            using var timing = StartupTrace.MeasureElapsed("estimate_search_match_worker");
            await Task.Run(() => prepared.Match(query, token), token);
            if (!request.IsCurrent || !EstimateSearchIsActive() || !_searchPending ||
                contract != _contractId || connection != _sqlConnectionString) return;
            if (!ReferenceEquals(display, _deletePreview ?? _movePreview ?? _estimate) ||
                revision != _publishedEstimateRevision ||
                !string.Equals(query, EstimateSearch.Text, StringComparison.Ordinal) ||
                HasActiveEstimateEdit())
            {
                _estimateSearchTimer?.Start();
                return;
            }

            // Existing projection consumes the cached match, preserving all
            // grouping, fold, stage, selection and optimistic-edit rules.
            _estimateSearchIndex = prepared;
            request.Dispose();
            ApplyFilter();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (request.IsCurrent && EstimateSearchIsActive() && contract == _contractId &&
                connection == _sqlConnectionString && revision == _publishedEstimateRevision &&
                ReferenceEquals(display, _deletePreview ?? _movePreview ?? _estimate) &&
                string.Equals(query, EstimateSearch.Text, StringComparison.Ordinal))
                SetStatus("Смета: ошибка поиска — " + ex.Message, true);
        }
    }


    // No timer or duplicate hierarchy: fill the same raw search cache as the
    // normal editor, only after the native read confirms this mounted owner.
    // The dispatcher still applies fold/selection changes to its live models.
    internal async Task<bool> PrepareLatestOpeningEstimateSearchAsync(long requestId, EstimateDocument document,
        GmcSmeta.Core.Db.SqlWriteFeedCursor? cursor, CancellationToken token)
    {
        if (_initialEstimateOpening is not { ViewChanged: true } opening || opening.Request != requestId ||
            !ReferenceEquals(opening.Document, document) || !ReferenceEquals(opening.Cursor, cursor)) return false;
        bool Current() => !token.IsCancellationRequested && ColdEstimateOpeningCurrent(opening);
        var index = new EstimateSearchIndex(document.Rows);
        while (Current())
        {
            var query = EstimateSearch.Text;
            if (index.HasCachedMatch(query))
            {
                _estimateSearchIndex = index;
                return true;
            }
            using var request = _estimateSearchRequest.Begin();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, request.Token);
            try
            {
                await Task.Run(() => index.Match(query, cancel.Token), cancel.Token);
                if (request.IsCurrent && Current() && string.Equals(query, EstimateSearch.Text, StringComparison.Ordinal))
                {
                    _estimateSearchIndex = index;
                    return true;
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        return false;
    }

    private EstimateSearchIndex SearchIndexFor(IReadOnlyList<EstimateRow> rows)
    {
        if (_estimateSearchIndex is null || !ReferenceEquals(_estimateSearchIndex.Rows, rows))
            _estimateSearchIndex = new EstimateSearchIndex(rows);
        return _estimateSearchIndex;
    }
}
