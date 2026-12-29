using System.Windows;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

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
        Func<SqlFeedSnapshot.OwnedProjectionCheckpoint?> Checkpoint)
    {
        // Dispatcher-owned loan of only the live accepted display. The
        // original reader still owns the native task and its cancellation.
        internal Func<ScopedMaterialsSnapshot,bool>? AcceptedFormatterOwner;
        // Only a positively proved, unlinked native company owner from the
        // parent publication. Null is not permission to borrow a company read.
        internal SqlSectionIdentity? CompanyOwner { get; init; }
    }
    private MaterialsAcceptedPrewarm? _materialsAcceptedPrewarm;
    // One completed, unpublished native packet may survive exactly KP -> Summary ->
    // first Materials. No active reader, formatter or second writer crosses the edge.
    private MaterialsAcceptedPrewarm? _materialsCleanPrewarm;

    // Workspace projects LegalIdentity.CompanyId from the LEFT JOIN to
    // agreements, not from c.company_id. An ordinary unlinked company KP
    // has no agreement card; a present conflicting card is never a loan or a
    // retained complete Materials packet.
    private static bool CompanyMaterialsLegalMetadataMatches(DocRow doc) =>
        doc is {Kind:"kp",CompanyId:>0,Locked:false,IsKpArchived:false,StageOf:null,
            StageRest:false,BaseContractId:null} &&
        (doc.LegalIdentity is null || doc.LegalIdentity is {AgreementId:null,ActiveCard:false,
            Number:"",Date:"",CompanyId:null,AnnexNumber:""});

    // The full canonical parent capture already counted every linked stage
    // and act. Do not scan its graph on the dispatcher or derive ownership
    // from the company label. The packet proves its own identity again below.
    private SqlSectionIdentity? CleanCompanyMaterialsPrewarmOwner(EstimateDocument document,
        SqlWriteFeedCursor cursor,string nonce) =>
        CompanyMaterialsLegalMetadataMatches(_doc) && _doc.Id==_contractId && _doc.ObjectId==_objectId
            ? CleanCompanyMaterialsNativeOwner(document,cursor,nonce):null;

    // One typed native owner proof, shared by the existing complete prewarm
    // policy and the independently fenced scalar palette loan.
    private SqlSectionIdentity? CleanCompanyMaterialsNativeOwner(EstimateDocument document,
        SqlWriteFeedCursor cursor,string nonce) =>
        ReferenceEquals(document,_estimate) && ReferenceEquals(cursor,_scopedCursor) && _scopedReadNonce==nonce &&
        OrdinaryEstimateMoneyOwner && _doc.CompanyId is >0 && _scopedStructureIdentity is {} native &&
        SqlNoteWriteBaseline.IsIndependentNumericOwner(native) && native.CompanyId==_doc.CompanyId &&
        native.ContractId==_contractId && native.ObjectId==_objectId && native.ProtocolEpoch==cursor.ProtocolEpoch &&
        native.Form==document.Form && FinancialBasisCurrent(_scopedEstimateFinancial,cursor) &&
        _scopedEstimateFinancial!.Original is {EstimateCells:true,SummaryLink:null,Graph:
            {HasCompleteNativeSnapshot:true,HasOtherContract:false,HasLinkedWarmTerms:false} graph} parent &&
        parent.Identity==native && parent.FixtureNonce==nonce && graph.OwnerId==native.ContractId
        ? native:null;

    private SqlFinancialGraphOriginal.UnchangedSummarySource? CaptureDerivedMaterialsParent(EstimateDocument? document,
        SqlWriteFeedCursor? cursor,string? nonce) =>
        document is not null && cursor is {IsPartial:false} && nonce is not null &&
        CleanCompanyMaterialsNativeOwner(document,cursor,nonce) is not null
            ? CaptureWarmSummarySource(document,cursor):null;

    // SetDocument already has this canonical parent from its own completed
    // Snapshot. Its receipt/publication is still being verified: this is
    // only a worker comparison operand, never permission to edit. The
    // derived editor still requires ScopedEstimateReady and exact current refs.
    private SqlFinancialGraphOriginal.UnchangedSummarySource? CaptureStagedDerivedMaterialsParent(
        EstimateLoad? loaded,EstimateDocument document,SqlWriteFeedCursor? cursor) =>
        loaded is {FeedHistoryLost:false,Financial:{} financial,EnabledKinds:{} kinds,StructureIdentity:{} identity} &&
        cursor is {IsPartial:false} && _scopedReadNonce is {} nonce &&
        ReferenceEquals(loaded.Estimate,document) && ReferenceEquals(loaded.ScopedCursor,cursor) &&
        ReferenceEquals(financial,_scopedEstimateFinancial) && ReferenceEquals(kinds,_scopedFeedKinds) &&
        ReferenceEquals(identity,_scopedStructureIdentity) &&
        CleanCompanyMaterialsNativeOwner(document,cursor,nonce)==identity
            ? new(financial.Original,cursor,kinds.ToHashSet()):null;

    private bool CleanMaterialsPrewarmOwner(MaterialsAcceptedPrewarm held) =>
        _isKp && !_detached && IsLoaded && IsVisible && !_inlineStagesOn &&
        _doc is {Kind:"kp",CompanyId:null or >0,StageOf:null,StageRest:false,IsKpArchived:false,BaseContractId:null} &&
        (_doc.CompanyId is null
            ? _doc.LegalIdentity is {AgreementId:null,AnnexNumber:""} && held.CompanyOwner is null
            : held.CompanyOwner is {} company && company==CleanCompanyMaterialsPrewarmOwner(held.Document,held.Owner,held.Nonce)) &&
        _estimate is {Locked:false,MoneyFromStages:false} document &&
        ReferenceEquals(held.Document,document) && ReferenceEquals(held.Owner,_scopedCursor) &&
        held.Contract==_contractId && held.Connection==_sqlConnectionString && held.Nonce==_scopedReadNonce &&
        held.Revision==_serverRevision && held.Revision==_publishedEstimateRevision && held.Session==_scopedSession &&
        _scopedFeedKinds is {} kinds && held.Kinds.SetEquals(kinds) &&
        !_serverConflict && !_reloadAfterAttach && !_reloadTimer.IsEnabled &&
        !_scopedWritePending && _scopedCellBurst is null && _scopedConfirmedReadback is null && _scopedUnresolved is null &&
        !HasCellRecovery && !HasUnsettledCacheWrites && !HasActiveEstimateEdit() && !HasActiveCostGridEdit() &&
        !_materialsBusy && _materialsData is null && _materialsBuilt.Count==0 && MaterialsGrid?.ItemsSource is null &&
        _materialsFeedBasis is null && _materialsFeedObserved is null && _scopedMaterialsCursor is null &&
        _scopedMaterialsCells is null && _scopedMaterialsPalette is null &&
        _scopedMaterialsInvoiceFact is null && _materialsSupplierPublication is null &&
        _materialsPendingOrder is null && _materialsSalePreviews.Count==0 &&
        Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId,_objectId,this);

    private MaterialsAcceptedPrewarm? CaptureCompletedCleanMaterialsPrewarm() =>
        _visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible && !MaterialsPanel.IsVisible &&
        _materialsLoading && _materialsLoadingAsPrewarm && _materialsLoadRequest.IsPending &&
        IsSettledForRead(allowHiddenMaterialsPrewarm:true) &&
        _materialsAcceptedPrewarm is {AcceptedFormatterOwner:null} held && held.Read.IsCompletedSuccessfully &&
        held.Version==_materialsLoadVersion && held.Visit==_materialsFeedVisit && CleanMaterialsPrewarmOwner(held) &&
        MatchAcceptedPrewarmPacket(held,held.Read.Result,held.Owner,_scopedFeedKinds) is not null
            ? held:null;

    private MaterialsAcceptedPrewarm? TakeCompletedCleanMaterialsPrewarm()
    {
        var held=_materialsCleanPrewarm;
        _materialsCleanPrewarm=null; // at most one first visit; all failures use the normal read
        return held is not null && _visibleEstimateMode=="materials" && MaterialsPanel.IsVisible &&
            !_materialsLoading && IsSettledForRead(allowHiddenMaterialsPrewarm:false) &&
            _materialsLoadVersion==unchecked(held.Version+1) && _materialsFeedVisit==unchecked(held.Visit+1) &&
            CleanMaterialsPrewarmOwner(held) ? held:null;
    }

    // The old packet already proved each native writer role independently. A
    // fresh, guarded *identical completed* checkpoint proves their preimages
    // are still the same, not just an equal DTO. Recheck current unsigned
    // document/links, exact native terms and field admission independently.
    // Return the original packet with its original cursor (never recertify its
    // graph to this transaction or rebind originals to a new journal floor).
    private static ScopedMaterialsSnapshot? ReuseCompletedCleanMaterialsPrewarm(MaterialsAcceptedPrewarm held,
        SqlConnection conn,SqlTransaction tx,SqlFeedSnapshot.OwnedProjectionCheckpoint current,CancellationToken token)
    {
        if(!held.Read.IsCompletedSuccessfully || !current.MatchesDisplayFloor(held.Owner,held.Kinds))return null;
        var packet=held.Read.Result;
        if(MatchAcceptedPrewarmPacket(held,packet,held.Owner,held.Kinds) is not {} saved ||
            !current.MatchesDisplayFloor(saved.Cursor,packet.EnabledKinds) ||
            // A large display may retain its actual absent cell role only when
            // the original capped selection took the root-budget exit. No
            // new originals, role admission or cursor are inferred from Data.
            (packet.Cells is null ? !packet.CellsRootBudgetExceeded || packet.PlanLeaf is not null : packet.CellsRootBudgetExceeded) ||
            packet.Financial is not {Original:var native} finance || !ReferenceEquals(finance.Cursor,packet.Cursor) ||
            native.FixtureNonce!=held.Nonce || native.SummaryLink is not null ||
            native.Identity is not {Schema32Fixture:true,Kind:"kp",CompanyId:null or >0,
                AgreementId:null,BaseContractId:null,StageOf:null,Locked:false,AnnexNumber:"",Form:"" or "kp"} identity ||
            (held.CompanyOwner is null ? identity.CompanyId is not null : identity!=held.CompanyOwner) ||
            identity.ContractId!=held.Contract || identity.ProtocolEpoch!=packet.Cursor.ProtocolEpoch ||
            // Preserve the actual captured palette (including absence), never
            // borrow company color originals from a different owner or cut.
            (packet.Palette is {} palette && (!ReferenceEquals(palette.Cursor,packet.Cursor) ||
                palette.Originals.Any(p=>p.Key!=p.Value.PositionId || p.Value.NoteOwner!=identity))) ||
            // The shared Materials reader supplies its graph with the display.
            // Its completed native task is the authority here, not the separate
            // canonical graph-only decoder's HasCompleteNativeSnapshot seal.
            native.Graph is not {HasOtherContract:false} graph ||
            graph.OwnerId!=held.Contract || !SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(graph,identity))return null;
        try
        {
            var fields=SqlPositionFeedProjection.MaterialsDraftFields | SqlPositionFeedFields.Note;
            if(packet.Suppliers is not null)fields |= SqlPositionFeedFields.Supplier | SqlPositionFeedFields.FactCost;
            if(packet.Articles is not null && packet.EnabledKinds.Contains(SqlTotalsArticleCommand.FixtureKind))
                fields |= SqlPositionFeedFields.ContractTotalsArticles;
            if(!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,fields,token) ||
                SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,held.Contract,token)!=identity ||
                !SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,graph,token))return null;
            token.ThrowIfCancellationRequested();
            return packet;
        }
        catch(SqlWriteDependencyException){return null;}
    }

    private static SqlFeedSnapshot.OwnedProjectionCheckpoint? MatchAcceptedPrewarmPacket(MaterialsAcceptedPrewarm prewarm,
        ScopedMaterialsSnapshot snapshot,SqlWriteFeedCursor floor,IReadOnlySet<string>? kinds) =>
        prewarm.Read.IsCompletedSuccessfully && ReferenceEquals(snapshot,prewarm.Read.Result) &&
        prewarm.Checkpoint() is {} checkpoint && checkpoint.MatchesDisplayFloor(floor,kinds) &&
        !snapshot.HistoryLost && ReferenceEquals(snapshot.Cursor,checkpoint.Cursor) &&
        snapshot.EnabledKinds.SetEquals(prewarm.Kinds) && !snapshot.Data.Locked ? checkpoint:null;

    // Lend the existing native task on the first actual Materials visit of
    // an already accepted ordinary KP literal. Await only its immutable full
    // result (not a provisional prefix), without blocking input/navigation or
    // canceling the reader when the display lease ends. The same completed
    // packet/checkpoint proof below covers both ready and still-running reads.
    private async Task<bool> TryAdoptMaterialsPrewarmAsync(AcceptedCellTab tab,Func<bool> acceptedCurrent,CancellationToken token)
    {
        if(_materialsAcceptedPrewarm is not {} prewarm ||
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
        bool OwnColdRead()=>SourceCurrent() && ReferenceEquals(prewarm,_materialsAcceptedPrewarm) && prewarm.Version==_materialsLoadVersion &&
            !_materialsBusy && (!_materialsLoading || _materialsLoadingAsPrewarm) &&
            MaterialsGrid is {ItemsSource:null} && _materialsData is null && _materialsBuilt.Count==0 &&
            _materialsFeedBasis is null && _materialsFeedObserved is null && _scopedMaterialsCursor is null &&
            _scopedMaterialsCells is null && _scopedMaterialsInvoiceFact is null && _materialsSalePreviews.Count==0;
        void RetireCompletedRead()
        {
            // Never cancel someone else's load or a still-running native read.
            if(!OwnColdRead() || !prewarm.Read.IsCompleted)return;
            if(_materialsLoading)CancelMaterialsRead();
            else _materialsAcceptedPrewarm=null;
        }
        if(!OwnColdRead())return false;
        var waited=!prewarm.Read.IsCompleted;
        Func<ScopedMaterialsSnapshot,bool>? waitingOwner=null;
        if(waited)
        {
            waitingOwner=snapshot=>OwnColdRead() && !token.IsCancellationRequested &&
                MatchAcceptedPrewarmPacket(prewarm,snapshot,burst.Cursor,tab.DisplayKinds) is not null;
            prewarm.AcceptedFormatterOwner=waitingOwner;
            StartupTrace.Mark("accepted_materials_prewarm_native_wait");
        }
        ScopedMaterialsSnapshot snapshot;
        try
        {
            // Only the accepted display wait is canceled on a tab/owner
            // change. The original request still owns the single SQL task.
            snapshot=await prewarm.Read.WaitAsync(token);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){return false;}
        catch(Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            RetireCompletedRead(); // the matching old load failed; normal cold proof may retry the read
            return false;
        }
        finally
        {
            if(ReferenceEquals(prewarm.AcceptedFormatterOwner,waitingOwner))prewarm.AcceptedFormatterOwner=null;
        }
        if(!OwnColdRead())return false;
        if(MatchAcceptedPrewarmPacket(prewarm,snapshot,burst.Cursor,tab.DisplayKinds) is not {} checkpoint)
        {
            RetireCompletedRead(); // only this completed native packet may be discarded, never substituted
            return false;
        }
        // Match the same early native publication the normal accepted cold
        // read would lend. A late diagnostic sidecar is not substituted.
        var sales=OrdinarySalePublication<CostMaterialsPosition>.OpeningPublicationFor(snapshot.Data,checkpoint.Cursor);
        RetireCompletedRead(); // SQL is complete; retire only the original formatter/prefix
        if(!SourceCurrent() || !ColdAcceptedBasis("materials") || MaterialsGrid?.ItemsSource is not null)return false;
        tab.ColdMaterialsRead=(checkpoint,visit);
        tab.ColdMaterials=snapshot.Data;
        tab.ColdMaterialsOrdinarySales=sales is null?null:(sales,checkpoint.Cursor);
        StartupTrace.Mark("accepted_materials_prewarm_native_reused");
        if(waited)StartupTrace.Mark("accepted_materials_prewarm_pending_native_reused");
        return true;
    }

    // Only the unpublished, unborrowed background read may yield. Callers
    // must recheck their own admission and owner after cancellation.
    private bool CanRetireHiddenMaterialsPrewarm(string connection,string nonce)
    {
        if(CanTransferDocument || !_isKp || _detached || !IsLoaded || !IsVisible ||
            _doc is not {Kind:"kp",StageOf:null,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:null or >0} ||
            _estimate is not {Locked:false} document || _inlineStagesOn || _visibleEstimateMode!="estimate" ||
            !EstimateTablePanel.IsVisible || MaterialsPanel.IsVisible || !_materialsLoading || !_materialsLoadingAsPrewarm ||
            !_materialsLoadRequest.IsPending || _materialsExcelCancellation is not null || _materialsSupplierPublication is not null ||
            _materialsPendingOrder is not null || _materialsSalePreviews.Count!=0 ||
            _materialsSearchDebounce?.IsEnabled==true || _materialsData is not null || _materialsBuilt.Count!=0 ||
            MaterialsGrid?.ItemsSource is not null || _materialsFeedBasis is not null || _materialsFeedObserved is not null ||
            _scopedMaterialsCursor is not null || _scopedCellBurst is not null || _scopedConfirmedReadback is not null ||
            _scopedUnresolved is not null || _scopedWritePending || _serverConflict || HasCellRecovery || HasActiveCostGridEdit() ||
            !IsSettledForRead(allowHiddenMaterialsPrewarm: true) ||
            _materialsAcceptedPrewarm is not {AcceptedFormatterOwner:null} prewarm ||
            _scopedCursor is not {IsPartial:false} owner || _materialsPrewarmEpoch!=owner.ProtocolEpoch ||
            prewarm.Version!=_materialsLoadVersion || prewarm.Visit!=_materialsFeedVisit ||
            !ReferenceEquals(prewarm.Document,document) || !ReferenceEquals(prewarm.Owner,owner) ||
            prewarm.Contract!=_contractId || prewarm.Session!=_scopedSession || prewarm.Revision!=_serverRevision ||
            prewarm.Nonce!=nonce || _scopedReadNonce!=nonce || prewarm.Connection!=connection || _sqlConnectionString!=connection ||
            _scopedFeedKinds is not {} kinds || !prewarm.Kinds.SetEquals(kinds) ||
            Window.GetWindow(this) is not MainWindow main || !main.IsCurrentEstimatePage(_contractId,_objectId,this))return false;
        return true;
    }

    internal bool TryRetireHiddenMaterialsPrewarmForDocumentDeparture(string connection,string nonce)
    {
        if(!CanRetireHiddenMaterialsPrewarm(connection,nonce) || _estimate is not {} document ||
            _scopedCursor is not {} owner || Window.GetWindow(this) is not MainWindow main)return false;
        // A company-bearing estimate already owns its native financial and
        // identity proof at this exact publication. Reuse the canonical link/
        // act witness (no graph traversal, new SQL or company-option inference).
        if(_doc.CompanyId is long company &&
            (document.MoneyFromStages || _doc.LegalIdentity is not {AgreementId:null,AnnexNumber:""} ||
            !main.IsCurrentUnlinkedEmptyKpSource(_contractId,_objectId,company,this) ||
            _scopedEstimateIdentity is not {EstimateCells:true,Owner:{Schema32Fixture:true,Kind:"kp",Locked:false,StageOf:null,
                AgreementId:null,BaseContractId:null,AnnexNumber:"",Form:"" or "kp"} nativeOwner} native ||
            !ReferenceEquals(_scopedIdentityCursor,owner) || native.Nonce!=nonce || nativeOwner.CompanyId!=company ||
            nativeOwner.ContractId!=_contractId || nativeOwner.ObjectId!=_objectId || nativeOwner.ProtocolEpoch!=owner.ProtocolEpoch ||
            nativeOwner.Form!=document.Form || _scopedEstimateFinancial is not {} financial || !FinancialBasisCurrent(financial,owner) ||
            financial.Original.Identity!=nativeOwner || financial.Original.FixtureNonce!=nonce || financial.Original.SummaryLink is not null ||
            financial.Original.Graph is not {HasCompleteNativeSnapshot:true,HasOtherContract:false,HasLinkedWarmTerms:false}))return false;
        var previousCompany=_doc.CompanyId;
        CancelMaterialsRead(); // existing request/version fence; never cancel a foreground or accepted writer
        bool settled=CanTransferDocument && ReferenceEquals(document,_estimate) && ReferenceEquals(owner,_scopedCursor) &&
            _scopedReadNonce==nonce && _sqlConnectionString==connection && main.IsCurrentEstimatePage(_contractId,_objectId,this) &&
            _doc.CompanyId==previousCompany && (previousCompany is null || main.IsCurrentUnlinkedEmptyKpSource(_contractId,_objectId,previousCompany,this));
        if(settled)StartupTrace.Mark("empty_kp_hidden_materials_prewarm_retired");
        return settled;
    }

    private bool NeedsMaterialsPrewarm(Guid epoch) => _materialsPrewarmEpoch != epoch &&
        (_materialsFeedBasis is not { IsPartial: false } shown || shown.ProtocolEpoch != epoch);

    private void ScheduleMaterialsPrewarm()
    {
        ScheduleCostOpeningPrewarm();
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
            _ = PrewarmMaterialsThenCostAsync();
        }, DispatcherPriority.ApplicationIdle);
        async Task PrewarmMaterialsThenCostAsync()
        {
            await LoadMaterialsAsync(prewarm:true);
            ScheduleCostOpeningPrewarm();
        }
    }

    // Только осевшая опубликованная смета простого КП в scoped-режиме: без правок, записи,
    // конфликта, чтения или перезагрузки. Ввод и действия пользователя всегда важнее подготовки.
    private bool CanPrewarmMaterials =>
        _isKp && !_detached && IsLoaded && IsVisible && _scopedReadNonce is not null &&
        _visibleEstimateMode == "estimate" && EstimateTablePanel.IsVisible &&
        _estimate is not null && _scopedCursor is { IsPartial: false } owner &&
        NeedsMaterialsPrewarm(owner.ProtocolEpoch) && !_inlineStagesOn &&
        !_scopedPositionRemovalPreparing && !_materialsLoading && !_materialsBusy && _costTabSavingMode is null &&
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
