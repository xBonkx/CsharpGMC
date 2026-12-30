using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Вкладка «Итоги» КП — перенос python\smeta\ui\cost_totals_view.py: итоговые цифры
/// документа перед выдачей. Статьи: Материалы и СМР (монтаж) — из строк (как «Сводная»),
/// ПНР/Транспортные/Расходные материалы/Прочие расходы/Непредвиденные — реквизиты
/// договора; расходные/прочие/непредвиденные входят в себестоимость и уменьшают маржу.
/// «Маржа, %» = (розница − себестоимость) / себестоимость × 100; при нулевой
/// себестоимости процент не показывается. Для «НДС сверху» — строки «НДС X% (сверху)»
/// и «ИТОГО с НДС». Вписываемые ячейки подсвечены #FFF7E6; записи через
/// SqlServerCostTotals.SaveTotalsField (смр_amount вводится как ИТОГ СМР).
/// </summary>
public partial class EstimateView
{
    // ------------------------------------------------------------------ model
    /// <summary>Строка «Итогов» — статья или итог (cost_totals_view._show).</summary>
    public sealed partial class TotalsRow : System.ComponentModel.INotifyPropertyChanged
    {
        public string Kind { get; init; } = "line";   // line | total | vat | grand
        public string Key { get; init; } = "";
        public string Name { get; init; } = "";
        public string NameTip { get; init; } = "";
        public string CostText { get; init; } = "";
        public string SellText { get; init; } = "";
        public (string Text, string Percent, bool Negative) Margin { get; init; } = ("", "", false);
        public string MarginText => (_pendingFigures ?? this).Margin.Text;
        public string PctText => (_pendingFigures ?? this).Margin.Percent;
        public bool MarginNeg => (_pendingFigures ?? this).Margin.Negative;
        public bool CostEditable { get; init; }
        public bool SellEditable { get; init; }
        public string CostRaw { get; init; } = "";
        public string SellRaw { get; init; } = "";
        public string SellTip { get; init; } = "";
        public bool IsSubtotal => Kind == "total";
        public bool IsBold => Kind is "total" or "grand";
        public bool CanEdit(string column) => Kind == "line" && (column switch
        {
            "cost" => CostEditable,
            "sell" => SellEditable,
            _ => false,
        });

    }

    // ------------------------------------------------------------------ state
    private CostTotalsData? _costTotalsData;
    // Figures already held by the bound rows and tiles. Unlike the write
    // original they outlive invalidation, exactly as those rows do.
    private CostTotalsData? _totalsShownData;
    // Canonical amounts from the completed row/tile bind; read only with its exact publication.
    private (decimal Cost, decimal Sell) _totalsShownSubtotals;
    private CostSummaryData? _totalsSourceSummary;
    private string _totalsRevision = "";
    // Parent identity, last full financial snapshot, and latest no-change observation.
    private SqlWriteFeedCursor? _totalsFeedOwner, _totalsPublishedCursor, _totalsFeedObserved;
    private IReadOnlySet<string>? _totalsFeedKinds;
    private SqlServerCostTotals.OwnedTotals? _totalsPublishedRead;
    // A terminal mixed read may finish while КП is visible. Keep only that verified
    // immutable result; normal refresh/invalidation or a changed owner drops it.
    private sealed record VerifiedMixedArticleFrame(SqlServerCostTotals.OwnedTotals Read, string Revision, string Connection, string Nonce, Guid Session);
    private VerifiedMixedArticleFrame? _mixedArticleTerminal;
    private int _totalsFeedVisit;
    private bool _totalsBindingIncomplete;
    private readonly SemaphoreSlim _totalsReadGate = new(1, 1);
    private bool TotalsSnapshotReady => _visibleEstimateMode == "totals" &&
        !_totalsLoading && !_serverConflict && (_totalsPendingDisplay is null || TotalsArticleBurstOpen) &&
        !string.IsNullOrWhiteSpace(_totalsRevision) && _totalsRevision == _serverRevision &&
        (_scopedReadNonce is not null
            ? _estimate is { } estimate && (ScopedEstimateReady(estimate) || TotalsArticleBurstOpen) && _scopedTotalsGridOriginal is not null &&
                ReferenceEquals(_totalsFeedOwner, _scopedCursor)
            : ActiveEstimateWriter() && CostTabCanQueue("totals"));
    private bool _totalsLoading;
    private int _totalsLoadVersion;
    private readonly GridSearchRequestSlot _totalsLoadRequest = new();

    // ------------------------------------------------------------------ lazy UI
    private EstimateTotalsPanel? TotalsView => TotalsPanel?.Child as EstimateTotalsPanel;
    private DataGrid? TotalsGrid => TotalsView?.TotalsGrid;

    private EstimateTotalsPanel EnsureTotalsView()
    {
        if (TotalsView is { } existing) return existing;
        using var timing = GmcSmeta.Core.StartupTrace.Measure("estimate_lazy_totals");
        var view = new EstimateTotalsPanel();
        view.TotalsGrid.BeginningEdit += TotalsGrid_BeginningEdit;
        view.TotalsGrid.PreparingCellForEdit += TotalsGrid_PreparingCellForEdit;
        view.TotalsGrid.CellEditEnding += TotalsGrid_CellEditEnding;
        // LayoutUpdated is global to the dispatcher: a hidden cached totals tab
        // does not need to poll its tag during layout of another document.
        view.TotalsGrid.LayoutUpdated += (_, _) =>
        {
            if (view.TotalsGrid.IsVisible) SyncTotalsEditAvailability();
        };
        view.TotalsGrid.IsVisibleChanged += (_, _) =>
        {
            if (_totalsPendingDisplay is { } pending)
            {
                if (!RetainingAcceptedCellTab || !CanRetainTotalsDisplay(pending))
                    ClearTotalsPendingDisplay(pending);
            }
            SyncTotalsEditAvailability();
        };
        view.TotalsGrid.Unloaded += (_, _) => ClearTotalsPendingDisplay(_totalsPendingDisplay);
        AttachScopedReadbackWake(view.TotalsGrid);
        TotalsPanel.Child = view;
        SyncTotalsEditAvailability();
        return view;
    }

    // The row eligibility is authoritative; transient load/write/conflict state
    // must not advertise an editor that BeginningEdit would reject.
    private void SyncTotalsEditAvailability()
    {
        if (TotalsView is not { } view) return;
        var grid = view.TotalsGrid;
        var ready = TotalsSnapshotReady;
        // Avoid boxing a bool on every visible layout; keep the exact bool Tag
        // consumed by the existing cell styles, and notify only on a transition.
        if (grid.Tag is not bool current || current != ready)
            grid.Tag = ready;

        // An interrupted bind can contain both old and new values. Cover it as a unit,
        // without hiding the grid itself or changing its focus, selection or poll lifetime.
        var mask = _scopedReadNonce is not null && _totalsBindingIncomplete ? Visibility.Visible : Visibility.Collapsed;
        if (view.TotalsBindingMask.Visibility != mask) view.TotalsBindingMask.Visibility = mask;
    }

    // ------------------------------------------------------------------ load
    private void SupersedeTotalsRead()
    {
        var retired = _totalsLoadVersion++;
        ClearTotalsOpening(retired);
        RetireChangedAcceptedColdTarget("totals", changedOnly: false);
        _totalsLoading = false;
        SyncTotalsEditAvailability();
        _totalsLoadRequest.Cancel();
    }

    private void CancelTotalsRead()
    {
        if (_totalsLoading) SupersedeTotalsRead();
    }

    private void InvalidateCostTotals()
    {
        RetireCostOpeningPrewarm();
        SupersedeTotalsRead();
        _mixedArticleTerminal = null;
        _costTotalsData = null;
        _totalsPublishedRead = null;
        _totalsTransportInput = null;
        _scopedTotalsGridOriginal = null;
        // Invalidation retires the view, not the last observed journal identity.
        _totalsFeedOwner = null;
        _totalsFeedKinds = null;
        _totalsSourceSummary = null;
        _totalsRevision = "";
        SyncTotalsEditAvailability();
        if (_scopedReadNonce is not null && _visibleEstimateMode == "totals") UpdateUndoButtons();
        if (_detached && TotalsGrid is { } grid)
        {
            ClearTotalsPendingDisplay(_totalsPendingDisplay);
            grid.ItemsSource = null;
        }
    }

    // Preflight and an unresolved COMMIT cannot authorize a preview clear.
    private TotalsPendingDisplay? CaptureTotalsPendingReadback() =>
        !_scopedWritePending && _scopedUnresolved is null && Volatile.Read(ref _pendingWrites) == 0 &&
        _totalsPendingDisplay is { Outcome: not null } settled ? settled : null;

    private SqlServerCostTotals.OwnExpense? TotalsFifoReadback(ScopedCellBurst burst) =>
        burst is { Running:false, TotalsBasis:not null, TotalsEvidence:{ } saved } &&
        saved.ReceiptCount == burst.Accepted.Count && burst.Connection == _sqlConnectionString &&
        saved.Session == _scopedSession && saved.Command.FixtureNonce == _scopedReadNonce &&
        saved.Before.ContractId == _contractId && ReferenceEquals(saved.Published,_totalsPublishedCursor) &&
        !_scopedWritePending && Volatile.Read(ref _pendingWrites) == 0 && !_detached && !_serverConflict &&
        _saveError is null && _scopedUnresolved is null ? saved : null;

    // Only the original visible visit may consume or clear its preview. The parent can
    // verify the same immutable ledger after navigation without painting the hidden source.
    private SqlServerCostTotals.OwnExpense? OwnExpenseReadback(TotalsPendingDisplay? pending) =>
        pending is { Outcome: PendingCellOutcome.Confirmed, Batch: { } batch, Writer: { } burst } &&
        ReferenceEquals(pending,_totalsPendingDisplay) && pending.Visit == _totalsFeedVisit &&
        batch.Count == burst.Accepted.Count && batch.All(c => c.Outcome == PendingCellOutcome.Confirmed)
            ? TotalsFifoReadback(burst) : null;

    private sealed record CostOpeningPrewarm(EstimateDocument Document,DocRow Metadata,SqlWriteFeedCursor Cursor,string Connection,string Nonce,
        Guid Session,string Revision,IReadOnlySet<string> Kinds,CancellationTokenSource Cancellation,Task<SqlServerCostTotals.OwnedTotals> Read,
        SqlSectionIdentity? CompanyOwner);
    private CostOpeningPrewarm? _costOpeningPrewarm;
    private Guid? _costOpeningPrewarmEpoch;
    private bool _costOpeningPrewarmScheduled;

    private SqlSectionIdentity? CostOpeningCompanyOwner(EstimateDocument document,SqlWriteFeedCursor floor)
    {
        if(SummaryCompanyMetadataHint(_doc,_contractId,document.MoneyFromStages) is not {} company ||
            _scopedEstimateFinancial is not {} parent || !FinancialBasisCurrent(parent,floor) ||
            parent.Original.Identity is not {} identity || !SqlNoteWriteBaseline.IsIndependentNumericOwner(identity) ||
            identity.ContractId!=_contractId || identity.ProtocolEpoch!=floor.ProtocolEpoch ||
            identity.ObjectId!=company.ObjectId || identity.CompanyId!=company.CompanyId || identity.Form!=document.Form ||
            parent.Original.FixtureNonce!=_scopedReadNonce ||
            parent.Original.Graph is not {HasCompleteNativeSnapshot:true,HasLinkedWarmTerms:false,HasOtherContract:false} graph ||
            graph.OwnerId!=identity.ContractId ||
            !graph.Cells.TryGetValue(new(SqlWriteEntity.Object,identity.ObjectId,"archived"),out var archived) ||
            !archived.MatchesNative(false)) return null;
        return identity;
    }

    private bool CostOpeningPrewarmCurrent(CostOpeningPrewarm held) =>
        ReferenceEquals(held,_costOpeningPrewarm) && !_detached && IsLoaded && IsVisible && IsEnabled &&
        OrdinaryEstimateMoneyOwner &&
        (held.CompanyOwner is {} company ? company==CostOpeningCompanyOwner(held.Document,held.Cursor) :
            SqlOrdinarySaleOpening.MayProbe(_doc,_contractId,held.Document.MoneyFromStages)) &&
        ReferenceEquals(held.Metadata,_doc) && ReferenceEquals(held.Document,_estimate) && ReferenceEquals(held.Cursor,_scopedCursor) &&
        (_scopedFeedCursor??held.Cursor).IsSameCompletedCheckpoint(held.Cursor) && held.Document.ContractId==_contractId &&
        held.Connection==_sqlConnectionString && held.Nonce==_scopedReadNonce && held.Session==_scopedSession &&
        held.Revision==_serverRevision && held.Revision==_publishedEstimateRevision &&
        _scopedFeedKinds is {} kinds && held.Kinds.SetEquals(kinds) && !_serverConflict && _saveError is null && _scopedUnresolved is null &&
        _scopedQueue?.Blocked!=true && !_estimateReadbackPublicationPending;

    private SqlServerCostTotals.OwnedTotals? MatchCostOpeningPrewarm(CostOpeningPrewarm held)
    {
        if(!CostOpeningPrewarmCurrent(held) || !held.Read.IsCompletedSuccessfully)return null;
        var packet=held.Read.Result;var doc=held.Document;
        return !packet.HistoryLost && packet.MinimumValidVersion<=held.Cursor.Version && packet.Cursor.IsSameCompletedCheckpoint(held.Cursor) &&
            held.Kinds.SetEquals(packet.EnabledKinds) && packet.Opening is {} opening && opening.Nonce==held.Nonce &&
            opening.SameOpeningAmounts is {Exact:true} amounts && ReferenceEquals(amounts.Data,opening.Data) &&
            ReferenceEquals(packet.Document,opening.Data.DocumentTotals) && packet.Document==doc.Totals &&
            opening.Data.Origin?.ContractId==doc.ContractId && opening.Data.SmrContract==doc.Totals.Smr &&
            doc.RoundRows is bool roundRows && opening.Data.RoundClientRows==roundRows && opening.Data.RowRounding==doc.RowRounding &&
            opening.Data.Rows is SqlServerCostSummary.OpeningRows rows && rows.IsOwner(opening.Data) &&
            opening.Rules.Has(doc.Form,"vat_top")==doc.VatTop && packet.Totals.VatTop==doc.VatTop && !packet.Totals.Locked &&
            (held.CompanyOwner is not {} company ||
                packet.Original?.LegalOwner==company &&
                packet.HeaderBasis?.BorrowCompanyOpeningClient(packet,opening,held.Nonce,(company.ObjectId,company.CompanyId!.Value)) is not null)
            ? packet:null;
    }

    // The optional native read has its own cancellation, not the active write
    // queue, the hidden WPF grid or a destination visit's request token.
    private void RetireCostOpeningPrewarm()
    {
        var held=_costOpeningPrewarm;_costOpeningPrewarm=null;
        if(held is not null)_=CancelCostOpeningPrewarmAsync(held);
    }
    private static async Task CancelCostOpeningPrewarmAsync(CostOpeningPrewarm held)
    {
        try{await held.Cancellation.CancelAsync().ConfigureAwait(false);}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        try{await held.Read.ConfigureAwait(false);}catch(Exception){/* optional canceled/refused read */}
        finally{held.Cancellation.Dispose();}
    }
    private async Task ObserveCostOpeningPrewarmAsync(CostOpeningPrewarm held)
    {
        try{await held.Read;}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        if(ReferenceEquals(held,_costOpeningPrewarm) && MatchCostOpeningPrewarm(held) is null)RetireCostOpeningPrewarm();
    }
    private async Task<(SqlServerCostTotals.OwnedTotals Packet,Func<bool> Current)?> AwaitCostOpeningPrewarmAsync(
        EstimateDocument? document,SqlWriteFeedCursor? owner,CancellationToken token)
    {
        if(_costOpeningPrewarm is not {} held || !ReferenceEquals(document,held.Document) || !ReferenceEquals(owner,held.Cursor) ||
            !CostOpeningPrewarmCurrent(held))return null;
        try{await held.Read.WaitAsync(token);}
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception){return null;}
        if(MatchCostOpeningPrewarm(held) is not {} packet)return null;
        return (packet,()=>ReferenceEquals(packet,MatchCostOpeningPrewarm(held)));
    }
    private void ScheduleCostOpeningPrewarm()
    {
        if(_costOpeningPrewarmScheduled || _costOpeningPrewarm is not null || _detached || _visibleEstimateMode!="estimate" ||
            _scopedCursor is not {IsPartial:false} floor || _costOpeningPrewarmEpoch==floor.ProtocolEpoch ||
            _costSummaryData is not null || _costTotalsData is not null || _summaryFeedBasis is not null || _totalsPublishedCursor is not null)return;
        _costOpeningPrewarmScheduled=true;
        _=Dispatcher.InvokeAsync(()=>
        {
            _costOpeningPrewarmScheduled=false;
            if(_costOpeningPrewarm is not null || _visibleEstimateMode!="estimate" || !EstimateTablePanel.IsVisible ||
                !OrdinaryEstimateMoneyOwner || _estimate is not {} document || document.Form is not ("" or "kp") ||
                _scopedCursor is not {IsPartial:false} owner || _costOpeningPrewarmEpoch==owner.ProtocolEpoch || _scopedReadNonce is not {} nonce ||
                _scopedFeedKinds is not {} enabled || !enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) ||
                _materialsPrewarmScheduled || _materialsLoading || _summaryLoading || _totalsLoading ||
                _costSummaryData is not null || _costTotalsData is not null || _summaryFeedBasis is not null || _totalsPublishedCursor is not null ||
                !ScopedEstimateReady(document) || !CanReadSettledEstimate || _reloadTimer.IsEnabled || _reloadAfterAttach ||
                HasCellRecovery || HasActiveCostGridEdit() || !(_scopedFeedCursor??owner).IsSameCompletedCheckpoint(owner) ||
                Window.GetWindow(this) is not MainWindow shell || !shell.IsCurrentEstimatePage(_contractId,_objectId,this))return;
            var ordinary=SqlOrdinarySaleOpening.MayProbe(_doc,_contractId,document.MoneyFromStages);
            var company=ordinary?null:CostOpeningCompanyOwner(document,owner);
            if(!ordinary && (company is null || !enabled.Contains(SqlTotalsArticleCommand.FixtureKind) ||
                !enabled.Contains(SqlProcurementFieldCommand.FixtureKind)))return;
            _costOpeningPrewarmEpoch=owner.ProtocolEpoch; // one passive attempt per document/epoch, not per edit
            var cancellation=new CancellationTokenSource();var kinds=enabled.ToHashSet();
            try
            {
                var read=SqlServerCostTotals.CaptureOwnedTotalsAsync(_sqlConnectionString,nonce,_contractId,owner,cancellation.Token,
                    ordinaryHint:ordinary,ordinaryOpeningSource:ordinary?CaptureWarmSummarySource(document,owner):null);
                var held=new CostOpeningPrewarm(document,_doc,owner,_sqlConnectionString,nonce,_scopedSession,_serverRevision,kinds,cancellation,read,company);
                _costOpeningPrewarm=held;
                StartupTrace.Mark("cost_opening_prewarm_started");
                _=ObserveCostOpeningPrewarmAsync(held);
            }
            catch(Exception ex){cancellation.Dispose();System.Diagnostics.Trace.WriteLine(ex);}
        },DispatcherPriority.ApplicationIdle);
    }

    private async Task LoadCostTotalsAsync()
    {
        if (_estimate is null || TotalsPanel is null || _detached) return;
        if (_totalsLoading || _costTabSavingMode == "totals") return;
        if (TryPublishMixedArticleTerminal()) return;
        // A return before the parent settles must not replace the source receipt window.
        // SetDocument requests the authoritative tab read again after resetting this FIFO.
        if (_totalsPendingDisplay is null && _scopedCellBurst?.TotalsBasis is not null &&
            (_scopedWritePending || _saveAwaitingReadback)) return;
        // Refreshes and cache checks must not instantiate an unopened tab.
        if (TotalsView is null && _visibleEstimateMode != "totals") return;
        if (HasGridEdit(TotalsGrid) || _totalsPendingDisplay is { Outcome: null }) return;
        if (ReferenceEquals(_scopedEstimatePollOwner, TotalsPanel))
            _scopedEstimatePollCancellation?.Cancel();
        var pendingDisplay = CaptureTotalsPendingReadback();
        var expense = OwnExpenseReadback(pendingDisplay);
        var expected = _serverRevision;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var nonce = _scopedReadNonce;
        var document = _estimate;
        var ordinaryHint=SqlOrdinarySaleOpening.MayProbe(_doc,contract,document?.MoneyFromStages==true);
        var displayed = _scopedCursor;
        var observedHistory = _totalsFeedObserved;
        var published = _totalsPublishedCursor;
        var visit = _totalsFeedVisit;
        // A visible scoped read must not enter the legacy snapshot path.
        if (nonce is not null && (_visibleEstimateMode != "totals" || displayed is not { IsPartial: false })) return;
        var ordinaryOpeningSource=ordinaryHint && observedHistory is null && published is null && pendingDisplay is null
            ? CaptureWarmSummarySource(document,displayed):null;
        var priorTotals = _costTotalsData;
        var priorOriginal = _scopedTotalsGridOriginal;
        var probeKinds = nonce is not null && displayed is not null && published is not null &&
            priorTotals is not null && TotalsGrid?.ItemsSource is not null &&
            !_totalsBindingIncomplete && !_totalsProjection.IsPending && _totalsPendingDisplay is null &&
            !_serverConflict && !HasUnsettledCacheWrites && _totalsRevision == expected &&
            ReferenceEquals(displayed, _totalsFeedOwner) && published.IsCompletedContinuationOf(displayed) &&
            observedHistory?.IsCompletedContinuationOf(published) == true
            ? _totalsFeedKinds : null;
        var publishedBaseline = nonce is null ? CapturePublishedCostBaseline(expected, false) : null;
        var ownRevision = _costTotalsData is not null && _totalsCellBaseline is not null &&
            _totalsCellBaselineRevision == _totalsRevision ? _totalsRevision : "";
        var cachedSummary = SummarySnapshotReady && !HasUnsettledCacheWrites
            ? _costSummaryData : null;
        var cachedRevision = cachedSummary is null ? "" : _summaryRevision;
        // A retired company Totals view can also borrow the current immutable
        // Summary. Do not lose a live receipt or the retained article FIFO;
        // a company loan needs its exact native client header as before.
        var firstTotalsVisit=observedHistory is null && published is null;
        var retiredCompanyId=!firstTotalsVisit && expense is null && pendingDisplay is null && _totalsPendingDisplay is null &&
            priorTotals is null && priorOriginal is null && _totalsPublishedRead is null && _totalsFeedOwner is null &&
            _totalsFeedKinds is null && !_totalsBindingIncomplete && !_totalsProjection.IsPending && OrdinaryEstimateMoneyOwner &&
            _doc.CompanyId is >0 ? _doc.CompanyId : null;
        var summarySource = nonce is not null && (firstTotalsVisit || retiredCompanyId is not null) &&
            displayed is not null && ReferenceEquals(displayed, _scopedSummaryOwner) &&
            ScopedEstimateReady(document) && !HasUnsettledCacheWrites && !HasActiveCostGridEdit() &&
            _summarySalePreviewOwner is null && _summaryDeferredRows is null &&
            _scopedSummaryCursor is { } summaryPublished && ReferenceEquals(summaryPublished, _summaryFeedBasis) &&
            _summaryFeedObserved is { } summaryObserved && _summaryFeedKinds is { } summaryKinds &&
            _scopedSummaryTotalsRules is { } rules && _summaryPublishedAmounts is { } amounts &&
            ReferenceEquals(amounts.Data, cachedSummary)
            ? new SqlServerCostTotals.OwnedSummarySource(amounts, rules, summaryPublished, summaryObserved, summaryKinds)
            {
                RetiredCompanyId=retiredCompanyId,
                HeaderClient=_summaryClientHeader is {} client && client.Nonce==nonce && ReferenceEquals(client.Data,amounts.Data) &&
                    ReferenceEquals(client.Cursor,summaryPublished) ? (client.Nonce,client.Basis) : null,
                HeaderDisplay=_summaryTotalsDisplay is {} display && display.Nonce==nonce &&
                    ReferenceEquals(display.Data,amounts.Data) && ReferenceEquals(display.Cursor,summaryPublished) ? display:null
            } : null;
        if(!firstTotalsVisit && summarySource?.CoversRetiredTotals(nonce,displayed!,observedHistory,published)!=true)
            summarySource=null;
        _totalsLoading = true;
        _totalsRevision = "";
        SyncTotalsEditAvailability();
        var version = ++_totalsLoadVersion;
        RetireChangedAcceptedColdTarget("totals", changedOnly: false);
        using var request = _totalsLoadRequest.Begin();
        var token = request.Token;
        bool ScopedContextCurrent() => CostReadCurrent(request, version, _totalsLoadVersion, contract, connection) &&
            !_detached && _visibleEstimateMode == "totals" && expected == _serverRevision &&
            _scopedReadNonce == nonce && ReferenceEquals(document, _estimate) && ReferenceEquals(displayed, _scopedCursor) &&
            visit == _totalsFeedVisit && ReferenceEquals(observedHistory, _totalsFeedObserved) &&
            Volatile.Read(ref _pendingWrites) == 0 && !HasGridEdit(TotalsGrid) &&
            (expense is null || ReferenceEquals(expense,OwnExpenseReadback(pendingDisplay)));
        try
        {
            var view = EnsureTotalsView();
            if (nonce is not null)
            {
                if (!ScopedContextCurrent() || displayed is null) return;
                if (probeKinds is null) _scopedTotalsGridOriginal = null;
                UpdateUndoButtons();
                if (!ScopedContextCurrent()) return;
                await _totalsReadGate.WaitAsync(token);
                SqlServerCostTotals.OwnedTotals? financial;
                try
                {
                    if (probeKinds is not null)
                    {
                        var checkedTotals = await SqlServerCostTotals.PollOwnedTotalsAsync(connection, nonce, contract,
                            displayed, observedHistory, probeKinds, token, published,ordinaryHint:ordinaryHint);
                        if (!ScopedContextCurrent()) return;
                        if (!checkedTotals.Checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                            !checkedTotals.Checkpoint.Cursor.IsCompletedContinuationOf(observedHistory!))
                            throw new InvalidOperationException("Изменилось поколение S-01. Повторно откройте документ.");
                        if (checkedTotals.Checkpoint.Unchanged && !HasUnsettledCacheWrites && !_serverConflict &&
                            ReferenceEquals(priorTotals, _costTotalsData) &&
                            ReferenceEquals(priorOriginal, _scopedTotalsGridOriginal) &&
                            ReferenceEquals(published, _totalsPublishedCursor))
                        {
                            _totalsFeedObserved = checkedTotals.Checkpoint.Cursor;
                            _totalsFeedKinds = checkedTotals.Checkpoint.EnabledKinds;
                            _totalsRevision = expected;
                            return;
                        }
                        financial = checkedTotals.Data;
                    }
                    else
                    {
                        financial=null;
                        // An ordinary Summary may have borrowed this very completed Totals opening.
                        // Keep its exact native article result, but never wait for an unfinished loan.
                        var ordinaryPrewarm = pendingDisplay is null && _totalsPendingDisplay is null &&
                            summarySource is {} warmSummary && ordinaryOpeningSource is {} warmGraph &&
                            warmGraph.Original.Graph is {HasCompleteNativeSnapshot:true,HasLinkedWarmTerms:false,HasOtherContract:false} &&
                            ReferenceEquals(warmGraph.Cursor,displayed) &&
                            SqlFinancialGraphOriginal.SupportsWarmNativeSummary(warmGraph.Original) &&
                            _costOpeningPrewarm is {CompanyOwner:null} candidate && MatchCostOpeningPrewarm(candidate) is {} packet &&
                            packet.Original is {Schema32Fixture:true,LegalOwner:null,StageGroup:false,Locked.Value:false} nativeArticle &&
                            nativeArticle.ContractId==contract && nativeArticle.ObjectId==_objectId && nativeArticle.ProtocolEpoch==packet.Cursor.ProtocolEpoch &&
                            packet.Opening is {} native && ReferenceEquals(warmSummary.Summary,native.SameOpeningAmounts) &&
                            ReferenceEquals(warmSummary.Rules,native.Rules) &&
                            warmSummary.Published.IsSameCompletedCheckpoint(packet.Cursor) && warmSummary.Observed.IsSameCompletedCheckpoint(packet.Cursor) &&
                            warmSummary.EnabledKinds.SetEquals(packet.EnabledKinds) && warmGraph.EnabledKinds.SetEquals(packet.EnabledKinds)
                            ? packet:null;
                        var prewarm=expense is null && observedHistory is null && published is null &&
                            (summarySource is null || ordinaryPrewarm is not null || _costOpeningPrewarm?.CompanyOwner is not null &&
                                summarySource.Published.IsSameCompletedCheckpoint(displayed))
                            ? await AwaitCostOpeningPrewarmAsync(document,displayed,token):null;
                        if(!ScopedContextCurrent())return;
                        if(prewarm is {} held && held.Current() && (summarySource is null || ReferenceEquals(ordinaryPrewarm,held.Packet) ||
                            held.Packet.Opening is {} loanOpening && loanOpening.SameOpeningAmounts is {} fold &&
                            ReferenceEquals(summarySource.Summary,fold) &&
                            summarySource.HeaderClient is {} loanClient && loanClient.Nonce==nonce &&
                            held.Packet.Original?.LegalOwner is {CompanyId:long company} legal &&
                            ReferenceEquals(loanClient.Basis,held.Packet.HeaderBasis?.BorrowCompanyOpeningClient(
                                held.Packet,loanOpening,nonce,(legal.ObjectId,company)))))
                        {
                            var checkedOpening=await SqlServerCostTotals.PollOwnedTotalsAsync(connection,nonce,contract,displayed,
                                held.Packet.Cursor,held.Packet.EnabledKinds,token,held.Packet.Cursor,ordinaryHint:ordinaryHint);
                            if(!ScopedContextCurrent())return;
                            if(!checkedOpening.Checkpoint.Cursor.IsCompletedContinuationOf(displayed))
                                throw new InvalidOperationException("Изменилось поколение истории итогов S-01.");
                            financial=checkedOpening.Data;
                            if(financial is null && held.Current() && checkedOpening.Checkpoint.Unchanged &&
                                checkedOpening.Checkpoint.MatchesDisplayFloor(held.Packet.Cursor,held.Packet.EnabledKinds) &&
                                (!ReferenceEquals(ordinaryPrewarm,held.Packet) ||
                                    SqlFinancialGraphOriginal.MatchesWarmNativeSummary(ordinaryOpeningSource!,nonce,contract,checkedOpening.Checkpoint)))
                            {
                                financial=held.Packet;
                                StartupTrace.Mark("totals_native_opening_prewarm_reused");
                            }
                        }
                        if(financial is null)
                        {
                        bool ColdOwner() => ScopedContextCurrent() && _totalsLoading && !_serverConflict &&
                            !HasUnsettledCacheWrites && _totalsPendingDisplay is null && !_totalsProjection.IsPending &&
                            !_totalsBindingIncomplete && _costTotalsData is null && _scopedTotalsGridOriginal is null &&
                            ReferenceEquals(view, TotalsView) && view.IsVisible;
                        var offer = expense is null && ColdOwner() && view.TotalsGrid.ItemsSource is null
                            ? new TaskCompletionSource<(CostTotalsData Data, SqlWriteFeedCursor Cursor)>(TaskCreationOptions.RunContinuationsAsynchronously)
                            : null;
                        var read = SqlServerCostTotals.CaptureOwnedTotalsAsync(connection, nonce, contract,
                            displayed, token, observedHistory, published, summarySource, expense,
                            offer is null ? null : (data, cursor) => offer.TrySetResult((data, cursor)),ordinaryHint,ordinaryOpeningSource);
                        financial = offer is null ? await read :
                            await ReadTotalsWithOpeningAsync(read, offer.Task, view, ColdOwner, displayed, version, token);
                        }
                    }
                }
                finally { _totalsReadGate.Release(); }
                if (financial is null || !ScopedContextCurrent() || !financial.Cursor.IsCompletedContinuationOf(displayed)) return;
                var opening = _totalsOpening;
                if (opening is not null && opening.Version == version)
                {
                    if (!opening.Complete || !ReferenceEquals(TotalsGrid?.ItemsSource, opening.Source)) return;
                    if (financial.HistoryLost || !ReferenceEquals(financial.Totals, opening.Data) ||
                        !ReferenceEquals(financial.Cursor, opening.Cursor))
                    {
                        ClearTotalsOpening(version);
                        if (!ScopedContextCurrent() || view.TotalsGrid.ItemsSource is not null) return;
                        opening = null;
                    }
                }
                bool HeldOpening() => opening is null || ReferenceEquals(opening, _totalsOpening) &&
                    ReferenceEquals(view.TotalsGrid.ItemsSource, opening.Source);
                PublishScopedTotals(financial, displayed, expected, pendingDisplay, opening is null ? null : HeldOpening);
                if (opening is not null)
                    opening.Retain = HeldOpening() && ReferenceEquals(financial, _totalsPublishedRead) &&
                        _totalsRevision == expected && !_totalsBindingIncomplete;
                return;
            }
            var result = await Task.Run(async () =>
            {
                using var conn = await SqlServerDatabase.OpenAsync(connection, token).ConfigureAwait(false);
                var observed = await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(observed)) throw new InvalidOperationException("SQL Server не подтвердил ревизию.");
                if (observed != expected || CostTabRevisionPolicy.CanReuse(expected, ownRevision, observed, false))
                    return (Snapshot: (CostFinancialSnapshot?)null, Revision: observed, Baseline: (CellWriteBaseline?)null);
                using var timing = StartupTrace.MeasureElapsed("embedded_totals_sql_and_projection");
                var (snapshot, baseline) = await CostFinancialSnapshot.ReadTotalsWithBaselineAsync(conn, contract,
                    cachedSummary, cachedRevision, observed, publishedBaseline, token).ConfigureAwait(false);
                return (Snapshot: (CostFinancialSnapshot?)snapshot, Revision: snapshot.Revision, Baseline: (CellWriteBaseline?)baseline);
            }, token);
            if (!CostReadCurrent(request, version, _totalsLoadVersion, contract, connection) ||
                _detached || !ConfirmCostTabRevision(expected, result.Revision)) return;
            if (result.Snapshot is null)
            {
                _totalsRevision = result.Revision;
                StartupTrace.Mark("embedded_totals_revision_hit");
                return;
            }
            using var bind = StartupTrace.Measure("embedded_totals_bind");
            _totalsCellBaseline = result.Baseline;
            _totalsCellBaselineRevision = result.Revision;
            _costTotalsData = result.Snapshot.Totals;
            _totalsSourceSummary = result.Snapshot.Summary;
            TotalsShow(preserveRows: true);
            _totalsRevision = result.Revision;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // Cancelled read is not a failed save.
        }
        catch (Exception ex)
        {
            if (nonce is not null ? ScopedContextCurrent() :
                CostReadCurrent(request, version, _totalsLoadVersion, contract, connection))
                SetStatus("Итоги: ошибка загрузки — " + ex.Message, true);
        }
        finally
        {
            ClearTotalsOpening(version);
            if (request.IsCurrent)
            {
                request.Dispose(); // release ownership before updating UI state
                _totalsLoading = false;
                SyncTotalsEditAvailability();
                if (nonce is not null) UpdateUndoButtons();
            }
        }
    }

    private VerifiedMixedArticleFrame? CaptureMixedArticleTerminal(EstimateLoad? loaded) =>
        loaded is {FeedHistoryLost:false, VerifiedMixedRootRead:{} read, MixedRootSource:{} before} &&
        _scopedReadNonce is {} nonce && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
        ReferenceEquals(before,_totalsPublishedRead) && ReferenceEquals(before.Cursor,_totalsPublishedCursor) &&
        ReferenceEquals(_costTotalsData,before.Totals) && ReferenceEquals(before.Original,_scopedTotalsGridOriginal) &&
        !read.HistoryLost && ReferenceEquals(read.Cursor,loaded.ScopedCursor) && ReferenceEquals(read.Parent,loaded.Estimate) &&
        ReferenceEquals(read.Cursor,_scopedCursor) && read.Cursor.IsCompletedContinuationOf(_totalsFeedObserved) &&
        read.EnabledKinds.SetEquals(before.EnabledKinds) && _scopedFeedKinds is {} kinds && read.EnabledKinds.SetEquals(kinds) &&
        loaded.Revision==_serverRevision ? new(read,loaded.Revision,_sqlConnectionString,nonce,_scopedSession) : null;

    private bool TryPublishMixedArticleTerminal(Func<bool>? parentCurrent=null)
    {
        if (_mixedArticleTerminal is not {} frame || _visibleEstimateMode!="totals" || !TotalsPanel.IsVisible) return false;
        _mixedArticleTerminal=null;
        var read=frame.Read;
        bool Owner() => parentCurrent?.Invoke()!=false && !_detached && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            _contractId==read.Original?.ContractId && frame.Connection==_sqlConnectionString && frame.Nonce==_scopedReadNonce &&
            frame.Session==_scopedSession && frame.Revision==_serverRevision && ReferenceEquals(read.Parent,_estimate) &&
            ReferenceEquals(read.Cursor,_scopedCursor) && MeetsScopedEstimateReadFloor(read.Cursor) &&
            _scopedFeedKinds is {} kinds && read.EnabledKinds.SetEquals(kinds);
        if (!Owner() || _totalsLoading || _totalsProjection.IsPending || _totalsBindingIncomplete || _scopedWritePending ||
            Volatile.Read(ref _pendingWrites)!=0 || _costTabSavingMode is not null || HasGridEdit(TotalsGrid) ||
            _totalsPublishedRead is not null || !read.Cursor.IsCompletedContinuationOf(_totalsFeedObserved) ||
            _totalsPendingDisplay is {Outcome:not PendingCellOutcome.Confirmed}) return false;
        try
        {
            PublishScopedTotals(read,read.Cursor,frame.Revision,CaptureTotalsPendingReadback(),Owner);
            return ReferenceEquals(_totalsPublishedRead,read);
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); return false; }
    }

    // The parent already read the native article and proved the complete receipt window in
    // its Snapshot. Consume that very result, never a later unproven cache or a sibling visit.
    private bool TryPublishParentTotals(EstimateLoad? loaded, Func<bool> parentCurrent)
    {
        if (loaded?.ParentExpenseReadback is not { } read || loaded.FeedHistoryLost ||
            _scopedReadNonce is null || _serverConflict || _scopedUnresolved is not null || _saveError is not null ||
            _detached || !TotalsPanel.IsVisible || HasGridEdit(TotalsGrid) || _totalsLoading ||
            _totalsProjection.IsPending || _totalsBindingIncomplete || !parentCurrent() ||
            !ReferenceEquals(read.Financial.Parent,_estimate) || !ReferenceEquals(loaded.Estimate,_estimate) ||
            !ReferenceEquals(read.Financial.Cursor,loaded.ScopedCursor) || !ReferenceEquals(loaded.ScopedCursor,_scopedCursor) ||
            !read.Financial.Cursor.IsCompletedContinuationOf(_totalsFeedObserved) ||
            loaded.Revision != _serverRevision || !read.Financial.EnabledKinds.SetEquals(read.Evidence.Kinds)) return false;
        var pending=CaptureTotalsPendingReadback();
        if (read.InverseVisit is int visit)
        {
            if (visit!=_totalsFeedVisit || _totalsPendingDisplay is not null ||
                _scopedConfirmedReadback is not {HistoryOwnerCurrent:true,TotalsInverse:{ } inverse} ||
                !ReferenceEquals(inverse.Evidence,read.Evidence) || !ReferenceEquals(inverse.Input.Publication.Cursor,_totalsPublishedCursor))
                return false;
        }
        else if (pending is null || !ReferenceEquals(OwnExpenseReadback(pending),read.Evidence)) return false;
        try
        {
            PublishScopedTotals(read.Financial,read.Financial.Cursor,loaded.Revision,pending,parentCurrent);
            return true;
        }
        catch (Exception ex)
        {
            // PublishScopedTotals marked the incomplete bind. Fall back to the normal guarded
            // tab read; a broken grid must not interrupt the parent's receipt/Undo verification.
            System.Diagnostics.Trace.WriteLine(ex);
            return false;
        }
    }

    // A display-only cold Totals projection can borrow the complete Summary
    // opening and its exact article metadata at the already owned checkpoint.
    // Never set the destination's native article writer or cursor from this.
    private (CostSummaryAmounts.Snapshot Amounts,TagRules Rules,SqlServerCostTotals.DisplayMetadata Metadata,Func<bool> Current)?
        CaptureAcceptedColdTotalsBasis(ScopedCellBurst burst,Func<bool> summaryCurrent)
    {
        var document=burst.Document;
        if(!summaryCurrent() || _summaryTotalsDisplay is not {} metadata || _summaryPublishedAmounts is not {Exact:true} amounts ||
            _scopedSummaryTotalsRules is not {} rules || metadata.Nonce!=burst.Nonce ||
            !ReferenceEquals(metadata.Cursor,_scopedSummaryCursor) || !ReferenceEquals(metadata.Data,amounts.Data) ||
            metadata.Metadata is not {Locked:false,StageOf:null,FromStages:false,Form:"" or "kp"} ||
            metadata.Metadata.Form!=document.Form || metadata.Metadata.SmrMode!=document.SmrMode ||
            rules.Has(metadata.Metadata.Form,"vat_top")!=document.VatTop ||
            document.RoundRows is not bool roundRows || amounts.Data is not {} data || data.RoundClientRows!=roundRows ||
            data.RowRounding!=document.RowRounding || data.DocumentTotals!=document.Totals || data.SmrContract!=document.Totals.Smr ||
            data.Origin?.ContractId!=document.ContractId || data.Rows is not SqlServerCostSummary.OpeningRows rows || !rows.IsOwner(data))return null;
        bool Current()=>summaryCurrent() && ReferenceEquals(metadata,_summaryTotalsDisplay) &&
            ReferenceEquals(amounts,_summaryPublishedAmounts) && ReferenceEquals(rules,_scopedSummaryTotalsRules) &&
            ReferenceEquals(data,_costSummaryData) && ReferenceEquals(metadata.Cursor,_scopedSummaryCursor) &&
            ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
            burst.Nonce==_scopedReadNonce && burst.Connection==_sqlConnectionString;
        return Current()?(amounts,rules,metadata.Metadata,Current):null;
    }

    // Tabs share only a completed publication of this very editor and document.
    // The consumer checks the actual SQL checkpoint before projecting even the first screen.
    private SqlServerCostTotals.OwnedTotals? CaptureTotalsForFirstSummary(EstimateDocument? document, SqlWriteFeedCursor? owner) =>
        document is not null && owner is not null && ScopedEstimateReady(document) &&
        !HasUnsettledCacheWrites && !HasActiveCostGridEdit() && _totalsPendingDisplay is null &&
        !_totalsLoading && !_totalsBindingIncomplete && !_totalsProjection.IsPending && _totalsRevision == _serverRevision &&
        ReferenceEquals(owner, _totalsFeedOwner) && _totalsPublishedRead is { Opening: not null } read &&
        ReferenceEquals(read.Cursor, _totalsPublishedCursor) && ReferenceEquals(read.Totals, _costTotalsData) &&
        read.Cursor.IsCompletedContinuationOf(owner) && _totalsFeedObserved?.IsCompletedContinuationOf(read.Cursor) == true
            ? read : null;

    private void PublishScopedTotals(SqlServerCostTotals.OwnedTotals financial, SqlWriteFeedCursor owner, string revision,
        TotalsPendingDisplay? pendingDisplay = null, Func<bool>? parentCurrent = null)
    {
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var nonce = _scopedReadNonce;
        var visit = _totalsFeedVisit;
        var load = _totalsLoadVersion;
        var document = _estimate;
        var observed = _totalsFeedObserved;
        var original = _scopedTotalsGridOriginal;
        var data = _costTotalsData;
        bool PublicationCurrent() => parentCurrent?.Invoke() != false && !_detached && _visibleEstimateMode == "totals" &&
            _contractId == contract && _sqlConnectionString == connection && _scopedReadNonce == nonce &&
            _totalsFeedVisit == visit && _totalsLoadVersion == load && _serverRevision == revision &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor) &&
            ReferenceEquals(observed, _totalsFeedObserved) && ReferenceEquals(original, _scopedTotalsGridOriginal) &&
            ReferenceEquals(data, _costTotalsData);
        _totalsRevision = "";
        _totalsBindingIncomplete = true;
        try
        {
            SyncTotalsEditAvailability();
            if (!PublicationCurrent()) return;
            UpdateUndoButtons();
            if (!PublicationCurrent()) return;
            _scopedTotalsGridOriginal = original = financial.Original;
            _costTotalsData = data = financial.Totals;
            _totalsSourceSummary = null; // legacy cache; S-01 retains the typed source on financial.Opening
            // A read that reproduces the shown figures keeps the bound row
            // instances and tiles as they are.
            if (!TryConfirmTotalsOpening(financial, PublicationCurrent))
            {
                if (!PublicationCurrent()) return;
                if (!TotalsRowsCurrent(data))
                    TotalsShow(preserveRows: true, publicationCurrent: PublicationCurrent);
            }
            if (!PublicationCurrent()) return;
            if (financial.HistoryLost) ClearScopedEstimateHistory();
            _totalsFeedOwner = owner;
            _totalsPublishedRead = financial;
            _totalsPublishedCursor = financial.Cursor;
            _totalsFeedObserved = observed = financial.Cursor;
            _totalsFeedKinds = financial.EnabledKinds;
            _totalsRevision = revision; // local publication generation, not a SQL CAS
            _totalsBindingIncomplete = false;
            RequestExpiredParentReadback(owner,financial.Cursor,financial.MinimumValidVersion);
            if (pendingDisplay is not null) ClearTotalsPendingDisplay(pendingDisplay);
            if (!PublicationCurrent()) return;
            SyncTotalsEditAvailability();
            if (PublicationCurrent()) UpdateUndoButtons();
        }
        catch (Exception ex)
        {
            if (!PublicationCurrent()) return;
            _totalsRevision = "";
            _scopedTotalsGridOriginal = original = null;
            SyncTotalsEditAvailability();
            if (!PublicationCurrent()) return;
            SetStatus("Итоги: ошибка публикации данных — " + ex.Message, true);
            throw;
        }
    }

    private bool CanPollScopedTotals() =>
        _scopedReadNonce is not null && IsLoaded && IsVisible && IsEnabled && !_detached &&
        _estimate is { } estimate && ScopedEstimateReady(estimate) &&
        TotalsPanel.IsVisible && _visibleEstimateMode == "totals" && Window.GetWindow(this) is { IsActive: true } &&
        !_reloadAfterAttach && !_reloadTimer.IsEnabled && CanReadSettledEstimate && ScopedPeerRecoveryReadReady() && !_totalsLoading &&
        _totalsPendingDisplay is not { Outcome: null } &&
        _costTabSavingMode is null && !_totalsProjection.IsPending && TotalsGrid is { } grid && !HasGridEdit(grid) &&
        !System.Windows.Interop.ComponentDispatcher.IsThreadModal && Mouse.LeftButton == MouseButtonState.Released &&
        !(Keyboard.FocusedElement is TextBox input && IsInside(input, this));

    private async Task PollScopedTotalsAsync()
    {
        if (!CanPollScopedTotals() || _scopedCursor is not { IsPartial: false } owner ||
            _scopedReadNonce is not { } nonce) return;
        var previous = _costTotalsData;
        using var cancellation = new CancellationTokenSource();
        BeginScopedEstimatePoll(TotalsPanel, cancellation);
        var token = cancellation.Token;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var ordinaryHint=SqlOrdinarySaleOpening.MayProbe(_doc,contract,_estimate?.MoneyFromStages==true);
        var version = _totalsLoadVersion;
        var visit = _totalsFeedVisit;
        var revision = _serverRevision;
        var original = _scopedTotalsGridOriginal;
        var observed = _totalsFeedObserved;
        var published = _totalsPublishedCursor;
        // The immediate read may have encountered a WPF row transaction.
        // Retry through the existing idle poll without an unchanged shortcut.
        var pendingDisplay = CaptureTotalsPendingReadback();
        var expense = OwnExpenseReadback(pendingDisplay);
        var canReuse = pendingDisplay is null && previous is not null && published is not null &&
            _totalsRevision == revision && ReferenceEquals(owner, _totalsFeedOwner) &&
            observed?.IsCompletedContinuationOf(owner) == true;
        bool Current() => !token.IsCancellationRequested && CanPollScopedTotals() &&
            _contractId == contract && _sqlConnectionString == connection && _scopedReadNonce == nonce &&
            _totalsLoadVersion == version && _totalsFeedVisit == visit && _serverRevision == revision &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(previous, _costTotalsData) &&
            ReferenceEquals(original, _scopedTotalsGridOriginal) && ReferenceEquals(observed, _totalsFeedObserved) &&
            ReferenceEquals(pendingDisplay, _totalsPendingDisplay) &&
            (expense is null || ReferenceEquals(expense,OwnExpenseReadback(pendingDisplay)));
        try
        {
            await _totalsReadGate.WaitAsync(token);
            (SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint, SqlServerCostTotals.OwnedTotals? Data) result;
            try
            {
                result = await SqlServerCostTotals.PollOwnedTotalsAsync(connection, nonce, contract, owner,
                    observed, canReuse ? _totalsFeedKinds : null, token, published, expense,ordinaryHint);
            }
            finally { _totalsReadGate.Release(); }
            if (!Current()) return;
            if (!result.Checkpoint.Cursor.IsCompletedContinuationOf(owner) ||
                (observed is not null && !result.Checkpoint.Cursor.IsCompletedContinuationOf(observed)))
                throw new InvalidOperationException("Изменилось поколение S-01. Повторно откройте документ.");
            if (result.Data is { } financial)
                PublishScopedTotals(financial, owner, revision, pendingDisplay);
            else
            {
                // A proven unchanged window only advances observation. Keep the
                // actual write original and the existing grid row instances.
                _totalsFeedObserved = result.Checkpoint.Cursor;
                _totalsFeedKinds = result.Checkpoint.EnabledKinds;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!Current()) return;
            _totalsRevision = "";
            _scopedTotalsGridOriginal = null;
            SyncTotalsEditAvailability();
            SetStatus("Итоги: не удалось проверить изменения — " + ex.Message, true);
            UpdateUndoButtons();
        }
        finally { EndScopedEstimatePoll(cancellation); }
    }

    // ------------------------------------------------------------------ show
    private static string TotalsMoney(decimal? value) => GmcSmeta.Core.Domain.TotalsDisplayPolicy.MoneyText(value);

    private static string TotalsPct(decimal cost, decimal sell) => GmcSmeta.Core.Domain.TotalsDisplayPolicy.PercentText(cost, sell);

    private static (string MarginText, string PctText, bool Neg) TotalsMargin(decimal? cost, decimal? sell) =>
        GmcSmeta.Core.Domain.TotalsDisplayPolicy.Margin(cost, sell);

    private void TotalsShow(bool preserveRows = false, Func<bool>? publicationCurrent = null)
    {
        var d = _costTotalsData;
        var view = TotalsView;
        if (d is null || view is null) return;
        _totalsProjection.PublishNow(() => TotalsShowCurrent(d, view, preserveRows, publicationCurrent));
    }

    private List<TotalsRow> BuildTotalsRows(CostTotalsData d, decimal costSum, decimal sellSum,
        IReadOnlyList<TotalsRow>? mounted = null, HashSet<TotalsRow>? touched = null)
    {
        var rows = new List<TotalsRow>();

        foreach (var line in d.Lines)
        {
            // A direct header preview changes only its own article lines. Keep
            // the other mounted rows by identity; totals below are always rebuilt.
            if (touched is not null && mounted is not null && rows.Count < mounted.Count &&
                mounted[rows.Count] is { Kind: "line" } held && held.Key == line.Key && !touched.Contains(held))
            {
                rows.Add(held);
                continue;
            }
            var nameTip = line.Key == "mat" && d.NoCost > 0
                ? line.Name + $"   (закуп не указан у {d.NoCost} поз.)" : line.Name;
            var sellTip = line.Key == "smr"
                ? line.SellEditable
                    ? "Итог СМР с учётом строк монтажа"
                    : "Ручной ввод доступен в режиме «Суммой, ₽» для незаблокированной сметы " +
                      "с самостоятельным итогом СМР"
                : "";
            var (costEditable, sellEditable, costRaw) = TotalsArticleInputs(line);
            rows.Add(new TotalsRow
            {
                Kind = "line", Key = line.Key, Name = line.Name, NameTip = nameTip,
                CostText = TotalsMoney(line.Cost),
                CostRaw = costRaw,
                SellText = GmcSmeta.Core.Domain.TotalsDisplayPolicy.SellText(line.Sell),
                SellRaw = TotalsSellInput(line, sellEditable),
                SellTip = sellTip,
                Margin = TotalsMargin(line.Cost, line.Sell),
                CostEditable = costEditable, SellEditable = sellEditable,
            });
        }

        // ИТОГО (+ строки НДС сверху для «ДНС» и им подобных)
        rows.Add(new TotalsRow
        {
            Kind = "total", Key = "total",
            Name = "ИТОГО" + (d.VatTop ? " (без НДС)" : ""),
            CostText = Money.Format(costSum), SellText = Money.Format(sellSum),
            Margin = TotalsMargin(costSum, sellSum),
        });
        if (d.VatTop)
        {
            rows.Add(new TotalsRow
            {
                Kind = "vat", Key = "vat",
                Name = $"НДС {d.VatRate:0.##}% (сверху)", SellText = Money.Format(d.Vat),
            });
            rows.Add(new TotalsRow
            {
                Kind = "grand", Key = "grand", Name = "ИТОГО с НДС", SellText = Money.Format(d.Total),
            });
        }
        return rows;
    }

    private void TotalsShowCurrent(CostTotalsData d, EstimateTotalsPanel view, bool preserveRows, Func<bool>? publicationCurrent)
    {
        // Until the last tile is set, the rows may hold a mix of two reads.
        _totalsShownData = null;
        var (costSum, sellSum) = d.ArticleSubtotals();
        var rows = BuildTotalsRows(d, costSum, sellSum);
        var grid = view.TotalsGrid;
        var saved = TakeAcceptedColdView("totals", grid);
        object? publishedSource;
        if (preserveRows && view.TotalsGrid.ItemsSource is ObservableCollection<TotalsRow> source &&
            source.Select(row => row.Key).SequenceEqual(rows.Select(row => row.Key)))
        {
            publishedSource = source;
            for (var i = 0; i < rows.Count; i++)
            {
                if (publicationCurrent?.Invoke() == false || !ReferenceEquals(grid.ItemsSource, source)) return;
                source[i].ApplyPresentation(rows[i]);
            }
        }
        else
        {
            if (publicationCurrent?.Invoke() == false) return;
            if (grid.ItemsSource is not null) saved ??= GridViewportOffsets.KeyedView.Capture(grid, CostViewportKey);
            var replacement = new ObservableCollection<TotalsRow>(rows);
            publishedSource = replacement;
            grid.ItemsSource = replacement;
        }

        // ItemsSource, row notifications and each tile setter can synchronously re-enter navigation.
        // Never resume an obsolete scoped projection on the reused panel.
        bool Current() => publicationCurrent?.Invoke() != false && ReferenceEquals(TotalsView, view) &&
            ReferenceEquals(grid.ItemsSource, publishedSource);
        if (RenderTotalsTiles(d, view, costSum, sellSum, Current))
        {
            _totalsShownSubtotals = (costSum, sellSum);
            _totalsShownData = d;
            saved?.Restore(grid, CostViewportKey, Current);
        }
    }

    private static bool RenderTotalsTiles(CostTotalsData d, EstimateTotalsPanel view,
        decimal costSum, decimal sellSum, Func<bool>? publicationCurrent)
    {
        if (publicationCurrent?.Invoke() == false) return false;
        view.TotalsTileCostValue.Text = Money.Format(costSum);
        if (publicationCurrent?.Invoke() == false) return false;
        view.TotalsTileSellCaption.Text = d.VatTop ? "Розница — всего с НДС" : "Розница — всего";
        if (publicationCurrent?.Invoke() == false) return false;
        view.TotalsTileSellValue.Text = Money.Format(d.VatTop ? d.Total : sellSum);
        var marg = sellSum - costSum;
        var pct = TotalsPct(costSum, sellSum);
        if (publicationCurrent?.Invoke() == false) return false;
        view.TotalsTileMarginValue.Text = pct.Length > 0
            ? $"{Money.Format(marg)}  ·  {pct}"
            : sellSum != 0m ? Money.Format(marg) : "—";
        if (publicationCurrent?.Invoke() == false) return false;
        view.TotalsTileMarginValue.Foreground = marg < 0m
            ? CellRenderBrushes.Danger : CellRenderBrushes.Text;
        return publicationCurrent?.Invoke() != false;
    }

    // The rows and tiles depend on the figures and, for the editable articles,
    // on the write original. A read that reproduces both leaves the bound rows
    // untouched: nothing is rebuilt, formatted or notified.
    private bool TotalsRowsCurrent(CostTotalsData next)
    {
        if (_totalsShownData is not { } shown || !shown.SameTotals(next) || _totalsProjection.IsPending ||
            TotalsGrid?.ItemsSource is not ObservableCollection<TotalsRow> source ||
            source.Count != next.Lines.Count + (next.VatTop ? 3 : 1)) return false;
        for (var i = 0; i < next.Lines.Count; i++)
        {
            var row = source[i];
            var line = next.Lines[i];
            var (costEditable, sellEditable, costRaw) = TotalsArticleInputs(line);
            if (row.Key != line.Key || row.CostEditable != costEditable ||
                row.SellEditable != sellEditable || row.CostRaw != costRaw) return false;
        }
        return true;
    }

    private static string TotalsSellInput(CostTotalsLine line, bool editable) =>
        editable && line.Sell is decimal value ? NumberText.QtyText(value) : "";

    // The only line inputs that the write original contributes to a row.
    private (bool CostEditable, bool SellEditable, string CostRaw) TotalsArticleInputs(CostTotalsLine line)
    {
        var costEditable = line.CostEditable && CanEditTotalsArticle(line.Key, "cost");
        var sellEditable = line.SellEditable && CanEditTotalsArticle(line.Key, "sell");
        var storedCost = costEditable && _scopedReadNonce is not null && _scopedTotalsGridOriginal is { } original &&
            SqlTotalsArticlePolicy.TryFind(TotalsField(line.Key, "cost"), out var article)
            ? original.Value(article).Value as double? : null;
        return (costEditable, sellEditable,
            costEditable ? TotalsDisplayPolicy.CostEditText(line.Cost, storedCost) : "");
    }

    private bool CanEditTotalsArticle(string key, string column) =>
        _scopedReadNonce is null ||
        SqlTotalsArticlePolicy.TryFind(TotalsField(key, column), out var article) &&
        ScopedArticleAvailable(_scopedTotalsGridOriginal, article);

    private static string TotalsField(string key, string column) => column switch
    {
        "cost" => key switch
        {
            "pnr" => "pnr_cost",
            "trans" => "transport_cost",
            "consumables" => "consumables_cost",
            "other" => "other_cost",
            "reserve" => "reserve_cost",
            _ => "",
        },
        "sell" => key switch
        {
            "smr" => "smr_amount",
            "pnr" => "pnr_amount",
            "trans" => "transport_amount",
            _ => "",
        },
        _ => "",
    };

    // ------------------------------------------------------------------ editing
    private static bool TryReadTotalsInput(string raw, string field, out decimal? value, out string? error)
    {
        var text = raw.Trim().Replace("₽", "").Trim();
        value = text.Length == 0 ? (decimal?)null : NumberText.Parse(text);
        error = text.Length > 0 && value is null ? "Недопустимое число: " + text :
            value < 0m ? "Отрицательные расходы или суммы недопустимы." : null;
        // Client amounts are never unknown; costs retain their native NULL.
        if (value is null && field is "pnr_amount" or "transport_amount") value = 0m;
        return error is null;
    }

    private void TotalsGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        // A refused second editor must not invalidate the accepted input
        // while its exact group is being prepared or read back.
        if (_totalsPendingDisplay is not null)
        {
            if (e.Row.Item is not TotalsRow next || !next.CanEdit(e.Column.SortMemberPath) ||
                !TotalsArticleBurstField(next, e.Column.SortMemberPath) ||
                (_refreshing || _scopedCellBurst is {SupersededOwnRead:not null}) &&
                _scopedCellBurst?.Accepted.Any(a => a.Field == TotalsField(next.Key, e.Column.SortMemberPath)) == true)
            { e.Cancel = true; return; }
            if (sender is DataGrid owner && ReferenceEquals(owner, TotalsGrid) &&
                ReferenceEquals(owner.CurrentCell.Item, next) && ReferenceEquals(owner.CurrentCell.Column, e.Column))
                TryContinueScopedInputReadback("totals");
            if (!TotalsArticleBurstOpen) { e.Cancel = true; return; }
        }
        _totalsTransportInput = null;
        if (!TotalsSnapshotReady || e.Row.Item is not TotalsRow row)
        {
            e.Cancel = true;
            if (!TotalsSnapshotReady) SetStatus("Обнови итоги перед редактированием.", true);
            return;
        }
        var column = e.Column.SortMemberPath ?? "";
        if (_scopedCellBurst is { } burst && WarmTotalsInput(burst) is not null &&
            !SqlTotalsArticlePolicy.TryFindMixedRootArticle(TotalsField(row.Key,column),out _))
        { e.Cancel = true; return; }
        if (row.CanEdit(column) && CanEditTotalsArticle(row.Key, column))
        {
            if (sender is DataGrid grid) _totalsTransportInput = CaptureTotalsTransportInput(grid, row, e.Column);
            if (_scopedReadNonce is not null && _totalsTransportInput is null) e.Cancel = true;
            return;
        }
        if (column == "sell" && (row.Key is "pnr" or "trans" or "smr"))
            SetStatus("Ручной ввод этой статьи сейчас недоступен", true);
        e.Cancel = true;
    }

    private void TotalsGrid_PreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        if (_totalsTransportInput is not null || e.EditingElement.Tag is TotalsTransportInput)
            e.EditingElement.Tag = _totalsTransportInput;
        var previous = e.Row.Item is TotalsRow row ? PendingArticlePredecessor(row,e.Column.SortMemberPath) : null;
        if (previous is not null && GridEditInteraction.FindTextEditor(e.EditingElement) is { } editor)
            editor.Text = previous.Recovery.Input;
        var captured = _totalsTransportInput;
        _totalsEditorOrigins.Remember(captured, captured?.Row, captured?.Column, e);
        if (captured is not null && ReferenceEquals(captured.Row, e.Row.Item) && ReferenceEquals(captured.Column, e.Column))
            captured.OpenInput = previous?.Recovery.Input ??
                (e.Column.SortMemberPath == "cost" ? captured.Row.CostRaw : captured.Row.SellRaw);
        GridEditInteraction.FocusTextEditor(grid,e,trackAcceptedEditor:_scopedReadNonce is not null && captured is not null &&
            ReferenceEquals(captured.Row,e.Row.Item) && ReferenceEquals(captured.Column,e.Column));
    }

    private void TotalsGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        using var inputTiming = GridEditInteraction.MeasureCellCommit(sender, e);
        if (sender is DataGrid accepted && GridEditInteraction.TryFinishAcceptedCellEdit(accepted, e)) return;
        var editor = GridEditInteraction.FindTextEditor(e.EditingElement);
        var origin = _totalsEditorOrigins.Original(e, editor);
        bool acceptedFinishQueued=false;
        void FinishOwnedRow(bool accepted)
        {
            if(acceptedFinishQueued || sender is not DataGrid grid)return;
            acceptedFinishQueued=accepted;
            var visit=_totalsFeedVisit;
            GridEditInteraction.FinishRowAfterCellEdit(grid,e,DispatcherPriority.Loaded,
                ()=>!_detached && visit==_totalsFeedVisit && ReferenceEquals(grid,TotalsGrid));
        }
        void Resolved(string input)
        {
            e.Cancel = false;
            if (sender is DataGrid grid && editor?.Text == input)
            {
                // The Loaded continuation must capture this exact accepted
                // native generation, not a null ticket from before handoff.
                GridEditInteraction.MarkAcceptedCellEdit(grid,e);
                FinishOwnedRow(accepted:true);
            }
        }
        bool RecoverRetired(string reason)
        {
            if (origin is null || editor is null || !ResolveRetiredTotalsEditor(origin, editor.Text, reason)) return false;
            Resolved(editor.Text);
            if (ReferenceEquals(origin, _totalsTransportInput)) _totalsTransportInput = null;
            return true;
        }
        if (e.EditAction != DataGridEditAction.Commit)
        {
            if (origin is not null && ReferenceEquals(origin, _totalsTransportInput) ||
                origin is null && ReferenceEquals(e.EditingElement.Tag, _totalsTransportInput)) _totalsTransportInput = null;
            return;
        }
        if (origin is not null && (!ReferenceEquals(origin, _totalsTransportInput) || origin.HandedOffInput is not null))
        {
            e.Cancel = !RecoverRetired("Правка не отправлена: исходный редактор Итогов был заменён.");
            return;
        }
        bool RecoverOwnerChange() => origin is { Standalone: true } &&
            !TotalsEditorSnapshotCurrent(origin) && RecoverRetired("Правка не отправлена: исходная статья Итогов изменилась во время ввода.");
        bool RecoverTerminal() => origin is not null && editor is not null && CompleteIdleTotalsArticleLane(origin) &&
            TryReadTotalsInput(editor.Text, SqlTotalsArticlePolicy.Column(origin.Article), out _, out _) &&
            RecoverRetired("Правка не отправлена: ожидается сверка предыдущей статьи Итогов.");
        if (!TotalsSnapshotReady) { e.Cancel = !(RecoverOwnerChange() || RecoverTerminal()); return; }
        if (e.Row.Item is not TotalsRow row || TotalsGrid?.Items.Contains(row) != true)
        { e.Cancel = !RecoverOwnerChange(); return; }
        if (editor is null) return;
        var column = e.Column.SortMemberPath ?? "";
        // The Tag remains the existing current-editor proof if the template
        // was prepared before its TextBox had a realized DataContext. It is
        // never used to recover a retired editor without the exact origin.
        var transport = origin ?? (!_totalsEditorOrigins.Contains(editor) ? e.EditingElement.Tag as TotalsTransportInput : null);
        if (_scopedReadNonce is not null || transport is not null || _totalsEditorOrigins.Contains(editor) ||
            e.EditingElement.Tag is TotalsTransportInput)
        {
            if (transport is null || !ReferenceEquals(transport, _totalsTransportInput) ||
                !ReferenceEquals(transport.Row, row) || !ReferenceEquals(transport.Column, e.Column) ||
                !ReferenceEquals(e.Column.GetCellContent(row), e.EditingElement) || !transport.Current())
            { e.Cancel = !(RecoverOwnerChange() || RecoverTerminal()); return; }
        }
        if (!row.CanEdit(column) || !CanEditTotalsArticle(row.Key, column)) { e.Cancel = !(RecoverOwnerChange() || RecoverTerminal()); return; }
        if (editor.Text == ((transport is { Standalone: true } ? transport.OpenInput : null) ??
                PendingArticlePredecessor(row,column)?.Recovery.Input ?? (column == "cost" ? row.CostRaw : row.SellRaw)))
        {
            if (transport is not null) { transport.HandedOffInput = editor.Text; Resolved(editor.Text); }
            return;
        }

        var field = TotalsField(row.Key, column);
        if (field.Length == 0) return;

        if (!TryReadTotalsInput(editor.Text, field, out var value, out var error))
        {
            SetStatus(error!, true);
            e.Cancel = true;
            return;
        }
        var raw = editor.Text;
        void HandedOff()
        {
            if (transport is null) return;
            transport.HandedOffInput = raw;
            Resolved(raw);
        }
        if (transport is { Direct: true } && TotalsArticleBurstField(row, column))
        {
            try
            {
                var proof = CaptureProvenTotalsArticle(transport, column);
                if (TrySubmitTotalsArticle(transport, column, field, value, raw, proof, HandedOff)) return;
            }
            catch (Exception ex)
            {
                e.Cancel = transport.HandedOffInput != raw && !RecoverRetired("Правка не отправлена: " + ex.Message);
                return;
            }
            if (_scopedCellBurst is not null) { e.Cancel = !(RecoverOwnerChange() || RecoverTerminal()); return; }
            // Unsupported first input retains the existing protected single-command route.
        }
        _ = TotalsCommitAsync(row.Key, column, field, value, raw, transport, transport is { Standalone: true } ? HandedOff : null);
        // Retain the protected fallback's native row completion. If its
        // acceptance is asynchronous, Resolved also queues the now accepted
        // exact editor; the common helper rejects any replacement generation.
        if(transport is not null)FinishOwnedRow(accepted:false);
    }
}
