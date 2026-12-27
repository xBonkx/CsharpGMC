using System.Threading;
using System.Threading.Tasks;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record MaterialsProjectionOptions(int Contract, string Mode, string Sort,
        long OrderVersion, MaterialsOrder Order);

    private MaterialsProjectionOptions CaptureMaterialsProjectionOptions() =>
        new(_contractId, _materialsMode, _materialsSort, _materialsOrderVersion, _materialsOrder.Fork());

    private sealed record MaterialsPreparedProjection(CostMaterialsData Data, List<CostMaterialsPosition> Top,
        Dictionary<long, CostMaterialsPosition> ById, Dictionary<long, int> TopIndices, Dictionary<long, string> Labels,
        (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) Counts, List<MaterialsRow> Rows,
        MaterialsProjectionOptions Options, MaterialsTileTotals.GroupedCounts? KpCounts = null,
        MaterialsTileTotals.TotalCounts? OrderedCounts = null,
        MaterialsVisibleRows? InitialVisibility = null);

    private sealed record MaterialsPreparationCounts(MaterialsTileTotals.GroupedCounts? Grouped,
        MaterialsTileTotals.TotalCounts? Total);

    private MaterialsPreparationCounts CaptureMaterialsPreparationCounts() =>
        new(_materialsKpContract == _contractId ? _materialsKpCounts : null,
            _materialsOrderedPublished is { } ordered && ordered.Contract == _contractId ? ordered.Counts : null);

    private static bool CanOfferMaterialsPrefix(MaterialsProjectionOptions options, MaterialsFilterOptions? filter) =>
        filter is not null && options.Mode is "kp" or "sup" or "same" or "sup_same";

    private static MaterialsFilterOptions OpeningMaterialsFilter(CostMaterialsData data, MaterialsFilterOptions filter) =>
        filter is { SystemId: long selected } && !data.Systems.Any(s => s.Id == selected)
            ? filter with { SystemId = null } : filter;

    private static MaterialsPreparedProjection PrepareMaterialsProjection(CostMaterialsData data,
        MaterialsProjectionOptions options, CancellationToken token, MaterialsFilterOptions? initialFilter = null,
        MaterialsPreparationCounts? previousCounts = null,
        int openingRows = 0,
        Action<MaterialsRow[]>? gridOpening = null, bool regroupPublished = false,
        Func<CostMaterialsPosition,OrdinarySaleEvidence?>? ordinarySaleOverride=null,
        Func<CostMaterialsPosition,OrdinarySaleForecast?>? ordinaryForecast=null)
    {
        token.ThrowIfCancellationRequested();
        var bands = options.Mode == "kp" && options.Sort == "kp" ? new MaterialsProjection.KpBands() : null;
        var (top, byId, topIndices) = MaterialsProjection.BuildLookup(data.Positions, token, bands);
        var labels = MaterialsProjection.SystemLabels(data.Systems);
        // The confirmed picker resets an obsolete single system to "Все системы".
        if (initialFilter is { } captured) initialFilter = OpeningMaterialsFilter(data, captured);
        var plain = initialFilter is { NoCost: false, NoPrice: false, SystemId: null } unfiltered &&
            string.IsNullOrWhiteSpace(unfiltered.Query);
        // The native section bands and ordered groups can prove qualifying
        // descendants without formatting the hidden branches first.
        var flat = bands is null && options.Mode == "kp";
        var orderedGroups = options.Mode is "sup" or "same" or "sup_same";
        var nativeHierarchy = bands is not null || orderedGroups;
        var stream = gridOpening is not null && initialFilter is not null && (plain || flat || nativeHierarchy);
        var leafFilter = stream && !plain && flat && initialFilter is { } active
            ? MaterialsVisibleRows.OpeningLeafFilter(active.Query, active.NoCost, active.NoPrice, active.SystemId) : null;
        var nativeFilter = stream && !plain && nativeHierarchy && initialFilter is { } selectedFilter
            ? MaterialsVisibleRows.OpeningNativeFilter(labels, selectedFilter.Query, selectedFilter.NoCost,
                selectedFilter.NoPrice, selectedFilter.SystemId) : null;
        MaterialsVisibleRows? PrepareVisibility(List<MaterialsRow> rows)
        {
            if (initialFilter is not { } filter) return null;
            var visible = MaterialsVisibleRows.PrepareDetached(rows, filter.Query, filter.NoCost, filter.NoPrice, filter.SystemId, token, linked: stream);
            if (!stream && gridOpening is not null && openingRows > 0 && visible.PreparedVisibleRows.Count > 0)
                gridOpening(visible.PreparedVisibleRows.Take(openingRows).ToArray());
            return visible;
        }
        if (bands is not null)
        {
            var grouped = MaterialsTileTotals.TryReuseGrouped(data.Positions, previousCounts?.Grouped, token);
            MaterialsTileTotals.GroupedCounts ExactCounts() =>
                grouped ??= MaterialsTileTotals.CountBySystem(data.Positions, token, retainedTotal: previousCounts?.Total);
            var rows = MaterialsBuildKp(data, labels, ExactCounts, token, openingRows, bands, stream ? gridOpening : null,
                nativeFilter, initialFilter?.SystemId,ordinarySaleOverride,ordinaryForecast);
            var exact = ExactCounts();
            return new(data, top, byId, topIndices, labels, exact.Total, rows, options, exact,
                InitialVisibility: PrepareVisibility(rows));
        }

        var counts = MaterialsTileTotals.TryReuseTotal(data.Positions, previousCounts?.Total, previousCounts?.Grouped, token) ??
            MaterialsTileTotals.CountSnapshot(data.Positions, token);
        var ordered = options.Order.Order(options.Contract, options.Mode, options.Sort, top, MatRowColors, token);
        var built = MaterialsBuildOrderedRows(ordered, labels, options.Mode, token,
            regroupPublished: regroupPublished && initialFilter is null && gridOpening is null,
            openingRows: openingRows, gridOpening: stream ? gridOpening : null, openingLeafFilter: leafFilter,
            openingNativeFilter: nativeFilter,ordinarySale:ordinarySaleOverride??OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(data),
            ordinaryForecast:ordinaryForecast);
        token.ThrowIfCancellationRequested();
        return new(data, top, byId, topIndices, labels, counts.Total, built, options, OrderedCounts: counts,
            InitialVisibility: PrepareVisibility(built));
    }

    // Only display objects enter this grid. All ordinary getters, writes, receipts and
    // Undo keep their native snapshot. Group formatting and search use one projected
    // row set; the native index is still available for an immediate withdrawal.
    private sealed class SupplierMaterialDisplay(EstimateView view,CostMaterialsData source,Func<CostMaterialsPosition,CostMaterialsPosition> saleBasis,
        System.Collections.IEnumerable initial,Func<bool> owns,Action withdrawSource)
    {
        internal sealed record Frame(CostMaterialsData Image,List<MaterialsRow> Rows,MaterialsVisibleRows Index);
        private Frame? _frame;
        private SupplierDisplayTree? _mounted;
        private SupplierSelection? _original,_last;
        internal bool Ready=>_frame is not null && owns() && ReferenceEquals(source,view._materialsData) &&
            ReferenceEquals(view.MaterialsGrid?.ItemsSource,(System.Collections.IEnumerable?)_mounted??initial);
        internal SupplierNotePrefix? Note;
        internal Frame? Active=>Ready && view._visibleEstimateMode=="materials" ? _frame:null;
        internal Frame Prepare(CostMaterialsData image,MaterialsProjectionOptions options,CancellationToken token)
        {
            var sale=OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(source);
            var projection=PrepareMaterialsProjection(image,options,token,
                ordinarySaleOverride:sale is null ? null : p=>sale(saleBasis(p)));
            return new(image,projection.Rows,new MaterialsVisibleRows(projection.Rows,token));
        }
        // Preserve disclosure by native row identity, not display text: system names
        // and merged supplier groups need not be unique across the document.
        internal void Install(Frame next)
        {
            CarryFolds(_frame?.Rows??view._materialsBuilt,next.Rows);
            _frame=next;
        }
        private void CarryFolds(List<MaterialsRow> from,List<MaterialsRow> to)
        {
            var expanded=new Dictionary<string,bool>(); var folded=new HashSet<string>();
            var active=view._materialsSearchDisclosure.SearchCollapsed;
            foreach(var row in from.Where(r=>r.HasChildren))
            {
                var key=SupplierSelection.Key(row); expanded[key]=row.IsExpanded;
                if(active.Contains(row))folded.Add(key);
            }
            view._materialsSearchDisclosure.ExpandSearchSections();
            foreach(var row in to.Where(r=>r.HasChildren))
            {
                var key=SupplierSelection.Key(row);
                if(expanded.TryGetValue(key,out var open))row.IsExpanded=open;
                if(folded.Contains(key))view._materialsSearchDisclosure.TryToggleSearch(row);
            }
        }
        internal void Publish(List<MaterialsRow> rows)
        {
            if(Active is not {} frame || view.MaterialsGrid is not {} grid || HasGridEdit(grid))return;
            var hold=grid.ItemsSource;
            var selected=SupplierSelection.Capture(grid);
            var filter=view.CaptureMaterialsFilter();
            frame.Index.UpdateDisplayedExpansion(filter.Query,view._materialsSearchDisclosure.SearchCollapsed);
            if(!Ready || !ReferenceEquals(hold,grid.ItemsSource))return;
            if(_last is null || _last.Current!=selected.Current || !_last.Cells.SequenceEqual(selected.Cells))
                _original=selected;
            SupplierDisplayTree Tree(IEnumerable<MaterialsRow> items)=>new(items,()=>Ready,()=>
            {
                var f=view.CaptureMaterialsFilter();
                return Tree(frame.Index.FilterCurrent(f.Query,f.NoCost,f.NoPrice,f.SystemId,view._materialsSearchDisclosure.SearchCollapsed));
            },r=>Note?.Painted is {Source:{} original} own && !r.IsGroup && ReferenceEquals(original,r.Source) ? own:null);
            var next=Tree(rows);
            bool Current()=>owns() && ReferenceEquals(frame,_frame) && ReferenceEquals(source,view._materialsData) &&
                (ReferenceEquals(hold,grid.ItemsSource) || ReferenceEquals(next,grid.ItemsSource));
            _mounted=next;
            selected.Swap(grid,next,Current);
            if(ReferenceEquals(next,grid.ItemsSource))_last=SupplierSelection.Capture(grid);
        }
        internal void Withdraw()
        {
            withdrawSource();
            if(_frame is not {} frame)return;
            if(Note is {Refused:true,Tail.Accepted:[var unsent]})
            {
                // Even an isolated rollback cannot dispatch this FIFO entry. Retain its exact
                // raw input immediately, without waiting for the supplier's journal/fence.
                view._cellRecovery.RecordFailure(unsent.Recovery,false,"Правка не отправлена: смена поставщика не подтверждена.");
                NotifyPendingCellOutcome(unsent.PricePreview,PendingCellOutcome.Rejected);
            }
            if(view.MaterialsGrid is {} editing && ReferenceEquals(editing.ItemsSource,_mounted) && HasGridEdit(editing))
            {
                view._withdrawSupplierRows=this;
                if(view._scopedMaterialsEditor is {SupplierNote:{} note} editor && ReferenceEquals(note.Prefix,Note) &&
                    (note.Prefix.Refused || !note.Owner()) && ReferenceEquals(editing.CurrentCell.Item,note.Visual) &&
                    GridEditInteraction.EditingCellContent(editing) is {} content && GridEditInteraction.FindTextEditor(content) is {} input)
                {
                    view.RecoverSupplierNote(editor,input.Text);
                    editing.CancelEdit(System.Windows.Controls.DataGridEditingUnit.Cell);
                    GridEditInteraction.FinishIdleRowEdit(editing);
                }
                if(HasGridEdit(editing))return; // preserve the same one-time editor on an own ACK
            }
            if(ReferenceEquals(view._withdrawSupplierRows,this))view._withdrawSupplierRows=null;
            _frame=null;
            if(ReferenceEquals(source,view._materialsData))CarryFolds(frame.Rows,view._materialsBuilt);
            var grid=view.MaterialsGrid;
            if(grid is null || _mounted is null || !ReferenceEquals(_mounted,grid.ItemsSource))return;
            if(!ReferenceEquals(source,view._materialsData) || !view.MaterialsRowsPublished(source))
            {grid.ItemsSource=null;return;} // a superseding native publication owns its own rows
            var f=view.CaptureMaterialsFilter(); var native=view._materialsVisibleRows;
            var folded=view._materialsSearchDisclosure.SearchCollapsed;
            native.UpdateDisplayedExpansion(f.Query,folded);
            var rows=new System.Collections.ObjectModel.ObservableCollection<MaterialsRow>(native.FilterCurrent(f.Query,f.NoCost,f.NoPrice,f.SystemId,folded));
            var selected=SupplierSelection.Capture(grid);
            (_original?.AfterRefusal(_last,selected)??selected).Swap(grid,rows,()=>ReferenceEquals(source,view._materialsData) &&
                ReferenceEquals(native,view._materialsVisibleRows) && (ReferenceEquals(_mounted,grid.ItemsSource) || ReferenceEquals(rows,grid.ItemsSource)));
            _mounted=null;
        }
    }

    private SupplierMaterialDisplay? ActiveSupplierMaterialDisplay =>
        _acceptedCellTab?.SupplierDisplay is {} display && display.Active is not null ? display:null;
    private MaterialsVisibleRows DisplayedMaterialsIndex => ActiveSupplierMaterialDisplay?.Active?.Index??_materialsVisibleRows;

    private readonly GridSearchRequestSlot _materialsViewProjection = new();
    private sealed record RequestedMaterialsView(MaterialsProjectionOptions Options,Func<bool> Current);
    private RequestedMaterialsView? _requestedMaterialsView;

    // Grouping and sorting are independent user choices. Compose the other
    // axis from this owner's still-current desired pair, not from an older
    // frame that the detached worker has not published yet.
    private (string Mode,string Sort) LatestMaterialsViewChoice()
    {
        if (!_detached && _visibleEstimateMode=="materials")
        {
            if (_materialsLoading && _materialsData is null && _materialsBuilt.Count==0 &&
                _checkedMaterialsOpening is {Source:not null,Choice:{} cold} opening &&
                opening.Version==_materialsLoadVersion && !opening.Token.IsCancellationRequested &&
                opening.Current() && ReferenceEquals(MaterialsGrid?.ItemsSource,opening.Source))
                return (cold.Mode,cold.Sort);
            if (_deferredMaterialsView is {} deferred && DeferredMaterialsViewCurrent(deferred))
                return (deferred.Mode,deferred.Sort);
            if (_requestedMaterialsView is {} requested && requested.Current())
                return (requested.Options.Mode,requested.Options.Sort);
        }
        // The published mode, frozen order and toolbar styling are unchanged
        // until their existing projection really publishes.
        return (_materialsMode,_materialsSort);
    }

    // The full canonical hierarchy already exists. Rapid changes while its
    // native read is pending supersede only the cold filter, not the table.
    private async Task<bool> PrepareLatestOpeningMaterialsFilterAsync(MaterialsPreparedProjection prepared,
        Func<bool> ownerAndEditorIdle, CancellationToken token)
    {
        if (prepared.InitialVisibility is not { } index) return true;
        var grid = MaterialsGrid;
        var opening = _checkedMaterialsOpening;
        var source = grid?.ItemsSource;
        bool Current() => ownerAndEditorIdle() && !token.IsCancellationRequested && !_detached &&
            _materialsData is null && _materialsBuilt.Count == 0 &&
            ReferenceEquals(grid, MaterialsGrid) && ReferenceEquals(opening, _checkedMaterialsOpening) &&
            ReferenceEquals(source, grid?.ItemsSource);
        while (Current())
        {
            var filter = OpeningMaterialsFilter(prepared.Data, CaptureMaterialsFilter());
            if (index.PreparedFilterMatches(filter.Query, filter.NoCost, filter.NoPrice, filter.SystemId)) return true;
            using var request = _materialsSearchProjection.Begin();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, request.Token);
            try
            {
                await Task.Run(() => index.PrepareOpeningFilter(filter.Query, filter.NoCost, filter.NoPrice,
                    filter.SystemId, cancel.Token), cancel.Token);
                if (request.IsCurrent && Current() && filter == OpeningMaterialsFilter(prepared.Data, CaptureMaterialsFilter()))
                    return true;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        return false;
    }


    private void CancelMaterialsViewProjection()
    {
        if (!_materialsViewProjection.IsPending) return;
        var requested=_requestedMaterialsView;
        _materialsViewProjection.Cancel();
        // Cancel invalidates before invoking callbacks; never erase a newer
        // choice installed reentrantly by one of those callbacks.
        if (ReferenceEquals(_requestedMaterialsView,requested)) _requestedMaterialsView=null;
        if (!_detached) UpdateUndoButtons();
    }

    // A native writer owns its mounted preview rows until its own terminal
    // readback. Remember the user's latest view choice without replacing
    // those rows or making an older preview an editable baseline.
    private sealed record DeferredMaterialsView(string Mode,string Sort,int Contract,int ObjectId,
        string Connection,string Nonce,Guid Session,Guid Epoch);
    private DeferredMaterialsView? _deferredMaterialsView;
    private bool _materialsDeferredViewPosted;

    private bool DeferPendingMaterialsView(string mode,string sort)
    {
        if(_scopedReadNonce is not {} nonce || ActiveSupplierMaterialDisplay is not null ||
            _visibleEstimateMode!="materials" || _materialsData is null && _deferredMaterialsView is null ||
            !(_scopedCellBurst is not null || _scopedWritePending || _saveAwaitingReadback ||
                _scopedConfirmedReadback is not null || _materialsSalePreviews.Count!=0 ||
                _materialsLoading && _deferredMaterialsView is not null))return false;
        var epoch=_scopedCursor?.ProtocolEpoch ??
            (_deferredMaterialsView is {} held && DeferredMaterialsViewCurrent(held)?held.Epoch:Guid.Empty);
        if(epoch==Guid.Empty)return false;
        CancelMaterialsViewProjection();
        _deferredMaterialsView=new(mode,sort,_contractId,_objectId,_sqlConnectionString,nonce,_scopedSession,epoch);
        if(!_serverConflict && _scopedUnresolved is null && _saveError is null)
            SetStatus("Материалы: выбранный вид будет показан после сверки правок.",false);
        return true;
    }

    private bool DeferredMaterialsViewCurrent(DeferredMaterialsView choice) =>
        ReferenceEquals(choice,_deferredMaterialsView) && !_detached && choice.Contract==_contractId &&
        choice.ObjectId==_objectId && choice.Connection==_sqlConnectionString &&
        choice.Nonce==_scopedReadNonce && choice.Session==_scopedSession &&
        (_scopedCursor is null || _scopedCursor.ProtocolEpoch==choice.Epoch);

    private bool DeferredMaterialsViewReady(DeferredMaterialsView choice) =>
        DeferredMaterialsViewCurrent(choice) && CanPrepareCostViewInBackground("materials",_materialsLoading,_materialsBusy,HasGridEdit(MaterialsGrid)) &&
        _scopedCellBurst is null && !_scopedWritePending && _scopedConfirmedReadback is null && !_saveAwaitingReadback &&
        _scopedUnresolved is null && _saveError is null && _materialsSalePreviews.Count==0 &&
        _materialsSupplierPublication is null && ActiveSupplierMaterialDisplay is null && _materialsPendingOrder is null &&
        !_materialsProjection.IsPending && _materialsData is {} data && MaterialsRowsPublished(data) &&
        _materialsRevision.Length!=0 && _materialsRevision==_serverRevision &&
        _scopedMaterialsCursor is {IsPartial:false} cursor && _scopedCursor is {IsPartial:false} owner &&
        cursor.IsCompletedContinuationOf(owner) && ReferenceEquals(cursor,_materialsFeedBasis) &&
        _materialsFeedObserved?.IsCompletedContinuationOf(cursor)==true;

    // State is rechecked on the owning Dispatcher after the existing
    // publication/ACK callback returns. No polling, second read or writer.
    private void TryResumeDeferredMaterialsView()
    {
        if(_deferredMaterialsView is not {} choice)return;
        if(!DeferredMaterialsViewCurrent(choice))
        { _deferredMaterialsView=null;return; }
        // The existing status callback may precede the final preview
        // retirement by a few synchronous instructions. Schedule once now;
        // the posted callback must prove the fully settled publication.
        if(_materialsDeferredViewPosted || _materialsViewProjection.IsPending || _visibleEstimateMode!="materials" ||
            Volatile.Read(ref _pendingWrites)!=0)return;
        _materialsDeferredViewPosted=true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>
        {
            _materialsDeferredViewPosted=false;
            if(_deferredMaterialsView is {} latest && !_materialsViewProjection.IsPending && DeferredMaterialsViewReady(latest))
                _=RequestMaterialsViewProjectionAsync(latest.Mode,latest.Sort,latest);
        }));
    }

    private async Task RequestMaterialsViewProjectionAsync(string mode, string sort,DeferredMaterialsView? deferred=null)
    {
        var supplier=ActiveSupplierMaterialDisplay;
        var image=supplier?.Active?.Image;
        bool MayPrepare()=>deferred is not null ? DeferredMaterialsViewReady(deferred) :
            supplier is not null ? ReferenceEquals(supplier,ActiveSupplierMaterialDisplay) && !HasGridEdit(MaterialsGrid) :
            CanPrepareCostViewInBackground("materials", _materialsLoading, _materialsBusy, HasGridEdit(MaterialsGrid));
        if (_materialsData is not { } data || !MayPrepare()) return;

        CancelMaterialsViewProjection();
        CancelMaterialsSearchProjection();
        _materialsSearchDebounce?.Stop();
        var version = _materialsLoadVersion;
        var orderVersion = _materialsOrderVersion;
        var revision = _materialsRevision;
        var serverRevision = _serverRevision;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var options = new MaterialsProjectionOptions(contract, mode, sort,
            orderVersion + 1, new MaterialsOrder());
        var previousCounts = CaptureMaterialsPreparationCounts();
        // Only a settled regroup of this exact published table may reuse formatted leaves.
        // Cold opens, SQL refreshes, pending overlays and exports always format complete rows.
        var published = _materialsBuilt;
        var filter = CaptureMaterialsFilter();
        bool SettledRows() => ReferenceEquals(published, _materialsBuilt) && MaterialsRowsPublished(data) &&
            _materialsSalePreviews.Count == 0 && _materialsPendingOrder is null && _materialsSupplierPublication is null &&
            !_materialsSearchDirty && !_materialsFilterDeferred && !_scopedWritePending && _scopedCellBurst is null &&
            !_materialsProjection.IsPending && !_materialsSearchProjection.IsPending && !_materialsAggregatePainted &&
            filter == CaptureMaterialsFilter();
        var regroup = mode is ("same" or "sup_same") && SettledRows();
        using var request = _materialsViewProjection.Begin();
        var token = request.Token;
        bool Obsolete() => !CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) ||
            orderVersion != _materialsOrderVersion ||
            revision != _materialsRevision || serverRevision != _serverRevision ||
            options.Contract != _contractId || !ReferenceEquals(data, _materialsData) ||
            !MayPrepare();
        var visit=_materialsFeedVisit;
        var session=_scopedSession;
        var nonce=_scopedReadNonce;
        var requested=new RequestedMaterialsView(options,()=>!Obsolete() &&
            !_detached && _visibleEstimateMode=="materials" && visit==_materialsFeedVisit &&
            session==_scopedSession && nonce==_scopedReadNonce);
        if (request.IsCurrent) _requestedMaterialsView=requested;
        try
        {
            UpdateUndoButtons();
            SetStatus("Материалы: подготовка вида…", false);
            using var timing = StartupTrace.MeasureElapsed("embedded_materials_view_projection");
            // The chosen grouping must also survive a refusal, under the same native
            // data. Neither detached formatter is allowed to replace a writer original.
            var displayOptions=supplier is null ? null : options with {Order=new MaterialsOrder()};
            var (prepared,display) = await Task.Run(() => (
                PrepareMaterialsProjection(data, options, token,previousCounts:previousCounts,regroupPublished:regroup),
                supplier is not null && image is not null && displayOptions is not null ? supplier.Prepare(image,displayOptions,token):null),token);
            if (Obsolete()) return;
            if (regroup && !SettledRows())
            {
                prepared = await Task.Run(() => PrepareMaterialsProjection(data, options, token,
                    previousCounts: previousCounts), token);
                if (Obsolete()) return;
            }

            if(display is not null)supplier!.Install(display);
            _materialsMode = options.Mode;
            _materialsSort = options.Sort;
            _materialsOrder = options.Order;
            _materialsOrderVersion = options.OrderVersion;
            _materialsPreparedProjection = prepared;
            MaterialsPrepareCache();
            MaterialsRebuild(preserveRows: true);
            // Do not consume a superseded request or retire a newer view.
            if(deferred is not null && DeferredMaterialsViewCurrent(deferred) &&
                ReferenceEquals(data,_materialsData) && MaterialsRowsPublished(data) &&
                _materialsMode==mode && _materialsSort==sort)_deferredMaterialsView=null;
            SetStatus("Материалы: вид обновлён.", false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) &&
                !_detached && _visibleEstimateMode == "materials" &&
                revision == _materialsRevision && serverRevision == _serverRevision &&
                orderVersion == _materialsOrderVersion && ReferenceEquals(data, _materialsData))
            {
                _materialsPreparedProjection = null;
                // A definite formatter failure must not schedule an endless
                // retry. A superseded cut above retains the user's choice.
                if(deferred is not null && DeferredMaterialsViewCurrent(deferred))_deferredMaterialsView=null;
                SetStatus("Материалы: ошибка подготовки вида — " + ex.Message, true);
            }
        }
        finally
        {
            // A superseded worker can finish after the next request begins.
            if (ReferenceEquals(_requestedMaterialsView,requested)) _requestedMaterialsView=null;
            if (request.IsCurrent)
            {
                request.Dispose();
                if (!_detached)
                {
                    if (_materialsSearchDirty) _materialsSearchDebounce?.Start();
                    UpdateUndoButtons();
                }
            }
        }
    }

    private readonly GridSearchRequestSlot _materialsSearchProjection = new();
    private readonly record struct MaterialsFilterOptions(string Query, bool NoCost, bool NoPrice, long? SystemId);

    private MaterialsFilterOptions CaptureMaterialsFilter()
    {
        var query = MaterialsSearch?.Text ?? "";
        _materialsSearchDisclosure.UpdateQuery(query);
        return new(query, MaterialsNoCostToggle?.IsChecked == true, MaterialsNoPriceToggle?.IsChecked == true,
            (MaterialsSystemFilter?.SelectedItem as MatSystemOption)?.Id);
    }

    private void CancelMaterialsSearchProjection()
    {
        if (!_materialsSearchProjection.IsPending) return;
        _materialsSearchProjection.Cancel();
        if (!_detached) UpdateUndoButtons();
    }

    private void RequestMaterialsSearchProjection() => RequestMaterialsSearchProjection(explicitView: false);

    private async void RequestMaterialsSearchProjection(bool explicitView)
    {
        _materialsSearchDebounce?.Stop();
        CancelMaterialsSearchProjection();
        if (_detached || _visibleEstimateMode != "materials" || _materialsLoading || _materialsBusy ||
            _materialsViewProjection.IsPending || MaterialsGrid is null || HasGridEdit(MaterialsGrid)) return;
        var index = DisplayedMaterialsIndex;
        var options = CaptureMaterialsFilter();
        var version = _materialsLoadVersion;
        var revision = _materialsRevision;
        var serverRevision = _serverRevision;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        using var request = _materialsSearchProjection.Begin();
        var token = request.Token;
        try
        {
            UpdateUndoButtons();
            var work = index.CaptureFilterWork(options.Query, options.NoCost, options.NoPrice,
                options.SystemId, _materialsSearchDisclosure.SearchCollapsed);
            using var timing = StartupTrace.MeasureElapsed("embedded_materials_search_projection");
            var prepared = await Task.Run(() => work(token), token);
            if (!CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) ||
                _detached || _visibleEstimateMode != "materials" || _materialsLoading || _materialsBusy ||
                revision != _materialsRevision ||
                !ReferenceEquals(index, DisplayedMaterialsIndex) || options != CaptureMaterialsFilter() ||
                !_materialsSearchDirty || HasGridEdit(MaterialsGrid) ||
                (explicitView && (serverRevision != _serverRevision || _materialsViewProjection.IsPending ||
                    _materialsProjection.IsPending ||
                    !CanPrepareCostViewInBackground("materials", _materialsLoading, _materialsBusy, HasGridEdit(MaterialsGrid))))) return;
            if (!index.TryRememberFilter(prepared, _materialsSearchDisclosure.SearchCollapsed))
            {
                // A disclosure change superseded this worker. Re-run only
                // the still-dirty search, never publish its obsolete rows.
                if (_materialsSearchDirty)
                {
                    if (explicitView) RequestMaterialsSearchProjection(explicitView: true);
                    else _materialsSearchDebounce?.Start();
                }
                return;
            }
            PublishMaterialsFilter(index,prepared.Rows);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) &&
                !_detached && _visibleEstimateMode == "materials" && revision == _materialsRevision &&
                ReferenceEquals(index, DisplayedMaterialsIndex) && options == CaptureMaterialsFilter())
                SetStatus((explicitView ? "Материалы: ошибка фильтра — " : "Материалы: ошибка поиска — ") + ex.Message, true);
        }
        finally
        {
            if (request.IsCurrent)
            {
                request.Dispose();
                if (!_detached) UpdateUndoButtons();
            }
        }
    }
}
