using System.Threading;
using System.Threading.Tasks;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private readonly GridSearchRequestSlot _summarySearchProjection = new();

    // Detached display only: the native source/cursor never becomes the
    // pending image's write authority. Forecasts are keyed by exact projected
    // row reference, and unchanged members by their proved source references.
    internal sealed record SummaryRawProjection(CostSummaryData Source,CostSummaryData Target,SqlWriteFeedCursor Cursor,
        OrdinarySalePublication<CostSummaryRow> Publication,
        IReadOnlyDictionary<CostSummaryRow,OrdinarySaleForecast>? Forecasts=null,IReadOnlySet<long>? Touched=null)
    {
        internal decimal? AmountFor(CostSummaryRow row)=>
            Forecasts?.GetValueOrDefault(row) is {} next ? next.Amount :
            Touched?.Contains(row.Id)==true ? null : Publication.For(Source,Cursor,row)?.Amount;
        internal bool Same(SummaryRawProjection? other)=>other is not null &&
            ReferenceEquals(Source,other.Source) && ReferenceEquals(Target,other.Target) &&
            ReferenceEquals(Cursor,other.Cursor) && ReferenceEquals(Publication,other.Publication) &&
            ReferenceEquals(Forecasts,other.Forecasts) && ReferenceEquals(Touched,other.Touched);
    }

    private SummaryRawProjection? CaptureSummaryRawProjection(CostSummaryData data)
    {
        if(_summaryOrdinarySales is not {} held || held.Nonce!=_scopedReadNonce ||
            !ReferenceEquals(data,_costSummaryData) || _scopedSummaryCursor is not {IsPartial:false} cursor ||
            !ReferenceEquals(_summaryFeedBasis,cursor) || !ReferenceEquals(_scopedSummaryOwner,_scopedCursor) ||
            _serverConflict || _scopedUnresolved is not null || _saveError is not null)return null;
        return new(data,data,cursor,held.Publication);
    }

    private static SummaryRawProjection? SummaryRawForecastProjection(CostSummaryData source,CostSummaryData projected,
        OrdinarySalePublication<CostSummaryRow>? publication,SqlWriteFeedCursor cursor,
        IReadOnlyList<SqlWritePreparedCommand> prepared,CancellationToken token=default,SummaryProjection? opening=null)
    {
        if(publication is null || cursor.IsPartial)return null;
        // The index only locates the original native row. Raw cents still require
        // the publication's real source object, completed cursor and exact writer.
        var originalRows = SummaryFinancialIndex(opening,source)?.Data.Rows ?? source.Rows;
        var forecasts=new Dictionary<CostSummaryRow,OrdinarySaleForecast>(ReferenceEqualityComparer.Instance);
        var touched=new HashSet<long>();
        var byId=prepared.SelectMany(op=>op.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position &&
            c.Target.Field is "qty" or "price").Select(c=>(Id:c.Target.Id,Op:op))).ToLookup(p=>p.Id,p=>p.Op);
        var batch=byId.Count>1 && (!CostRowPreview.HasMatchingIndex(originalRows,SqlServerCostSummary.PreviewRowId) ||
            !CostRowPreview.HasMatchingIndex(projected.Rows,SqlServerCostSummary.PreviewRowId));
        if(batch)
            foreach(var group in byId)
            {
                token.ThrowIfCancellationRequested();
                touched.Add(group.Key);
            }
        var originalById=batch ? CostRowPreview.PrepareUnindexedUniqueLookup(originalRows,touched,SqlServerCostSummary.PreviewRowId,token) : null;
        IReadOnlyDictionary<long,CostSummaryRow?>? projectedById=null;
        var projectedLookupReady=false;
        bool Find(IReadOnlyList<CostSummaryRow> rows,IReadOnlyDictionary<long,CostSummaryRow?>? lookup,long id,out CostSummaryRow? row) =>
            lookup is null ? CostRowPreview.TryGetUniqueById(rows,id,SqlServerCostSummary.PreviewRowId,out row,token) :
                lookup.TryGetValue(id,out row) && row is not null;
        foreach(var group in byId)
        {
            token.ThrowIfCancellationRequested();
            if(!batch)touched.Add(group.Key);
            if(!Find(originalRows,originalById,group.Key,out var before))continue;
            // Do not scan the projected side at all if no original row is unique.
            if(batch && !projectedLookupReady)
            {
                projectedById=CostRowPreview.PrepareUnindexedUniqueLookup(projected.Rows,touched,SqlServerCostSummary.PreviewRowId,token);
                projectedLookupReady=true;
            }
            if(!Find(projected.Rows,projectedById,group.Key,out var after) ||
                before is null || after is null || after.SystemId!=before.SystemId || after.Name!=before.Name ||
                after.Unit!=before.Unit || after.Work || after.Kids || after.Fact || !after.ProcurementIdentityKnown || after.NativeProcurementId is not null ||
                publication.Forecast(source,cursor,before,group.Distinct<SqlWritePreparedCommand>(ReferenceEqualityComparer.Instance).ToArray()) is not {} forecast ||
                after.Qty!=Money.FromDouble(forecast.NativeQty) || after.UPrice!=Money.FromDouble(forecast.NativePrice))continue;
            forecasts[after]=forecast;
        }
        return new(source,projected,cursor,publication,forecasts,touched);
    }
    internal sealed record SummaryProjectionInput(CostSummaryData Data, CostSummarySearchIndex? SearchIndex,
        Dictionary<long, string> Labels, HashSet<long>? SystemIds, string Search, string Mode, string Sort,
        bool MissingOnly, CostMissingPrice MissingMask, HashSet<string> MarkKinds,
        HashSet<long> CollapsedSystems, HashSet<string> CollapsedSuppliers, CostSummaryAmounts.Snapshot? CachedAmounts = null,
        IReadOnlyDictionary<long, SummaryKpGroupProjection>? CachedKpGroups = null,
        CostSummaryAmounts.Snapshot? PreviousAmounts = null, bool CheckedOpeningPicker = false,
        SummaryKpMembership? CachedKpMembership = null, SummaryIndices? OpeningSource = null, SummaryRawProjection? RawSales = null)
    {
        // Document and retail order can open from exact native system ranges before indexing.
        // Text and missing-price filters still require the index.
        internal bool PrepareHeaderRefs { get; init; }
        // Only the detached view worker may prepare a new alternate-view
        // index. A Dispatcher rebuild can reuse the already completed one.
        internal bool PrepareScalarIndex { get; init; }
        internal bool CaptureSupplierGroups { get; init; }
        internal IReadOnlyDictionary<string,SummaryKpGroupProjection>? PreviousSupplierGroups { get; init; }
        internal CostSummarySearchIndex Index => SearchIndex ?? throw new InvalidOperationException("Не подготовлен индекс поиска.");
    }
    internal sealed record SummaryProjection(List<SummaryRow> Rows, decimal MCost, decimal MSell,
        decimal WCost, decimal WSell, bool Filtered, int Shown, CostSummaryAmounts.Snapshot AmountSnapshot,
        IReadOnlyDictionary<long, SummaryKpGroupProjection>? KpGroups = null)
    {
        internal CostSummaryAmounts Amounts => AmountSnapshot.Amounts;
        internal CostSummaryAmounts.Snapshot? IndexedAmounts { get; init; }
        internal AddressedSummaryHeaderRefs? HeaderRefs { get; init; }
        // Physical native rows, separate from Shown (all filter matches, including folded sections).
        internal int? FoldedVisible { get; init; }
        internal SummaryKpMembership? KpMembership { get; init; }
        internal SummarySupplierBranches? SupplierBranches { get; init; }
    }

    // Private templates in displayed sort order, with their native members in document order.
    // Supplier branches use only whole-group Matches/AppendRows, not the positional KP index.
    internal sealed record SummarySupplierBranches(CostSummaryData Data,string Sort,
        IReadOnlyDictionary<string,SummaryKpGroupProjection> Groups);

    // One exact accepted predicate/snapshot, backed by the existing detached
    // group members and amounts (no second matching-row array). Disclosure
    // does not change this membership; marks and all filter options do.
    internal sealed class SummaryKpMembership(SummaryProjectionInput input, int shown,
        IReadOnlyDictionary<long, SummaryKpGroupProjection> groups)
    {
        private readonly CostSummaryData _data = input.Data;
        private readonly SummaryRawProjection? _rawSales=input.RawSales;
        private readonly CostSummarySearchIndex? _index = input.SearchIndex;
        private readonly Dictionary<long, string> _labels = input.Labels;
        private readonly HashSet<long>? _systems = input.SystemIds is { } ids ? new(ids) : null;
        private readonly HashSet<string> _marks = new(input.MarkKinds);
        private readonly string _query = input.Search;
        private readonly bool _missing = input.MissingOnly;
        private readonly CostMissingPrice _mask = input.MissingMask;
        internal readonly int Shown = shown;
        internal readonly IReadOnlyDictionary<long, SummaryKpGroupProjection> Groups = groups;

        internal bool SameRawSales(SummaryRawProjection? next)=>_rawSales is null ? next is null : _rawSales.Same(next);
        internal bool Matches(SummaryProjectionInput next) =>
            SameRawSales(next.RawSales) &&
            ReferenceEquals(_data, next.Data) && ReferenceEquals(_labels, next.Labels) &&
            (ReferenceEquals(_index, next.SearchIndex) || _index is null && _systems is null &&
                !_missing && string.IsNullOrWhiteSpace(_query)) &&
            (_systems is null ? next.SystemIds is null : next.SystemIds is { } ids && _systems.SetEquals(ids)) &&
            _missing == next.MissingOnly && _mask == next.MissingMask && _marks.SetEquals(next.MarkKinds) &&
            GridSearchQuery.EquivalentQueries(_query, next.Search);
    }

    private sealed record SummaryProjectionOptions(string Search, string Mode, string Sort,
        bool MissingOnly, CostMissingPrice MissingMask, HashSet<string> MarkKinds,
        HashSet<long> Systems, HashSet<long> CollapsedSystems, HashSet<string> CollapsedSuppliers);
    private sealed record PreparedSummaryProjection(SummaryProjectionOptions Options, SummaryProjectionInput Input,
        SummaryProjection Result, CostMissingPriceIndex Missing, SummaryProjectionOptions RequestedOptions);

    private PreparedSummaryProjection? _summaryPreparedProjection;
    private CostSummaryAmounts.Snapshot? _summaryPublishedAmounts;
    private IReadOnlyDictionary<long, SummaryKpGroupProjection>? _summaryPublishedKpGroups;
    private SummaryKpMembership? _summaryPublishedKpMembership;
    private long _summaryPublishedKpTemplateCount;

    private SummaryProjectionOptions CaptureSummaryProjectionOptions()
    {
        var chosen = SummaryMissingSelected();
        // With the missing filter off, its menu changes only the caption.
        // Do not invalidate an otherwise identical detached projection.
        var mask = _summaryMissingOn
            ? chosen.Aggregate(CostMissingPrice.None, (value, key) => value | SummaryFlag(key))
            : CostMissingPrice.None;
        var query = SummarySearch?.Text ?? "";
        _summarySearchSystems.UpdateQuery(query);
        _summarySearchSuppliers.UpdateQuery(query);
        return new(query, _summaryMode, _summarySort, _summaryMissingOn, mask,
            SummaryMoneyDisplay.ActiveMarkKinds(_summaryMissingOn,chosen),
            new HashSet<long>(_summarySelectedSystems), _summarySearchSystems.CaptureCollapsed(_collapsedSummarySystems),
            _summarySearchSuppliers.CaptureCollapsed(_collapsedSummarySuppliers));
    }

    private static SummaryProjectionInput MakeSummaryProjectionInput(CostSummaryData data,
        CostSummarySearchIndex? index, Dictionary<long, string> labels, SummaryProjectionOptions options) =>
        new(data, index, labels, SummarySystemSelection.Expand(options.Systems, data.SystemParents),
            options.Search, options.Mode, options.Sort, options.MissingOnly, options.MissingMask,
            options.MarkKinds, options.CollapsedSystems, options.CollapsedSuppliers);

    // All fields in this bundle refer to one immutable accepted snapshot.
    internal sealed record SummaryIndices(CostSummaryData Data, CostSummarySearchIndex Search,
        Dictionary<long, string> Labels, CostMissingPriceIndex Missing);

    private SummaryIndices? CaptureSummaryIndices() =>
        _summaryIndexedData is { } previous && _summarySearchIndex is { } index
            ? new(previous, index, _summaryLabels, _summaryMissingIndex) : null;

    internal static SummaryIndices RefreshSummaryIndices(CostSummaryData data,
        SummaryIndices? previous, CancellationToken token,
        Action<Dictionary<long, string>>? labelsReady = null)
    {
        token.ThrowIfCancellationRequested();
        if (previous is not null && ReferenceEquals(previous.Data, data))
        {
            labelsReady?.Invoke(previous.Labels);
            return previous;
        }
        var sameLabels = previous is not null &&
            ReferenceEquals(previous.Data.Systems, data.Systems) &&
            ReferenceEquals(previous.Data.SystemParents, data.SystemParents);
        var labels = sameLabels ? previous!.Labels :
            SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        labelsReady?.Invoke(labels);
        token.ThrowIfCancellationRequested();
        if (previous is not null && sameLabels && ReferenceEquals(previous.Data.Rows, data.Rows))
            return previous with { Data = data }; // extra-only preview
        if (previous is not null && previous.Data.Rows.Count==data.Rows.Count)
        {
            var index = previous.Search.Refresh(data.Rows, labels, out var sameMissingFlags, token);
            return new(data, index, labels, sameMissingFlags ? previous.Missing : new CostMissingPriceIndex(data.Rows, token));
        }
        var (search,missing)=CostSummarySearchIndex.PrepareWithMissing(data.Rows, labels, token);
        return new(data, search, labels, missing);
    }

    private void PublishSummaryIndices(SummaryIndices indices)
    {
        _summarySearchIndex = indices.Search;
        _summaryLabels = indices.Labels;
        _summaryMissingIndex = indices.Missing;
        _summaryIndexedData = indices.Data;
    }

    private void EnsureSummaryIndices(CostSummaryData data)
    {
        if (_summarySearchIndex is not null && ReferenceEquals(_summaryIndexedData, data)) return;
        PublishSummaryIndices(RefreshSummaryIndices(data, CaptureSummaryIndices(), CancellationToken.None));
    }

    private SummaryProjectionInput CaptureSummaryProjection(CostSummaryData data)
    {
        EnsureSummaryIndices(data);
        return MakeSummaryProjectionInput(data, _summarySearchIndex!, _summaryLabels, CaptureSummaryProjectionOptions()) with
        {
            CachedAmounts = _summaryPublishedAmounts is { } cached && ReferenceEquals(cached.Data, data)
                ? cached : null,
            CachedKpGroups = _summaryPublishedKpGroups,
            CachedKpMembership = _summaryPublishedKpMembership,
            PreviousAmounts = _summaryPublishedAmounts,
            RawSales=CaptureSummaryRawProjection(data),
            CaptureSupplierGroups=_scopedReadNonce is not null,
        };
    }

    // These are detached financial indices/sums/templates, not live grid rows.
    // All worker routes capture the same immutable cache bundle on Dispatcher.
    private sealed record SummaryPreparationCache(SummaryIndices? Indices,
        CostSummaryAmounts.Snapshot? Amounts,
        IReadOnlyDictionary<long, SummaryKpGroupProjection>? Groups, SummaryKpMembership? Membership,
        bool CaptureSupplierGroups=false, SummarySupplierBranches? SupplierBranches=null);

    private SummaryPreparationCache CaptureSummaryPreparationCache() =>
        new(CaptureSummaryIndices(), _summaryPublishedAmounts, _summaryPublishedKpGroups, _summaryPublishedKpMembership,
            _scopedReadNonce is not null, _summaryAggregateBaseline?.SupplierBranches);

    private static bool CanOfferSummaryPrefix(SummaryProjectionOptions options) =>
        options.Mode is "kp" or "sup" or "same";

    private static bool HasNativeSummaryOpeningOwner(CostSummaryData data) =>
        data.Rows is SqlServerCostSummary.OpeningRows owned && owned.IsOwner(data);

    private static SummaryProjectionOptions OpeningSummaryOptions(CostSummaryData data, SummaryProjectionOptions options,
        CancellationToken token = default)
    {
        if (options.Systems.Count == 0) return options;
        var selection = SummarySystemSelection.ReconcilePicker(data, options.Systems, token);
        return ReferenceEquals(selection, options.Systems) ? options : options with { Systems = selection };
    }

    private static PreparedSummaryProjection PrepareSummaryProjection(CostSummaryData data,
        SummaryProjectionOptions options, CancellationToken token, SummaryPreparationCache? cache = null,
        Action<SummaryRow[]>? firstRows = null, int firstPaintRows = 0, bool openingPicker = false, SummaryRawProjection? rawSales=null,
        bool prepareHeaderRefs=false, Action<SummaryRow>? aggregateReady = null, CostSummaryData? confirmedSupplierSource=null,
        IReadOnlySet<long>? groupWorkLeaves=null)
    {
        var requested = options;
        var checkedPicker = openingPicker;
        if (checkedPicker) options = OpeningSummaryOptions(data, options, token);
        var previousAmounts = cache?.Amounts;
        SummaryProjectionInput Input(CostSummarySearchIndex? index, Dictionary<long,string> labels) =>
            MakeSummaryProjectionInput(data, index, labels, options) with
            {
                CachedAmounts = previousAmounts is { } cached && ReferenceEquals(cached.Data, data) ? cached : null,
                CachedKpGroups = cache?.Groups,
                CachedKpMembership = cache?.Membership,
                PreviousAmounts = previousAmounts,
                CheckedOpeningPicker = checkedPicker,
                RawSales=rawSales,
                PrepareHeaderRefs=prepareHeaderRefs || openingPicker,
                PrepareScalarIndex=true,
                CaptureSupplierGroups=cache?.CaptureSupplierGroups==true && aggregateReady is null,
                PreviousSupplierGroups=cache?.SupplierBranches is {} previous && previous.Sort==options.Sort &&
                    ReferenceEquals(previous.Data,confirmedSupplierSource) ? previous.Groups : null,
            };
        SummaryProjection? opening = null;
        var early = firstRows is not null && CanOfferSummaryPrefix(options) &&
            !options.MissingOnly && string.IsNullOrWhiteSpace(options.Search) &&
            (options.Systems.Count == 0 || checkedPicker && options.Mode == "kp" && options.Sort == "sell") &&
            HasNativeSummaryOpeningOwner(data);
        var indices = RefreshSummaryIndices(data, cache?.Indices, token, early ? labels =>
        {
            opening = BuildSummaryProjection(Input(null, labels), token, firstRows, firstPaintRows, aggregateReady,groupWorkLeaves);
        } : null);
        // This exact index was prepared from the captured publication. It can
        // supply a read-only first frame even when its rows have no native
        // system ranges. It is not a SQL original and never lends a range.
        var input = Input(indices.Search, indices.Labels) with { OpeningSource = openingPicker ? indices : null };
        return new(options, input, opening ?? BuildSummaryProjection(input, token, firstRows, firstPaintRows, aggregateReady,groupWorkLeaves), indices.Missing, requested);
    }

    // Called on Dispatcher only after the native read. Rapid input supersedes just the view
    // worker. The original verified projection/indices remain reusable (including A→B→A).
    private async Task<PreparedSummaryProjection?> PrepareLatestOpeningSummaryAsync(
        PreparedSummaryProjection original, Func<bool> ownsView)
    {
        var data = original.Input.Data;
        var cache = new SummaryPreparationCache(new(data, original.Input.Index, original.Input.Labels, original.Missing),
            original.Result.AmountSnapshot, original.Result.KpGroups, original.Result.KpMembership, original.Input.CaptureSupplierGroups);
        while (ownsView())
        {
            var options = CaptureSummaryProjectionOptions();
            if (SameSummaryProjectionOptions(options, original.RequestedOptions)) return original;
            using var request = _summarySearchProjection.Begin();
            try
            {
                var token = request.Token;
                var prepared = await Task.Run(() => PrepareSummaryProjection(data, options, token, cache, openingPicker: true,rawSales:original.Input.RawSales), token);
                if (request.IsCurrent && ownsView() &&
                    SameSummaryProjectionOptions(options, CaptureSummaryProjectionOptions()))
                    return prepared;
            }
            catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
        }
        return null;
    }

    // The cold accepted viewport checks after each CollectionChanged. The
    // selected missing mask is derived solely from the same selected kinds.
    private bool SummaryOptionsStillCurrent(SummaryProjectionOptions old) =>
        old.Search == (SummarySearch?.Text ?? "") && old.Mode == _summaryMode && old.Sort == _summarySort &&
        old.MissingOnly == _summaryMissingOn && (!_summaryMissingOn || old.MarkKinds.SetEquals(SummaryMissingSelected())) &&
        old.Systems.SetEquals(_summarySelectedSystems) &&
        old.CollapsedSystems.SetEquals(_summarySearchSystems.IsSearching ? _summarySearchSystems.SearchCollapsed : _collapsedSummarySystems) &&
        old.CollapsedSuppliers.SetEquals(_summarySearchSuppliers.IsSearching ? _summarySearchSuppliers.SearchCollapsed : _collapsedSummarySuppliers);

    private static bool SameSummaryProjectionOptions(SummaryProjectionOptions options, SummaryProjectionOptions old) =>
        !(options.Search != old.Search || options.Mode != old.Mode || options.Sort != old.Sort ||
            options.MissingOnly != old.MissingOnly || options.MissingMask != old.MissingMask ||
            !options.MarkKinds.SetEquals(old.MarkKinds) || !options.Systems.SetEquals(old.Systems) ||
            !options.CollapsedSystems.SetEquals(old.CollapsedSystems) ||
            !options.CollapsedSuppliers.SetEquals(old.CollapsedSuppliers));

    private bool TryPublishPreparedSummary(CostSummaryData data, bool forceRebind, Func<bool, bool>? continuePublication)
    {
        var prepared = _summaryPreparedProjection;
        _summaryPreparedProjection = null;
        if (prepared is null || !ReferenceEquals(prepared.Input.Data, data)) return false;
        var options = CaptureSummaryProjectionOptions();
        var old = prepared.Options;
        // Indices are financial-snapshot specific even if the user changed view.
        PublishSummaryIndices(new(data, prepared.Input.Index, prepared.Input.Labels, prepared.Missing));
        if (!SameSummaryProjectionOptions(options, old)) return false;
        PublishSummaryProjection(prepared.Input, prepared.Result, forceRebind, continuePublication);
        return true;
    }

    private void CancelSummarySearchProjection()
    {
        if (!_summarySearchProjection.IsPending) return;
        _summarySearchProjection.Cancel();
        if (!_detached) UpdateUndoButtons();
    }

    // Only the captured financial snapshot and detached rows are used off Dispatcher.
    // Other rebuilds (including authoritative write readback) cancel this search.
    private void RequestSummarySearchProjection() => RequestSummarySearchProjection(explicitView: false);

    private async void RequestSummarySearchProjection(bool explicitView)
    {
        _summarySearchDebounce?.Stop();
        CancelSummarySearchProjection();
        var grid = SummaryGrid;
        if (_detached || _visibleEstimateMode != "summary" || _summaryLoading || _summaryBusy ||
            _costSummaryData is not { } data || grid is null ||
            HasGridEdit(grid) || GridEditInteraction.EditingCellContent(grid) is not null) return;
        // A direct deferred-row flush can replace the visible projection without
        // changing the financial snapshot or cancelling this request.
        var itemsSource = grid.ItemsSource;
        var viewGeneration = _summaryViewRestoreGeneration;
        var revision = _summaryRevision;
        var serverRevision = _serverRevision;
        var version = _summaryLoadVersion;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        using var request = _summarySearchProjection.Begin();
        var token = request.Token;
        try
        {
            UpdateUndoButtons();
            if (explicitView) SetStatus("Сводная: подготовка вида…", false);
            // Capture immutable data/caches and detached view options on UI.
            var options = CaptureSummaryProjectionOptions();
            var cache = CaptureSummaryPreparationCache();
            var raw=CaptureSummaryRawProjection(data);
            using var timing = StartupTrace.MeasureElapsed("embedded_summary_search_projection");
            var prepared = await Task.Run(() => PrepareSummaryProjection(data, options, token, cache,rawSales:raw), token);
            if (!CostReadCurrent(request, version, _summaryLoadVersion, contract, connection) ||
                _detached || _visibleEstimateMode != "summary" || _summaryLoading || _summaryBusy ||
                revision != _summaryRevision ||
                !ReferenceEquals(data, _costSummaryData) || !(raw is null?CaptureSummaryRawProjection(data) is null:raw.Same(CaptureSummaryRawProjection(data))) || !_summarySearchDirty ||
                !SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options) ||
                !ReferenceEquals(grid, SummaryGrid) || !ReferenceEquals(itemsSource, grid.ItemsSource) ||
                viewGeneration != _summaryViewRestoreGeneration ||
                HasGridEdit(grid) || GridEditInteraction.EditingCellContent(grid) is not null ||
                (explicitView && (serverRevision != _serverRevision || _summaryCellWorkerActive ||
                    _summaryProjection.IsPending ||
                    !CanPrepareCostViewInBackground("summary", _summaryLoading, _summaryBusy, editing: false)))) return;
            PublishSummaryIndices(new(data, prepared.Input.Index, prepared.Input.Labels, prepared.Missing));
            PublishSummaryProjection(prepared.Input, prepared.Result, forceRebind: true);
            if (explicitView && request.IsCurrent) SetStatus("Сводная: вид обновлён.", false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (CostReadCurrent(request, version, _summaryLoadVersion, contract, connection) &&
                !_detached && _visibleEstimateMode == "summary" && revision == _summaryRevision &&
                ReferenceEquals(data, _costSummaryData))
                SetStatus((explicitView ? "Сводная: ошибка подготовки вида — " : "Сводная: ошибка поиска — ") + ex.Message, true);
        }
        finally
        {
            if (request.IsCurrent)
            {
                request.Dispose();
                if (!_detached)
                {
                    UpdateUndoButtons();
                    // The view was published while this search slot was pending.
                    // Reevaluate the same full-source transfer guard after release.
                    SummaryUpdateTransferButton();
                }
            }
        }
    }

    internal static SummaryProjection BuildSummaryProjection(SummaryProjectionInput input, CancellationToken token,
        Action<SummaryRow[]>? firstRows = null, int firstPaintRows = 0, Action<SummaryRow>? aggregateReady = null,
        IReadOnlySet<long>? groupWorkLeaves=null)
    {
        token.ThrowIfCancellationRequested();
        var data = input.Data;
        var markKinds = input.MarkKinds;
        var raw=ReferenceEquals(input.RawSales?.Target,data)?input.RawSales:null;
        SummaryRec DisplayRec(CostSummaryRow row)
        {
            var record=ToRec(row);
            record.OrdinarySaleCents=raw?.AmountFor(row);
            return record;
        }
        // A template's native rows alone no longer prove its display cents.
        // Keep the existing cached group path only for the exact same raw
        // publication, or for two entirely canonical frames.
        var withinGroupBudget = data.Rows.Count <= 10000;
        var cacheTemplates = input.Mode == "kp" && input.Sort == "kp" && withinGroupBudget;
        var cachedGroups=(input.CachedKpMembership?.SameRawSales(raw) ?? raw is null)?input.CachedKpGroups:null;
        var retained = cacheTemplates && ReferenceEquals(raw,input.RawSales) && firstRows is null && input.CachedKpMembership?.Matches(input) == true
            ? input.CachedKpMembership : null;
        // Each grouping branch consumes the matches exactly once. Count while grouping:
        // a broad active filter must not first allocate/copy a document-sized result list.
        var plain = input.SystemIds is null && !input.MissingOnly && string.IsNullOrWhiteSpace(input.Search);
        var shown = retained?.Shown ?? (plain ? data.Rows.Count : 0);
        var native = data.Rows is SqlServerCostSummary.OpeningRows owned && owned.IsOwner(data) ? owned : null;
        // A sale sort in the KP view is per system, not global. Exact native ranges already
        // partition these immutable rows in stable tie order. No document-wide ToLookup.
        var saleRanges = native is not null && input.Mode == "kp" && input.Sort == "sell" &&
            !input.MissingOnly && string.IsNullOrWhiteSpace(input.Search);
        if (saleRanges && input.SystemIds is { } selected)
            foreach (var id in selected)
            {
                token.ThrowIfCancellationRequested();
                shown += native!.For(id).Count; // selection already includes children, even if a header is absent
            }
        IEnumerable<CostSummaryRow> CountFiltered()
        {
            foreach (var row in input.Index.Filter(input.Search, input.SystemIds, input.MissingOnly,
                input.MissingMask, token, owner: data))
            {
                shown++;
                yield return row;
            }
        }
        var rows = plain ? data.Rows : CountFiltered();

        var built = new List<SummaryRow>();
        decimal totMCost = 0m, totMSell = 0m, totWCost = 0m, totWSell = 0m;
        // A complete plain view uses its authoritative shared amount snapshot
        // below. Only a possibly filtered view needs these visible subtotals.
        var sumVisible = !plain || shown != data.Rows.Count;
        void AddVisibleTotals(decimal mc, decimal ms, decimal wc, decimal ws)
        {
            if (!sumVisible) return;
            totMCost += mc; totMSell += ms;
            totWCost += wc; totWSell += ws;
        }
        int stripe = 0;
        Dictionary<long, SummaryKpGroupProjection>? kpGroups = null;
        var supplierGroups = input.CaptureSupplierGroups && input.Mode=="sup" && input.RawSales is null &&
            withinGroupBudget ? new Dictionary<string,SummaryKpGroupProjection>(StringComparer.Ordinal):null;
        var headerBuilder=input.PrepareHeaderRefs && cacheTemplates && plain ? new AddressedSummaryHeaderBuilder():null;
        // Detached ordinary KP projections retain their existing safe order;
        // alternate modes require the exact native owner. Group and sort the
        // actual members before emitting any row, never a provisional header.
        var ordinaryKpPrefix = plain && input.Mode == "kp" && input.Sort == "kp" &&
            input.CollapsedSystems.Count == 0 && cachedGroups is null;
        // An active filter must consume all real matches before grouping and
        // sorting, but only the first viewport needs row formatting up front.
        var checkedPrefix = native is not null && input.Mode is "kp" or "sup" or "same" &&
            (plain || (input.SystemIds is null || input.CheckedOpeningPicker) &&
                (saleRanges || input.SearchIndex?.OwnsOpening(data, input.Labels, token) == true));
        var indexedPrefix = input.OpeningSource is { } source && ReferenceEquals(data, source.Data) &&
            ReferenceEquals(input.SearchIndex, source.Search) && ReferenceEquals(input.Labels, source.Labels) &&
            (input.SystemIds is null || input.CheckedOpeningPicker) && input.Mode is "kp" or "sup" or "same";
        List<SummaryRow>? prefix = firstRows is not null && firstPaintRows > 0 &&
            data.Rows.Count > firstPaintRows && (ordinaryKpPrefix || checkedPrefix || indexedPrefix) ? new(firstPaintRows) : null;
        void CollectFirstRow(SummaryRow row)
        {
            // The group worker already formats each physical leaf. Emit
            // only the requested affected labels from this same traversal.
            if(groupWorkLeaves is not null && row is {Kind:"pos",MemberIds:[var id]} &&
                row.PositionId==id && groupWorkLeaves.Contains(id))aggregateReady?.Invoke(row);
            headerBuilder?.Add(row);
            if (prefix is null) return;
            prefix.Add(row);
            if (prefix.Count != firstPaintRows) return;
            token.ThrowIfCancellationRequested();
            var ready = prefix.ToArray();
            prefix = null; // publish once, leave full projection untouched
            firstRows!(ready);
        }

        // Native system ranges partition only the KP view. A supplier group
        // or global identity merge must use its complete actual grouping.
        var ranges = saleRanges || prefix is not null && input.Mode == "kp" && plain ? native : null;
        IEnumerable<CostSummaryRow> RangeMembers(int start, int count)
        {
            for (var i = 0; i < count; i++) { token.ThrowIfCancellationRequested(); yield return ranges![start + i]; }
        }
        if (input.Mode == "same")
        {
            // «Одинаковые вместе»: одна строка на (наименование + ед.), суммы количеств
            var merged = CostViewGroups.FoldInFirstSeenOrder(rows,
                static r => MaterialsMerge.IdentityKey(r.Name, r.Unit), (_, r) => DisplayRec(r), MergeInto, token);
            var list = SortRecs(merged, input.Sort);
            foreach (var item in list)
            {
                token.ThrowIfCancellationRequested();
                var row = SummaryRowFromRec(item, markKinds, stripe++ % 2 == 1);
                built.Add(row);
                if (row.IsMerged) aggregateReady?.Invoke(row);
                CollectFirstRow(row);
                AddVisibleTotals(item.MCost, item.MSell, item.WCost, item.WSell);
            }
        }
        else if (cacheTemplates || ranges is not null)
        {
            // Only the ordinary document order can reuse exact group templates.
            // Retain one bounded set per published view, never live WPF rows.
            if (cacheTemplates && retained is null) kpGroups = new Dictionary<long, SummaryKpGroupProjection>();
            // Same accepted filter already owns the exact groups, even those
            // hidden by disclosure; don't enumerate the raw index or rebuild ToLookup.
            var bySystem = retained is null && ranges is null ? rows.ToLookup(r => r.SystemId) : null;
            foreach (var (id, label, _) in data.Systems)
            {
                token.ThrowIfCancellationRequested();
                if (saleRanges && input.SystemIds is not null && !input.SystemIds.Contains(id)) continue;
                var collapsed = id != 0 && input.CollapsedSystems.Contains(id);
                var group = cacheTemplates ? (retained?.Groups ?? cachedGroups)?.GetValueOrDefault(id) : null;
                if (retained is not null)
                {
                    if (group is null) continue;
                    if (!collapsed)
                    {
                        var expanded = group.Expand(member => SummaryRowFromRec(DisplayRec(member), markKinds, odd: false, indented: true), token);
                        if (!ReferenceEquals(expanded, group))
                        {
                            (kpGroups ??= new Dictionary<long, SummaryKpGroupProjection>(retained.Groups))[id] = expanded;
                            group = expanded;
                        }
                    }
                }
                else
                {
                    var bounds = ranges?.For(id) ?? default;
                    if (ranges is null ? !bySystem!.Contains(id) : bounds.Count == 0) continue;
                    var members = bySystem is not null ? bySystem[id] : RangeMembers(bounds.Start, bounds.Count);
                    var title = input.Labels.GetValueOrDefault(id, label);
                    if (group is null || !group.Matches(members, title, collapsed, markKinds, token))
                    {
                        var memberArray = cacheTemplates ? members.ToArray() : Array.Empty<CostSummaryRow>();
                        var removable=cacheTemplates?new CostSummaryGroupDelta.Builder(id):null;
                        var records = SortRecs((cacheTemplates ? memberArray : members).Select(member =>
                        {
                            token.ThrowIfCancellationRequested();
                            removable?.Add(member);
                            return DisplayRec(member);
                        }), input.Sort);
                        var delta=removable?.Build();
                        var groupAmounts = delta?.Amounts ?? AccumulateSummaryGroup(records);
                        var templates = kpGroups is not null ? new List<SummaryRow>() : null;
                        void AddRow(SummaryRow template)
                        {
                            templates?.Add(template);
                            var live = SummaryKpGroupProjection.LiveRow(template, collapsed && template.IsSystemHeader,
                                ref stripe, keepTemplate: templates is not null);
                            built.Add(live);
                            if (prefix is not null || headerBuilder is not null || groupWorkLeaves is not null) CollectFirstRow(live);
                        }
                        AddRow(SummaryRowFromGroup(id, null, title, records, groupAmounts, collapsed));
                        aggregateReady?.Invoke(built[^1]);
                        if (!collapsed)
                        {
                            var reusePositions = group?.CanReusePositionTemplates(markKinds) == true;
                            var prior = 0;
                            for (var i = 0; i < records.Count; i++)
                            {
                                token.ThrowIfCancellationRequested();
                                var template = reusePositions ? group!.ReusePositionTemplate(memberArray[i], records.Count - i, ref prior, token) : null;
                                template ??= SummaryRowFromRec(records[i], markKinds, odd: false, indented: true);
                                AddRow(template);
                            }
                        }
                        if (templates is not null)
                            kpGroups![id] = new SummaryKpGroupProjection(memberArray, title, markKinds, groupAmounts, templates,delta);
                        AddVisibleTotals(groupAmounts.MaterialCost, groupAmounts.MaterialSell, groupAmounts.WorkCost, groupAmounts.WorkSell);
                        continue;
                    }
                    kpGroups![id] = group;
                }
                // Same system order and exact unrounded group amounts as the
                // original implementation: no subtraction/addition delta.
                AddVisibleTotals(group.Amounts.MaterialCost, group.Amounts.MaterialSell, group.Amounts.WorkCost, group.Amounts.WorkSell);
                var headerSlot = built.Count;
                group.AppendRows(built, collapsed, ref stripe, token, prefix is not null || headerBuilder is not null || groupWorkLeaves is not null ? CollectFirstRow : null);
                aggregateReady?.Invoke(built[headerSlot]);
            }
        }
        else
        {
            // группы: по системам или по поставщикам; свёрнутая группа тоже редактируется
            var groups = SummaryProjectionGroups.InViewOrder(rows, data.Systems, input.Labels,
                input.Mode == "sup", static row => row, token);
            foreach (var (title, sysId, supplierKey, members) in groups)
            {
                token.ThrowIfCancellationRequested();
                var collapsed = supplierKey is not null ? input.CollapsedSuppliers.Contains(supplierKey) :
                    sysId != 0 && input.CollapsedSystems.Contains(sysId);
                SummaryGroupAccumulator groupAmounts;
                // The verified predecessor is only a candidate. Match actual ordered native
                // references (not a supplier name, total or ID set). A moved row invalidates
                // both its old and new branch; a fact change invalidates its own branch.
                if (supplierGroups is not null && supplierKey is not null &&
                    input.PreviousSupplierGroups?.GetValueOrDefault(supplierKey) is {} prior &&
                    prior.Matches(members,title,collapsed,markKinds,token))
                {
                    var start=built.Count;
                    prior.AppendRows(built,collapsed,ref stripe,token,prefix is null && groupWorkLeaves is null?null:CollectFirstRow);
                    aggregateReady?.Invoke(built[start]);
                    supplierGroups.Add(supplierKey,prior);
                    groupAmounts=prior.Amounts;
                }
                else
                {
                    var nativeMembers=supplierGroups is not null ? members.ToArray() : null;
                    var sorted=SortRecs((nativeMembers ?? members).Select(DisplayRec),input.Sort);
                    groupAmounts=AccumulateSummaryGroup(sorted);
                    var templates=nativeMembers is not null ? new List<SummaryRow>(collapsed?1:sorted.Count+1):null;
                    void Add(SummaryRow template)
                    {
                        templates?.Add(template);
                        var live=SummaryKpGroupProjection.LiveRow(template,collapsed && template.IsSystemHeader,
                            ref stripe,keepTemplate:templates is not null);
                        built.Add(live);
                        if(live.IsSystemHeader)aggregateReady?.Invoke(live);
                        if(prefix is not null || groupWorkLeaves is not null)CollectFirstRow(live);
                    }
                    Add(SummaryRowFromGroup(sysId,supplierKey,title,sorted,groupAmounts,collapsed));
                    if(!collapsed)foreach(var r in sorted)
                    {
                        token.ThrowIfCancellationRequested();
                        Add(SummaryRowFromRec(r,markKinds,odd:false,indented:true));
                    }
                    if(templates is not null)
                        supplierGroups!.Add(supplierKey!,new(nativeMembers!,title,markKinds,groupAmounts,templates));
                }
                // Сворачивание скрывает только детали, не исключает группу из итогов.
                AddVisibleTotals(groupAmounts.MaterialCost, groupAmounts.MaterialSell, groupAmounts.WorkCost, groupAmounts.WorkSell);
            }
        }

        bool filtered = shown != data.Rows.Count;
        // extra: прочие затраты на монтаж / куплено вне КП / транспорт — только без фильтра
        if (!filtered)
        {
            var zeroMargin = SummaryMoneyDisplay.Margin(0m, 0m).Text;
            foreach (var (name, cost, sell, kind) in data.Extra)
            {
                token.ThrowIfCancellationRequested();
                var work = kind == "works";
                var material = kind == "mat";

                var costText = SumText(cost);
                var sellText = SumText(sell);
                var margin = SummaryMoneyDisplay.Margin(cost, sell);
                built.Add(new SummaryRow
                {
                    Kind = "extra", Name = name, IsTransport = kind == "trans",
                    IsOdd = stripe++ % 2 == 1,
                    MCostText = material ? costText : "", MSellText = material ? sellText : "",
                    WCostText = work ? costText : "", WSellText = work ? sellText : "",
                    TotalCostText = costText, TotalSellText = sellText,
                    MatLegacyMargin = material ? sell - cost : 0m,
                    WorkLegacyMargin = work ? sell - cost : 0m,
                    MatMarginText = material ? margin.Text : zeroMargin,
                    WorkMarginText = work ? margin.Text : zeroMargin,
                    MatMarginNeg = material && margin.Negative,
                    WorkMarginNeg = work && margin.Negative,
                });
                headerBuilder?.Add(built[^1]);
            }
        }

        // One financial breakdown belongs to this exact captured snapshot.
        // Reuse it for both the total row and the Dispatcher-side tiles.
        var amountSnapshot = input.CachedAmounts ??
            (input.PreviousAmounts is { } previous
                ? CostSummaryAmounts.TryUpdateSnapshot(previous, data, token)
                : null) ?? CostSummaryAmounts.PrepareSnapshot(data, token);
        var amounts = amountSnapshot.Amounts;
        // Grouping and sorting are presentation only. The unfiltered total row
        // and tiles must use the same ordered financial breakdown as Totals,
        // not an independently accumulated set of visible groups.
        if (!filtered)
        {
            totMCost = amounts.MaterialCost;
            totMSell = amounts.MaterialSell;
            totWCost = amounts.WorkCost;
            totWSell = amounts.WorkSell;
        }
        // ИТОГО
        var matMargin = SummaryMoneyDisplay.Margin(totMCost, totMSell);
        var workMargin = SummaryMoneyDisplay.Margin(totWCost, totWSell);
        built.Add(new SummaryRow
        {
            Kind = "total",
            Name = "ИТОГО" + (filtered ? " (по фильтру)" : ""),
            MCostText = SumText(totMCost), MSellText = SumText(totMSell),
            WCostText = SumText(totWCost), WSellText = SumText(totWSell),
            TotalCostText = SumText(totMCost + totWCost + (filtered ? 0m : amounts.OtherCost)),
            TotalSellText = SumText(totMSell + totWSell + (filtered ? 0m : amounts.OtherSell)),
            MatLegacyMargin = totMSell - totMCost, WorkLegacyMargin = totWSell - totWCost,
            MatMarginText = matMargin.Text,
            WorkMarginText = workMargin.Text,
            MatMarginNeg = matMargin.Negative,
            WorkMarginNeg = workMargin.Negative,
        });

        token.ThrowIfCancellationRequested();
        // A narrow filter can produce fewer rows than the budget, even only
        // ИТОГО. Its exact full frame may paint before the SQL edit witnesses.
        if (prefix is not null) firstRows!(built.Take(firstPaintRows).ToArray());
        var groupsResult = (IReadOnlyDictionary<long, SummaryKpGroupProjection>?)kpGroups ?? retained?.Groups;
        headerBuilder?.Add(built[^1]);
        aggregateReady?.Invoke(built[^1]);
        return new(built, totMCost, totMSell, totWCost, totWSell, filtered, shown, amountSnapshot, groupsResult)
        {
            SupplierBranches=supplierGroups is null?null:new(data,input.Sort,supplierGroups),
            HeaderRefs = !filtered && groupsResult is not null ? headerBuilder?.Finish(groupsResult,built.Count):null,
            IndexedAmounts = StableSummaryNumberView(input.Mode,input.Sort,input.MissingOnly) ?
                CostSummaryAmounts.PreparedIndex(amountSnapshot) ??
                (input.PrepareScalarIndex || !filtered && input.Sort=="kp" ?
                    CostSummaryAmounts.TryPrepareIndexedSnapshot(amountSnapshot,token):null):null,
            FoldedVisible = input.Mode == "kp" && filtered && input.CollapsedSystems.Count != 0 ? stripe : null,
            KpMembership = groupsResult is null ? null : ReferenceEquals(groupsResult, retained?.Groups)
                ? retained : new(input, shown, groupsResult),
        };
    }
}
