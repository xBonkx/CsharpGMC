using System.Windows;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // «Материалы» в виде «как в КП» повторяют опубликованную смету: те же системы и позиции в
    // том же порядке. Вкладка готовится один раз в фоне, пока открыта смета: тот же owned
    // Snapshot и та же проекция строк, что при явном открытии, публикуются в скрытую вкладку.
    // WPF готовит её разметку обычным циклом; клик проверяет журнал (PollScopedMaterialsAsync).
    private bool _materialsPrewarmScheduled;
    // The view already owns one fixed document and connection. Revisions
    // change on every edit, but only a new protocol epoch can restart prewarm.
    private Guid? _materialsPrewarmEpoch;

    // The hidden native read can be finished while its original background
    // formatter is still running, or its pending-write publication is refused.
    // Keep that one exact read, never a provisional prefix or writer original.
    private sealed record MaterialsAcceptedPrewarm(int Version,int Visit,EstimateDocument Document,
        SqlWriteFeedCursor Owner,int Contract,string Connection,string Nonce,string Revision,Guid Session,
        IReadOnlySet<string> Kinds,Task<ScopedMaterialsSnapshot> Read,
        Func<SqlFeedSnapshot.OwnedProjectionCheckpoint?> Checkpoint);
    private MaterialsAcceptedPrewarm? _materialsAcceptedPrewarm;

    // Adopt only a *completed* old read on the first actual Materials visit
    // of an already accepted ordinary KP literal. The existing cold-money
    // reader/projector still independently checks the accepted delta. Pending
    // SQL, a different checkpoint or an already mounted destination may not
    // inherit this loan, and no numeric editor or Undo witness is exported.
    private bool TryAdoptCompletedMaterialsPrewarm(AcceptedCellTab tab,Func<bool> acceptedCurrent)
    {
        if(_materialsAcceptedPrewarm is not {} prewarm || !prewarm.Read.IsCompletedSuccessfully ||
            _visibleEstimateMode!="materials" || !MaterialsPanel.IsVisible || tab.Mode!="estimate" ||
            tab.StandaloneCurrent is not null || tab.ColdMaterials is not null || tab.ColdMaterialsRead is not null ||
            !_isKp || _doc.CompanyId is not null || _doc.IsStage || _inlineStagesOn ||
            tab.Burst is not {Accepted:[var input],FinancialRootBasis:null,LinkedPriceSeries:null,Arrival:null} burst ||
            input.Field is not ("qty" or "price") || input.Completion.IsCompleted ||
            input.Command.Adapter is not SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} ||
            !SqlServerCostSummary.UnsignedMaterialOwner(input.Command,_contractId) ||
            !acceptedCurrent())return false;
        int visit=_materialsFeedVisit;
        bool SourceCurrent()=>ReferenceEquals(tab,NavigableCellTab) && acceptedCurrent() && !input.Completion.IsCompleted &&
            ReferenceEquals(prewarm.Document,burst.Document) && ReferenceEquals(prewarm.Document,_estimate) &&
            ReferenceEquals(prewarm.Owner,burst.Cursor) && ReferenceEquals(prewarm.Owner,_scopedCursor) &&
            prewarm.Contract==burst.Document.ContractId && prewarm.Contract==_contractId &&
            prewarm.Nonce==burst.Nonce && prewarm.Nonce==_scopedReadNonce &&
            prewarm.Connection==burst.Connection && prewarm.Connection==_sqlConnectionString &&
            prewarm.Revision==_serverRevision && prewarm.Session==tab.DisplaySession && prewarm.Session==_scopedSession &&
            tab.DisplayKinds is {} kinds && _scopedFeedKinds is {} live &&
            prewarm.Kinds.SetEquals(kinds) && kinds.SetEquals(live) &&
            visit==unchecked(prewarm.Visit+1) && visit==_materialsFeedVisit;
        if(!SourceCurrent() || prewarm.Version!=_materialsLoadVersion ||
            _materialsBusy || _materialsLoading && !_materialsLoadingAsPrewarm ||
            MaterialsGrid is not {ItemsSource:null} || _materialsData is not null || _materialsBuilt.Count!=0 ||
            _materialsFeedBasis is not null || _materialsFeedObserved is not null || _scopedMaterialsCursor is not null ||
            _scopedMaterialsCells is not null || _scopedMaterialsInvoiceFact is not null || _materialsSalePreviews.Count!=0 ||
            prewarm.Checkpoint() is not {} checkpoint || !checkpoint.MatchesDisplayFloor(burst.Cursor,tab.DisplayKinds))
            return false;
        var snapshot=prewarm.Read.Result;
        if(snapshot.HistoryLost || !ReferenceEquals(snapshot.Cursor,checkpoint.Cursor) ||
            !snapshot.EnabledKinds.SetEquals(prewarm.Kinds) || snapshot.Data.Locked)return false;
        // Match the same early native publication the normal accepted cold
        // read would lend. A late diagnostic sidecar is not substituted.
        var sales=OrdinarySalePublication<CostMaterialsPosition>.OpeningPublicationFor(snapshot.Data,checkpoint.Cursor);
        if(_materialsLoading)CancelMaterialsRead(); // completed SQL cannot be canceled; retire old formatter/prefix
        else _materialsAcceptedPrewarm=null;
        if(!SourceCurrent() || !ColdAcceptedBasis("materials") || MaterialsGrid?.ItemsSource is not null)return false;
        tab.ColdMaterialsRead=(checkpoint,visit);
        tab.ColdMaterials=snapshot.Data;
        tab.ColdMaterialsOrdinarySales=sales is null?null:(sales,checkpoint.Cursor);
        StartupTrace.Mark("accepted_materials_prewarm_native_reused");
        return true;
    }

    private bool NeedsMaterialsPrewarm(Guid epoch) => _materialsPrewarmEpoch != epoch &&
        (_materialsFeedBasis is not { IsPartial: false } shown || shown.ProtocolEpoch != epoch);

    private void ScheduleMaterialsPrewarm()
    {
        // Вызывается из хвоста публикации, пока чтение сметы ещё считается активным:
        // здесь — только устойчивые признаки, условие «смета осела» — при простое.
        if (_materialsPrewarmScheduled || !_isKp || _detached || _scopedReadNonce is null ||
            _visibleEstimateMode != "estimate" || _scopedCursor is not { IsPartial: false } owner ||
            !NeedsMaterialsPrewarm(owner.ProtocolEpoch)) return;
        _materialsPrewarmScheduled = true;
        _ = Dispatcher.InvokeAsync(() =>
        {
            _materialsPrewarmScheduled = false;
            if (!CanPrewarmMaterials || _scopedCursor is not { } current) return;
            _materialsPrewarmEpoch = current.ProtocolEpoch;
            _ = LoadMaterialsAsync(prewarm: true);
        }, DispatcherPriority.ApplicationIdle);
    }

    // Только осевшая опубликованная смета простого КП в scoped-режиме: без правок, записи,
    // конфликта, чтения или перезагрузки. Ввод и действия пользователя всегда важнее подготовки.
    private bool CanPrewarmMaterials =>
        _isKp && !_detached && IsLoaded && IsVisible && _scopedReadNonce is not null &&
        _visibleEstimateMode == "estimate" && EstimateTablePanel.IsVisible &&
        _estimate is not null && _scopedCursor is { IsPartial: false } owner &&
        NeedsMaterialsPrewarm(owner.ProtocolEpoch) && !_inlineStagesOn &&
        !_materialsLoading && !_materialsBusy && _costTabSavingMode is null &&
        !_reloadTimer.IsEnabled && !_refreshing && !_reloadAfterAttach && !_serverConflict &&
        Volatile.Read(ref _pendingWrites) == 0 && !_saveAwaitingReadback && !_cellSaveQueue.Blocked &&
        CanReadSettledEstimate && !HasCellRecovery && !HasActiveCostGridEdit() &&
        !MaterialsPreparedCurrent;

    // Показанные строки и исходники записи относятся к текущей ревизии и курсору владельца.
    // The first visible visit may adopt its own prewarm. A foreground read,
    // a hidden tab or a later visit must still match its original visit exactly.
    internal static bool MaterialsLoadVisitMatches(int startedVisit, int currentVisit,
        bool prewarm, bool materialsVisible) =>
        startedVisit == currentVisit ||
        prewarm && materialsVisible && currentVisit == unchecked(startedVisit + 1);

    private bool MaterialsPreparedCurrent =>
        !_materialsLoading && _materialsData is not null && _materialsRevision.Length != 0 &&
        _materialsRevision == _serverRevision && MaterialsGrid?.ItemsSource is not null &&
        _scopedMaterialsCursor is { IsPartial: false } shown && _scopedCursor is { IsPartial: false } owner &&
        shown.IsCompletedContinuationOf(owner);

    // Hidden participates in ordinary WPF layout, unlike Collapsed. Let the Dispatcher
    // do that work rather than forcing a synchronous measure/arrange on the active window.
    private void LayoutPreparedMaterials()
    {
        var panel = MaterialsPanel;
        if (!IsLoaded || !IsVisible || !EstimateTablePanel.IsVisible || panel.Visibility != Visibility.Collapsed) return;
        panel.Visibility = Visibility.Hidden;
    }
}
