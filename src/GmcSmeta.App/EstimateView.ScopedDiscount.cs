using SqlEmptyDopTrashRestoreCommand = GmcSmeta.Core.Db.SqlServerTrash.SqlEmptyDopTrashRestoreCommand;
using ContractHeaderCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Explicit owned schema32 binding. Ordinary EstimateView construction keeps
    // the legacy route; only this exact nonce may use the scoped financial FIFO.
    private string? _scopedReadNonce;
    private SqlWriteFeedCursor? _scopedCursor;
    private SqlContractDiscountCommand.Original? _scopedDiscountOriginal;
    private SqlTotalsArticleOriginal? _scopedArticleOriginal, _scopedTotalsGridOriginal;
    private SqlSectionIdentity? _scopedStructureIdentity;
    private SqlExcelAppendCommand.Original? _scopedExcelAppendOriginal;
    private SqlSmrModeOriginal? _scopedModeOriginal;
    private readonly List<(SqlWritePreparedCommand Command, SqlWriteExecutionResult Result)> _scopedUndo = new(), _scopedRedo = new();
    private (SqlWritePreparedCommand Command, SqlWriteReceipt Receipt, bool HistoryOwnerCurrent, TotalsInverseAck? TotalsInverse)? _scopedConfirmedReadback;
    private sealed record ScopedFinancialPending(SqlWritePreparedCommand Command, CellEditRecoveryLedger.Attempt Recovery,
        int Direction, bool StageBurst = false, bool CellBurst = false, SqlWritePreparedCommand? HistorySource = null);
    private readonly Dictionary<(long Stage, long Source), SqlStageAllocationCommand.ReadbackCell> _scopedStageReadbacks = new();
    private readonly Dictionary<SqlWriteTarget, (ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)> _scopedCellReadbacks = new();
    private Guid? _scopedCellReadbackEpoch;
    private ScopedFinancialPending? _scopedUnresolved;
    private readonly Guid _scopedSession = Guid.NewGuid();
    private readonly OrderedWriteGate _scopedOrder = new();
    private ContractCellSaveQueue? _scopedQueue;
    private bool _scopedWritePending;

    internal string? ScopedNonce => _scopedReadNonce;

    // A modal file owner may inherit only an explicitly admitted, live
    // estimate binding. Do not select the protocol from a database name.
    internal bool CanOpenOwnedFiles(string connection, string nonce) =>
        _sqlConnectionString == connection && _scopedReadNonce == nonce &&
        _scopedCursor is { IsPartial: false } && IsLoaded && !_detached && CanTransferDocument;
    internal SqlWriteFeedCursor? ScopedCursor => _scopedCursor;

    // Reattaching an owned estimate must preserve its own Undo history but
    // must not admit writes against the previous displayed snapshot.
    private SqlWriteFeedCursor? _scopedAttachFloor;

    // A navigation read advances the minimum acceptable snapshot, not the
    // displayed rows, their Undo basis or an editor's uncommitted input.
    internal void RetainScopedEstimateReadFloor(SqlWriteFeedCursor shellCursor) =>
        _scopedAttachFloor = SqlFeedSnapshot.RequireRecoveryBasis(_scopedAttachFloor ?? _scopedLaunchCursor, shellCursor);

    private bool MeetsScopedEstimateReadFloor(SqlWriteFeedCursor? cursor) =>
        _scopedAttachFloor is null || cursor?.IsCompletedContinuationOf(_scopedAttachFloor) == true;

    internal void RequireScopedRefreshOnAttach(SqlWriteFeedCursor shellCursor,LinkedStageClientMoney.ReadSource? linkedOpening=null)
    {
        if (_scopedReadNonce is null || !CanTransferDocument)
            throw new InvalidOperationException("Редактор не готов к повторному открытию S-01.");
        RetainScopedEstimateReadFloor(shellCursor);
        _linkedStageOpening=linkedOpening;
        _checkCachedEstimateOnAttach = true;
    }

    internal void OnScopedTrashLifecycleConfirmed()
    {
        if (_scopedReadNonce is null) return;
        // Never discard pending local input. A settled affected view receives
        // the same irreversible lifecycle barrier as its active owner.
        if (CanTransferDocument)
        {
            ClearScopedEstimateHistory();
            _publishedEstimateRevision = "";
            UpdateUndoButtons();
        }
        RequestRefresh();
    }
    internal decimal? ScopedDiscountRate =>
        _scopedDiscountOriginal is { } original ? (decimal)original.Rate : null;

    private int ScopedQueuePending => _scopedQueue?.PendingCount ?? 0;
    private bool ScopedQueueBlocked => _scopedWritePending || _scopedUnresolved is not null || _scopedQueue?.Blocked == true;

    private sealed record ParentTotalsRead((ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)[] Writes,
        SqlServerCostTotals.OwnExpense Evidence, SqlServerCostTotals.OwnedTotals Financial, SqlTotalsArticleOriginal Original, int? InverseVisit = null);

    private sealed record EstimateLoad(
        EstimateDocument? Estimate, string Revision, UndoSnapshot? Undo, SpecRevisionHead? SpecHead,
        DocRow? Metadata, DocRow? StageParent, CellWriteBaseline? CellBaseline,
        SqlWriteFeedCursor? ScopedCursor = null,
        SqlContractDiscountCommand.Original? DiscountOriginal = null,
        SqlTotalsArticleOriginal? ArticleOriginal = null, SqlSmrModeOriginal? ModeOriginal = null,
        IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? StructuralReadback = null, ScopedCells? Cells = null,
        SqlSectionIdentity? StructureIdentity = null, Workspace.ScopedObjectNavigation? TrashNavigation = null,
        string? TrashNavigationError = null, bool? StageBurstReadback = null, bool ArticlesAdmitted = false,
        IReadOnlySet<string>? EnabledKinds = null, bool FeedHistoryLost = false,
        IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>? PositionInsertOriginals = null,
        SqlRootPositionInsertCommand.Original? FirstSectionOriginal = null,
        long? CreatedPosition = null, SqlExcelAppendCommand.Original? ExcelAppendOriginal = null,
        Guid? ContractHeaderReadbackOperation = null, Guid? MaterialFactMarkupReadbackOperation = null,
        SqlSectionCreateCommand.Original? SystemCreateOriginal = null, CreatedSystemRead? CreatedSystem = null,
        Guid? MaterialNoteReadbackOperation = null, Guid? SummarySupplierWorkCostReadbackOperation = null,
        ScopedFinancialBasis? Financial = null, SqlEstimateIdentityOriginal? IdentityCells = null,
        Guid? RateTransferReadbackOperation = null,
        ScopedAreaPublication? Area = null, Guid? SystemCopyReadbackOperation = null, IReadOnlySet<Guid>? IdentityBurstProof = null, Guid? EstimatePurchasePairProof = null,
        ParentTotalsRead? ParentExpenseReadback = null, SqlWriteReceipt? VerifiedBulkGroup = null,
        SqlTotalsArticleOriginal? VerifiedHeaderSeries = null, IReadOnlySet<Guid>? FirstSupplierBurstProof = null,
        Guid? InvoiceTailReadback = null, IReadOnlySet<Guid>? MaterialNoteBurstProof = null,
        SqlServerCostTotals.OwnedTotals? VerifiedMixedRootRead = null, SqlServerCostTotals.OwnedTotals? MixedRootSource = null,
        Guid? DirectArticleInverseOperation = null, AddressedCostReadback? AddressedCostReadback = null,
        Guid? FinancialRootHistoryOperation = null, Guid? LinkedSaleHistoryOperation = null, ScopedFinancialBasis? HistoricalKpSale = null,SqlWriteReceipt? VerifiedNumberBeforeText=null,SqlWriteReceipt? VerifiedNoteBeforeText=null,
        SqlSectionCreateCommand.Original? SectionDeleteOriginal=null,SummaryGroupReceiptProof? SummaryGroupProof=null,
        Guid? SummaryIndependentWorkReadbackOperation=null,
        SqlWriteReceipt? VerifiedPaletteReceipt=null,
        (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[]? VerifiedPaletteFifo=null,LinkedSummaryWorkWarmSeed? LinkedSummaryWorkWarmSeed=null,ReverseNoteQtyNative? ReverseNoteQtyNative=null,ReverseLabelQtyNative? ReverseLabelQtyNative=null);

    // The displayed document and the exact discount original come from one
    // owned Snapshot and cursor. The dialog never guesses a rate or member set.
    private Task<EstimateLoad> ReadOwnedEstimateSnapshotAsync(string nonce, CancellationToken token,
        SqlWriteFeedCursor? probeCursor = null, IReadOnlySet<string>? probeKinds = null, string publishedRevision = "",
        SqlWriteFeedCursor? requiredDisplayed = null, SqlWriteFeedCursor? requiredObserved = null,
        SqlWriteFeedCursor? attachFloor = null, CellReadback? sparse = null,
        Action<EstimateDocument, DocRow, SqlWriteFeedCursor>? openingReady = null, Func<CancellationToken,Task>? beforeSnapshot = null,
        (SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,bool HistoryOwnerCurrent)? isolatedFirstSupplier=null,
        (SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,bool HistoryOwnerCurrent)? isolatedMaterialsScalar=null)
    {
        var ordinaryHint=SqlOrdinarySaleOpening.MayProbe(_doc,_contractId,_estimate?.MoneyFromStages==true);
        var displayedFinancial = _scopedEstimateFinancial; // capture before entering the Snapshot worker
        // The opening parameters cannot yet know the fresh graph. Request an
        // optional seal only for a possible company parent KP, not a known
        // ordinary displayed owner. Actual eligibility uses the native graph.
        bool possibleRestCopyRead=_doc is {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false,Locked:false,CompanyId:>0,BaseContractId:null}&&
            (_estimate?.ContractId!=_contractId||_estimate?.MoneyFromStages==true||displayedFinancial?.LinkedQuantities?.HasRestCopies==true);
        var linkedOpening=_linkedStageOpening;
        _linkedStageOpening=null; // one attach, never a global or retry cache
        var displayedHistory=_historicalKpSale;
        var historicalWrites=_scopedCellBurst is {LinkedPriceSeries:{IsHistorical:true} historicalSeries} historicalBurst &&
            ReferenceEquals(displayedHistory?.LinkedPriceSeries,historicalSeries) && ReferenceEquals(historicalBurst.Cursor,requiredDisplayed) &&
            ReferenceEquals(displayedHistory!.Cursor,requiredDisplayed) && _scopedConfirmedReadback is null && CompleteLinkedPriceReceipts(historicalBurst)
            ? historicalBurst.Accepted.Select(a=>((SqlFinancialGraphCommand)a.Command.Adapter,a.ConfirmedReceipt!)).ToArray() : null;
        var traceRequiredNative=RequiredReadbackTraceEnabled;
        if(traceRequiredNative)StartupTrace.Mark("p0_native_capture_"+(sparse?.FinancialRootOriginal is not null?"financial_root":sparse is not null?"cells":"full"));
        var capturedCost=CaptureAddressedCostRead(sparse,displayedFinancial,requiredDisplayed) ?? CaptureAddressedGroupRead(sparse,displayedFinancial,requiredDisplayed);
        if(_scopedCellBurst is {AddressedPurchaseLane:true,CostTabOwner:not null})StartupTrace.Mark(capturedCost is not null?"addressed_cost_capture_exact":"addressed_cost_capture_refused");
        if(_scopedCellBurst is {FinancialRootBasis:not null,CostTabOwner:not null})
            StartupTrace.Mark(capturedCost is not null?"financial_root_cost_capture_exact":"financial_root_cost_capture_refused");
        else if(_financialRootPassive is {Active:true} cross && ReferenceEquals(cross.Burst,_scopedCellBurst))
            StartupTrace.Mark(capturedCost is {CrossTab:true}?"financial_root_cross_cost_capture_exact":"financial_root_cross_cost_capture_refused");
        var displayedIdentity = requiredDisplayed is not null && ReferenceEquals(_scopedIdentityCursor,requiredDisplayed)
            ? _scopedEstimateIdentity : null;
        var reverseNoteQtyOpening=CaptureReverseNoteQtyOpening(displayedFinancial,displayedIdentity,requiredDisplayed,sparse);
        var reverseLabelQtyOpening=CaptureReverseLabelQtyOpening(displayedFinancial,displayedIdentity,requiredDisplayed,sparse);
        var literalSession = _scopedSession;
        var confirmedReadback = _scopedConfirmedReadback;
        (SqlWritePreparedCommand Command, SqlWriteReceipt Receipt, bool HistoryOwnerCurrent)? pendingReadback =
            confirmedReadback is { } own ? (own.Command, own.Receipt, own.HistoryOwnerCurrent) :
                isolatedFirstSupplier ?? isolatedMaterialsScalar;
        var pending = pendingReadback?.Command;
        var linkedWorkWarmOpening=CaptureLinkedSummaryWorkWarmOpening(displayedFinancial,requiredDisplayed,pendingReadback);
        // A retained money graph is an exact own publication, but it does not
        // carry a new Snapshot seal for positive copied-quantity witnesses.
        // Only this currently confirmed deferred money predecessor with an
        // accepted copied-qty follower needs a fresh full native basis.
        bool deferredQuantityNeedsNativeBasis=possibleRestCopyRead&&
            _deferredFinancialDrain is {} qtyDrain&&qtyDrain.Active.Quantity is null&&
            qtyDrain.Remaining.Any(e=>e.Quantity is not null)&&displayedFinancial is {} qtyBefore&&
            ReferenceEquals(qtyDrain.Before,qtyBefore)&&ReferenceEquals(qtyDrain.BeforeIdentity,displayedIdentity)&&
            ReferenceEquals(qtyBefore.Cursor,requiredDisplayed)&&pendingReadback is {HistoryOwnerCurrent:true} qtyPredecessor&&
            qtyDrain.Active.MatchesPrepared(qtyBefore,displayedIdentity,qtyPredecessor.Command)&&_scopedUndo.Count>0&&
            ReferenceEquals(_scopedUndo[^1].Command,qtyPredecessor.Command)&&ReferenceEquals(_scopedUndo[^1].Result.Receipt,qtyPredecessor.Receipt)&&
            SqlWriteReceipt.IsConfirmed(literalSession,qtyPredecessor.Command.Intent,_scopedUndo[^1].Result);
        var capturedGroupLabel=CaptureEstimateGroupLabelRead(displayedFinancial,requiredDisplayed,displayedIdentity);
        (SqlSchema32NoteCommand Command,SqlWriteReceipt Receipt)? paletteWrite=null;
        if(pendingReadback is { Command.Adapter:SqlSchema32NoteCommand {IsIndependentEstimatePalette:true} pendingPalette } palettePending)
            paletteWrite=(pendingPalette,palettePending.Receipt);
        else if(_scopedCellBurst?.Accepted.FirstOrDefault()?.Command.Adapter is SqlSchema32NoteCommand {IsIndependentEstimatePalette:true} activePalette &&
            _scopedCellReadbacks.TryGetValue(activePalette.Intent.Changes[0].Target,out var heldPalette) && ReferenceEquals(heldPalette.Adapter,activePalette))
            paletteWrite=(activePalette,heldPalette.Receipt);
        else if(_scopedCellBurst is null && _scopedCellReadbacks.Count!=0)
        {
            var paletteReads=_scopedCellReadbacks.Values.Where(w=>w.Adapter is SqlSchema32NoteCommand {IsIndependentEstimatePalette:true}).Take(2).ToArray();
            if(paletteReads.Length==1 && paletteReads[0].Adapter is SqlSchema32NoteCommand paletteAdapter)
                paletteWrite=(paletteAdapter,paletteReads[0].Receipt);
        }
        var paletteFifo=paletteWrite is {} paletteHead && pendingReadback is null && displayedIdentity is not null &&
            _scopedCellBurst is {Running:false} colorBurst && ReferenceEquals(colorBurst.Cursor,requiredDisplayed) &&
            ReferenceEquals(colorBurst.Accepted.FirstOrDefault()?.Command.Adapter,paletteHead.Command) &&
            _scopedCellReadbacks.Count==colorBurst.Accepted.Count && CurrentAcceptedRootProof(colorBurst,displayedIdentity,confirmed:true) is not null
            ? colorBurst.Accepted.Select(i=>(Adapter:i.Command.Adapter,Receipt:i.ConfirmedReceipt!)).ToArray():null;
        var capturedWorkHistory=CaptureConfirmedSelectedHistoryRead(displayedFinancial,requiredDisplayed,pendingReadback);
        var mixedSupplierKinds=pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlMaterialSupplierCreateCommand {IsSummaryMixed:true}} &&
            requiredDisplayed is not null && ReferenceEquals(displayedFinancial?.Cursor,requiredDisplayed) ? _scopedFeedKinds : null;
        var mixedSupplierDocument=mixedSupplierKinds is null?null:_estimate;
        var capturedSummaryPlanning=CaptureConfirmedSummaryPlanningRead(displayedFinancial,requiredDisplayed,pendingReadback);
        var parkedMixedIds=_mixedSummaryDraft is {Suspended:true,Interrupted:false,Command:{} parkedWriter} draft &&
            ReferenceEquals(parkedWriter,pendingReadback?.Command) && MixedDraftCellCurrent(draft) &&
            ReferenceEquals(draft.Edit.Data,capturedSummaryPlanning?.Summary?.Original.Data) ? draft.Edit.MemberIds : null;
        var capturedOrdinaryWorkHistory=pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true}} &&
            _scopedCellBurst is null && _scopedCellReadbacks.Count==0 && _scopedStageReadbacks.Count==0 &&
            _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered ? capturedSummaryPlanning:null;
        if(pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true}})
            StartupTrace.Mark(capturedOrdinaryWorkHistory is not null?"ordinary_summary_work_history_capture_exact":"ordinary_summary_work_history_capture_refused");
        var ordinaryWorkSeries=pendingReadback is null && _doc.CompanyId is null && _visibleEstimateMode=="summary" &&
            _scopedCellBurst is {Running:false,CostTabOwner:not null} directWork && directWork.Accepted.Count>0 &&
            directWork.Accepted.All(a=>a.Command.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true});
        var capturedOrdinaryWork=ordinaryWorkSeries?capturedSummaryPlanning:capturedOrdinaryWorkHistory;
        if(ordinaryWorkSeries)StartupTrace.Mark(capturedOrdinaryWork is not null?"ordinary_summary_work_series_capture_exact":"ordinary_summary_work_series_capture_refused");
        var capturedMaterialsProcurement=CaptureConfirmedMaterialsProcurementRead(displayedFinancial,requiredDisplayed,pendingReadback);
        var systemReadbackKinds=pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlSystemSmrTransferCommand} &&
            requiredDisplayed is not null && ReferenceEquals(displayedFinancial?.Cursor,requiredDisplayed) ? _scopedFeedKinds : null;
        var markupReadbackKinds = pendingReadback is { HistoryOwnerCurrent:true,
            Command.Adapter:SqlFinancialGraphCommand {IsMaterialMarkupHistory:true} } &&
            requiredDisplayed is not null && ReferenceEquals(displayedFinancial?.Cursor,requiredDisplayed)
            ? _scopedFeedKinds : null;
        var linkedFullReadbackKinds = pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand} &&
            requiredDisplayed is not null && ReferenceEquals(displayedFinancial?.Cursor,requiredDisplayed) ? _scopedFeedKinds : null;
        var areaUndo = CaptureScopedAreaHistoryProbe(undo: true);
        var areaRedo = CaptureScopedAreaHistoryProbe(undo: false);
        var areaExpand = CaptureScopedAreaExpansionProbe();
        var stageReadbacks = _scopedStageReadbacks.Values.ToArray();
        // The isolated supplier retains a real FIFO receipt and the same
        // single addressed-read policy. No map or history transfer.
        var hasCellReadbacks = _scopedCellReadbacks.Count != 0 && isolatedFirstSupplier is null && isolatedMaterialsScalar is null;
        var sameRowMixed = _scopedCellBurst is {Running:false,SupersededOwnRead:{Count:1} lease,
            Accepted:[var mixHead,var mixTail]} fifo && mixHead.Id==mixTail.Id &&
            (SqlEstimateIdentityCommand.IsPlainTextNumberField(mixHead.Field) && mixTail.Field is ("name" or "unit") ||
             mixHead.Field is ("name" or "unit") && SqlEstimateIdentityCommand.IsPlainTextNumberField(mixTail.Field)) &&
            ReferenceEquals(fifo.Cursor,requiredDisplayed) && _scopedCellReadbacks.Count==2 &&
            OwnCellReceipt(fifo,mixHead) && OwnCellReceipt(fifo,mixTail) &&
            lease.Cells.Numbers.TryGetValue((mixHead.Id,SqlEstimateIdentityCommand.IsPlainTextNumberField(mixHead.Field)?mixHead.Field:mixTail.Field),out var basisNumber)
            ? (Number:SqlEstimateIdentityCommand.IsPlainTextNumberField(mixHead.Field)?mixHead:mixTail,
                Text:SqlEstimateIdentityCommand.IsPlainTextNumberField(mixHead.Field)?mixTail:mixHead,Basis:basisNumber,TextFirst:mixHead.Field is "name" or "unit") : default;
        var noteBeforeText = _scopedCellBurst is {Running:false,SupersededOwnRead:{Count:1} noteLease,Accepted:[var noteHead,var textTail]} noteFifo &&
            noteHead.Id==textTail.Id && noteHead.Field is ("note" or "cost_note") && textTail.Field is ("name" or "unit") &&
            ReferenceEquals(noteFifo.Cursor,requiredDisplayed) && _scopedCellReadbacks.Count==2 && OwnCellReceipt(noteFifo,noteHead) && OwnCellReceipt(noteFifo,textTail) &&
            MixedRootNote(noteLease.Mode,noteHead.Id) is {} priorNote
            ? (Note:noteHead,Text:textTail,Prior:priorNote):default;
        var materialNoteTail=_scopedCellReadbacks.Values.Where(w=>w.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true})
            .Select(w=>((SqlSchema32NoteCommand)w.Adapter,w.Receipt)).ToArray();
        var invoiceTail=_scopedCellReadbacks.Values.Where(w=>w.Adapter is SqlProcurementFieldCommand {IsMaterialInvoiceFact:true})
            .Select(w=>((SqlProcurementFieldCommand)w.Adapter,w.Receipt)).ToArray();
        var purchasePair = _scopedCellBurst?.PurchasePair;
        (ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt) bulkReceipt = pendingReadback is { Command.Adapter: SqlPurchasePriceKeyCommand { IsPreparedBulkEstimate: true } bulk } single
            ? (bulk,single.Receipt) : _scopedCellReadbacks.Values.FirstOrDefault(w => w.Adapter is SqlPurchasePriceKeyCommand { IsPreparedBulkEstimate: true });
        var identityReceipts = _scopedCellReadbacks.Values.Where(w => w.Adapter is SqlEstimateIdentityCommand)
            .Select(w => ((SqlEstimateIdentityCommand)w.Adapter, w.Receipt)).ToArray();
        var companyGraphs = _scopedCellReadbacks.Values.Where(w => w.Adapter is SqlFinancialGraphCommand)
            .Select(w => ((SqlFinancialGraphCommand)w.Adapter,w.Receipt)).ToArray();
        // Freeze the FIFO before leaving the dispatcher. Grid ownership can
        // expire independently of a committed series. Never infer Enter order
        // from the terminal dictionary (it also folds repeated targets).
        var fullWork = pendingReadback is null && companyGraphs.Length>0 &&
            companyGraphs.Length==_scopedCellReadbacks.Count && _scopedStageReadbacks.Count==0 &&
            _scopedUnresolved is null && _scopedCellBurst is {Running:false,FinancialRootBasis:not null,
                CostTabOwner:not null,Pending.Count:0,Preparation.IsCompletedSuccessfully:true} work &&
            ReferenceEquals(work.Cursor,requiredDisplayed) && work.Nonce==nonce && work.Next==work.Accepted.Count &&
            work.Accepted.All(a=>a.Command.Adapter is SqlFinancialGraphCommand &&
                a.ConfirmedReceipt?.Changes is [{Target.Field:"work_cost" or "work_sell"}])
            ? sparse is {FinancialRootOriginal:not null} ? sparse.Writes :
                work.Accepted.Select(a=>(a.Command.Adapter,Receipt:a.ConfirmedReceipt!)).ToArray() : null;
        var planningReceipts = (pendingReadback is null && capturedSummaryPlanning is {} planningSeries
                ? planningSeries.Readback.Writes.AsEnumerable() : _scopedCellReadbacks.Values)
            .Where(w=>w.Adapter is SqlPurchasePriceKeyCommand { RequiresOwnedSummaryWorkJournalProof: true }).ToArray();
        var componentReadbacks = MaterialsComponentReadbackIds(_scopedCellReadbacks.Values);
        var firstSupplierReceipts = _scopedCellReadbacks.Values.Where(w => w.Adapter is SqlMaterialSupplierCreateCommand)
            .Select(w => (Command:(SqlMaterialSupplierCreateCommand)w.Adapter, w.Receipt)).ToArray();
        var companyFirstSupplierPairLane=sparse?.CompanyFirstMaterialPair is not null ||
            _scopedCellBurst is {CompanyFirstMaterial:not null} && firstSupplierReceipts.Length!=0 && companyGraphs.Length!=0;
        var supplierSession = _scopedSession;
        // The WPF check can pause only the real reader after its immutable
        // inputs are captured. It cannot supply any data or confirm a write.
        return beforeSnapshot is null ? Snapshot() : WaitForSnapshot();
        async Task<EstimateLoad> WaitForSnapshot()
        {
            await beforeSnapshot!(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await Snapshot().ConfigureAwait(false);
        }
        Task<EstimateLoad> Snapshot() => SqlFeedSnapshot.RunOwnedSchema32Async(_sqlConnectionString, nonce, (conn, tx, ct) =>
        {
            using var traceRequiredNativeDuration=traceRequiredNative?StartupTrace.MeasureElapsed("p0_native_snapshot_worker"):null;
            if(traceRequiredNative)StartupTrace.Mark("p0_native_snapshot_enter");
            // Even a confirmed no-op cell has native evidence to reconcile.
            // Never replace that mandatory projection with a cursor-only hit.
            var cachedBasis = SqlFeedSnapshot.RequireRecoveryBasis(requiredDisplayed, requiredObserved) ?? _scopedLaunchCursor;
            var recoveryBasis = SqlFeedSnapshot.RequireRecoveryBasis(attachFloor, cachedBasis);
            // The shell can be ahead of the detached editor. Its watermark
            // sets the minimum result; only the editor's own journal window
            // can prove that its older rows and history still apply.
            var mayReuse = pending is null && stageReadbacks.Length == 0 && !hasCellReadbacks &&
                !string.IsNullOrEmpty(publishedRevision) && probeCursor is not null &&
                ReferenceEquals(probeCursor, cachedBasis) && probeKinds is not null;
            var checkCells = sparse is not null && stageReadbacks.Length == 0 && firstSupplierReceipts.Length == 0 &&
                probeKinds is not null && requiredDisplayed is not null &&
                // Idle polling may replace the cursor instance at the same version.
                requiredDisplayed.IsCompletedContinuationOf(recoveryBasis);
            var checkMarkup = markupReadbackKinds is not null && requiredDisplayed is not null &&
                requiredDisplayed.IsCompletedContinuationOf(recoveryBasis);
            var checkWorkHistory=capturedWorkHistory is not null && requiredDisplayed is not null &&
                requiredDisplayed.IsCompletedContinuationOf(recoveryBasis);
            var checkOrdinaryWork=capturedOrdinaryWork is not null && requiredDisplayed is not null &&
                requiredDisplayed.IsCompletedContinuationOf(recoveryBasis);
            var checkGroupLabel=capturedGroupLabel is not null && probeKinds is not null && requiredDisplayed is not null &&
                requiredDisplayed.IsCompletedContinuationOf(recoveryBasis);
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                displayed: mayReuse || checkCells || checkMarkup || checkWorkHistory || checkOrdinaryWork || checkGroupLabel ? null : recoveryBasis,
                probeCursor: checkCells || checkMarkup || checkWorkHistory || checkOrdinaryWork || checkGroupLabel ? requiredDisplayed : mayReuse ? probeCursor : null,
                probeKinds: checkOrdinaryWork ? capturedOrdinaryWork!.Kinds : checkWorkHistory ? capturedWorkHistory!.Kinds : checkMarkup ? markupReadbackKinds : mayReuse || checkCells || checkGroupLabel ? probeKinds : null,
                retainedDisplayed: requiredDisplayed,
                canReuseWindow: mayReuse && displayedFinancial is {} foreignPriceBasis &&
                    ReferenceEquals(foreignPriceBasis.Cursor,requiredDisplayed) && foreignPriceBasis.Original.FixtureNonce==nonce &&
                    foreignPriceBasis.Original.Identity.ContractId==_contractId
                    ? page =>
                    {
                        var reuse=SqlEstimateForeignPriceFeed.CanReuse(conn,tx,foreignPriceBasis.Original,probeCursor!,page,ct);
                        if(reuse)StartupTrace.Mark("estimate_foreign_price_cache_reused");
                        return reuse;
                    }
                    : null,
                sealLinkedRead:possibleRestCopyRead);
            var cursor = checkpoint.Cursor;
            if(traceRequiredNative)StartupTrace.Mark("p0_native_checkpoint_ready");
            // A full read (including a fallback after lost feed history) must
            // not regress the last observed cursor merely because reuse is off.
            if (cursor.IsPartial ||
                (recoveryBasis is not null && !cursor.IsCompletedContinuationOf(recoveryBasis)) ||
                (_scopedLaunchCursor is not null && !cursor.IsCompletedContinuationOf(_scopedLaunchCursor)) ||
                (requiredDisplayed is not null && !cursor.IsCompletedContinuationOf(requiredDisplayed)) ||
                (requiredObserved is not null && !cursor.IsCompletedContinuationOf(requiredObserved)))
                throw new SqlWriteDependencyException("Изменилось поколение истории S-01. Повторно откройте документ.");
            var enabled = checkpoint.EnabledKinds;
            // History may not fall through to the older scalar reader. Its
            // work-only selected branch below proves the current native range;
            // other history and every failed proof use the complete reader.
            bool financialRootHistoryRead=pending?.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true};
            if(financialRootHistoryRead)checkCells=false;
            if (mayReuse && checkpoint.Unchanged)
                return new EstimateLoad(null, publishedRevision, null, null, null, null, null,
                    cursor, EnabledKinds: enabled);
            var saleRead = new EstimateReader.OrdinarySalesRead(tx);
            var identityRead = enabled.Contains(SqlSchema32NoteCommand.CommandKind) || enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind)
                ? new SqlEstimateIdentityOriginal.DisplayRead(tx,_contractId,nonce,cursor) : null;
            EstimateDocument? document = null;
            LinkedStageClientMoney.ParentOrderRead? fullParentOrders = null;
            ScopedCells? sparseCells = null;
            SqlPurchasePriceOriginal? literalNative = null;
            LiteralSeriesNatives? pairNative = null;
            Guid? materialNoteReadback = null;
            DocRow? metadata = null;
            bool freshCompanyArticleOwner = false;
            ParentTotalsRead? expenseReadback = null;
            SqlServerCostTotals.OwnedTotals? mixedFinancial = null;
            if (checkCells && pending is null && sparse is { MixedTotals: { Original: { } mixedPrior, Opening: { } opening } source } &&
                !checkpoint.HistoryLost && enabled.SetEquals(probeKinds!) &&
                CaptureMixedArticleReceipts(sparse,mixedPrior,enabled,nonce,cursor.ProtocolEpoch,literalSession) is {} articleProofs &&
                CaptureMixedRootReceipts(sparse,mixedPrior,enabled,nonce,cursor.ProtocolEpoch) is {} rootProofs &&
                mixedPrior.ContractId==_contractId && source.Document==sparse.Document.Totals &&
                source.Cursor.Version==requiredDisplayed!.Version && source.Cursor.IsCompletedContinuationOf(requiredDisplayed) &&
                sparse.MixedRootSlots is {} rootSlots && checkpoint.Window?.ProvesMixedRootWrites(requiredDisplayed,literalSession,_contractId,
                    articleProofs.Select(p=>(p.Kind,p.Receipt)).ToArray(),rootProofs,rootSlots)==true)
            {
                // Capture only the exact root rows and their formula witnesses in
                // the same bounded native reader. Article receipts are handled separately.
                var rows=new Dictionary<long,EstimateReader.LiteralDisplayRow>();
                var verifiedCells=ReadCellOriginals(conn,tx,nonce,new(sparse.Document,sparse.Cells,sparse.Writes[^sparse.MixedRootCount..]),
                    cursor.ProtocolEpoch,ct,out var ids,out _,captureSingleNative:(native,line) =>
                    {
                        if (native.Identity.ObjectId==mixedPrior.ObjectId && native.Identity.ContractId==_contractId &&
                            rootProofs.Any(root=>root.Position==native.Identity.PositionId && root.Field==native.Field))
                            rows[native.Identity.PositionId]=line;
                    },literalFinancial:true);
                if (verifiedCells is not null && rows.Count==rootProofs.Length && ids.SetEquals(rows.Keys) &&
                    SqlServerCostTotals.TryReadMixedRoot(conn,tx,nonce,source,checkpoint,rootProofs.Select(r=>(r.Position,r.Field)).ToArray(),articleProofs.Select(p=>p.Kind).ToArray(),rows,ct) is
                        { Original:{ } mixedArticle, Document:{ } mixedTotals } mixedRead &&
                    articleProofs.All(p=>p.Command.MatchesIndependentArticle(p.Receipt,mixedArticle)) &&
                    (articleProofs is [{Kind:SqlTotalsArticle.SmrPercent} percent] ? (sparse.HeaderOriginal ?? mixedPrior).ProjectPercentHeader(
                        sparse.Document,percent.Command.Intent.Changes,mixedArticle) : sparse.Document) is {} parentBasis &&
                    EstimateReader.LiteralDisplayRow.WithTotals(rows.Values,parentBasis,ids,mixedTotals,opening.Rules,ct,saleRead) is { } mixedParent)
                {
                    metadata=Workspace.ReadDocumentMetadata(conn,_contractId,ct,tx);
                    if (metadata is { Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:null } &&
                        metadata.Id==_contractId && metadata.ObjectId==mixedArticle.ObjectId && metadata.Title==mixedParent.Title &&
                        metadata.KindTitle==mixedParent.KindTitle && metadata.KpPhase==mixedParent.KpPhase)
                    {
                        document=mixedParent; sparseCells=verifiedCells; mixedFinancial=mixedRead with { Parent=mixedParent };
                        var articleLabel=articleProofs.Length==3 ? "three_articles" : articleProofs.Length==2 ? "two_articles" : articleProofs[0].Kind switch
                        {SqlTotalsArticle.PnrAmount=>"pnr",SqlTotalsArticle.TransportAmount=>"transport",_=>SqlTotalsArticlePolicy.Column(articleProofs[0].Kind)};
                        StartupTrace.Mark($"estimate_scoped_{articleLabel}_{SqlPositionNumericPolicy.Column(rootProofs[0].Field)}_sparse");
                    }
                }
            }
            if (checkCells && sparse is { MixedTotals:null, Expense: { } expense } &&
                (pending is null || confirmedReadback is { HistoryOwnerCurrent: true, TotalsInverse: { } inverse } ack &&
                    ReferenceEquals(inverse.Evidence, expense) && ReferenceEquals(inverse.Command, pending) &&
                    ReferenceEquals(inverse.Evidence.Result.Receipt, ack.Receipt)) &&
                enabled.SetEquals(probeKinds!) && SqlServerCostTotals.TryReadOwnArticle(conn, tx, _contractId, expense, checkpoint, ct,
                    new(sparse.Document, requiredDisplayed!, nonce, sparse.ParentFifo ?? sparse.Writes)) is
                    { Original: { } fresh, Parent: { } verifiedParent } financial)
            {
                metadata = Workspace.ReadDocumentMetadata(conn, _contractId, ct, tx);
                if (metadata is { Kind: "kp", Locked: false, IsStage: false, StageRest: false, IsKpArchived: false,
                    BaseContractId: null } && metadata.Id == _contractId && metadata.ObjectId == fresh.ObjectId &&
                    metadata.CompanyId == fresh.LegalOwner?.CompanyId && metadata.Title == verifiedParent.Title && metadata.KindTitle == verifiedParent.KindTitle && metadata.KpPhase == verifiedParent.KpPhase)
                {
                    document = verifiedParent;
                    sparseCells = sparse.Cells;
                    expenseReadback = new(sparse.Writes, expense, financial, fresh, confirmedReadback?.TotalsInverse?.Input.Visit);
                }
            }
            SqlTotalsArticleOriginal? verifiedHeader = null;
            if (checkCells && pending is null && sparse is {Document.SmrMode:"percent",MixedTotals:null,HeaderOriginal:{ } headerNativeBase, ParentFifo:{ } headerFifo} &&
                !checkpoint.HistoryLost && enabled.SetEquals(probeKinds!) && enabled.Contains(SqlTotalsArticleCommand.FixtureKind) &&
                checkpoint.Window?.ProvesCellWrites(requiredDisplayed!,headerFifo.Select(p => p.Receipt).ToArray(),
                    articles:headerFifo.Select(p => SqlTotalsArticlePolicy.TryFind(p.Receipt.Changes[0].Target.Field,out var a) ? a :
                        throw new InvalidOperationException("Неизвестная статья КП.")).ToArray(),percentHeader:true) == true)
            {
                metadata=Workspace.ReadDocumentMetadata(conn,_contractId,ct,tx);
                if (metadata is { Kind:"kp", Locked:false, IsStage:false, StageRest:false, IsKpArchived:false, BaseContractId:null,CompanyId:null } &&
                    metadata.Id==_contractId && metadata.ObjectId==headerNativeBase.ObjectId && metadata.Title==sparse.Document.Title &&
                    metadata.KindTitle==sparse.Document.KindTitle && metadata.KpPhase==sparse.Document.KpPhase)
                {
                    try
                    {
                        var native=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,_contractId,"kp",ct);
                        if (headerNativeBase.ProjectPercentHeader(sparse.Document,headerFifo.Select(p =>
                            ((SqlTotalsArticleCommand)p.Adapter).Intent.Changes[0]),native) is { } projected)
                        { document=projected; sparseCells=sparse.Cells; verifiedHeader=native; }
                    }
                    catch (SqlWriteDependencyException) { /* Reload changed ownership through the full snapshot below. */ }
                }
            }
            // Only a completely verified header-only parent may retain its
            // previous native position map/graph. Mixed or fallback documents
            // still follow their own existing readers.
            (SqlTotalsArticleOriginal Before,SqlTotalsArticleOriginal Fresh,
                (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[] Writes,bool Percent)? retainedHeader=null;
            if (sparse is {} headerSource && document is not null &&
                ReferenceEquals(document.Rows,headerSource.Document.Rows) &&
                ReferenceEquals(document.PositionsInOrder,headerSource.Document.PositionsInOrder))
            {
                if (expenseReadback is {} exactExpense)
                    retainedHeader=(exactExpense.Evidence.Before,exactExpense.Original,headerSource.ParentFifo ?? headerSource.Writes,false);
                else if (verifiedHeader is {} exactPercent && headerSource.HeaderOriginal is {} originalHeader && headerSource.ParentFifo is {} exactFifo)
                    retainedHeader=(originalHeader,exactPercent,exactFifo,true);
            }
            CompanyScalarSparse? companySparse=null;
            OwnFinancialGroupRead? financialGroupRead=null;
            AddressedCostReadback? addressedCost=null;
            OwnFinancialRootRead? financialRootRead=null;
            OwnFinancialRootLabelRead? financialLabelRead=null;
            OwnLinkedSaleRead? linkedSaleRead=null;
            if(document is null && checkGroupLabel && capturedGroupLabel is {} groupLabel && requiredDisplayed is {} groupLabelFloor &&
                !checkpoint.HistoryLost && checkpoint.MinimumValidVersion<=groupLabelFloor.Version && enabled.SetEquals(probeKinds!) &&
                enabled.Contains(groupLabel.Command.Kind) && enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) && checkpoint.Window is {} groupLabelPage)
            {
                if(traceRequiredNative)StartupTrace.Mark("p0_native_estimate_group_label_start");
                if(ReadEstimateGroupLabel(conn,tx,nonce,_contractId,groupLabelFloor,groupLabelPage,cursor,groupLabel,literalSession,ct) is {} selected &&
                    (groupLabel.Cost is null || (addressedCost=PrepareAddressedCostLabelRead(groupLabel.Cost,selected,enabled,ct,conn,tx)) is not null))
                {
                    companySparse=selected.Sparse;document=companySparse.Document;metadata=companySparse.Metadata;sparseCells=selected.Cells;
                    StartupTrace.Mark("p0_native_estimate_group_label_exact");
                }
                else if(traceRequiredNative)StartupTrace.Mark("p0_native_estimate_group_label_refused");
            }
            if(document is null && checkWorkHistory && capturedWorkHistory is {} history &&
                !checkpoint.HistoryLost && checkpoint.MinimumValidVersion<=history.Parent.Cursor.Version &&
                enabled.SetEquals(history.Kinds) && checkpoint.Window is {} historyPage)
            {
                bool groupHistory=history.Readback is {SummaryGroupWork:true,GroupSource:not null,
                    Writes:[(SqlPurchasePriceKeyCommand groupHistoryWriter,var groupHistoryReceipt)]} &&
                    groupHistoryWriter.MatchesCompanySystemWorkSparseHistoryReceipt(groupHistoryReceipt,literalSession) &&
                    CompanySystemWorkWindow(history.Readback);
                if(groupHistory || history.Readback.Writes is [(SqlPurchasePriceKeyCommand {IsCompanyPhysicalMarkupSparseReadback:true},var _)])
                {
                    if(TryReadOwnFinancialMaterialGroups(conn,tx,nonce,_contractId,history.Parent.Cursor,historyPage,cursor,
                        history.Readback,displayedIdentity,history.Parent,literalSession,ct,standaloneMarkup:groupHistory?null:history) is {} selectedWork &&
                        PrepareAddressedCostRead(history,selectedWork.Sparse,enabled,ct,conn:conn,tx:tx,group:selectedWork) is {} selectedCost)
                    {
                        financialGroupRead=selectedWork;companySparse=selectedWork.Sparse;document=companySparse.Document;
                        metadata=companySparse.Metadata;sparseCells=selectedWork.Cells;addressedCost=selectedCost;
                        StartupTrace.Mark(groupHistory?"estimate_scoped_summary_group_work_history_sparse_exact":"estimate_scoped_summary_physical_markup_sparse_exact");
                    }
                    else StartupTrace.Mark(groupHistory?"estimate_scoped_summary_group_work_history_sparse_refused":"estimate_scoped_summary_physical_markup_sparse_refused");
                }
                else
                {
                    bool sameSaleHistory=history.Materials?.Options.Mode=="same";
                    var nativeHistory=ReadOwnSelectedFinancialHistory(conn,tx,nonce,history,historyPage,cursor,ct);
                    if(history.SummarySameQuantityHistory)StartupTrace.Mark(nativeHistory is not null?
                        "p1_summary_same_qty_history_native_exact":"p1_summary_same_qty_history_native_refused");
                    if(sameSaleHistory)StartupTrace.Mark(nativeHistory is not null?
                        "p0_native_materials_same_sale_history_native_exact":"p0_native_materials_same_sale_history_native_refused");
                    var parentHistory=nativeHistory is {} nativeExact?TryProjectOwnFinancialRootRead(conn,tx,nonce,_contractId,history.Parent.Cursor,cursor,
                        history.Readback,displayedIdentity,history.Parent,nativeExact,literalSession,ct):null;
                    if(history.SummarySameQuantityHistory)StartupTrace.Mark(parentHistory is not null?
                        "p1_summary_same_qty_history_parent_project_exact":"p1_summary_same_qty_history_parent_project_refused");
                    if(sameSaleHistory)StartupTrace.Mark(parentHistory is not null?
                        "p0_native_materials_same_sale_history_parent_project_exact":"p0_native_materials_same_sale_history_parent_project_refused");
                    if(nativeHistory is {} exact && parentHistory is {} projected &&
                        PrepareAddressedCostRead(history,projected.Sparse,enabled,ct,financialRead:exact,conn:conn,tx:tx) is {} selected)
                    {
                        // Both parent and mounted Summary must own this exact cut.
                        // Only then retire the full history reader and carry its ACK.
                        financialRootRead=exact;companySparse=projected.Sparse;document=companySparse.Document;
                        metadata=companySparse.Metadata;sparseCells=projected.Cells;addressedCost=selected;
                        StartupTrace.Mark("estimate_scoped_financial_root_history_sparse_exact");
                        if(sameSaleHistory)StartupTrace.Mark("p0_native_materials_same_sale_history_sparse_exact");
                        if(history.SummarySameQuantityHistory)StartupTrace.Mark("p1_summary_same_qty_history_sparse_exact");
                    }
                    else
                    {
                        StartupTrace.Mark("estimate_scoped_financial_root_history_sparse_refused");
                        if(sameSaleHistory)StartupTrace.Mark("p0_native_materials_same_sale_history_sparse_refused");
                        if(history.SummarySameQuantityHistory)StartupTrace.Mark("p1_summary_same_qty_history_sparse_refused");
                    }
                }
            }
            if(document is null && checkOrdinaryWork && capturedOrdinaryWork is {} ordinary &&
                !checkpoint.HistoryLost && checkpoint.MinimumValidVersion<=ordinary.Parent.Cursor.Version &&
                enabled.SetEquals(ordinary.Kinds) && checkpoint.Window is {} ordinaryPage)
            {
                if(TryReadOwnOrdinarySummaryWork(conn,tx,nonce,ordinary,displayedIdentity,ordinaryPage,cursor,enabled,ct) is {} selected)
                {
                    companySparse=selected.Parent;document=companySparse.Document;metadata=companySparse.Metadata;
                    sparseCells=selected.Cells;addressedCost=selected.Summary;
                    StartupTrace.Mark(ordinaryWorkSeries?"estimate_scoped_summary_work_series_sparse_exact":"estimate_scoped_summary_work_history_sparse_exact");
                }
                else StartupTrace.Mark(ordinaryWorkSeries?"estimate_scoped_summary_work_series_sparse_refused":"estimate_scoped_summary_work_history_sparse_refused");
            }
            bool linkedSaleHistory=pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand ownSale} confirmedSale &&
                (ownSale.IsAddressedLinkedSale || ownSale.IsHistoricalSale) &&
                sparse?.Writes is [(var saleAdapter,var saleReceipt)] && ReferenceEquals(saleAdapter,ownSale) && ReferenceEquals(saleReceipt,confirmedSale.Receipt);
            if(document is null && checkCells && (pending is null || linkedSaleHistory) && sparse is {} saleInput &&
                (linkedSaleHistory || saleInput.LinkedPriceSeries is {RootOnlyPrice:true} &&
                    MatchesFinancialRootTerminalReceipts(saleInput.Writes,companyGraphs)) &&
                requiredDisplayed is {} saleFloor && (displayedFinancial ?? displayedHistory) is {} saleBasis &&
                !checkpoint.HistoryLost && enabled.SetEquals(probeKinds!) && enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                checkpoint.Window is {} linkedWindow)
            {
                linkedSaleRead=ReadOwnLinkedSaleReadback(conn,tx,nonce,_contractId,saleFloor,linkedWindow,cursor,
                    saleInput,saleBasis,literalSession,ct,history:linkedSaleHistory);
                if(linkedSaleRead is {} exactSale && TryProjectOwnLinkedSaleRead(conn,tx,nonce,_contractId,cursor,saleInput,
                    displayedIdentity,saleBasis,exactSale,ct) is {} projectedSale)
                {
                    companySparse=projectedSale.Sparse; document=companySparse.Document; metadata=companySparse.Metadata; sparseCells=projectedSale.Cells;
                    StartupTrace.Mark(saleBasis.Original.HistoricalSale is not null
                        ? linkedSaleHistory?"estimate_scoped_historical_sale_history_sparse":"estimate_scoped_historical_sale_series_sparse"
                        : linkedSaleHistory?"estimate_scoped_addressed_linked_sale_history_sparse":"estimate_scoped_addressed_linked_sale_series_sparse");
                }
                else StartupTrace.Mark(linkedSaleRead is null?"addressed_linked_sale_native_refused":"addressed_linked_sale_projection_refused");
            }
            // An addressed history ticket cannot fall through to the older
            // literal scalar reader. Its native range proof must be complete.
            if(pending?.Adapter is SqlFinancialGraphCommand saleHistoryCommand &&
                (saleHistoryCommand.IsAddressedLinkedSale || saleHistoryCommand.IsHistoricalSale) && document is null)
                checkCells=false;
            if(document is null&&checkCells&&pending is null&&sparse is {GroupSource:not null} groupInput&&
                requiredDisplayed is {} materialGroupFloor&&displayedFinancial is {} materialGroupBasis&&!checkpoint.HistoryLost&&
                enabled.SetEquals(probeKinds!)&&enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind)&&checkpoint.Window is {} materialGroupPage)
            {
                if(traceRequiredNative)StartupTrace.Mark("p0_native_material_group_start");
                financialGroupRead=TryReadOwnFinancialMaterialGroups(conn,tx,nonce,_contractId,materialGroupFloor,materialGroupPage,cursor,
                    groupInput,displayedIdentity,materialGroupBasis,literalSession,ct);
                if(traceRequiredNative)StartupTrace.Mark(financialGroupRead is null?"p0_native_material_group_refused":"p0_native_material_group_exact");
                if(financialGroupRead is {} verifiedGroup)
                {
                    companySparse=verifiedGroup.Sparse;document=companySparse.Document;metadata=companySparse.Metadata;sparseCells=verifiedGroup.Cells;
                    addressedCost=PrepareAddressedCostRead(capturedCost,companySparse,enabled,ct,conn:conn,tx:tx,group:verifiedGroup);
                    if(traceRequiredNative && capturedCost is not null)StartupTrace.Mark(addressedCost is null?"p0_native_material_group_cost_refused":"p0_native_material_group_cost_exact");
                    StartupTrace.Mark("estimate_scoped_material_group_sparse");
                }
            }
            if(document is null && checkCells && pending is null && sparse is {FinancialRootOriginal:not null,IndependentShellReceipt:null} rootRead &&
                requiredDisplayed is {} rootFloor && displayedFinancial is {} rootBasis &&
                !checkpoint.HistoryLost && enabled.SetEquals(probeKinds!) && enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                checkpoint.Window is {} rootPage)
            {
                if(traceRequiredNative)StartupTrace.Mark("p0_native_root_verify_start");
                if(rootRead.Writes.Any(w=>w.Adapter is SqlEstimateIdentityCommand) &&
                    rootRead.Writes.All(w=>w.Adapter is SqlEstimateIdentityCommand or SqlFinancialGraphCommand))
                {
                    financialLabelRead=TryReadOwnFinancialRootLabels(conn,tx,nonce,_contractId,rootFloor,rootPage,cursor,
                        rootRead,displayedIdentity,rootBasis,literalSession,ct);
                    if(traceRequiredNative)StartupTrace.Mark(financialLabelRead is null?"p0_native_root_labels_refused":"p0_native_root_labels_exact");
                    if(financialLabelRead is {} labels)
                    {
                        companySparse=labels.Sparse;document=companySparse.Document;metadata=companySparse.Metadata;sparseCells=labels.Cells;
                        addressedCost=PrepareAddressedCostLabelRead(capturedCost,labels,enabled,ct,conn,tx);
                        StartupTrace.Mark("estimate_scoped_financial_root_label_sparse");
                    }
                }
                else
                {
                    financialRootRead=ReadOwnFinancialRootReadback(conn,tx,nonce,_contractId,rootFloor,rootPage,cursor,
                        rootRead,rootBasis,literalSession,ct);
                if(traceRequiredNative)StartupTrace.Mark(financialRootRead is null?"p0_native_root_verify_refused":"p0_native_root_verify_exact");
                if(financialRootRead is {} verified && TryProjectOwnFinancialRootRead(conn,tx,nonce,_contractId,rootFloor,cursor,
                    rootRead,displayedIdentity,rootBasis,verified,literalSession,ct) is {} projected)
                {
                    companySparse=projected.Sparse; document=companySparse.Document; metadata=companySparse.Metadata; sparseCells=projected.Cells;
                    addressedCost=PrepareAddressedCostRead(capturedCost,companySparse,enabled,ct,financialRead:verified,conn:conn,tx:tx);
                    if(capturedCost is not null)StartupTrace.Mark(capturedCost.CrossTab?
                        addressedCost is not null?"financial_root_cross_cost_prepared_exact":"financial_root_cross_cost_prepared_refused":
                        addressedCost is not null?"financial_root_cost_prepared_exact":"financial_root_cost_prepared_refused");
                    StartupTrace.Mark("estimate_scoped_financial_root_series_sparse");
                }
                else if(traceRequiredNative)StartupTrace.Mark("p0_native_root_projection_refused");
                }
            }
            bool addressedHistory=pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand {IsAddressedPurchase:true} historyAdapter} priorHistory &&
                sparse?.Writes is [(var historyWrite,var historyReceipt)] && ReferenceEquals(historyWrite,historyAdapter) && ReferenceEquals(historyReceipt,priorHistory.Receipt);
            bool addressedNoteOnly=sparse is {} noteInput && SqlFinancialGraphCommand.IsSingleAddressedNoteReadback(noteInput.Writes);
            bool addressedNoteHistory=addressedNoteOnly && pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlSchema32NoteCommand noteHistory} ownNoteHistory &&
                sparse?.Writes is [(var noteWrite,var addressedNoteReceipt)] && ReferenceEquals(noteWrite,noteHistory) && ReferenceEquals(addressedNoteReceipt,ownNoteHistory.Receipt);
            if(capturedCost is not null)StartupTrace.Mark($"addressed_cost_worker_{document is null}_{checkCells}_{pending is null}_{!checkpoint.HistoryLost}_{probeKinds is not null && enabled.SetEquals(probeKinds)}_{checkpoint.Window is not null}");
            if (reverseNoteQtyOpening is null && reverseLabelQtyOpening is null && document is null && checkCells && (pending is null || addressedHistory || addressedNoteHistory) && sparse is {LinkedPriceSeries:null,FinancialRootOriginal:null} addressedRead &&
                !(addressedRead.SummaryGroupWork && addressedRead.Writes.Any(w=>w.Adapter is SqlFinancialGraphCommand)) && requiredDisplayed is {} floor &&
                !checkpoint.HistoryLost && enabled.SetEquals(probeKinds!) && enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                (!addressedRead.Writes.Any(w=>w.Adapter is SqlSchema32NoteCommand) || enabled.Contains(SqlSchema32NoteCommand.CommandKind)) &&
                checkpoint.Window is {} ap && TryReadOwnAddressedPurchaseSparse(conn,tx,nonce,_contractId,floor,ap,cursor,addressedRead,
                    displayedIdentity,displayedFinancial,literalSession,ct,history:addressedHistory || addressedNoteHistory,
                    allowSummaryAreaPurchase:capturedCost?.Summary is not null) is {} addressed)
            {
                companySparse=addressed.Sparse; document=companySparse.Document; metadata=companySparse.Metadata; sparseCells=addressed.Cells;
                if(!addressedHistory && !addressedNoteOnly)addressedCost=PrepareAddressedCostRead(capturedCost,companySparse,enabled,ct);
                if(capturedCost is not null)StartupTrace.Mark(addressedCost is not null?"addressed_cost_prepared_exact":"addressed_cost_prepared_refused");
                StartupTrace.Mark(addressedNoteOnly?"estimate_scoped_addressed_linked_note_sparse":
                    addressedHistory?"estimate_scoped_addressed_purchase_history_sparse":
                    addressedRead.Writes.Any(w=>w.Adapter is SqlSchema32NoteCommand)?"estimate_scoped_addressed_mixed_sparse":"estimate_scoped_addressed_purchase_sparse");
            }
            bool companySingle=pendingReadback is { HistoryOwnerCurrent:true } acceptedCompany &&
                sparse?.Writes is [(var companyAdapter,var companyReceipt)] && ReferenceEquals(companyAdapter,acceptedCompany.Command.Adapter) &&
                ReferenceEquals(acceptedCompany.Receipt,companyReceipt) && (companyAdapter switch
                {
                    SqlFinancialGraphCommand sale => sale.OwnLiteralCompanySale(companyReceipt,literalSession) is not null ||
                        sale.OwnLiteralCompanyQuantity(companyReceipt,literalSession) is not null ||
                        sale.OwnLiteralCompanyPlan(companyReceipt,literalSession) is not null,
                    SqlEstimateIdentityCommand identityCompany when displayedIdentity is not null =>
                        identityCompany.OwnLiteralCompanyQuantity(companyReceipt,literalSession,displayedIdentity) is not null,
                    _=>false
                });
            if (reverseLabelQtyOpening is null && document is null && checkCells && sparse is {LinkedPriceSeries:null,FinancialRootOriginal:null} companyRead &&
                !(companyRead.SummaryGroupWork && companyRead.Writes.Any(w=>w.Adapter is SqlFinancialGraphCommand)) && (companySingle || pending is null && (companyGraphs.Length is >=1 and <=SqlWriteQueueMode.MaxPendingCommands || identityReceipts.Length is >=1 and <=SqlWriteQueueMode.MaxPendingCommands)) && displayedIdentity is not null &&
                !checkpoint.HistoryLost && enabled.SetEquals(probeKinds!) && enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                checkpoint.Window is { } companyPage)
            {
                companySparse=TryReadOwnCompanyScalarSparse(conn,tx,nonce,_contractId,requiredDisplayed!,companyPage,cursor,sparse!,
                    displayedIdentity,displayedFinancial,literalSession,ct,checkpoint);
                if(companySparse is { } verified)
                {
                    document=verified.Document; metadata=verified.Metadata; sparseCells=sparse!.Cells;
                    StartupTrace.Mark(pending?.Intent.Changes.Any(c=>c.Target.Field=="purchase_price")==true ?
                        "estimate_scoped_company_plan_sparse" : pending?.Intent.Changes.Any(c=>c.Target.Field=="price")==true ?
                        "estimate_scoped_company_price_sparse" : "estimate_scoped_company_qty_sparse");
                }
            }
            if (reverseLabelQtyOpening is null && companySparse is null && checkCells && sparse is { Expense: null, HeaderOriginal:null, MixedTotals:null,LinkedPriceSeries:null,FinancialRootOriginal:null,SummaryGroupWork:false } && !checkpoint.HistoryLost && enabled.SetEquals(probeKinds!) &&
                checkpoint.Window?.ProvesCellWrites(requiredDisplayed!, sparse.Journal ?? sparse.Writes.Select(w => w.Receipt).ToArray(),
                    singleMaterialNote: sparse.Writes is [(SqlSchema32NoteCommand { IsSingleMaterialNote: true }, var noteReceipt)] &&
                        ReferenceEquals(noteReceipt, pendingReadback?.Receipt) && enabled.Contains(SqlSchema32NoteCommand.CommandKind),
                    exactFifo:sparse.Journal is not null) == true)
            {
                pairNative = pending is null ? CaptureLiteralSeriesNatives(sparse) : null;
                EstimateReader.LiteralDisplayRow? display = null;
                sparseCells = ReadCellOriginals(conn, tx, nonce, sparse, cursor.ProtocolEpoch, ct, out var ids, out materialNoteReadback, purchasePair?.Projection,
                    sparse.Structure is { } held && ReferenceEquals(held.Cursor, requiredDisplayed) ? (native,line) => { literalNative = native; display = line; } : null, pairNative);
                if (sparseCells is not null)
                    document = display is not null ? display.Complete(conn,tx,sparse.Document,ids,
                        sparse.Structure!.Identity.Owner,requiredDisplayed!,checkpoint.Window!,ct,saleRead) : EstimateReader.ReadSparseSqlAsync(conn, _contractId, sparse.Document, ids, ct, tx,saleRead)
                        .GetAwaiter().GetResult();
                if (document is not null && OrdinarySalePublication<EstimateRow>.OpeningPublicationFor(sparse.Document,requiredDisplayed!) is {} saleOpening)
                {
                    // ReadCellOriginals and the complete own-window above already
                    // verified these native writes. The existing sparse row and
                    // raw header readers supply all remaining display evidence.
                    // Bind before openingReady/reconcile, never stamp a draft.
                    if (saleRead.HasExactZeroTerms(tx,_contractId) &&
                        EstimateReader.SameFinancialReuseTerms(sparse.Document,document) &&
                        saleOpening.AdvanceConfirmed(sparse.Document,requiredDisplayed!,document,cursor,
                            sparse.Document.PositionsInOrder,document.PositionsInOrder,
                            r=>(r.SystemId,r.Id,r.NativeSaleValues),sparse.Writes,checkpoint.Window!,literalSession,ct) is {} nextSale)
                        OrdinarySalePublication<EstimateRow>.RetainOpening(nextSale);
                    else document=null; // existing complete native reader, not a stale or partial row proof
                }
                if (document is null) { sparseCells = null; materialNoteReadback = null; literalNative = null; }
                else StartupTrace.Mark("estimate_scoped_cells_sparse");
            }
            if (document is null)
            {
                if(traceRequiredNative)StartupTrace.Mark("p0_native_full_fallback_enter");
                var openingSales=!checkpoint.HistoryLost?SqlOrdinarySaleOpening.Begin(tx,_contractId,nonce,cursor,ordinaryHint):null;
                (document, metadata) = EstimateReader.ReadSqlDocumentAsync(conn, _contractId, ct, tx,
                    includeDiscount: true, captureNativeSectionOrders: true, withMetadata: true, saleRead:saleRead,
                    identityRead:identityRead,openingSales:openingSales).GetAwaiter().GetResult();
                // This exact Snapshot header rules out the plain NULL-company article reader.
                // A sparse or previous UI owner cannot choose the extended reader first.
                freshCompanyArticleOwner = metadata is { Kind: "kp", CompanyId: > 0 } &&
                    metadata.Id == _contractId && document.ContractId == _contractId;
                if(metadata is {Kind:"kp",StageRest:false,IsKpArchived:false,Locked:false} && metadata.Id==_contractId)
                    fullParentOrders=new(tx,metadata,document);
            }
            else
                metadata ??= Workspace.ReadDocumentMetadata(conn, _contractId, ct, tx); // sparse rows don't carry a header
            if(traceRequiredNative)StartupTrace.Mark("p0_native_document_ready");
            if (metadata is null) throw new InvalidOperationException("Документ удалён или недоступен.");
            // Diagnostic only: distinguish the DTO/early frame from the
            // authoritative native editor/receipt capabilities of this first read.
            // No scopes or I/O when the existing startup trace is disabled.
            var traceFirstNative=StartupTrace.Enabled && requiredDisplayed is null && string.IsNullOrEmpty(publishedRevision);
            using var nativeTotalTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_after_dto") : null;
            using var nativeOfferTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_offer_callback") : null;
            // Physical, archived and remainder KP use the same actual base rows.
            // Their role/links are not writer admission: the full read still
            // owns stage-parent metadata and every edit witness.
            if (!checkpoint.HistoryLost && metadata.Kind == "kp" &&
                document.ContractId == _contractId && metadata.Id == _contractId)
                openingReady?.Invoke(document, metadata, cursor);
            nativeOfferTiming?.Dispose();
            using var nativeStageTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_stage_parent") : null;
            // As in the legacy header, resolve only this linked child's parent
            // in the same Snapshot; no parent read for an ordinary document.
            var stageParent = metadata is { Kind: "kp", StageOf: int parentId } && parentId > 0 && parentId != metadata.Id &&
                Workspace.ReadDocumentMetadata(conn, parentId, ct, tx) is
                    { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } parent &&
                parent.Id == parentId && parent.ObjectId == metadata.ObjectId ? parent : null;
            nativeStageTiming?.Dispose();
            using var nativeDiscountTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_discount") : null;
            SqlContractDiscountCommand.Original? discount = null;
            if (metadata.Kind != "kp" || !document.MoneyFromStages && document.SupportsFinalDiscount &&
                enabled.Contains(SqlContractDiscountCommand.FixtureKind))
                try
                {
                    discount = SqlContractDiscountCommand.CaptureInSnapshot(conn, tx, _contractId, ct,
                        metadata.Kind == "kp" ? document.Totals : null);
                }
                catch (SqlWriteDependencyException) { /* unsupported forms stay read-only */ }
            nativeDiscountTiming?.Dispose();
            using var nativeModeTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_smr_mode") : null;
            SqlTotalsArticleOriginal? articles = expenseReadback?.Original ?? verifiedHeader ?? mixedFinancial?.Original;
            SqlSmrModeOriginal? mode = null;
            var articlesAdmitted = enabled.Contains(SqlTotalsArticleCommand.FixtureKind);
            // Reuse the safe-mode identity only for the existing independent KP
            // capability. All direct financial owners share one capture path.
            if (metadata.Kind is ("kp" or "main" or "dop") && !metadata.IsStage && !metadata.StageRest &&
                !document.MoneyFromStages && document.SmrMode is ("sum" or "pos") && enabled.Contains(SqlSmrModeCommand.FixtureKind))
                try { mode = SqlSmrModeOriginal.Read(conn, tx, _contractId, ct, schema32Fixture: true); }
                catch (Exception ex) when (ex is SqlWriteDependencyException or FormatException or OverflowException)
                { /* unsafe mode switch remains unavailable */ }
            nativeModeTiming?.Dispose();
            using var nativeArticlesTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_articles") : null;
            var transportReadback = pending?.Adapter is SqlTotalsArticleCommand &&
                pending.Intent.Changes.Any(change => change.Target.Field == "transport_note");
            if (mode is not null && !transportReadback)
                articles = document.SmrMode=="sum" ? mode.OrdinaryDirectArticle ?? mode.Identity : mode.Identity;
            else if (articles is null && !metadata.StageRest && (articlesAdmitted || pending?.Adapter is SqlTotalsArticleCommand or SqlSmrModeCommand))
                try { articles = SqlTotalsArticleOriginal.ReadDirectOwned(conn, tx, _contractId, metadata.Kind, ct,
                    includeTransportNote: transportReadback, stageGroupHint: metadata.IsStage || document.MoneyFromStages || freshCompanyArticleOwner,
                    smrOwnerHint: document.SmrMode == "systems"); }
                catch (SqlWriteDependencyException) { /* unsupported documents stay read-only */ }
            Guid? directArticleInverseOperation = null;
            if (expenseReadback is {Original:{} companyNative,Evidence:{} companyExpense} &&
                SqlTotalsArticleCommand.CompanyClientReadback(companyNative) &&
                confirmedReadback is {HistoryOwnerCurrent:true,TotalsInverse:{} companyInverse} ownCompany &&
                ReferenceEquals(companyInverse.Command,ownCompany.Command) && ReferenceEquals(companyExpense.Command,ownCompany.Command.Adapter) &&
                ReferenceEquals(companyInverse.Evidence,companyExpense) && ReferenceEquals(companyExpense.Result.Receipt,ownCompany.Receipt) &&
                companyExpense.Command.IsDirectOwnInverse && companyExpense.Command.MatchesOwnReadbackOwner(companyNative) &&
                companyExpense.Command.MatchesIndependentArticle(ownCompany.Receipt,companyNative))
                directArticleInverseOperation=ownCompany.Receipt.OperationId;
            else if (pendingReadback is { HistoryOwnerCurrent:true,Command.Adapter:SqlTotalsArticleCommand { IsDirectOwnInverse:true } directArticle } ownArticle &&
                directArticle.FixtureNonce==nonce && directArticle.Intent.Changes is [var inverseChange] &&
                SqlTotalsArticlePolicy.TryFindMixedRootArticle(inverseChange.Target.Field,out _) && directArticle.IsIndependentArticle(inverseChange.Target.Field) &&
                directArticle.Intent.ProtocolEpoch==cursor.ProtocolEpoch && directArticle.Intent.ClientSessionId==literalSession &&
                ownArticle.Receipt.ClientSessionId==literalSession && !checkpoint.HistoryLost && enabled.Contains(directArticle.Kind) &&
                metadata is { Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false } && metadata.Id==_contractId)
            {
                // Mode's owner can be an extended KP, while this own inverse is bound
                // to the plain article original. Compare like owners, not just amounts.
                // Keep this evidence receipt-local; never grant a new editable article.
                var direct = expenseReadback?.Original ?? verifiedHeader ?? mixedFinancial?.Original ?? articles;
                try
                {
                    if (direct is null || !directArticle.MatchesReadbackOwner(direct))
                        direct = SqlTotalsArticleOriginal.Read(conn,tx,_contractId,ct,schema32Fixture:true);
                    if (direct.ObjectId==metadata.ObjectId && direct.ContractId==_contractId &&
                        directArticle.MatchesIndependentArticle(ownArticle.Receipt,direct))
                        directArticleInverseOperation=ownArticle.Receipt.OperationId;
                }
                catch (SqlWriteDependencyException) { /* missing exact native authority: refuse this inverse readback */ }
            }
            nativeArticlesTiming?.Dispose();
            using var nativeStructureTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_structure_identity") : null;
            // Section identity is independent of financial eligibility and
            // is captured in this same displayed Snapshot, including legal
            // contracts and their signed acts; never grant a money writer.
            // The private historical DOP proof cannot authorize structure or
            // general financial/cell identity. Keep it separate at publication.
            var historicalSparse=companySparse?.Financial.Original.HistoricalSale is not null?companySparse.Financial:null;
            SqlSectionIdentity? structureIdentity = companySparse?.Identity?.Owner;
            SqlPlainPositionRead.CompanyRootExclusion? companyRootExclusion=null;
            if (historicalSparse is null && structureIdentity is null && (metadata.Kind is "kp" or "main" or "dop") && !metadata.StageRest && !document.Locked)
                try
                {
                    structureIdentity = SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, _contractId, ct, renameAndOrder: true);
                    if (structureIdentity.CompanyId is >0) companyRootExclusion=new(tx,structureIdentity,cursor);
                }
                catch (SqlWriteDependencyException) { /* unsupported groups stay read-only */ }
            nativeStructureTiming?.Dispose();
            using var nativeIdentityTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_identity_cells") : null;
            var firstInsertionRead = requiredDisplayed is null && string.IsNullOrEmpty(publishedRevision) &&
                pending is null && !hasCellReadbacks && stageReadbacks.Length==0 && sparse is null &&
                enabled.Contains(SqlRootPositionInsertCommand.FixtureKind) &&
                structureIdentity is { Kind:"kp",StageOf:null,AgreementId:null,BaseContractId:null,Form:"" } &&
                document.NativePositionOrders is not null;
            SqlRootPositionInsertCommand.OpeningSlotProof? openingSlot=null;
            bool IdentitySlotInstalled() => firstInsertionRead
                ? (openingSlot=SqlRootPositionInsertCommand.OpeningSlotProof.Capture(conn,tx,ct)).Installed
                : SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct);
            ScopedFinancialBasis? retainedHeaderFinancial=null;
            if (retainedHeader is {} ownHeader && requiredDisplayed is {} headerFloor &&
                displayedFinancial is {} previousHeader && ReferenceEquals(previousHeader.Cursor,headerFloor) &&
                previousHeader.Original is {EstimateCells:true,SummaryLink:null,HistoricalSale:null} oldHeader &&
                oldHeader.FixtureNonce==nonce && oldHeader.Identity==structureIdentity && oldHeader.Identity.ContractId==_contractId &&
                !checkpoint.HistoryLost && enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                probeKinds is not null && enabled.SetEquals(probeKinds) && checkpoint.Window is {} headerPage &&
                ReferenceEquals(headerPage.Cursor,cursor))
            {
                try
                {
                    var graph=SqlLinkedFinancialGraph.AfterOwnHeader(oldHeader.Graph,oldHeader.Identity,ownHeader.Before,ownHeader.Fresh,
                        headerFloor,headerPage,ownHeader.Writes,nonce,literalSession,ownHeader.Percent,
                        projected => document.SmrMode=="systems" ? SqlLinkedFinancialGraph.LiteralSystemTermsCurrent(conn,tx,projected,ct) :
                            SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,projected,ct));
                    if (graph is not null)
                    {
                        retainedHeaderFinancial=new(cursor,oldHeader with {Graph=graph});
                        StartupTrace.Mark("estimate_scoped_header_graph_retained");
                    }
                }
                catch (SqlWriteDependencyException) { /* the complete native reader remains authoritative */ }
            }
            SqlEstimateIdentityOriginal? identityCells = companySparse?.Identity;
            bool retainedLiteralStructure = false;
            if (historicalSparse is null && identityCells is null && !document.Locked && !metadata.StageRest && !cursor.IsPartial &&
                (enabled.Contains(SqlSchema32NoteCommand.CommandKind) || enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind)) &&
                IdentitySlotInstalled())
                try
                {
                    var cellOwner = structureIdentity ?? SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn, tx, _contractId, ct);
                    if (structureIdentity is null && cellOwner.CompanyId is >0) companyRootExclusion=new(tx,cellOwner,cursor);
                    if (retainedHeaderFinancial is not null && displayedIdentity is {EstimateCells:true} unchanged &&
                        unchanged.Nonce==nonce && unchanged.Owner==cellOwner)
                    {
                        identityCells=unchanged;
                        StartupTrace.Mark("estimate_scoped_header_identity_retained");
                    }
                    else if (literalNative is not null && sparse?.Structure is { } held && structureIdentity is not null)
                    {
                        identityCells = held.Identity.AfterOwnLiteral(nonce, structureIdentity, literalNative, sparse.Writes[0].Receipt);
                        retainedLiteralStructure = identityCells is not null;
                    }
                    identityCells ??= identityRead?.Complete(conn,tx,document,metadata,cellOwner,cursor,ct) ??
                        SqlEstimateIdentityOriginal.Capture(conn, tx, nonce, cellOwner, ct, estimateCells: true);
                }
                catch (SqlWriteDependencyException) { /* incomplete native identity remains read-only */ }
            nativeIdentityTiming?.Dispose();
            using var nativeSystemsTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_system_tree") : null;
            SqlSectionCreateCommand.Original? systemCreateOriginal = null;
            SqlSectionCreateCommand.SnapshotTree? confirmedSectionTree = null;
            if (enabled.Contains(SqlSectionCreateCommand.FixtureKind) && !cursor.IsPartial &&
                structureIdentity is { } systemOwner && SqlSectionCreateCommand.Supports(systemOwner))
            {
                try
                {
                    var tree = pendingReadback?.Command.Adapter is SqlSectionCreateCommand
                        ? SqlSectionCreateCommand.SnapshotTree.Capture(conn, tx, _contractId, systemOwner, ct) : null;
                    var original = tree?.Tree ?? SqlSectionCreateCommand.Read(conn, tx, _contractId, ct, systemOwner);
                    if (original.Identity == systemOwner && SqlSectionCreateCommand.MatchesDisplayed(original, document))
                    {
                        systemCreateOriginal = original;
                        confirmedSectionTree = tree;
                    }
                }
                catch (SqlWriteDependencyException) { /* unavailable exact system tree */ }
            }
            // Permanent removal has its own owner/tree capability. A legal
            // deletion witness never becomes a creation/copy/insert original.
            SqlSectionCreateCommand.Original? sectionDeleteOriginal=
                identityCells?.Owner==systemCreateOriginal?.Identity?systemCreateOriginal:null;
            if(sectionDeleteOriginal is null && enabled.Contains(SqlSchema32NoteCommand.CommandKind) &&
                !cursor.IsPartial && identityCells is { EstimateCells:true } sectionOwner &&
                SqlEstimateIdentityCommand.SupportsSectionDeletion(sectionOwner.Owner))
                try
                {
                    var original=SqlSectionCreateCommand.Read(conn,tx,_contractId,ct,sectionOwner.Owner,sectionDelete:true);
                    if(SqlSectionCreateCommand.MatchesDisplayed(original,document) && original.Sections.Count>0)
                        sectionDeleteOriginal=original;
                }
                catch(SqlWriteDependencyException) { /* unavailable exact ordinary deletion tree */ }
            nativeSystemsTiming?.Dispose();
            using var nativeCellsTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_cells") : null;
            // Excel append requires its own independent-draft/digest proof.
            // That operation is read on demand before selecting a workbook;
            // it must never delay opening or navigating an ordinary estimate.
            var cells = (metadata.Kind is "kp" or "main" or "dop") && !metadata.StageRest
                ? sparseCells ?? ReadScopedCells(conn, tx, nonce, _contractId, document, ct,
                    includeCostNote: pending?.Intent.Changes.Any(c => c.Target.Field == "cost_note" ||
                        c.Target.Field == "cost_color" && pending.Adapter is not (SqlSchema32NoteCommand { IsEstimateColorSelection: true } or
                            SqlSchema32NoteCommand { IsDirectEstimateColor: true })) == true || materialNoteTail.Length!=0,
                    expectedEpoch: cursor.ProtocolEpoch, noteOnly: metadata.Kind != "kp" || metadata.IsStage,
                    componentNumericIds: (pending?.Adapter as SqlPurchasePriceKeyCommand)?.ComponentPositionIds ?? componentReadbacks,
                    includeEstimateColor: !metadata.IsStage && !cursor.IsPartial,
                    noteAdapterEnabled: enabled.Contains(SqlSchema32NoteCommand.CommandKind),
                    materialNoteReadbackIds: pending?.Adapter is SqlSchema32NoteCommand
                        ? pending.Intent.Changes.Where(c => c.Target.Field == "cost_note").Select(c => c.Target.Id).ToArray()
                        : materialNoteTail.Length!=0 ? materialNoteTail.Select(w=>w.Receipt.Changes[0].Target.Id).ToArray() : null,
                    completeCursor: !cursor.IsPartial, companyRootExclusion: companyRootExclusion) : null;
            nativeCellsTiming?.Dispose();
            using var nativeInsertsTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_insertions") : null;
            IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>? positionInserts = null;
            SqlRootPositionInsertCommand.Original? firstSectionOriginal = null;
            bool capturedFirstInsertionRead = false;
            if (enabled.Contains(SqlRootPositionInsertCommand.FixtureKind) &&
                structureIdentity is { Kind: "kp", StageOf: null, AgreementId: null, BaseContractId: null, Form: "" } insertOwner &&
                document.NativePositionOrders is not null)
            {
                // Only a proved literal in the same fully published tree can carry section ordinals.
                try
                {
                    positionInserts = retainedLiteralStructure ? sparse?.Structure?.ConfirmInserts(systemCreateOriginal, articles) : null;
                    // The selected ordinary work ACK proved no KP structure
                    // changed. Reuse its exact native insertion membership
                    // ONLY against this Snapshot's separate current tree and
                    // article identities, never against a guessed same-row map.
                    if(positionInserts is null && addressedCost is {Summary:not null,Source.Readback.Structure:{} retainedWork} selectedWork &&
                        companySparse is {} parentWork && ReferenceEquals(selectedWork.Parent,parentWork.Financial) &&
                        ReferenceEquals(selectedWork.Source.Readback.Document,document) && ReferenceEquals(parentWork.Identity,retainedWork.Identity) &&
                        ReferenceEquals(retainedWork.Cursor,selectedWork.Source.Parent.Cursor) &&
                        ReferenceEquals(parentWork.Financial.Cursor,cursor))
                    {
                        positionInserts=retainedWork.ConfirmInserts(systemCreateOriginal,articles);
                        if(positionInserts is not null)StartupTrace.Mark("estimate_scoped_summary_work_insert_originals_reused");
                    }
                    if(positionInserts is null)
                    {
                        if(firstInsertionRead)
                        {
                            positionInserts=SqlRootPositionInsertCommand.ReadDisplayedSections(conn,tx,document,ct,
                                insertOwner,openingSlot,out firstSectionOriginal);
                            capturedFirstInsertionRead=true;
                        }
                        else positionInserts=SqlRootPositionInsertCommand.ReadDisplayedSections(conn,tx,document,ct);
                    }
                }
                catch (SqlWriteDependencyException) { /* ineligible insertion sections stay read-only */ }
            }
            if (!capturedFirstInsertionRead && enabled.Contains(SqlRootPositionInsertCommand.FixtureKind) && structureIdentity is { } emptyOwner &&
                document.NativePositionOrders is not null)
            {
                try { firstSectionOriginal = SqlRootPositionInsertCommand.ReadDisplayedFirstSection(conn, tx, document, emptyOwner, ct); }
                catch (SqlWriteDependencyException) { /* non-empty or ineligible documents stay read-only */ }
            }
            nativeInsertsTiming?.Dispose();
            using var nativeReadbacksTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_receipt_adapters") : null;
            // Complete Summary group receipts are neither a KP purchase-pair
            // nor direct single-work originals. Verify the entire current
            // native group selector and exact packed work fields after the
            // authoritative full parent read, in this same Snapshot.
            SummaryGroupReceiptProof? summaryGroupProof=financialGroupRead?.Proof;
            if(sparseCells is null && cells is not null && sparse is {SummaryGroupWork:true} groupRead &&
                requiredDisplayed is {} groupFloor && !checkpoint.HistoryLost && checkpoint.MinimumValidVersion<=groupFloor.Version &&
                metadata is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:null or >0,BaseContractId:null} &&
                displayedIdentity?.Owner is {} groupOwner && groupOwner.CompanyId==metadata.CompanyId)
            {
                var groupPage=checkpoint.Window is {} window && window.HasValidContinuationFrom(groupFloor)
                    ?window:SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,groupFloor,token:ct);
                if(ReadSummaryGroupReceipts(conn,tx,nonce,groupRead,cells,document,displayedIdentity?.Owner,structureIdentity,
                    groupFloor,cursor,groupPage,enabled,literalSession,ct,identityCells) is {} verifiedGroup)
                {cells=verifiedGroup.Cells;summaryGroupProof=verifiedGroup.Proof;}
                StartupTrace.Mark(summaryGroupProof is not null?"ordinary_summary_group_native_readback_exact":"ordinary_summary_group_native_readback_refused");
            }
            // Planning columns are not part of the ordinary KP projection.
            // Verify only the confirmed targets inside this same readback Snapshot.
            if (sparseCells is null && cells is not null && planningReceipts.Length != 0)
                cells = ReadSummaryWorkCells(conn,tx,nonce,new(document,cells,planningReceipts),
                    cursor.ProtocolEpoch,literalSession,ct,out _,out _) ?? cells;
            if (sparseCells is null && sparse?.SummaryGroupWork!=true && pending?.Adapter is SqlPurchasePriceKeyCommand planning && !planning.IsOwnedSummarySupplierWorkCost &&
                planning.Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
                (!planning.IsIndependentSummaryWork || cells is not null && planning.PositionIds.All(id=>cells.Numbers.ContainsKey((id,"purchase_price")))))
            {
                var field = planning.Field == SqlPositionNumericField.WorkCost
                    ? SqlPositionFeedFields.WorkCost : SqlPositionFeedFields.WorkSell;
                if (planning.HasMarkupCostDependency) field |= SqlPositionFeedFields.WorkCost;
                var verifiedPlanning = ReadScopedCellsForIds(conn, tx, nonce, _contractId,
                    pending.Intent.Changes.Select(change => change.Target.Id), field, ct, expectedEpoch: cursor.ProtocolEpoch);
                if (verifiedPlanning is not null)
                    cells = cells is null ? verifiedPlanning : cells with
                    {
                        Numbers = cells.Numbers.Concat(verifiedPlanning.Numbers).ToDictionary(pair => pair.Key, pair => pair.Value)
                    };
            }
            (long ObjectId, long? DocumentId)? restoredIdentity = null;
            long? createdPosition = null;
            SqlSystemSmrTransferOriginal? systemTerminal = null;
            IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? summarySupplierNative=null;
            SqlProcurementFieldOriginal? materialPeer=null;
            SqlMaterialSupplierCreateCommand.CreationReadback? supplierCreationNative=null;
            var structural = pendingReadback is { Command.Adapter:SqlMixedCellWriteCommand {IsOwnedSummaryWorkbook:true} workbook } workbookAck
                ? enabled.Contains(workbook.Kind) && workbook.RequiredKinds.All(enabled.Contains)
                    ? workbook.ReadOwnedSummaryReceiptValues(conn,tx,_contractId,nonce,cursor.ProtocolEpoch,literalSession,workbookAck.Receipt,ct)
                    : null
                : pending?.Adapter is SqlEstimateIdentityCommand identity
                ? companySparse?.StructuralReceipt ?? identity.ReadReceiptValues(conn, tx, _contractId, ct)
                : pending?.Adapter is SqlMaterialComponentUnitCommand unit
                ? unit.ReadReceiptValues(conn, tx, _contractId, ct)
                : pending?.Adapter is SqlMaterialSupplierCreateCommand supplierCreate
                ? supplierCreate.ReadReceiptValues(conn, tx, _contractId, ct,
                    pendingReadback is {HistoryOwnerCurrent:true} summaryGeneratedSupplierReceipt ? summaryGeneratedSupplierReceipt.Receipt : null,out summarySupplierNative,out supplierCreationNative)
                : pendingReadback is { Command.Adapter:SqlProcurementFieldCommand {MaterialSupplierTransition:not null} transition } transitionAck &&
                    capturedMaterialsProcurement?.Materials?.SupplierPublication is not null
                ? enabled.Contains(SqlProcurementFieldCommand.FixtureKind)
                    ? transition.ReadOwnedMaterialTransitionReceiptValues(conn,tx,_contractId,nonce,cursor.ProtocolEpoch,literalSession,
                        transitionAck.Receipt,ct,out summarySupplierNative)
                    : null
                : pendingReadback is { Command.Adapter: SqlProcurementFieldCommand { MaterialSupplierTransition: null } procurement } materialAck &&
                    (procurement.IsMaterialInvoiceFact || procurement.IsMaterialSupplier)
                ? enabled.Contains(SqlProcurementFieldCommand.FixtureKind)
                    ? procurement.ReadOwnedMaterialReceiptValues(conn, tx, _contractId, nonce, cursor.ProtocolEpoch, literalSession, materialAck.Receipt, ct,out summarySupplierNative,
                        capturedMaterialsProcurement is {Parent.Original.Identity.CompanyId:null} ? peer=>materialPeer=peer : null)
                    : null
                : pending is null or { Adapter: SqlSectionCreateCommand or SqlAreaBySystemCommand } or { Adapter: SqlProcurementFieldCommand { MaterialSupplierTransition: not null } } ? null :
                    ReadScopedStructureReceipt(conn, tx, _contractId, pending, ct, out restoredIdentity, out createdPosition,
                        cursor, pendingReadback?.Receipt.GeneratedIdentity, out systemTerminal,
                        pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlSystemSmrTransferCommand} ownSystemReadback &&
                        !checkpoint.HistoryLost && requiredDisplayed is {} systemReadbackFloor &&
                        checkpoint.MinimumValidVersion<=systemReadbackFloor.Version && cursor.IsCompletedContinuationOf(systemReadbackFloor) && enabled.Contains(ownSystemReadback.Command.Adapter.Kind)
                        ? (ownSystemReadback.Receipt,nonce,literalSession) : null);
            Workspace.ScopedObjectNavigation? trashNavigation = null;
            string? trashNavigationError = null;
            if (restoredIdentity is { } restored && structural is not null)
            {
                try
                {
                    using var restoreNavigationTiming=pending is {Adapter:SqlStandaloneTrashRestoreCommand}?StartupTrace.LiveMeasure("live_ui_trash_restore_navigation_read"):null;
                    trashNavigation = Workspace.ReadScopedObjectNavigation(conn, tx, checked((int)restored.ObjectId),
                        restored.DocumentId is long id ? checked((int)id) : null, cursor, ct);
                }
                catch (Exception ex) when (ex is SqlWriteDependencyException or OverflowException or FormatException)
                {
                    // A navigation projection is not part of COMMIT proof.
                    // Do not turn a verified write into an unknown save.
                    trashNavigationError = ex.Message;
                }
            }
            bool? stageBurstReadback = null;
            if (stageReadbacks.Length != 0)
            {
                try { stageBurstReadback = SqlStageAllocationCommand.VerifyReadbackCells(conn, tx, _contractId, stageReadbacks, ct); }
                catch (SqlWriteDependencyException) { stageBurstReadback = false; }
            }
            Guid? headerReadback = null;
            if (pendingReadback is { Command.Adapter: ContractHeaderCommand header } confirmedHeader)
            {
                try
                {
                    var basis = ContractHeaderCommand.ReadInSnapshot(conn, tx, _contractId, header.ObjectId,
                        cursor.ProtocolEpoch, ct, expectedAgreementId: header.AgreementId);
                    if (header.MatchesReadback(basis, confirmedHeader.Receipt) && header.MatchesFormDirectory(conn, tx, write: false, ct))
                        headerReadback = confirmedHeader.Receipt.OperationId;
                }
                catch (SqlWriteDependencyException) { /* revoked or superseded owner */ }
            }
            CreatedSystemRead? createdSystem = null;
            if (pendingReadback is { Command.Adapter: SqlSectionCreateCommand createSystem } confirmedSystem &&
                createSystem.FixtureNonce == nonce && createSystem.Intent.ProtocolEpoch == cursor.ProtocolEpoch)
            {
                try
                {
                    var id = createSystem.ReadConfirmedSystem(conn, tx, structureIdentity, confirmedSystem.Receipt, ct, confirmedSectionTree);
                    if (createSystem.MatchesCreatedProjection(document, id))
                        createdSystem = new(document, confirmedSystem.Receipt, id);
                }
                catch (Exception ex) when (ex is SqlWriteDependencyException or System.Data.DBConcurrencyException or System.IO.InvalidDataException)
                { /* a confirmed write no longer owns the visible result */ }
            }
            Guid? systemCopyReadback = null;
            if (pendingReadback is { Command.Adapter: SqlSystemCopyCommand copy } confirmedCopy &&
                copy.FixtureNonce == nonce && copy.Intent.ProtocolEpoch == cursor.ProtocolEpoch)
            {
                try
                {
                    var id = copy.ReadConfirmed(conn, tx, _contractId, cursor.ProtocolEpoch, confirmedCopy.Receipt, ct);
                    if (id == 0 || document.Rows.Any(r => r.IsSystem && r.SystemId == id))
                        systemCopyReadback = confirmedCopy.Receipt.OperationId;
                }
                catch (Exception ex) when (ex is SqlWriteDependencyException or System.Data.DBConcurrencyException or System.IO.InvalidDataException)
                { /* a confirmed copy no longer owns the visible result */ }
            }
            if (materialNoteReadback is null && pendingReadback is { Command.Adapter: SqlSchema32NoteCommand { IsMaterialNote: true } materialNote } confirmedNote &&
                materialNote.Nonce == nonce && materialNote.Intent.ProtocolEpoch == cursor.ProtocolEpoch && cells is not null)
            {
                try
                {
                    if (materialNote.MatchesMaterialNoteReadback(conn, tx, confirmedNote.Receipt, cells.AdditionalText, ct))
                        materialNoteReadback = confirmedNote.Receipt.OperationId;
                }
                catch (SqlWriteDependencyException) { /* a peer changed the exact note group or owner */ }
            }
            var materialNotes = ConfirmMaterialNoteSeries(materialNoteTail,cells?.AdditionalText,nonce,cursor,literalSession,
                !checkpoint.HistoryLost && enabled.Contains(SqlSchema32NoteCommand.CommandKind));
            // Own fact and graph terminal evidence belongs to this one Snapshot, never to an earlier Materials visit.
            Guid? invoiceOperation=null;
            if (invoiceTail is [(var invoice,var receipt)] && !checkpoint.HistoryLost && enabled.Contains(SqlProcurementFieldCommand.FixtureKind) &&
                invoice.ContractId==_contractId && invoice.FixtureNonce==nonce && invoice.Intent.ProtocolEpoch==cursor.ProtocolEpoch &&
                invoice.Intent.ClientSessionId==literalSession && receipt.ClientSessionId==literalSession &&
                invoice.Intent.OperationId==receipt.OperationId && invoice.Intent.RequestFingerprint==receipt.RequestFingerprint &&
                invoice.Intent.AtomicGroupId is null && invoice.Intent.Changes is [var input] && receipt.Changes is [var terminal] &&
                input.Expected.Value is null && input.Desired.Value is double amount && amount>0 &&
                input.Target.Entity==SqlWriteEntity.Procurement && input.Target.Field=="cost_price" && input.Target==terminal.Target &&
                terminal.Before.Equals(input.Expected) && terminal.After.Equals(input.Desired))
            {
                if (invoice.ReadOwnedMaterialReceiptValues(conn, tx, _contractId, nonce, cursor.ProtocolEpoch, literalSession, receipt, ct) is not null)
                    invoiceOperation=receipt.OperationId;
            }
            Guid? supplierWorkCostReadback = null;
            IReadOnlyDictionary<(long,string),SqlScopedNumericCell>? supplierWorkNative=null;
            if (pendingReadback is { Command.Adapter: SqlPurchasePriceKeyCommand { IsOwnedSummarySupplierWorkCost: true } supplierCost } confirmedSupplierCost &&
                supplierCost.FixtureNonce == nonce && supplierCost.Intent.ProtocolEpoch == cursor.ProtocolEpoch &&
                supplierCost.MatchesSummarySupplierWorkCostReadback(conn, tx, confirmedSupplierCost.Receipt, ct,out supplierWorkNative))
                supplierWorkCostReadback = confirmedSupplierCost.Receipt.OperationId;
            SqlWriteReceipt? independentWorkReceipt=null;
            IReadOnlyDictionary<(long,string),SqlScopedNumericCell>? independentWorkNative=null;
            if(pendingReadback is {Command.Adapter:SqlPurchasePriceKeyCommand {IsIndependentSummaryWork:true} independentWork} independentAck &&
                independentWork.FixtureNonce==nonce && independentWork.Intent.ProtocolEpoch==cursor.ProtocolEpoch &&
                independentWork.Intent.ClientSessionId==literalSession && enabled.Contains(independentWork.Kind) &&
                !checkpoint.HistoryLost)
            {
                // Reuse the already proved packed plain/group readback. A root
                // with procurement instead needs its work-only native packet;
                // the parent KP legitimately has no editable purchase operand.
                if(cells is not null && (summaryGroupProof?.Owns(independentWork,independentAck.Receipt,cells.Numbers)==true ||
                    independentWork.MatchesOwnedReadback(independentAck.Receipt,cells.Numbers) &&
                    independentWork.MatchesOrdinarySummaryWorkReadback(conn,tx,independentAck.Receipt,cells.Numbers,ct)))
                    independentWorkNative=cells.Numbers;
                else if(!independentWork.MatchesSummaryWorkReadback(conn,tx,independentAck.Receipt,ct,out independentWorkNative))
                    independentWorkNative=null;
                if(independentWorkNative is not null)independentWorkReceipt=independentAck.Receipt;
            }
            Guid? materialMarkupReadback = null;
            if (pendingReadback is { Command.Adapter: SqlPurchasePriceKeyCommand { HasMaterialFactMarkupDependency: true } markup } confirmedMarkup &&
                markup.MatchesMaterialFactMarkupReadback(conn, tx, confirmedMarkup.Receipt, ct))
                materialMarkupReadback = confirmedMarkup.Receipt.OperationId;
            Guid? rateTransferReadback = pendingReadback is { Command.Adapter: SqlServerRateTransfer.OwnedCommand rates } confirmedRates &&
                rates.FixtureNonce == nonce && rates.MatchesTargetReadback(conn, tx, _contractId, cursor.ProtocolEpoch, confirmedRates.Receipt, ct)
                ? confirmedRates.Receipt.OperationId : null;
            ScopedFinancialBasis? retainedSystemFinancial=null;
            if(pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlSystemSmrTransferCommand systemWrite} systemAck &&
                structureIdentity is {} systemReadbackOwner && structural is not null && displayedFinancial is {} systemBefore &&
                requiredDisplayed is {} systemFloor && ReferenceEquals(systemBefore.Cursor,systemFloor) &&
                !checkpoint.HistoryLost && checkpoint.MinimumValidVersion<=systemFloor.Version &&
                systemReadbackKinds is not null && enabled.SetEquals(systemReadbackKinds) &&
                enabled.Contains(systemWrite.Kind) && enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                document.SmrMode is ("systems" or "sum" or "pos" or "percent"))
            {
                try
                {
                    var window=checkpoint.Window ?? SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,systemFloor,token:ct);
                    if(window.Cursor.IsSameCompletedCheckpoint(cursor) &&
                        systemWrite.AdvanceOwnSystemReadback(nonce,systemBefore.Original,systemReadbackOwner,systemFloor,window,
                            systemAck.Receipt,literalSession,structural,document,
                            graph=>graph.HasOtherContract ? SqlLinkedFinancialGraph.WarmLinkedTermsCurrent(conn,tx,graph,ct) :
                                SqlLinkedFinancialGraph.LiteralSystemTermsCurrent(conn,tx,graph,ct,allowOtherModes:document.SmrMode!="systems"),systemTerminal,
                            ()=>SqlFinancialGraphCommand.ReadIndependentCompanyQuantities(conn,tx,systemReadbackOwner,token:ct)) is {} updatedSystem)
                    {
                        retainedSystemFinancial=new(cursor,updatedSystem);
                        StartupTrace.Mark("estimate_scoped_system_smr_graph_retained");
                    }
                }
                catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
                { /* mandatory complete native fallback */ }
            }
            ScopedFinancialBasis? retainedMixedSupplierFinancial=null;
            SqlWriteFeedPage? mixedSupplierPage=null;
            if(pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlMaterialSupplierCreateCommand {IsSummaryMixed:true} mixedSupplier} supplierAck &&
                supplierCreationNative is {} creation && structural is not null && displayedFinancial is {} supplierBefore &&
                requiredDisplayed is {} supplierFloor && ReferenceEquals(supplierBefore.Cursor,supplierFloor) &&
                identityCells is {EstimateCells:true} supplierIdentity && supplierIdentity.Owner==structureIdentity &&
                mixedSupplierKinds is not null && enabled.SetEquals(mixedSupplierKinds) &&
                enabled.Contains(mixedSupplier.Kind) && enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                !checkpoint.HistoryLost && checkpoint.MinimumValidVersion<=supplierFloor.Version &&
                stageReadbacks.Length==0 && !hasCellReadbacks && mixedSupplierDocument is {} beforeSupplier &&
                beforeSupplier.Totals==document.Totals && beforeSupplier.Positions==document.Positions &&
                EstimateReader.SameFinancialReuseTerms(beforeSupplier,document))
            {
                try
                {
                    mixedSupplierPage=checkpoint.Window ?? SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,supplierFloor,token:ct);
                    if(mixedSupplierPage.Cursor.IsSameCompletedCheckpoint(cursor) &&
                        mixedSupplier.AdvanceOwnMixedSupplierPublication(nonce,supplierBefore.Original,supplierIdentity.Owner,
                            supplierFloor,mixedSupplierPage,supplierAck.Receipt,literalSession,creation,
                            (graph,ids)=>SqlLinkedFinancialGraph.LinkedTerminalCurrent(conn,tx,graph,ids,ct)) is {} retained)
                    {
                        retainedMixedSupplierFinancial=new(cursor,retained);
                        StartupTrace.Mark("estimate_scoped_mixed_supplier_graph_retained");
                    }
                }
                catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
                { /* mandatory complete native fallback */ }
            }
            nativeReadbacksTiming?.Dispose();
            using var nativeGraphTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_financial_graph") : null;
            // A native remainder header from this Snapshot is already a negative
            // witness for both general and historical KP financial-cell owners:
            // their identity SQL requires stage_rest=0. Only skip the initial
            // capability probes, never a receipt/Undo or the display read itself.
            var passiveRestOpening = metadata.StageRest && requiredDisplayed is null && string.IsNullOrEmpty(publishedRevision) &&
                pending is null && !hasCellReadbacks && stageReadbacks.Length==0 && sparse is null;
            if(passiveRestOpening)StartupTrace.Mark("estimate_open_native_rest_financial_probes_skipped");
            var financialBasis = passiveRestOpening || historicalSparse is not null?null:companySparse?.Financial ?? retainedHeaderFinancial ?? retainedSystemFinancial ?? retainedMixedSupplierFinancial ?? ReadScopedFinancialBasisForMarkupPublication(conn, tx, nonce, _contractId, cursor, enabled, ct, pendingReadback,
                () => companyFirstSupplierPairLane || financialRootHistoryRead || sparse?.FinancialRootOriginal is not null || sparse?.LinkedPriceSeries is not null ||
                    pending?.Adapter is SqlFinancialGraphCommand {IsAddressedLinkedSale:true} ||
                    checkpoint.HistoryLost || probeKinds is null || !enabled.SetEquals(probeKinds) ? null :
                    TryReadOwnCellFinancial(conn, tx, nonce, _contractId, cursor, ct, pendingReadback, displayedFinancial,
                    requiredDisplayed, checkpoint.Window, retainedLiteralStructure ? structureIdentity : null, literalNative, sparse, document,
                    identityCells?.Owner == structureIdentity && (sparseCells is not null ||
                        !retainedLiteralStructure && companyGraphs.Length == 1 && !checkpoint.HistoryLost &&
                        probeKinds is not null && enabled.SetEquals(probeKinds)) ? identityCells : null, pairNative, literalSession, sparseCells),
                () => checkMarkup && pendingReadback is { HistoryOwnerCurrent:true,
                    Command.Adapter:SqlFinancialGraphCommand {IsMaterialMarkupHistory:true} ownMarkup } ack &&
                    displayedFinancial is not null && requiredDisplayed is not null &&
                    ownMarkup.TryReadOwnMaterialMarkupPublicationGraph(conn,tx,nonce,displayedFinancial.Original,requiredDisplayed,
                        checkpoint,markupReadbackKinds,ack.Receipt,literalSession,ct) is {} advancedMarkup
                        ? new(cursor,advancedMarkup) : null,
                () =>
                {
                    if(deferredQuantityNeedsNativeBasis)
                    {
                        StartupTrace.Mark("deferred_qty_fresh_native_graph");
                        return null; // existing complete sealed reader, never a re-seal of retained graph
                    }
                    if(pendingReadback is not {HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand fullSale} ownSale ||
                        displayedFinancial is not {} linkedBefore || requiredDisplayed is not {} linkedFloor ||
                        structureIdentity is not {} linkedOwner || checkpoint.HistoryLost ||
                        checkpoint.MinimumValidVersion>linkedFloor.Version || linkedFullReadbackKinds is null ||
                        !enabled.SetEquals(linkedFullReadbackKinds) || !ReferenceEquals(linkedBefore.Cursor,linkedFloor) ||
                        !SqlFinancialGraphCommand.HasLinkedRootPublicationGraph(linkedBefore.Original))return null;
                    try
                    {
                        var linkedPage=checkpoint.Window ?? SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,linkedFloor,token:ct);
                        if(linkedPage.Cursor.IsSameCompletedCheckpoint(cursor) &&
                            fullSale.ReadOwnLinkedRootPublication(conn,tx,nonce,linkedBefore.Original,linkedOwner,linkedFloor,
                                linkedPage,ownSale.Receipt,literalSession,ct,fullParentOrders) is {} retainedLinked)
                        {
                            StartupTrace.Mark(retainedLinked.Identity.StageOf is not null ?
                                "estimate_scoped_full_linked_leaf_stage_graph_retained" :
                                fullSale.Intent.Changes.Any(c=>c.Target.Field=="qty") ?
                                "estimate_scoped_full_linked_quantity_graph_retained" :
                                fullSale.Intent.Changes.Any(c=>c.Target.Field=="work_price") ? "estimate_scoped_full_linked_work_graph_retained" :
                                fullSale.Intent.Changes.Any(c=>c.Target.Field=="purchase_price") ? "estimate_scoped_full_linked_purchase_graph_retained" :
                                "estimate_scoped_full_linked_sale_graph_retained");
                            return new(cursor,retainedLinked);
                        }
                    }
                    catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
                    { /* existing complete native reader remains authoritative */ }
                    return null;
                },linkedOpening:pending is null && !hasCellReadbacks && !checkpoint.HistoryLost &&
                    linkedOpening is {} stageOffer && checkpoint.MinimumValidVersion<=stageOffer.Cursor.Version && stageParent is not null
                    ? stageOffer:null,linkedDocument:document,fullParentOrders:fullParentOrders,sealLinkedRead:possibleRestCopyRead&&document.MoneyFromStages);
            nativeGraphTiming?.Dispose();
            using var nativeReconcileTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_publication_reconcile") : null;
            if(addressedCost is null && capturedSummaryPlanning is {} summaryPlanning && financialBasis is {} planningTerminal &&
                !checkpoint.HistoryLost && checkpoint.MinimumValidVersion<=summaryPlanning.Parent.Cursor.Version && enabled.SetEquals(summaryPlanning.Kinds) &&
                (pendingReadback?.Command.Adapter ?? summaryPlanning.Readback.Writes[0].Adapter) is {} planningWriter)
            {
                try
                {
                    var page=(ReferenceEquals(summaryPlanning.Parent.Cursor,requiredDisplayed)?mixedSupplierPage:null) ?? checkpoint.Window ?? SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,summaryPlanning.Parent.Cursor,token:ct);
                    // A supplier work burst has no standalone pendingReadback.
                    // Reuse its actual, already verified native group packet
                    // only for this exact owner, cursor and complete receipt set.
                    var groupNative=summaryGroupProof is {} group && ReferenceEquals(group.Cursor,planningTerminal.Cursor) &&
                        group.Owner==planningTerminal.Original.Identity && group.Session==summaryPlanning.Session && group.Nonce==nonce &&
                        summaryPlanning.Readback.Writes.All(w=>group.Owns(w.Adapter,w.Receipt,group.Numbers))?group.Numbers:null;
                    addressedCost=planningWriter switch
                    {
                        SqlPurchasePriceKeyCommand workWriter=>PrepareConfirmedSummaryWorkRead(conn,tx,nonce,summaryPlanning,planningTerminal,document,page,enabled,
                            groupNative??(workWriter.IsOwnedSummarySupplierWorkCost?supplierWorkNative:independentWorkReceipt is not null?independentWorkNative:cells?.Numbers),
                            ct,verifiedGroup:summaryGroupProof,verifiedIndependentWork:independentWorkReceipt),
                        SqlProcurementFieldCommand {IsMaterialInvoiceFact:true} when structural is not null=>
                            PrepareConfirmedSummaryFactRead(conn,tx,nonce,summaryPlanning,planningTerminal,document,page,enabled,summarySupplierNative,ct),
                        SqlProcurementFieldCommand {IsOwnedSummarySupplier:true} when structural is not null=>
                            PrepareConfirmedSummarySupplierRead(conn,tx,nonce,summaryPlanning,planningTerminal,document,page,enabled,summarySupplierNative,ct),
                        SqlMaterialSupplierCreateCommand {IsOwnedSummaryReassignment:true} when structural is not null=>
                            PrepareConfirmedSummarySupplierRead(conn,tx,nonce,summaryPlanning,planningTerminal,document,page,enabled,summarySupplierNative,ct),
                        SqlMaterialSupplierCreateCommand {IsOwnedSummaryCreation:true} when structural is not null=>
                            PrepareConfirmedSummaryCreationRead(conn,tx,nonce,summaryPlanning,planningTerminal,document,page,enabled,supplierCreationNative,ct) ??
                            (parkedMixedIds is not null && ReferenceEquals(retainedMixedSupplierFinancial,planningTerminal)
                                ? ReadParkedMixedSummary(conn,tx,nonce,summaryPlanning,planningTerminal,document,checkpoint,page,
                                    supplierCreationNative,parkedMixedIds,ordinaryHint,ct) : null),
                        _=>null
                    };
                }
                catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or ArgumentException or OverflowException)
                { /* authoritative complete Summary fallback */ }
            }
            if(addressedCost is null && capturedMaterialsProcurement is {} materialProcurement && financialBasis is {} materialTerminal &&
                !checkpoint.HistoryLost && checkpoint.MinimumValidVersion<=materialProcurement.Parent.Cursor.Version &&
                enabled.SetEquals(materialProcurement.Kinds) && structural is not null)
            {
                try
                {
                    var page=(ReferenceEquals(materialProcurement.Parent.Cursor,requiredDisplayed)?mixedSupplierPage:null) ?? checkpoint.Window ?? SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,materialProcurement.Parent.Cursor,token:ct);
                    addressedCost=PrepareConfirmedMaterialsProcurementRead(conn,tx,nonce,materialProcurement,materialTerminal,document,page,enabled,summarySupplierNative,supplierCreationNative,materialPeer,ct);
                }
                catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or ArgumentException or OverflowException)
                { /* authoritative complete Materials fallback */ }
            }
            var reverseMixedProof=sameRowMixed.TextFirst && sameRowMixed.Number is {} reverseNumber && sameRowMixed.Text is {} reverseText &&
                !checkpoint.HistoryLost && displayedIdentity is not null && cells?.Numbers.GetValueOrDefault((reverseNumber.Id,reverseNumber.Field)) is {} terminalNumber
                ? new SqlEstimateIdentityCommand.MixedTextNumberReadback(reverseText.Command,reverseText.Completion.Result.ScopedResult!,sameRowMixed.Basis,
                    reverseNumber.Command,reverseNumber.Completion.Result.ScopedResult!,displayedIdentity,terminalNumber,literalSession):null;
            SqlFinancialGraphCommand.FinancialIdentityPairReadback? companyIdentityPair=null;
            if(sparse is {FinancialIdentitySource:{} companySource,FinancialRootOriginal:{} companyOriginal,FinancialNoteSeries:{} companySeries,
                Writes:[var companyLabel,var companyNumber]} && companyLabel.Adapter is SqlEstimateIdentityCommand companyText &&
                companyNumber.Adapter is SqlFinancialGraphCommand companyScalar &&
                companyLabel.Receipt.Changes.Count==1 && companyNumber.Receipt.Changes.Count==2 &&
                companyLabel.Receipt.Changes[0].Target.Id==companyNumber.Receipt.Changes[0].Target.Id)
                companyIdentityPair=new(companyOriginal,companySeries,companySource,companyText,companyLabel.Receipt,
                    companyScalar,companyNumber.Receipt,literalSession);
            IReadOnlySet<Guid>? identityBurstProof = companySparse?.IdentityReceipts ?? (identityReceipts.Length != 0 && identityCells is not null
                ? identityReceipts.All(w => w.Receipt.Changes.Any(c => c.Target.Field == "qty"))
                    ? identityReceipts.Where(w => w.Item1.ReadReceiptValues(conn,tx,_contractId,ct) is { } values &&
                        w.Receipt.Changes.All(c => values.TryGetValue(c.Target,out var value) && value.Equals(c.After)))
                        .Select(w => w.Receipt.OperationId).ToHashSet()
                    : SqlEstimateIdentityCommand.VerifyRootTextBatch(conn, tx, identityCells, identityReceipts, ct,
                        financialBasis is { } currentFinancial && ReferenceEquals(currentFinancial.Cursor,cursor) ? currentFinancial.Original : null,reverseMixedProof,companyIdentityPair) : null);
            // The mixed identity/financial lane must retain this actual
            // persisted catalog/row proof before the numeric collector changes
            // its own acknowledgement mask.
            var persistedFinancialText=identityBurstProof;
            SqlWriteReceipt? numberBeforeText=null;
            if(sameRowMixed.Number is {} number && sameRowMixed.Text is {} text && text.Command.Adapter is SqlEstimateIdentityCommand textCommand &&
                identityBurstProof?.Contains(text.Command.Intent.OperationId)==true)
            {
                var currentNumber=cells?.Numbers.GetValueOrDefault((number.Id,number.Field));
                bool native=!checkpoint.HistoryLost && identityCells is not null && displayedIdentity is not null && currentNumber is not null &&
                    (sameRowMixed.TextFirst?reverseMixedProof is not null:
                    textCommand.MatchesNumberThenText(number.Command,number.Completion.Result.ScopedResult!,sameRowMixed.Basis,
                        text.Command,text.Completion.Result.ScopedResult!,identityCells,currentNumber,literalSession));
                if(native && !sameRowMixed.TextFirst)numberBeforeText=number.ConfirmedReceipt;
                else if(!native)identityBurstProof=identityBurstProof.Where(op=>op!=text.Command.Intent.OperationId).ToHashSet();
            }
            SqlWriteReceipt? verifiedNoteBeforeText=null;
            if(noteBeforeText.Note is {} priorTextNote && noteBeforeText.Text is {} labelTail &&
                identityBurstProof?.Contains(labelTail.Command.Intent.OperationId)==true && !checkpoint.HistoryLost &&
                displayedIdentity is not null && identityCells is not null && cells is not null)
            {
                var currentNote=priorTextNote.Field=="note"?cells.Notes.GetValueOrDefault(priorTextNote.Id):
                    cells.AdditionalText.GetValueOrDefault((priorTextNote.Id,priorTextNote.Field));
                if(currentNote is not null && SqlEstimateIdentityCommand.MatchesNoteThenText(displayedIdentity,priorTextNote.Command,
                    priorTextNote.Completion.Result.ScopedResult!,noteBeforeText.Prior,labelTail.Command,labelTail.Completion.Result.ScopedResult!,
                    identityCells,currentNote,literalSession))verifiedNoteBeforeText=priorTextNote.ConfirmedReceipt;
            }
            // Addressed purchase receipts have disjoint local native postimages.
            // Do not require the entire graph that existed before a peer's different edit.
            if(companyGraphs.Length>0 && financialBasis is not null && !checkpoint.HistoryLost &&
                companyGraphs.All(w=>w.Item1.IsAddressedPurchase && w.Item1.MatchesAddressedPurchaseReceipt(financialBasis.Original,w.Receipt,literalSession)))
                identityBurstProof=companyGraphs.Select(w=>w.Receipt.OperationId).ToHashSet();
            if (companySparse?.IdentityReceipts is null && companyGraphs.Length > 0 && financialBasis is not null &&
                SqlFinancialGraphCommand.MatchesCompanyQuantities(companyGraphs,financialBasis.Original))
                identityBurstProof = companyGraphs.Select(w=>w.Receipt.OperationId).ToHashSet();
            if(sparse is {LinkedPriceSeries:not null} linkedRead)
            {
                // A zero-copy series may publish only the exact authoritative
                // sparse graph and all actual tickets. Anything else retains
                // the existing complete canonical graph proof.
                identityBurstProof=null;
                if(linkedSaleRead is {} exactSale && companySparse?.IdentityReceipts?.SetEquals(exactSale.Operations)==true &&
                    ReferenceEquals(financialBasis??historicalSparse,exactSale.Financial) &&
                    MatchesFinancialRootTerminalReceipts(linkedRead.Writes,companyGraphs))
                {
                    identityBurstProof=exactSale.Operations;
                    StartupTrace.Mark(historicalSparse is not null?"estimate_scoped_historical_sale_series_exact":"estimate_scoped_addressed_linked_sale_series_exact");
                }
                else if(displayedFinancial is {} linkedBasis && ReferenceEquals(linkedBasis.LinkedPriceSeries,linkedRead.LinkedPriceSeries) &&
                    requiredDisplayed is {} linkedFloor && ReferenceEquals(linkedBasis.Cursor,linkedFloor) &&
                    financialBasis is not null && ReferenceEquals(financialBasis.Cursor,cursor) && !checkpoint.HistoryLost &&
                    enabled.SetEquals(probeKinds!) && checkpoint.Window is {} linkedPage &&
                    companyGraphs.Length==linkedRead.Writes.Length && linkedRead.Writes.All(w=>w.Adapter is SqlFinancialGraphCommand) &&
                    SqlFinancialGraphCommand.MatchesLinkedPriceSeries(linkedBasis.Original,
                        linkedRead.Writes.Select(w=>((SqlFinancialGraphCommand)w.Adapter,w.Receipt)).ToArray(),
                        financialBasis.Original,literalSession,linkedFloor,linkedPage,cursor))
                {
                    identityBurstProof=linkedRead.Writes.Select(w=>w.Receipt.OperationId).ToHashSet();
                    StartupTrace.Mark("estimate_scoped_linked_price_series_exact");
                }
            }
            if(sparse is {FinancialRootOriginal:not null} financialRead)
            {
                // Supersede all older single-cell/quantity acknowledgements:
                // only the native proof covering the entire ordered FIFO can
                // acknowledge this new root lane at the same cursor.
                identityBurstProof=null;
                if(financialLabelRead is {} exactLabels && ReferenceEquals(companySparse,exactLabels.Sparse) && !checkpoint.HistoryLost &&
                    financialBasis is {} labelTerminal && ReferenceEquals(labelTerminal.Cursor,cursor) &&
                    ReferenceEquals(labelTerminal.Original.Graph,exactLabels.Native.ParentOriginal.Graph) &&
                    ReferenceEquals(identityCells,exactLabels.Native.Identity) && financialRead.Writes.Any(w=>w.Adapter is SqlEstimateIdentityCommand) &&
                    MatchesFinancialRootTerminalReceipts(financialRead.Writes,companyGraphs) && exactLabels.Native.Operations.SetEquals(financialRead.Writes.Select(w=>w.Receipt.OperationId)))
                {
                    identityBurstProof=exactLabels.Native.Operations;
                    StartupTrace.Mark("estimate_scoped_financial_root_label_exact");
                }
                else if(financialRootRead is {} exactRoot && !checkpoint.HistoryLost &&
                    financialBasis is {} terminalRoot && ReferenceEquals(terminalRoot.Cursor,cursor) &&
                    MatchesFinancialRootTerminalReceipts(financialRead.Writes,companyGraphs) &&
                    exactRoot.Operations.SetEquals(financialRead.Writes.Select(w=>w.Receipt.OperationId)) &&
                    terminalRoot.Original.Identity==exactRoot.Financial.Original.Identity &&
                    terminalRoot.Original.FixtureNonce==nonce &&
                    SqlLinkedFinancialGraph.Same(terminalRoot.Original.Graph,exactRoot.Financial.Original.Graph))
                {
                    identityBurstProof=exactRoot.Operations;
                    StartupTrace.Mark("estimate_scoped_financial_root_series_exact");
                }
            }
            if(sparse is {GroupSource:not null} groupAck && groupAck.Writes.Any(w=>w.Adapter is SqlFinancialGraphCommand))
            {
                if(financialGroupRead is {} mixedGroup && ReferenceEquals(companySparse,mixedGroup.Sparse) && ReferenceEquals(identityCells,mixedGroup.Native.Identity) &&
                    financialBasis is {} groupTerminal && ReferenceEquals(groupTerminal.Original.Graph,mixedGroup.Native.ParentOriginal.Graph) &&
                    ReferenceEquals(summaryGroupProof,mixedGroup.Proof) && MatchesFinancialRootTerminalReceipts(groupAck.Writes,companyGraphs) &&
                    mixedGroup.Native.Operations.SetEquals(groupAck.Writes.Select(w=>w.Receipt.OperationId))) identityBurstProof=mixedGroup.Native.Operations;
                else identityBurstProof=null;
            }
            if (financialBasis is not null && ReferenceEquals(financialBasis.Cursor,cursor) &&
                (OrdinarySalePublication<EstimateRow>.OpeningPublicationFor(document,cursor) ??
                    saleRead.Complete(tx,document,metadata,financialBasis.Original,cursor,ct)) is { } sales)
                financialBasis = financialBasis with { EstimateSales = sales };
            Guid? linkedSaleHistoryOperation=null;
            // A proved local inverse can be older than the displayed graph of
            // subsequent disjoint own writes. The complete native range/window
            // verifies its terminal projection on that exact displayed graph.
            if(linkedSaleHistory && pendingReadback is {} ownLinked && linkedSaleRead is {} verifiedLinked &&
                verifiedLinked.Operations.SetEquals([ownLinked.Receipt.OperationId]) &&
                (financialBasis??historicalSparse) is {} linkedTerminal && ReferenceEquals(linkedTerminal.Cursor,cursor) &&
                linkedTerminal.Original.Identity==verifiedLinked.Financial.Original.Identity &&
                linkedTerminal.Original.FixtureNonce==nonce &&
                SqlLinkedFinancialGraph.Same(linkedTerminal.Original.Graph,verifiedLinked.Financial.Original.Graph))
            {
                linkedSaleHistoryOperation=ownLinked.Receipt.OperationId;
                StartupTrace.Mark(historicalSparse is not null?"estimate_scoped_historical_sale_history_exact":
                    companySparse is null?"estimate_scoped_addressed_linked_sale_history_full_exact":"estimate_scoped_addressed_linked_sale_history_exact");
            }
            nativeReconcileTiming?.Dispose();
            using var nativeLinkedSeriesTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_linked_series") : null;
            financialBasis=WithLinkedLiteralPriceSeries(conn,tx,financialBasis,document,ct);
            financialBasis=WithLinkedQuantities(conn,tx,financialBasis,identityCells,document,ct,checkpoint);
            nativeLinkedSeriesTiming?.Dispose();
            using var nativeRootSeriesTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_root_series") : null;
            if(financialBasis is not null && financialBasis.Original.Identity==identityCells?.Owner &&
                SqlFinancialGraphCommand.MaterialsPlanOwner(financialBasis.Original.Identity))
            {
                // Initial/full native publication builds the optional common
                // root witness once. The own terminal sparse publication
                // advances exactly the previous candidate set, not another
                // full operand or graph SELECT.
                if(companySparse is not null)
                {
                    if(financialRootRead is {} exact && identityBurstProof?.SetEquals(exact.Operations)==true &&
                        displayedFinancial?.FinancialRoots is {} retained)
                        financialBasis=financialBasis with {FinancialRoots=exact.HistoryPage is not null?exact.Financial.FinancialRoots:
                            exact.Writes.Length==0 && exact.MixedNotes is {} noteOnly?retained.RetainAfterOwnNotes(financialBasis.Original,noteOnly):
                            retained.AdvanceOwn(financialBasis.Original,exact.Writes,exact.Operands,literalSession)};
                }
                else
                    financialBasis=financialBasis with {FinancialRoots=SqlFinancialGraphCommand.FinancialRootSeries.CaptureNative(conn,tx,financialBasis.Original,ct)};
            }
            nativeRootSeriesTiming?.Dispose();
            using var nativeHistoryTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_history_reconcile") : null;
            Guid? financialRootHistoryOperation=financialRootRead is {HistoryPage:not null,Writes:[var selectedHistory]} &&
                addressedCost is not null && companySparse is not null?selectedHistory.Receipt.OperationId:null;
            // Do not preserve an own history suffix merely because the full
            // graph happens to compare equal. The existing procurement row,
            // NULL fact and each root's full native operands are also mandatory.
            IReadOnlySet<Guid>? companyFirstSupplierProof=null;
            if(companyFirstSupplierPairLane)identityBurstProof=null;
            if(companySparse is null && financialBasis is {} fullRoot && !checkpoint.HistoryLost &&
                requiredDisplayed is {} fullFloor && enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                ReferenceEquals(fullRoot.Cursor,cursor))
            {
                if(companyFirstSupplierPairLane)
                {
                    if(sparse is {CompanyFirstMaterialPair:{} pair,FinancialRootOriginal:{} firstBasis,Writes:[var supplierWrite,var numberWrite]} pairRead &&
                        firstSupplierReceipts is [var first] && ReferenceEquals(first.Command,pair.Supplier.Prepared.Adapter) &&
                        ReferenceEquals(first.Command,supplierWrite.Adapter) && ReferenceEquals(first.Receipt,supplierWrite.Receipt) &&
                        ReferenceEquals(numberWrite.Adapter,pair.Command) && MatchesFinancialRootTerminalReceipts(pairRead.Writes,companyGraphs) &&
                        identityCells is {EstimateCells:true} nativeIdentity && nativeIdentity.Owner==fullRoot.Original.Identity && nativeIdentity.Nonce==nonce &&
                        probeKinds is not null && enabled.SetEquals(probeKinds) && enabled.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) &&
                        enabled.Contains(SqlProcurementFieldCommand.FixtureKind) && checkpoint.MinimumValidVersion<=fullFloor.Version)
                    {
                        var pairPage=checkpoint.Window ?? SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,fullFloor,token:ct);
                        if(ConfirmFinancialRootFullRead(conn,tx,nonce,fullRoot,fullFloor,pairPage,[(pair.Command,numberWrite.Receipt)],
                            literalSession,ct,firstBasis,verifiedWindow:[supplierWrite.Receipt,numberWrite.Receipt],
                            ownedCompanyFirstMaterial:pair,currentSupplierIdentity:nativeIdentity) is {} allPair &&
                            allPair.SetEquals([supplierWrite.Receipt.OperationId,numberWrite.Receipt.OperationId]))
                        {
                            identityBurstProof=allPair;
                            companyFirstSupplierProof=new HashSet<Guid>{supplierWrite.Receipt.OperationId};
                        }
                    }
                    StartupTrace.Mark(companyFirstSupplierProof is not null?"estimate_scoped_company_first_material_pair_full_exact":"estimate_scoped_company_first_material_pair_full_refused");
                }
                if(!companyFirstSupplierPairLane && identityBurstProof is null && sparse is {FinancialRootOriginal:{} firstRoot} fullRead &&
                    checkpoint.Window is {} fullWindow && enabled.SetEquals(probeKinds!) &&
                    MatchesFinancialRootTerminalReceipts(fullRead.Writes,companyGraphs))
                {
                    if(fullRead.Writes.All(w=>w.Adapter is SqlFinancialGraphCommand))
                        identityBurstProof=ConfirmFinancialRootFullRead(conn,tx,nonce,fullRoot,fullFloor,fullWindow,
                            fullRead.Writes.Select(w=>((SqlFinancialGraphCommand)w.Adapter,w.Receipt)).ToArray(),literalSession,ct,firstRoot,
                            independentShellReceipt:fullRead.IndependentShellReceipt);
                    else if(fullRead.FinancialIdentitySource is {} identitySource && ReferenceEquals(identitySource,displayedIdentity) &&
                        fullRead.FinancialNoteSeries is {} identitySeries && identityCells is {} currentIdentity &&
                        displayedFinancial is {} textOwner && textOwner.Original.Identity==firstRoot.Identity &&
                        textOwner.Original.FixtureNonce==firstRoot.FixtureNonce && SqlLinkedFinancialGraph.Same(textOwner.Original.Graph,firstRoot.Graph) &&
                        fullRoot.FinancialRoots?.Operands is {} nativeRoots && persistedFinancialText is {} persistedText)
                        identityBurstProof=SqlFinancialGraphCommand.ReadFinancialRootIdentitySeries(conn,tx,firstRoot,identitySeries,
                            identitySource,currentIdentity,fullRoot.Original,fullRead.Writes,nativeRoots,persistedText,
                            literalSession,fullFloor,fullWindow,cursor,ct,fullRead.FinancialNoteOriginals,
                            fullRead.FinancialNoteOriginals?.Where(n=>cells is not null && (n.Value.Field=="note"?cells.Notes.ContainsKey(n.Key):
                                cells.AdditionalText.ContainsKey((n.Key,n.Value.Field)))).ToDictionary(n=>n.Key,n=>n.Value.Field=="note"?
                                    cells!.Notes[n.Key]:cells!.AdditionalText[(n.Key,n.Value.Field)]));
                    else if(fullRead.FinancialNoteSeries is {} noteSeries && fullRead.FinancialNoteOriginals is {} originalNotes &&
                        displayedFinancial is {} held && held.Original.Identity==firstRoot.Identity && held.Original.FixtureNonce==firstRoot.FixtureNonce &&
                        SqlLinkedFinancialGraph.Same(held.Original.Graph,firstRoot.Graph) && cells is not null &&
                        SqlFinancialGraphCommand.CaptureFinancialRootNotes(firstRoot,noteSeries,fullRead.Writes,originalNotes,literalSession,out var numbers,allowMixedEstimateColor:true) is {} noteWrites &&
                        (!noteWrites.Values.Any(w=>w.Command.IsSingleMaterialNote || w.Command.IsDirectEstimateColor) ||
                            fullRoot.FinancialRoots is {} noteRoots &&
                            SqlFinancialGraphCommand.MatchesFinancialRootNoteOperands(firstRoot,noteSeries,noteWrites.Keys,
                                SqlFinancialGraphCommand.SelectFinancialRootOperands(noteRoots.Operands,noteWrites.Keys))) &&
                        SqlFinancialGraphCommand.MatchesFinancialRootNotes(firstRoot,noteSeries,noteWrites,noteWrites.Keys.Where(id=>
                            originalNotes[id].Field=="note"?cells.Notes.ContainsKey(id):cells.AdditionalText.ContainsKey((id,originalNotes[id].Field)))
                            .ToDictionary(id=>id,id=>originalNotes[id].Field=="note"?cells.Notes[id]:cells.AdditionalText[(id,originalNotes[id].Field)])))
                        identityBurstProof=ConfirmFinancialRootFullRead(conn,tx,nonce,fullRoot,fullFloor,fullWindow,numbers,literalSession,ct,firstRoot,
                            fullRead.Writes.Select(w=>w.Receipt).ToArray(),noteWrites.Keys.ToHashSet(),
                            noteWrites.Values.Any(w=>w.Command.IsSingleMaterialNote)?
                                noteWrites.Values.Where(w=>w.Command.IsSingleMaterialNote).Select(w=>w.Receipt).ToArray():null,
                            colorReceipts:noteWrites.Values.Any(w=>w.Command.IsDirectEstimateColor)?
                                noteWrites.Values.Where(w=>w.Command.IsDirectEstimateColor).Select(w=>w.Receipt).ToArray():null);
                    if(identityBurstProof is not null)StartupTrace.Mark("estimate_scoped_financial_root_series_full_exact");
                }
                // A failed sparse projection must not discard an otherwise
                // exact mixed own receipt. Reuse the same native verifier
                // with the rows already loaded by this full Snapshot.
                if(identityBurstProof is null && summaryGroupProof is null && cells is not null &&
                    sparse is {GroupSource:{} offer} groupFull && groupFull.Writes.Any(w=>w.Adapter is SqlFinancialGraphCommand) &&
                    displayedFinancial is {} mixedFullOpening && ReferenceEquals(mixedFullOpening.Cursor,fullFloor) &&
                    mixedFullOpening.FinancialRoots is {} parentRoots && offer.Basis.FinancialRoots is {} writerRoots &&
                    identityCells is {} mixedFullIdentity && mixedFullIdentity.Owner==offer.Identity.Owner &&
                    fullRoot.Original.Identity==offer.Identity.Owner && ReferenceEquals(displayedIdentity,offer.Identity) &&
                    fullRoot.FinancialRoots is {} currentRoots && checkpoint.Window is {} groupWindow &&
                    probeKinds is not null && enabled.SetEquals(probeKinds) &&
                    MatchesFinancialRootTerminalReceipts(groupFull.Writes,companyGraphs))
                {
                    var ids=groupFull.Writes.SelectMany(w=>w.Receipt.Changes).Select(c=>c.Target.Id)
                        .Distinct().Take(SqlWriteQueueMode.MaxPendingCommands+1).ToArray();
                    if(ids.Length is >=1 and <=SqlWriteQueueMode.MaxPendingCommands &&
                        ids.All(id=>mixedFullIdentity.Rows.ContainsKey(id)&&currentRoots.Operands.ContainsKey(id)) &&
                        SqlFinancialGraphCommand.ReadOwnFinancialMaterialGroups(conn,tx,offer.Basis.Original,writerRoots,offer.Identity,
                            groupFull.Writes,ids.ToDictionary(id=>id,id=>mixedFullIdentity.Rows[id]),
                            ids.ToDictionary(id=>id,id=>currentRoots.Operands[id]),literalSession,fullFloor,groupWindow,cursor,ct,
                            parentOriginal:mixedFullOpening.Original,parentSeries:parentRoots,allowNumbers:true) is {} exactGroup &&
                        exactGroup.Operations.SetEquals(groupFull.Writes.Select(w=>w.Receipt.OperationId)) &&
                        SqlLinkedFinancialGraph.Same(exactGroup.ParentOriginal.Graph,fullRoot.Original.Graph) &&
                        ids.All(id=>Equals(exactGroup.Identity.Rows[id],mixedFullIdentity.Rows[id])))
                    {
                        summaryGroupProof=new(cursor,mixedFullIdentity.Owner,literalSession,nonce,groupFull.Writes,cells.Numbers);
                        identityBurstProof=exactGroup.Operations;
                        StartupTrace.Mark("estimate_scoped_material_group_mixed_full_exact");
                    }
                }
                if(identityBurstProof is null && (sparse is null || checkpoint.Window is null) &&
                    fullWork is not null && displayedFinancial is {} parentWork &&
                    ReferenceEquals(parentWork.Cursor,fullFloor) && checkpoint.MinimumValidVersion<=fullFloor.Version &&
                    probeKinds is not null && enabled.SetEquals(probeKinds) &&
                    MatchesFinancialRootTerminalReceipts(fullWork,companyGraphs))
                {
                    // A full refresh can lack a probe window. Read it in this
                    // same Snapshot, without replaying any edits or borrowing
                    // a newer Summary cursor as the start of the series.
                    var page=checkpoint.Window ?? SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,fullFloor,token:ct);
                    var writes=fullWork.Select(w=>((SqlFinancialGraphCommand)w.Adapter,w.Receipt)).ToArray();
                    if(SqlFinancialGraphCommand.MatchesFullWorkSeries(parentWork.Original,writes,fullRoot.Original,
                        literalSession,fullFloor,checkpoint,page))
                        identityBurstProof=ConfirmFinancialRootFullRead(conn,tx,nonce,fullRoot,fullFloor,page,
                            writes,literalSession,ct,writes[0].Item1.Original);
                    StartupTrace.Mark(identityBurstProof is null ? "summary_work_full_recheck_refused" : "summary_work_full_recheck_exact");
                }
                if(pendingReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} rootHistory} ownRoot &&
                    companyGraphs.Length==0)
                {
                    // History may not have required a sparse probe. Read its
                    // bounded complete window in this SAME full Snapshot.
                    var historyWindow=checkpoint.Window ?? SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,fullFloor,token:ct);
                    // The actual parent floor can trail a separately refreshed
                    // Summary. A historical inverse never borrows its old
                    // command graph as today's authoritative readback source.
                    var historyBasis=rootHistory.OwnFinancialWorkHistoryValue(ownRoot.Receipt,literalSession) is not null &&
                        displayedFinancial is {} retainedParent && ReferenceEquals(retainedParent.Cursor,fullFloor)
                        ? retainedParent.Original : null;
                    if(ConfirmFinancialRootFullRead(conn,tx,nonce,fullRoot,fullFloor,historyWindow,
                        [(rootHistory,ownRoot.Receipt)],literalSession,ct,retainedWorkHistoryBasis:historyBasis) is {} operations && operations.Contains(ownRoot.Receipt.OperationId))
                    {
                        financialRootHistoryOperation=ownRoot.Receipt.OperationId;
                        StartupTrace.Mark("estimate_scoped_financial_root_history_full_exact");
                    }
                }
            }
            nativeHistoryTiming?.Dispose();
            using var nativeHistoricalTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_historical_basis") : null;
            ScopedFinancialBasis? historicalSale=WithLinkedLiteralPriceSeries(conn,tx,historicalSparse,document,ct);
            if(!passiveRestOpening && historicalSale is null && financialBasis is null && document is {Locked:false} && !cursor.IsPartial &&
                enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind))
                try
                {
                    if(SqlFinancialGraphCommand.HistoricalKpSale.Capture(conn,tx,_contractId,nonce,cursor.ProtocolEpoch,ct) is {} historical)
                    {
                        historicalSale=new(cursor,historical); // retain the established single editor if the optional series cannot be captured
                        historicalSale=historicalSale with {LinkedPriceSeries=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(historical,document,ct)};
                        if(historicalWrites is not null && requiredDisplayed is {} historicalFloor && !checkpoint.HistoryLost &&
                            probeKinds is not null && enabled.SetEquals(probeKinds) && displayedHistory is not null &&
                            SqlFinancialGraphCommand.MatchesLinkedPriceSeries(displayedHistory.Original,historicalWrites,historical,literalSession,
                                historicalFloor,checkpoint.Window ?? SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,historicalFloor,token:ct),cursor))
                            identityBurstProof=historicalWrites.Select(w=>w.Item2.OperationId).ToHashSet();
                    }
                }
                catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or ArgumentException or OverflowException)
                { /* optional single-cell capability only; never withhold the read-only estimate */ }
            nativeHistoricalTiming?.Dispose();
            // One optional exact monetary certificate on this same owned
            // Snapshot worker and the exact DTO/cells that will be published.
            // A refused/cancelled or differently published owner cannot use it.
            if(enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind))
                CaptureOrdinaryOpeningRootMoney(document,metadata,cursor,cells,identityCells,nonce,ct);
            using var nativeAreaTiming=traceFirstNative ? StartupTrace.MeasureElapsed("estimate_open_native_result_area") : null;
            if(traceRequiredNative)StartupTrace.Mark("p0_native_result_build");
            // Full authoritative palette proof, including unchanged selected members.
            // A partial failure or unrelated peer write still gets a full native
            // readback of every confirmed operation (no sparse image is reused).
            SqlWriteReceipt? verifiedPalette=null;
            (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[]? verifiedPaletteFifo=null;
            if(paletteWrite is {} ownPalette && ownPalette.Command.Nonce==nonce && ownPalette.Command.Intent.ProtocolEpoch==cursor.ProtocolEpoch &&
                ownPalette.Command.Intent.ClientSessionId==literalSession && cells is not null && !cursor.IsPartial &&
                !document.Locked && !document.MoneyFromStages && enabled.Contains(ownPalette.Command.Kind) &&
                ownPalette.Command.MatchesEstimatePaletteReadback(ownPalette.Receipt,cells.AdditionalText))
            {
                verifiedPalette=ownPalette.Receipt;
                if(paletteFifo is {Length:>0} paletteSeries && ReferenceEquals(paletteSeries[0].Receipt,verifiedPalette) &&
                    requiredDisplayed is {} paletteFloor && !checkpoint.HistoryLost && probeKinds is not null && enabled.SetEquals(probeKinds) &&
                    paletteSeries.Skip(1).All(w=>w.Adapter is SqlEstimateIdentityCommand
                        ? identityBurstProof?.Contains(w.Receipt.OperationId)==true : cells.MatchesReceipt(w.Adapter,w.Receipt)))
                {
                    var palettePage=checkpoint.Window is {} paletteWindow && paletteWindow.HasValidContinuationFrom(paletteFloor)
                        ? paletteWindow : SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,paletteFloor,token:ct);
                    var paletteLabels=paletteSeries.Where(w=>w.Adapter is SqlEstimateIdentityCommand).Select(w=>w.Receipt).ToArray();
                    if(palettePage.Cursor.IsSameCompletedCheckpoint(cursor) && palettePage.ProvesCellWrites(paletteFloor,
                        paletteSeries.Select(w=>w.Receipt).ToArray(),exactFifo:true,ownedIdentityTextReceipts:paletteLabels.Length==0?null:paletteLabels,
                        ownedEstimatePalette:(ownPalette.Command,ownPalette.Receipt)))verifiedPaletteFifo=paletteSeries;
                }
            }
            var linkedWorkWarmSeed=PrepareLinkedSummaryWorkWarmSeed(linkedWorkWarmOpening,conn,tx,checkpoint,financialBasis,document,ct);
            if(linkedWorkWarmOpening is not null && linkedWorkWarmSeed is null)StartupTrace.Mark("linked_summary_work_warm_native_seed_refused");
            var reverseNoteQtyNative=ConfirmReverseNoteQtyNative(reverseNoteQtyOpening,conn,tx,checkpoint,financialBasis,identityCells,document,cells,ct);
            var reverseLabelQtyNative=ConfirmReverseLabelQtyNative(reverseLabelQtyOpening,conn,tx,checkpoint,financialBasis,identityCells,document,cells,ct);
            var result = new EstimateLoad(document, "s1:" + cursor.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                null, null, metadata, stageParent, null, cursor, discount, articles, mode, structural, cells, structureIdentity,
                trashNavigation, trashNavigationError, stageBurstReadback, articlesAdmitted, enabled, checkpoint.HistoryLost,
                PositionInsertOriginals: positionInserts,FirstSectionOriginal: firstSectionOriginal,CreatedPosition: createdPosition,ContractHeaderReadbackOperation: headerReadback, MaterialFactMarkupReadbackOperation: materialMarkupReadback,
                SystemCreateOriginal: systemCreateOriginal, CreatedSystem: createdSystem, SectionDeleteOriginal:sectionDeleteOriginal,
                MaterialNoteReadbackOperation: materialNoteReadback, SummarySupplierWorkCostReadbackOperation: supplierWorkCostReadback,
                Financial: financialBasis, HistoricalKpSale:historicalSale, VerifiedNumberBeforeText:numberBeforeText, VerifiedNoteBeforeText:verifiedNoteBeforeText,
                IdentityCells: identityCells, RateTransferReadbackOperation: rateTransferReadback,
                SystemCopyReadbackOperation: systemCopyReadback, IdentityBurstProof: identityBurstProof,
                FirstSupplierBurstProof: companyFirstSupplierPairLane ? companyFirstSupplierProof : firstSupplierReceipts.Length == 0 || !enabled.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) || !enabled.Contains(SqlProcurementFieldCommand.FixtureKind) ? null :
                    isolatedFirstSupplier is {} singleSupplier ?
                        // ReadReceiptValues already verified the same native generated
                        // payload and current procurement on this Snapshot. Do not query it twice.
                        firstSupplierReceipts is [var isolatedSupplierWrite] && ReferenceEquals(isolatedSupplierWrite.Command,singleSupplier.Command.Adapter) &&
                        isolatedSupplierWrite.Command.FixtureNonce==nonce && isolatedSupplierWrite.Command.Intent.ProtocolEpoch==cursor.ProtocolEpoch &&
                        isolatedSupplierWrite.Command.Intent.ClientSessionId==supplierSession && ReferenceEquals(isolatedSupplierWrite.Receipt,singleSupplier.Receipt) &&
                        supplierCreationNative is {Delete:false,Created.Count:1,Existing.Count:0} isolatedCreation &&
                        isolatedCreation.Created[0].Absence.ContractId==_contractId && ReferenceEquals(isolatedCreation.VerifiedReceipt,isolatedSupplierWrite.Receipt) && structural is not null &&
                        isolatedSupplierWrite.Receipt.Changes.All(d=>structural.TryGetValue(d.Target,out var isolatedValue) && isolatedValue.Equals(d.After))
                            ? new HashSet<Guid>{isolatedSupplierWrite.Receipt.OperationId}:null :
                        SqlMaterialSupplierCreateCommand.VerifyKnownFirstSummaryReceipts(conn, tx, _contractId, nonce,
                            cursor.ProtocolEpoch, supplierSession, firstSupplierReceipts, ct),
                // The mode original still authorizes only its original writer. Keep the
                // exact plain-article postimage attached solely to this operation's readback.
                DirectArticleInverseOperation: directArticleInverseOperation, VerifiedMixedRootRead: mixedFinancial, MixedRootSource: mixedFinancial is null ? null : sparse!.MixedTotals,
                ParentExpenseReadback: expenseReadback, VerifiedHeaderSeries: verifiedHeader, InvoiceTailReadback: invoiceOperation, MaterialNoteBurstProof: materialNotes,
                VerifiedBulkGroup: bulkReceipt.Adapter is SqlPurchasePriceKeyCommand bulkGroup && cells is not null &&
                    bulkGroup.MatchesPreparedBulkReadback(identityCells,bulkReceipt.Receipt,cells.Numbers) ? bulkReceipt.Receipt : null,
                // The exact sparse owned-only window cannot change the confirmed membership.
                // A full fallback must resolve the key against every visible and hidden root.
                EstimatePurchasePairProof: purchasePair is not null && (sparseCells is not null || purchasePair.Matches(document) &&
                        (purchasePair.Projection?.Prepared?.MatchesOwner(identityCells,purchasePair.Key) ?? true)) &&
                    (purchasePair.Projection is null || purchasePair.Projection.Matches(cells) && purchasePair.Projection.MatchesDisplay(document))
                    ? purchasePair.Operation : null,
                SummaryGroupProof:summaryGroupProof,SummaryIndependentWorkReadbackOperation:independentWorkReceipt?.OperationId,
                VerifiedPaletteReceipt:verifiedPalette,VerifiedPaletteFifo:verifiedPaletteFifo,
                LinkedSummaryWorkWarmSeed:linkedWorkWarmSeed,
                ReverseNoteQtyNative:reverseNoteQtyNative,ReverseLabelQtyNative:reverseLabelQtyNative,
                AddressedCostReadback: addressedCost, FinancialRootHistoryOperation: financialRootHistoryOperation,
                LinkedSaleHistoryOperation: linkedSaleHistoryOperation,
                Area: ReadScopedAreaProjection(conn, tx, nonce, document, cursor, enabled,
                    ordinaryKp: metadata is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false },
                    pendingReadback, areaUndo, areaRedo, areaExpand, literalSession, ct));
            if(traceRequiredNative)StartupTrace.Mark("p0_native_result_ready");
            return result;
        }, token);
    }

    private bool ScopedEstimateReady(EstimateDocument estimate) => ScopedEstimateReadyForDeferred(estimate,null);

    private bool ScopedEstimateReadyForDeferred(EstimateDocument estimate,SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation? deferredOwner,DeferredLinkedQuantityReservation? deferredQuantityOwner=null,LinkedSummaryWorkDispatch? linkedWorkDispatch=null,DeferredLinkedLabelHandoff? linkedLabelDispatch=null,DeferredLinkedNoteTransfer? returnedNoteDispatch=null) =>
        _scopedReadNonce is not null && _scopedCursor is { IsPartial: false } &&
        ReferenceEquals(estimate, _estimate) && !_detached && _deferredFinancialReadback is null && !DeferredLinkedNotePending &&
        (_returnedTerminalNoteHandoff is null?returnedNoteDispatch is null:
            deferredOwner is null&&deferredQuantityOwner is null&&linkedWorkDispatch is null&&linkedLabelDispatch is null&&OwnsReturnedTerminalNoteDispatch(returnedNoteDispatch)) &&
        (!ReverseNoteQtyPending || deferredOwner is null && linkedWorkDispatch is null && OwnsReverseNoteQtyDispatch(deferredQuantityOwner)) &&
        (!ReverseLabelQtyPending || deferredOwner is null && linkedWorkDispatch is null && OwnsReverseLabelQtyDispatch(deferredQuantityOwner)) &&
        (!DeferredLinkedLabelPending || deferredOwner is null && deferredQuantityOwner is null && linkedWorkDispatch is null && OwnsDeferredLinkedLabelDispatch(linkedLabelDispatch)) &&
        (linkedWorkDispatch is null ? !LinkedSummaryWorkPending : deferredOwner is null && deferredQuantityOwner is null && OwnsLinkedSummaryWorkDispatch(linkedWorkDispatch)) &&
        (_deferredFinancialDrain is null || OwnsDeferredFinancialDrain(deferredOwner) || OwnsDeferredQuantityDrain(deferredQuantityOwner)) &&
        IsLoaded && IsVisible && IsEnabled && !_serverConflict && !ScopedQueueBlocked &&
        _saveError is null && !_saveAwaitingReadback &&
        _publishedEstimateRevision == _serverRevision &&
        Volatile.Read(ref _pendingWrites) == 0 && ScopedQueuePending == 0 &&
        _reloadCancellation is null && !_refreshing;

    private bool ScopedDiscountReady(EstimateDocument estimate) =>
        ScopedEstimateReady(estimate) && CanTransferDocument && !estimate.Locked && estimate.SupportsFinalDiscount &&
        _scopedFeedKinds?.Contains(SqlContractDiscountCommand.FixtureKind) == true &&
        _scopedDiscountOriginal is { } original && original.ContractId == _contractId && original.ObjectId == _objectId &&
        original.Epoch == _scopedCursor?.ProtocolEpoch && original.Rate == (double)estimate.Totals.DiscountPercent &&
        (original.Standalone is not null) == _isKp && (original.Standalone is not { } standalone ||
            !estimate.MoneyFromStages && standalone.Totals == estimate.Totals);

    private bool ScopedPriceDiscountReady(EstimateDocument estimate) =>
        ScopedEstimateReady(estimate) && CanTransferDocument && !estimate.Locked && !_doc.IsStage &&
        _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) == true &&
        _scopedEstimateFinancial is { } basis && FinancialBasisCurrent(basis, _scopedCursor) &&
        basis.Original.EstimateCells && basis.Original.FixtureNonce == _scopedReadNonce &&
        basis.Original.Identity.ObjectId == _objectId && SqlFinancialGraphCommand.SupportsEstimatePriceDiscount(basis.Original);

    private bool ScopedArticleAvailable(SqlTotalsArticleOriginal? original, SqlTotalsArticle article)
    {
        if (original is null || original.ContractId != _contractId ||
            original.ProtocolEpoch != _scopedCursor?.ProtocolEpoch) return false;
        if (original.CanUseStageMoneyArticle(article) &&
            _scopedFeedKinds?.Contains(SqlStageTargetCommand.FixtureKind) == true) return true;
        if (original.CanUseParentMoneyArticle(article) &&
            _scopedFeedKinds?.Contains(SqlStageTargetCommand.FixtureKind) == true &&
            _scopedFeedKinds?.Contains(SqlTotalsArticleCommand.FixtureKind) == true) return true;
        try { original.RequireEditable([article]); return true; }
        catch (SqlWriteDependencyException) { return false; }
    }

    private async Task ApplyScopedArticleAsync(SqlTotalsArticleOriginal? original,
        string field, decimal? value, string caption, string input, Func<bool>? ownerBeforeAdmission = null,
        Action<PendingCellOutcome>? cellOutcome = null, Action? displayAccepted = null)
    {
        var outcomePublished = false;
        Action<PendingCellOutcome>? outcomeCallback = cellOutcome is null ? null : outcome =>
        {
            outcomePublished = true;
            NotifyPendingCellOutcome(cellOutcome, outcome);
        };
        try
        {
            if (_estimate is not { } estimate || !ScopedEstimateReady(estimate) ||
                !SqlTotalsArticlePolicy.TryFind(field, out var article) || !ScopedArticleAvailable(original, article))
                throw new InvalidOperationException("Статья недоступна: обновите документ S-01.");
            if (original!.CanUseStageMoneyArticle(article) || original.CanUseParentMoneyArticle(article))
            {
                var nonce = _scopedReadNonce!;
                var cursor = _scopedCursor;
                var contract = _contractId;
                var mode = _visibleEstimateMode;
                var connection = _sqlConnectionString;
                bool Current() => ScopedEstimateReady(estimate) && _contractId == contract &&
                    _sqlConnectionString == connection && _scopedReadNonce == nonce &&
                    ReferenceEquals(cursor, _scopedCursor) && _visibleEstimateMode == mode &&
                    ReferenceEquals(original, mode == "totals" ? _scopedTotalsGridOriginal : _scopedArticleOriginal);
                if (!Current()) throw new SqlWriteDependencyException("Исходный снимок этапа изменился.");
                // Only acquire the full group when the user actually edits a
                // derived amount. Compare native displayed inputs, not a
                // global feed version; the parent proof is transaction-local.
                var session = _scopedSession;
                Func<SqlStageTargetCommand> buildGroup;
                if (original.CanUseParentMoneyArticle(article))
                {
                    var parent = await SqlStageTargetCommand.CaptureOwnedParentMoneyAsync(connection, nonce, contract, article);
                    if (!Current()) throw new SqlWriteDependencyException("Исходный снимок полного КП изменился.");
                    buildGroup = () => SqlStageTargetCommand.CreateParentArticleOwnedSchema32(nonce, parent, original,
                        article, value, Guid.NewGuid(), session);
                }
                else
                {
                    var stage = await SqlStageTargetCommand.CaptureOwnedArticleMoneyAsync(connection, nonce,
                        original.LegalOwner!.StageOf!.Value, contract);
                    if (!Current()) throw new SqlWriteDependencyException("Исходный снимок этапа изменился.");
                    buildGroup = () => SqlStageTargetCommand.CreateDirectArticleOwnedSchema32(nonce, stage, original,
                        article, value, Guid.NewGuid(), session);
                }
                SqlWritePreparedCommand PrepareGroup()
                {
                    var grouped = buildGroup();
                    return SqlWriteExecutor.Prepare(grouped.Intent, grouped);
                }

                SqlWritePreparedCommand prepared;
                if (mode == "totals")
                {
                    // SQL capture already completed on its read worker. Construct
                    // the plan and all its scopes from immutable inputs off WPF.
                    prepared = await Task.Run(() =>
                    {
                        using var timing = StartupTrace.Measure("embedded_totals_group_article_plan_worker");
                        return PrepareGroup();
                    });
                    if (!Current() || ownerBeforeAdmission?.Invoke() == false)
                        throw new SqlWriteDependencyException("Исходный снимок статьи изменился.");
                }
                else prepared = PrepareGroup();
                await SubmitScopedEstimateAsync(prepared, caption, field, input,
                    ownerBeforeAdmission: ownerBeforeAdmission, cellOutcome: outcomeCallback);
                return;
            }
            var command = SqlTotalsArticleCommand.CreateOwnedSchema32(_scopedReadNonce!, original,
                Guid.NewGuid(), _scopedSession, new Dictionary<SqlTotalsArticle, decimal?> { [article] = value });
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command), caption, field, input,
                ownerBeforeAdmission: ownerBeforeAdmission, cellOutcome: outcomeCallback, displayAccepted: displayAccepted);
        }
        catch (Exception ex)
        {
            if (!outcomePublished) NotifyPendingCellOutcome(cellOutcome, PendingCellOutcome.Rejected);
            _cellRecovery.RecordFailure(_cellRecovery.BeginContract(_contractId, field, input, caption), false, ex.Message);
            SetStatus(caption + ": " + ex.Message, true);
            ScheduleCellRecoveryReport();
        }
    }

    private async Task ApplyScopedModeAsync(EstimateDocument estimate, string mode)
    {
        Func<bool>? retained=null;
        var displayedVisit=_scopedEstimateVisit;
        try
        {
            if (!ScopedEstimateReady(estimate) || _scopedModeOriginal is not { } original ||
                original.ProtocolEpoch != _scopedCursor?.ProtocolEpoch || original.ContractId != _contractId)
                throw new InvalidOperationException("Режим недоступен: обновите документ S-01.");
            var document = _estimate;
            var cursor = _scopedCursor;
            var nonce = _scopedReadNonce;
            var session = _scopedSession;
            var visit = _scopedEstimateVisit;
            bool Current() => !_detached && IsLoaded && IsVisible && IsEnabled &&
                TotalsFooterPanel.IsVisible && _visibleEstimateMode == "estimate" &&
                !_serverConflict && !_saveAwaitingReadback && _saveError is null && !_refreshing &&
                visit == _scopedEstimateVisit && ReferenceEquals(document, _estimate) &&
                ReferenceEquals(estimate, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
                nonce == _scopedReadNonce && session == _scopedSession &&
                ReferenceEquals(original, _scopedModeOriginal) && cursor is { IsPartial: false } &&
                _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
                _scopedFeedKinds?.Contains(SqlSmrModeCommand.FixtureKind) == true &&
                original.ContractId == _contractId && _publishedEstimateRevision == _serverRevision &&
                !estimate.Locked && !estimate.MoneyFromStages && SmrModeCombo.IsEnabled &&
                SmrModeCombo.SelectedItem is ComboBoxItem { Tag: string selected } && selected == mode;
            var command = SqlSmrModeCommand.CreateOwnedSchema32(_scopedReadNonce!, original,
                Guid.NewGuid(), _scopedSession, mode);
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            var view=CaptureSafeSmrModeDisplay(estimate,prepared);
            retained=view?.Retain;
            await SubmitScopedEstimateAsync(prepared, "Режим СМР", "smr_mode", mode,
                ownerBeforeAdmission: Current,cellOutcome:view?.Complete,displayAccepted:view?.Begin);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        finally { if (retained?.Invoke()!=true && displayedVisit==_scopedEstimateVisit && ReferenceEquals(estimate,_estimate) && !_detached) SetSmrControls(estimate); }
    }

    private bool ScopedHistoryReady(bool undo, bool areaMenuNavigation = false)
    {
        if (_blankBurst is { StartsWithSection:true }) return false;
        if (HasHistoryInput) return false;
        if (_estimate is not { } estimate || !ScopedEstimateReady(estimate) ||
            _scopedCursor is not { IsPartial: false } cursor ||
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor) != true) return false;
        var steps = undo ? _scopedUndo : _scopedRedo;
        if (steps.Count == 0) return false;
        // A stage inverse can change the whole allocation or parent money.
        // Do not start it while any local editor owns unsubmitted input or
        // while a stage readback/command still owns the displayed snapshot.
        if (IsVisibleSummaryPriceHistory(steps[^1].Command) && !SummaryPriceHistoryPublished) return false;
        if (IsVisibleMaterialsSingleNoteHistory(steps[^1].Command) && !MaterialsSingleNoteHistoryPublished(steps[^1])) return false;
        if (IsVisibleMaterialsSaleHistory(steps[^1].Command) && !MaterialsSaleHistoryPublished(steps[^1])) return false;
        if (IsVisibleTotalsTransportHistory(steps[^1].Command) && !TotalsTransportHistoryPublished(steps[^1])) return false;
        if (IsVisibleHeaderTotalsHistory(steps[^1].Command) && !HeaderTotalsHistoryPublished(steps[^1])) return false;
        if (IsVisibleSmrModeHistory(steps[^1].Command) && !SmrModeHistoryPublished(steps[^1])) return false;
        var adapter = steps[^1].Command.Adapter;
        if (adapter is SqlEstimateIdentityCommand { IsPositionRemoval: true } && _scopedPositionRemovalPreparing)
            return false;
        if (adapter is SqlStageDeleteCommand { IsEmptyRest: true } &&
            (!undo || _scopedFeedKinds?.Contains(SqlStageRestoreCommand.FixtureKind) != true ||
             Window.GetWindow(this) is not MainWindow stageShell || !stageShell.IsCurrentEstimatePage(_contractId, _objectId, this)))
            return false;
        if(IsLinkedCompanyEstimateTextHistory(steps[^1].Command) && !LinkedCompanyEstimateTextHistoryCurrent(steps[^1]))return false;
        if (adapter is SqlPurchasePriceKeyCommand { IsPreparedBulkEstimate: true } bulk &&
            (!OrdinaryEstimateMoneyOwner || _inlineStagesOn || _visibleEstimateMode != "estimate" || !EstimateTablePanel.IsVisible ||
             bulk.Field == SqlPositionNumericField.WorkPrice && estimate.SmrMode != "pos")) return false;
        if (adapter is SqlSystemCopyCommand { OtherContract: not null } other && !ScopedCopyHistoryTargetCurrent(other)) return false;
        if (adapter is SqlAreaBySystemCommand && !OwnAreaHistoryStepCurrent(undo, steps[^1], areaMenuNavigation)) return false;
        if (adapter is SqlServerRateTransfer.OwnedCommand rates && !ScopedRateTransferHistorySurfaceCurrent(rates)) return false;
        if (adapter is SqlContractDiscountCommand discount &&
            (!ScopedDiscountReady(estimate) || _scopedDiscountOriginal is not { } basis ||
                !discount.CanReverseStandalone(_scopedSession, steps[^1].Result, basis))) return false;
        if (adapter is SqlPurchasePriceKeyCommand { RequiresOwnedClipboardPriceJournalProof: true } &&
            !ClipboardPriceHistoryPublished(steps[^1])) return false;
        if (_materialsSupplierPublication is not null &&
            adapter is SqlProcurementFieldCommand { MaterialSupplierTransition: not null }) return false;
        if (_scopedFeedKinds?.Contains(adapter.Kind) != true) return false;
        if (adapter is SqlSchema32NoteCommand color && (color.IsEstimateColorSelection || color.IsDirectEstimateColor) &&
            !ScopedInlineNoteReady) return false;
        if (IsScopedStageCommand(adapter) &&
            (!CanTransferDocument || _inlineStageCommandBusy || _stageEditSession is not null))
            return false;
        if (estimate.Locked && (steps[^1].Command.Adapter switch
        {
            SqlPurchasePriceKeyCommand number => number.IsPreparedBulkEstimate || SqlPositionNumericPolicy.RequiresUnsigned(number.Field),
            SqlFinancialGraphCommand financial => financial.Intent.Changes.Any(change => change.Target.Entity != SqlWriteEntity.Position ||
                change.Target.Field is not ("purchase_price" or "formulas")),
            // Internal material formatting is editable even in signed KP.
            // Customer notes and the other text fields remain prohibited.
            SqlSchema32NoteCommand => steps[^1].Command.Intent.Changes.Any(change =>
                change.Target.Entity != SqlWriteEntity.Position ||
                change.Target.Field is not ("cost_note" or "cost_color")) ||
                steps[^1].Command.Intent.Expectations.Any(e => e.Target.Field == "locked" && e.Expected.Value is false),
            SqlTotalsArticleCommand => steps[^1].Command.Intent.Changes.Any(change =>
                change.Target.Field != "transport_note" &&
                (!SqlTotalsArticlePolicy.TryFind(change.Target.Field, out var article) ||
                    SqlTotalsArticlePolicy.IsClient(article) &&
                    !(article == SqlTotalsArticle.TransportAmount && change.Expected.Equals(change.Desired) &&
                      steps[^1].Command.Intent.Expectations.Any(e => e.Target.Field == "locked" && e.Expected.Value is true)))),
            _ => true
        })) return false;
        // Availability, keyboard execution and the asynchronous root history
        // recheck must all use the same local owner and snapshot generation.
        var source = steps[^1].Command.Intent;
        return source.ClientSessionId == _scopedSession && source.ProtocolEpoch == cursor.ProtocolEpoch &&
            SqlWriteReceipt.IsConfirmed(_scopedSession, source, steps[^1].Result);
    }

    // Every ordinary history preview uses the same actual own receipt and
    // exact reverse native fields (including nullable formula evidence).
    // This is a display witness, never an alternative write admission.
    private bool MatchesOwnHistoryPreviewInverse(
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous,SqlWritePreparedCommand prepared) =>
        previous.Command.Intent.AtomicGroupId is null && prepared.Intent.AtomicGroupId is null &&
        prepared.Intent.ClientSessionId==_scopedSession && prepared.Intent.ProtocolEpoch==previous.Command.Intent.ProtocolEpoch &&
        prepared.Intent.OperationId!=previous.Command.Intent.OperationId &&
        SqlWriteReceipt.IsConfirmed(_scopedSession,previous.Command.Intent,previous.Result) &&
        previous.Result.Receipt is {GeneratedIdentity:null} receipt && receipt.Changes.Count>0 &&
        prepared.Intent.Changes.Count==receipt.Changes.Count &&
        !prepared.Intent.Changes.Where((c,i)=>c.Target!=receipt.Changes[i].Target ||
            !c.Expected.Equals(receipt.Changes[i].After) || !c.Desired.Equals(receipt.Changes[i].Before)).Any();

    private async Task ScopedUndoRedoAsync(bool undo)
    {
        if (!ScopedHistoryReady(undo)) return;
        if (_materialsLoading && _scopedReadNonce is { } prewarmNonce &&
            CanRetireHiddenMaterialsPrewarm(_sqlConnectionString, prewarmNonce))
        {
            var step = (undo ? _scopedUndo : _scopedRedo)[^1].Command;
            var displayed = _estimate;
            var cursorBeforeCancel = _scopedCursor;
            CancelMaterialsRead();
            if (!CanTransferDocument || _scopedReadNonce != prewarmNonce ||
                Window.GetWindow(this) is not MainWindow shell || !shell.IsCurrentEstimatePage(_contractId, _objectId, this) ||
                !ReferenceEquals(displayed, _estimate) ||
                !ReferenceEquals(cursorBeforeCancel, _scopedCursor) || !ScopedHistoryReady(undo) ||
                !ReferenceEquals(step, (undo ? _scopedUndo : _scopedRedo)[^1].Command)) return;
        }
        // The text editor owns local unsent input. Do not commit or cancel it
        // implicitly to make room for a database inverse.
        if (HasActiveEstimateEdit() || HasNestedCacheActivity)
        {
            SetStatus("Завершите ввод или обновление перед отменой/повтором.", false);
            return;
        }
        var previous = (undo ? _scopedUndo : _scopedRedo)[^1];
        try
        {
            if (undo && previous.Command.Adapter is SqlStageDeleteCommand { IsEmptyRest: true } deletion)
            {
                await UndoOwnEmptyRestAsync(deletion, previous);
                return;
            }
            if (previous.Command.Adapter is SqlContractDiscountCommand discount)
            {
                if (_scopedDiscountOriginal is not { } basis ||
                    Window.GetWindow(this) is not MainWindow main || !main.IsCurrentEstimatePage(_contractId, _objectId, this))
                    return;
                var steps = undo ? _scopedUndo : _scopedRedo;
                var snapshot = _estimate;
                var document = _doc;
                var visit = _scopedEstimateVisit;
                var cursor = _scopedCursor;
                bool Current() => !_detached && IsLoaded && IsVisible && IsEnabled && DocumentHeaderLayout.IsVisible &&
                    visit == _scopedEstimateVisit && ReferenceEquals(snapshot, _estimate) && ReferenceEquals(document, _doc) &&
                    ReferenceEquals(basis, _scopedDiscountOriginal) && ReferenceEquals(cursor, _scopedCursor) &&
                    _scopedFeedKinds?.Contains(discount.Kind) == true &&
                    ReferenceEquals(main, Window.GetWindow(this)) && main.IsCurrentEstimatePage(_contractId, _objectId, this) &&
                    steps.Count != 0 && ReferenceEquals(steps[^1].Command, previous.Command) &&
                    ReferenceEquals(steps[^1].Result, previous.Result);
                var inverse = discount.CreateStandaloneInverse(_scopedSession, previous.Result, basis, Guid.NewGuid());
                var view=snapshot is not null ? CaptureFinalDiscountSummary(snapshot,inverse) : null;
                await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(inverse.Intent, inverse), undo ? "Отмена скидки" : "Повтор скидки",
                    "discount_percent", inverse.Intent.Changes[0].Desired.Value?.ToString() ?? "", undo ? -1 : 1,
                    ownerBeforeAdmission: Current,cellOutcome:view?.Complete,displayAccepted:view?.Begin);
                return;
            }
            if (previous.Command.Adapter is SqlPurchasePriceKeyCommand { IsPreparedBulkEstimate: true } group)
            {
                var snapshot = _estimate; var cursor = _scopedCursor; var identity = _scopedEstimateIdentity;
                var visit = _scopedEstimateVisit; var session = _scopedSession; var nonce = _scopedReadNonce;
                var connection = _sqlConnectionString; var op = Guid.NewGuid(); var steps = undo ? _scopedUndo : _scopedRedo;
                bool Owns() => OrdinaryEstimateMoneyOwner && _visibleEstimateMode == "estimate" && EstimateTablePanel.IsVisible &&
                    ReferenceEquals(snapshot,_estimate) && ReferenceEquals(cursor,_scopedCursor) && ReferenceEquals(identity,_scopedEstimateIdentity) &&
                    visit == _scopedEstimateVisit && session == _scopedSession && nonce == _scopedReadNonce && connection == _sqlConnectionString &&
                    steps.Count > 0 && ReferenceEquals(steps[^1].Command,previous.Command) && ReferenceEquals(steps[^1].Result,previous.Result);
                long[] positions = [];
                await RunScopedPalettePreparationAsync(() =>
                {
                    positions = group.PositionIds.ToArray();
                    var inverse = group.CreateInverse(session,previous.Result,op);
                    return PrepareInverse(inverse);
                },() => Owns() && ScopedHistoryReady(undo),command => SubmitScopedEstimateAsync(command,undo ? "Отмена группы" : "Повтор группы",
                    SqlPositionNumericPolicy.Column(group.Field),"Группа из истории", undo ? -1 : 1,
                    ownerBeforeAdmission: Owns,recoveryPositions: positions),progress:null);
                return;
            }
            if (previous.Command.Adapter is SqlSchema32NoteCommand palette &&
                (palette.IsEstimateColorSelection || palette.IsDirectEstimateColor))
            {
                var snapshot = _estimate;
                var cursor = _scopedCursor;
                var nonce = _scopedReadNonce;
                var connection = _sqlConnectionString;
                var mode = _visibleEstimateMode;
                var inlineStages = _inlineStagesOn;
                var stageSnapshot = inlineStages ? _inlineStagesData : null;
                var session = _scopedSession;
                var paletteOperation = Guid.NewGuid();
                bool Current() => ScopedHistoryReady(undo) && ReferenceEquals(snapshot, _estimate) &&
                    ReferenceEquals(cursor, _scopedCursor) && nonce == _scopedReadNonce &&
                    connection == _sqlConnectionString && mode == _visibleEstimateMode &&
                    inlineStages == _inlineStagesOn &&
                    ReferenceEquals(stageSnapshot, _inlineStagesOn ? _inlineStagesData : null) &&
                    ReferenceEquals(previous.Command, (undo ? _scopedUndo : _scopedRedo)[^1].Command);
                await RunScopedPalettePreparationAsync(
                    () => PrepareInverse(palette.CreateInverse(session, previous.Result, paletteOperation)), Current,
                    command => SubmitScopedEstimateAsync(command, undo ? "Отмена цвета" : "Повтор цвета",
                        "cost_color", "Точная операция истории цвета (не повторять как одну заливку).", undo ? -1 : 1,
                        recoveryPositions: command.Intent.Changes.Select(change => change.Target.Id).ToArray()));
                return;
            }
            if (previous.Command.Adapter is SqlSchema32NoteCommand { IsMaterialNote: true } materialNote &&
                previous.Command.Intent.AtomicGroupId is not null &&
                previous.Command.Intent.Expectations.Any(e => e.Target.Entity == SqlWriteEntity.Contract && e.Target.Field == "display_group"))
            {
                await RunMaterialGroupNoteHistoryAsync(undo, previous, materialNote);
                return;
            }
            if (await TryRunSmrPriceDiscountHistoryAsync(undo,previous)) return;
            if (await TryRunSectionHistoryAsync(undo,previous)) return;
            if (await TryRunScopedRootHistoryAsync(undo, previous)) return;
            if (await TryRunScopedPositionToSectionHistoryAsync(undo,previous)) return;
            if (await TryRunScopedSystemCopyHistoryAsync(undo, previous)) return;
            if (await TryRunScopedOrderHistoryAsync(undo, previous)) return;
            if (await TryRunScopedAreaHistoryAsync(undo, previous)) return;
            if (await TryRunScopedRateTransferHistoryAsync(undo, previous)) return;
            if (await TryRunScopedExcelQuantityHistoryAsync(undo, previous)) return;
            if (await TryRunScopedSummaryWorkbookHistoryAsync(undo, previous)) return;
            if (await TryRunScopedExcelReplacementHistoryAsync(undo, previous)) return;
            Func<bool>? identityOwner = null;
            if (previous.Command.Adapter is SqlEstimateIdentityCommand identityHistory &&
                previous.Command.Intent.AtomicGroupId is null &&
                previous.Command.Intent.Changes is [{ Target: { Entity: SqlWriteEntity.Position, Field: "name" or "unit" } textHistoryTarget }])
            {
                var snapshot = _estimate;
                var cursor = _scopedCursor;
                var metadata = _doc;
                var textCells = _scopedCells;
                bool linkedTextHistory=IsLinkedCompanyEstimateTextHistory(previous.Command);
                var linkedIdentity=_scopedEstimateIdentity;
                var linkedFinancial=_scopedEstimateFinancial;
                var visit = _scopedEstimateVisit;
                var stageVisit = _inlineStagesVersion;
                var window = Window.GetWindow(this);
                var steps = undo ? _scopedUndo : _scopedRedo;
                // The exact history step owns this inverse, regardless of the selected row.
                var originMode = _visibleEstimateMode;
                var originVisit = originMode == "summary" ? _summaryFeedVisit : _materialsFeedVisit;
                bool CostTabCurrent() => _visibleEstimateMode == originMode &&
                    (originMode == "summary" && originVisit == _summaryFeedVisit && SummaryPanel.IsVisible ||
                     originMode == "materials" && originVisit == _materialsFeedVisit && MaterialsPanel.IsVisible);
                identityOwner = () => steps.Count != 0 && ReferenceEquals(steps[^1].Command, previous.Command) &&
                    ReferenceEquals(steps[^1].Result, previous.Result) && visit == _scopedEstimateVisit &&
                    !_inlineStagesOn && stageVisit == _inlineStagesVersion &&
                    (_visibleEstimateMode == "estimate" || identityHistory.IsCostTabRootText && CostTabCurrent()) &&
                    ReferenceEquals(snapshot, _estimate) && snapshot is { Locked: false } && (linkedTextHistory || !snapshot.MoneyFromStages) &&
                    ReferenceEquals(metadata, _doc) && metadata is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
                    (linkedTextHistory ? ReferenceEquals(linkedIdentity,_scopedEstimateIdentity) && ReferenceEquals(linkedFinancial,_scopedEstimateFinancial) &&
                        LinkedCompanyEstimateTextHistoryCurrent(previous) :
                        identityHistory.IsCostTabRootText || ReferenceEquals(textCells, _scopedCells) &&
                        textCells?.AdditionalText.ContainsKey((textHistoryTarget.Id, textHistoryTarget.Field)) == true) &&
                    ReferenceEquals(cursor, _scopedCursor) && _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
                    _scopedFeedKinds?.Contains(identityHistory.Kind) == true && ScopedIdentityHandoffReady() &&
                    !_detached && IsLoaded && IsVisible && IsEnabled &&
                    (EstimateTablePanel.IsVisible || identityHistory.IsCostTabRootText && CostTabCurrent()) &&
                    window is not null && ReferenceEquals(window, Window.GetWindow(this)) &&
                    _publishedEstimateRevision == _serverRevision && !HasActiveEstimateEdit() && !HasNestedCacheActivity;
            }
            Func<bool>? numericOwner = IsVisibleSummaryPriceHistory(previous.Command)
                ? CaptureSummaryPriceHistoryOwner(undo, previous) : null;
            if (IsVisibleMaterialsSingleNoteHistory(previous.Command))
                numericOwner = CaptureMaterialsSingleNoteHistoryOwner(undo, previous);
            if (IsVisibleMaterialsSaleHistory(previous.Command))
                numericOwner = CaptureMaterialsSaleHistoryOwner(undo, previous);
            if (IsVisibleTotalsTransportHistory(previous.Command))
                numericOwner = CaptureTotalsTransportHistoryOwner(undo, previous);
            var visibleHeaderHistory = IsVisibleHeaderTotalsHistory(previous.Command);
            var visibleModeHistory=IsVisibleSmrModeHistory(previous.Command);
            if (previous.Command.Adapter is SqlPurchasePriceKeyCommand { RequiresOwnedClipboardPriceJournalProof: true })
                numericOwner = CaptureClipboardPriceHistoryOwner(undo, previous);
            else if (_visibleEstimateMode == "estimate" && previous.Command.Adapter is SqlPurchasePriceKeyCommand historyNumber &&
                (historyNumber.Field is SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice ||
                 _estimate is { Locked: false } && !_inlineStagesOn &&
                 historyNumber.Field == SqlPositionNumericField.PurchasePrice && historyNumber.ComponentPositionIds.Length == 1) &&
                previous.Command.Intent.AtomicGroupId is null && !historyNumber.PositionIds.Skip(1).Any())
            {
                var snapshot = _estimate;
                var cursor = _scopedCursor;
                var visit = _scopedEstimateVisit;
                var stageVisit = _inlineStagesVersion;
                var window = Window.GetWindow(this);
                var steps = undo ? _scopedUndo : _scopedRedo;
                // Status updates can change WPF ownership before FIFO admission.
                // The selected row is not the target; the confirmed step is.
                numericOwner = () => steps.Count != 0 && ReferenceEquals(steps[^1].Command, previous.Command) &&
                    ReferenceEquals(steps[^1].Result, previous.Result) && visit == _scopedEstimateVisit &&
                    (historyNumber.Field != SqlPositionNumericField.PurchasePrice || !_inlineStagesOn && stageVisit == _inlineStagesVersion) &&
                    ReferenceEquals(snapshot, _estimate) && snapshot is { Locked: false } &&
                    ReferenceEquals(cursor, _scopedCursor) && cursor is not null &&
                    _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
                    _scopedFeedKinds?.Contains(historyNumber.Kind) == true &&
                    !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
                    window is not null && ReferenceEquals(window, Window.GetWindow(this)) &&
                    !_serverConflict && _publishedEstimateRevision == _serverRevision &&
                    !HasActiveEstimateEdit() && !HasNestedCacheActivity;
            }
            var operation = Guid.NewGuid();
            var prepared = previous.Command.Adapter switch
            {
                SqlSchema32NoteCommand note => PrepareInverse(note.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlPurchasePriceKeyCommand number => PrepareInverse(number.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlFinancialGraphCommand { IsMaterialMarkupHistory: true } markup =>
                    await PrepareScopedMaterialMarkupHistoryAsync(undo, previous, markup, operation, owner => numericOwner = owner),
                SqlFinancialGraphCommand financial => PrepareInverse(financial.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlEstimateIdentityCommand identity => PrepareInverse(identity.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlProcurementFieldCommand procurement => PrepareInverse(procurement.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlMaterialComponentUnitCommand unit => PrepareInverse(unit.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlMaterialSupplierCreateCommand supplier => PrepareInverse(supplier.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlTotalsArticleCommand article => PrepareInverse(article.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlSmrModeCommand mode => PrepareInverse(mode.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlSystemSmrTransferCommand transfer => PrepareInverse(transfer.CreateInverse(_scopedSession, previous.Result, operation)),
                ContractHeaderCommand header => PrepareInverse(header.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlSectionRenameCommand rename => PrepareInverse(rename.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlSectionOrderCommand sections => PrepareInverse(sections.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlPositionOrderCommand positions => PrepareInverse(positions.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlPositionIndentCommand indent => PrepareInverse(indent.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlPositionTransferCommand positionTransfer => PrepareInverse(positionTransfer.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlStageRenameCommand stageName => PrepareInverse(stageName.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlStageAllocationCommand allocation => PrepareInverse(allocation.CreateInverse(_scopedSession, previous.Result, operation)),
                SqlStageTargetCommand money => PrepareInverse(money.CreateInverse(_scopedSession, previous.Result, operation)),
                _ => throw new InvalidOperationException("Операция необратима.")
            };
            var headerHistory = visibleHeaderHistory ? CaptureHeaderTotalsHistoryOwner(undo, previous, prepared) :
                visibleModeHistory ? CaptureSmrModeHistoryOwner(undo,previous,prepared) : null;
            var modeDisplay=visibleModeHistory && _estimate is {} modeSource ? CaptureSafeSmrModeDisplay(modeSource,prepared) : null;
            (Action Begin, Action<PendingCellOutcome> Complete)? ordinaryHistory = null;
            // Preview is optional: a stale projection or visual exception
            // never prevents the already prepared, otherwise legal inverse.
            try
            {
                ordinaryHistory = _visibleEstimateMode switch
                {
                    "estimate" => CaptureEstimateHistoryPreview(undo,previous,prepared),
                    "materials" => CaptureMaterialsHistoryPreview(undo,previous,prepared),
                    "summary" => CaptureSummaryHistoryPreview(undo,previous,prepared),
                    _ => null
                };
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            if ((visibleHeaderHistory || visibleModeHistory) && headerHistory is null)
                throw new SqlWriteDependencyException("Контекст истории итогов изменился.");
            await SubmitScopedEstimateAsync(prepared, undo ? "Отмена" : "Повтор",
                prepared.Intent.Changes[0].Target.Field, prepared.Intent.Changes[0].Desired.Value?.ToString() ?? "", undo ? -1 : 1,
                ownerBeforeAdmission: numericOwner ?? identityOwner, headerHistory: headerHistory,
                cellOutcome:modeDisplay?.Complete ?? ordinaryHistory?.Complete,
                displayAccepted:modeDisplay?.Begin ?? ordinaryHistory?.Begin);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        finally { UpdateUndoButtons(); }

        static SqlWritePreparedCommand PrepareInverse(ISqlWriteAdapter adapter) => adapter switch
        {
            SqlSchema32NoteCommand note => SqlWriteExecutor.Prepare(note.Intent, note),
            SqlPurchasePriceKeyCommand number => SqlWriteExecutor.Prepare(number.Intent, number),
            SqlFinancialGraphCommand financial => SqlWriteExecutor.Prepare(financial.Intent, financial),
            SqlEstimateIdentityCommand identity => SqlWriteExecutor.Prepare(identity.Intent, identity),
            SqlProcurementFieldCommand procurement => SqlWriteExecutor.Prepare(procurement.Intent, procurement),
            SqlMaterialComponentUnitCommand unit => SqlWriteExecutor.Prepare(unit.Intent, unit),
            SqlMaterialSupplierCreateCommand supplier => SqlWriteExecutor.Prepare(supplier.Intent, supplier),
            SqlTotalsArticleCommand article => SqlWriteExecutor.Prepare(article.Intent, article),
            SqlSmrModeCommand mode => SqlWriteExecutor.Prepare(mode.Intent, mode),
            SqlSystemSmrTransferCommand transfer => SqlWriteExecutor.Prepare(transfer.Intent, transfer),
            ContractHeaderCommand header => SqlWriteExecutor.Prepare(header.Intent, header),
            SqlSectionRenameCommand rename => SqlWriteExecutor.Prepare(rename.Intent, rename),
            SqlSectionOrderCommand sections => SqlWriteExecutor.Prepare(sections.Intent, sections),
            SqlPositionOrderCommand positions => SqlWriteExecutor.Prepare(positions.Intent, positions),
            SqlPositionIndentCommand indent => SqlWriteExecutor.Prepare(indent.Intent, indent),
            SqlPositionTransferCommand positionTransfer => SqlWriteExecutor.Prepare(positionTransfer.Intent, positionTransfer),
            SqlStageRenameCommand stageName => SqlWriteExecutor.Prepare(stageName.Intent, stageName),
            SqlStageAllocationCommand allocation => SqlWriteExecutor.Prepare(allocation.Intent, allocation),
            SqlStageTargetCommand money => SqlWriteExecutor.Prepare(money.Intent, money),
            _ => throw new InvalidOperationException()
        };
    }

    private void RecordScopedFinancialHistory(SqlWritePreparedCommand prepared, SqlWriteExecutionResult confirmed,
        int direction, bool stageBurst = false, bool cellBurst = false, SqlWritePreparedCommand? historySource = null, TotalsInverseInput? totalsInput = null,
        bool recovered=false,ScopedCellBurst? historyBurst=null,ScopedCellInput? historyItem=null)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(_scopedSession, prepared.Intent, confirmed);
        var source = direction < 0 ? _scopedUndo : _scopedRedo;
        var historyOwnerCurrent = direction == 0 || (historySource is not null &&
            source.Count != 0 && ReferenceEquals(source[^1].Command, historySource));
        if (direction == 0 && prepared.Adapter is ContractHeaderCommand { IsKpPhaseChange: false }) _scopedContractHeaderDraft = null;
        if (cellBurst)
        {
            _scopedCellReadbackEpoch = prepared.Intent.ProtocolEpoch;
            // Single logical cells keep their latest receipt. The estimate pair
            // keeps one complete atomic receipt; all its member rows are fenced.
            // Reuse the adapter's identity-aware proof instead of comparing only
            // target values: a peer may move/rename the row after our COMMIT.
            _scopedCellReadbacks[receipt.Changes[0].Target] = (prepared.Adapter, receipt);
        }
        else if (stageBurst)
        {
            var cell = ((SqlStageAllocationCommand)prepared.Adapter).DescribeSingleCellReadback(receipt);
            _scopedStageReadbacks[(cell.StageId, cell.SourceId)] = cell;
        }
        else
        {
            _scopedConfirmedReadback = (prepared, receipt, historyOwnerCurrent,
                historyOwnerCurrent && direction != 0 && totalsInput is not null ? ConfirmTotalsInverse(totalsInput, prepared, confirmed) : null);
            if (prepared.Adapter is SqlProcurementFieldCommand { MaterialSupplierTransition: not null } procurement)
                _materialsSupplierPublication = new(procurement, receipt);
        }
        // A separate trash snapshot cannot invalidate the live document history.
        if (IsScopedHistoryNeutral(prepared.Adapter) ||
            !((prepared.Adapter as SqlPurchasePriceKeyCommand)?.PreparedBulkChanged ?? receipt.Changes.Any(c => !c.Before.Equals(c.After)))) return;
        // A confirmed inverse whose originating step was retired still needs
        // readback, but cannot move or invalidate another stack's history.
        if (!historyOwnerCurrent) return;
        if (direction < 0 && prepared.Adapter is SqlStageRestoreCommand { IsOwnEmptyRestUndo: true })
        {
            // The restored physical ID is new. Never offer the retired
            // delete request as Redo or replace unrelated earlier history.
            source.RemoveAt(source.Count - 1);
            _scopedRedo.Clear();
            PruneMixedHistoryCertificates();
            return;
        }
        if(prepared.Adapter is SqlEstimateIdentityCommand { IsPermanentSectionDelete:true })
        {
            // Only a receipt-bound inverse can move between history stacks.
            if (prepared.Adapter is not SqlEstimateIdentityCommand { IsOwnSectionUndo:true })
            {
                ClearScopedEstimateHistory();
                return;
            }
        }
        // An Undo/Redo can itself lose the transaction-local postimage on journal
        // reconciliation. Test the inverse factory in BOTH directions before
        // moving a step to another stack; an acknowledged write is still saved.
        if (!(prepared.Adapter is SqlEstimateIdentityCommand or SqlSchema32NoteCommand or SqlPurchasePriceKeyCommand or SqlFinancialGraphCommand or SqlProcurementFieldCommand or SqlMaterialSupplierCreateCommand or SqlMaterialComponentUnitCommand or SqlTotalsArticleCommand or SqlSmrModeCommand or SqlSystemSmrTransferCommand or
                ContractHeaderCommand or SqlSectionCreateCommand or SqlSectionRenameCommand or SqlSectionOrderCommand or SqlPositionOrderCommand or SqlPositionIndentCommand or SqlPositionTransferCommand or SqlPositionToSectionCommand or SqlRootPositionInsertCommand or SqlAreaBySystemCommand or SqlSystemCopyCommand or SqlStageRenameCommand ||
                prepared.Adapter is SqlContractDiscountCommand { IsStandaloneKp: true } ||
                prepared.Adapter is SqlExcelAppendCommand { SupportsOwnHistory: true } ||
                CanReverseScopedConditionalHistory(prepared, confirmed)))
        {
            ClearScopedEstimateHistory();
            return;
        }
        // Capture the exact source certificate before the original pop. A
        // metadata refusal does not change the confirmed native history path.
        var certificate=TryMixedHistoryCertificate(prepared,confirmed,direction,stageBurst,cellBurst,recovered,historyBurst,historyItem,source);
        if (direction != 0)
        {
            source.RemoveAt(source.Count - 1);
            Append(direction < 0 ? _scopedRedo : _scopedUndo);
        }
        else
        {
            _scopedRedo.Clear();
            Append(_scopedUndo);
        }

        void Append(List<(SqlWritePreparedCommand Command, SqlWriteExecutionResult Result)> history)
        {
            history.Add((prepared, confirmed));
            if(certificate is not null)_linkedMixedHistory[prepared]=certificate;
            // Ordinary history keeps its existing 30-step limit. An actual
            // linked literal burst may keep up to 100 *contiguous compact*
            // steps (the anchor quantity plus 99 addressed sparse edges).
            // Never extend a generic/full-graph or independent legal history.
            static bool CompactLinked(ISqlWriteAdapter adapter)=>adapter is
                SqlFinancialGraphCommand {IsCompactAddressedRestCopyHistory:true} or
                SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true};
            int limit=UndoManager.MaxSteps;
            if(history.Count>limit && CompactLinked(prepared.Adapter))
            {
                int suffix=0;
                for(int i=history.Count-1;i>=0&&CompactLinked(history[i].Command.Adapter);i--)suffix++;
                limit=Math.Max(limit,Math.Min(MaxLinkedLiteralBurstSteps,suffix));
            }
            if(history.Count>UndoManager.MaxSteps)limit=Math.Max(limit,MixedLinkedHistorySuffixCount(history));
            while(history.Count>limit)history.RemoveAt(0);
            while(history.Count>UndoManager.MaxSteps && history.Sum(step=>(long)step.Command.Intent.EncodedPayloadBytes+
                256L*step.Command.ExecutionScope.Requests.Count)>SqlWriteBinaryCodec.MaxPayloadBytes)history.RemoveAt(0);
            // A large palette retains many immutable scope/intent objects.
            // Keep at least the latest step and a contiguous suffix, not
            // scattered history. Ordinary small history retains 30 steps.
            // This is a conservative weight budget, not measured heap bytes.
            while (history.Count > 1 && history.Any(step => step.Command.Adapter is
                       SqlSchema32NoteCommand { IsEstimateColorSelection: true } &&
                       step.Command.Intent.Changes.Count > SqlNoteWriteSql.InlineEstimateColorLimit) &&
                   history.Sum(step => (long)step.Command.Intent.EncodedPayloadBytes +
                       256L * step.Command.ExecutionScope.Requests.Count) > SqlWriteBinaryCodec.MaxPayloadBytes)
                history.RemoveAt(0);
            PruneMixedHistoryCertificates();
        }
    }

    private bool IsScopedHistoryNeutral(ISqlWriteAdapter adapter) =>
        adapter is SqlTrashForgetCommand ||
        adapter is SqlStandaloneTrashRestoreCommand restored && !restored.AffectsLiveContract(_contractId) ||
        adapter is SqlEmptyDopTrashRestoreCommand paired && !paired.AffectsLiveContract(_contractId) ||
        adapter is SqlStageRestoreCommand stage && !stage.AffectsLiveContract(_contractId);

    private void ClearScopedEstimateHistory()
    {
        _localSectionRedo=null;
        _sectionReplayIds.Clear();
        _blankReplayIds.Clear();
        _scopedUndo.Clear();
        _scopedRedo.Clear();
        _linkedMixedHistory.Clear();
    }

    // Only reconcile the original operation, never submit it again.
    private async Task<bool> ReconcileScopedFinancialAsync(string nonce, long visit)
    {
        if (_scopedUnresolved is not { } pending) return true;
        var connectionString = _sqlConnectionString;
        var cursor = _scopedCursor;
        if(cursor is null || !ScopedQueueIntentCurrent(pending.Command,connectionString,nonce,cursor.ProtocolEpoch))return false;
        var result = await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(connectionString, nonce, pending.Command));
        // A recovery read must not publish history or release the pending guard
        // into a detached or newer visit of this editor.
        if (_detached || visit != _scopedEstimateVisit || !ReferenceEquals(_scopedUnresolved,pending) ||
            !ReferenceEquals(cursor,_scopedCursor) || !ScopedQueueIntentCurrent(pending.Command,connectionString,nonce,cursor.ProtocolEpoch))return false;
        if (SqlWriteReceipt.IsConfirmed(_scopedSession, pending.Command.Intent, result))
        {
            RecordScopedFinancialHistory(pending.Command, result, pending.Direction, pending.StageBurst, pending.CellBurst,
                historySource: pending.HistorySource,recovered:true);
            _saveError = null;
        }
        else if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, pending.Command.Intent, result, journalOnly: true))
        {
            _cellRecovery.RecordFailure(pending.Recovery, false, "Операция не применена; повтор заблокирован.");
            _saveError = "Операция не применена.";
        }
        else
        {
            SetStatus("Результат COMMIT ещё неизвестен. Запись заблокирована; повторите сверку F5.", true);
            return false;
        }
        _scopedUnresolved = null;
        return true;
    }

    // The scoped queue belongs to one published snapshot. A fresh snapshot
    // must never inherit an earlier burst policy, block or epoch.
    private void ResetScopedQueue()
    {
        CancelEarlyLinkedTabRequest();
        var queue = _scopedQueue;
        _scopedQueue = null;
        _clearPreparedGroupPricePreview?.Invoke();
        if(_scopedCellBurst is {} burst)RejectDeferredFinancialTail(burst,"Отложенная цена не получила подтверждённый новый снимок.");
        if(_scopedCellBurst is {} noteBurst)RejectDeferredLinkedNoteTail(noteBurst,"Deferred note not sent before queue owner changed.");
        if(_scopedCellBurst is {} reverseBurst){RejectReverseNoteQtyTail(reverseBurst,"Deferred quantity not sent before queue owner changed.");RejectReverseLabelQtyTail(reverseBurst,"Deferred quantity not sent before queue owner changed.");}
        if(_scopedCellBurst is {} labelBurst)RejectDeferredLinkedLabelTail(labelBurst,"Deferred spelling not sent before queue owner changed.");
        _scopedCellBurst = null;
        if (queue is not null) _ = queue.SealScopedAndDrainAsync();
    }

    private async Task ApplyScopedDiscountAsync(EstimateDocument estimate,
        EstimateDiscountInput.Preview result, string connectionString, int contractId, Func<bool> ownerCurrent)
    {
        if (!ownerCurrent() || _scopedReadNonce is not { } nonce || _scopedDiscountOriginal is not { } original ||
            _scopedCursor is not { } cursor || !result.OnTotal || !ScopedDiscountReady(estimate) ||
            contractId != _contractId || !string.Equals(connectionString, _sqlConnectionString, StringComparison.Ordinal))
        {
            SetStatus("Скидка недоступна: контекст S-01 изменился. Обновите смету.", true);
            return;
        }
        // The displayed rate must still be the exact rate captured with the
        // displayed document. A newer peer rate is rejected before SQL.
        if ((decimal)original.Rate != estimate.Totals.DiscountPercent)
        {
            SetStatus("Ставка скидки изменилась. Обновите смету.", true);
            return;
        }

        try
        {
            var command = SqlContractDiscountCommand.CreateOwnedSchema32(nonce, original,
                result.Percent, Guid.NewGuid(), _scopedSession);
            var view=CaptureFinalDiscountSummary(estimate,command);
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command), "Скидка",
                "discount_percent", result.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ownerBeforeAdmission: ownerCurrent,cellOutcome:view?.Complete,displayAccepted:view?.Begin);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async Task ApplyScopedPriceDiscountAsync(EstimateDocument estimate,
        EstimateDiscountInput.Preview result, string connectionString, int contractId, Func<bool> ownerCurrent)
    {
        if (!ownerCurrent() || _scopedReadNonce is not { } nonce || _scopedCursor is not { } cursor ||
            result.OnTotal || !ScopedPriceDiscountReady(estimate) || _scopedEstimateFinancial is not { } basis ||
            contractId != _contractId || !string.Equals(connectionString, _sqlConnectionString, StringComparison.Ordinal) ||
            !SqlFinancialGraphCommand.SupportsEstimatePriceDiscount(basis.Original) ||
            basis.Original.FixtureNonce != nonce || basis.Original.Identity.ProtocolEpoch != cursor.ProtocolEpoch)
        {
            SetStatus("Скидка недоступна: контекст S-01 изменился. Обновите смету.", true);
            return;
        }
        try
        {
            var session = _scopedSession;
            bool Current() => ownerCurrent() && session == _scopedSession && nonce == _scopedReadNonce &&
                ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(basis, _scopedEstimateFinancial) &&
                ReferenceEquals(estimate, _estimate) && connectionString == _sqlConnectionString &&
                !_serverConflict && _publishedEstimateRevision == _serverRevision;
            var paint = CanShowScopedPriceDiscount && (estimate.SmrMode=="systems" || !result.Smr || estimate.SmrMode is "sum" or "pos" or "percent");
            var (prepared, projection) = await Task.Run(() =>
            {
                var command = SqlFinancialGraphCommand.CreateEstimatePriceDiscount(basis.Original,
                    result.Percent, result.Smr, result.WholeRubles, Guid.NewGuid(), session);
                return (SqlWriteExecutor.Prepare(command.Intent, command),
                    paint && (!result.Smr || command.PriceDiscountSmrMode==estimate.SmrMode) ? command.PreviewEstimatePriceDiscount(estimate) : null);
            });
            if (!Current() || !ScopedPriceDiscountReady(estimate))
                throw new SqlWriteDependencyException("Смета изменилась во время подготовки скидки. Обновите смету.");
            var display = ScopedPriceDiscountDisplay(estimate, projection, Current);
            await SubmitScopedEstimateAsync(prepared, "Скидка на расценки",
                "price", result.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ownerBeforeAdmission: Current, cellOutcome: display.Complete, displayAccepted: display.Begin, discountImage: projection);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async Task SubmitScopedEstimateAsync(SqlWritePreparedCommand prepared, string caption,
        string field, string input, int historyDirection = 0, long? recoveryPosition = null,
        IReadOnlyList<long>? recoveryPositions = null, Func<bool>? ownerBeforeAdmission = null,
        Action<PendingCellOutcome>? cellOutcome = null, Action? displayAccepted = null,
        SqlFinancialGraphCommand.DiscountPriceDisplay? discountImage = null, SqlFinancialGraphOriginal? checkedInverseBasis = null, HeaderTotalsHistoryInput? headerHistory = null, SystemTransferFrame? systemFrame = null,
        Action<PendingCellOutcome>? writeSettled = null,CellEditRecoveryLedger.Attempt? preparedRecovery=null,
        SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation? deferredOwner=null,DeferredLinkedQuantityReservation? deferredQuantityOwner=null,LinkedSummaryWorkDispatch? linkedWorkDispatch=null,DeferredLinkedLabelHandoff? linkedLabelDispatch=null)
    {
        var trace = IdentityQuantityTrace(prepared);
        using var submission = trace?.Phase("identity_qty_submit");
        if (_estimate is not { } estimate || !ScopedEstimateReadyForDeferred(estimate,deferredOwner,deferredQuantityOwner,linkedWorkDispatch,linkedLabelDispatch) ||
            linkedLabelDispatch is not null&&(historyDirection!=0||deferredOwner is not null||deferredQuantityOwner is not null||linkedWorkDispatch is not null||
                !DeferredLinkedLabelPreparedCurrent(linkedLabelDispatch,prepared)) ||
            linkedWorkDispatch is not null && (historyDirection!=0 || !LinkedSummaryWorkPreparedCurrent(linkedWorkDispatch,prepared)) ||
            deferredOwner is not null && (!OwnsDeferredFinancialDrain(deferredOwner)||prepared.Adapter is not SqlFinancialGraphCommand deferredGraph||
                _scopedEstimateFinancial is not {} deferredBasis||!deferredOwner.MatchesPrepared(deferredBasis.Original,deferredGraph)) ||
            deferredQuantityOwner is not null&&(deferredOwner is not null||!OwnsDeferredQuantityDrain(deferredQuantityOwner)||
                _scopedEstimateFinancial is not {} qtyBasis||!deferredQuantityOwner.MatchesPrepared(qtyBasis,_scopedEstimateIdentity,prepared)) ||
            _scopedReadNonce is not { } nonce || _scopedCursor is not { } cursor ||
            !ScopedQueueIntentCurrent(prepared, _sqlConnectionString, nonce, cursor.ProtocolEpoch))
        {
            trace?.Sample("identity_qty_owner_refused_submit");
            throw new InvalidOperationException(caption + ": контекст изменился.");
        }
        if (prepared.Adapter is SqlTrashForgetCommand or SqlStandaloneTrashRestoreCommand or SqlStageRestoreCommand or SqlEmptyDopTrashRestoreCommand &&
            Window.GetWindow(this) is MainWindow shell && !shell.CanStartScopedTrashLifecycle(prepared.Adapter, this))
            throw new InvalidOperationException("Сначала завершите операции затронутых документов и сверку корзины.");
        var connectionString = _sqlConnectionString;
        var history = historyDirection < 0 ? _scopedUndo : _scopedRedo;
        var historySource = historyDirection != 0 && history.Count != 0 ? history[^1].Command : null;
        // A visible header inverse has a command-specific witness. Check the
        // genuinely idle owner before this invocation reserves its own write.
        // Only that exact witness may use the post-reservation owner callback.
        if (headerHistory is { } header)
        {
            if (historyDirection == 0 || header.Undo != (historyDirection < 0) ||
                !ReferenceEquals(header.Source,historySource) || !ReferenceEquals(header.Inverse,prepared) ||
                ownerBeforeAdmission is not null || !header.Idle())
                throw new SqlWriteDependencyException("Контекст истории итогов изменился.");
            ownerBeforeAdmission = header.BeforeAdmission;
        }
        var totalsInput = historyDirection != 0 && history.Count != 0 ? CaptureTotalsInverseInput(history[^1], prepared) : null;
        if(preparedRecovery is not null&&(historyDirection!=0||recoveryPositions is null||
            preparedRecovery.IsDraft||preparedRecovery.Field!=field||preparedRecovery.Input!=input||
            preparedRecovery.Label!=caption||!preparedRecovery.PositionIds.SequenceEqual(recoveryPositions)))
            throw new SqlWriteDependencyException("Исходный ввод отложенной правки не совпадает.");
        var recovery = preparedRecovery??(recoveryPositions is not null
            ? _cellRecovery.Begin(recoveryPositions, field, input, caption)
            : recoveryPosition is long position
                ? _cellRecovery.Begin([position], field, input, caption)
                : _cellRecovery.BeginContract(_contractId, field, input, caption));
        var summaryIdleRow = historyDirection == 0 ? CaptureScopedSummaryAckIdleRow(estimate, cursor, recoveryPositions) : null;
        var admissionWindow = ownerBeforeAdmission is null ? null : Window.GetWindow(this);
        var reloadScheduled = _reloadTimer.IsEnabled;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        _scopedWritePending = true;
        if (historyDirection != 0) StartHistoryInput(prepared);
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // structural financial edit: full reload
        if (_inlineStagesOn && (IsScopedStageCommand(prepared.Adapter) || prepared.Adapter is SqlPositionOrderCommand ||
                prepared.Adapter is SqlSchema32NoteCommand color && (color.IsEstimateColorSelection || color.IsDirectEstimateColor)) &&
            (prepared.Adapter is not SqlStageRestoreCommand stage || stage.AffectsLiveContract(_contractId)))
        {
            void RequireStageReadback()
            {
                _stageReadbackRequired = true;
                RefreshInlineStagesSelectionButtons();
            }
            if (prepared.Adapter is (SqlPositionOrderCommand or SqlStageCreationCommand or SqlStageDeleteCommand) && ownerBeforeAdmission is not null)
            {
                // A reentrant view change can still refuse the command.
                // No FIFO admission means no stage readback is owed.
                var begin = displayAccepted;
                displayAccepted = () => { RequireStageReadback(); begin?.Invoke(); };
            }
            else RequireStageReadback();
        }
        SyncTotalsEditAvailability();

        string? failure = null;
        SqlWriteExecutionResult? confirmed = null;
        var unknown = false;
        var directConflict = false;
        var ownerRefused = false;
        var uncertainPaint = false;
        var rejectedPaint = false;
        try
        {
            var outcome = await DispatchScopedEstimateAsync(prepared, connectionString, nonce, cursor.ProtocolEpoch, ownerBeforeAdmission, displayAccepted,
                historyDirection==0 && systemFrame is not null && ReferenceEquals(systemFrame.Delta.SystemTransferWriter,prepared) ?
                    completion=>CaptureAdmittedSystemTransfer(systemFrame,prepared,completion,recovery) :
                historyDirection==0 && _visibleEstimateMode=="summary" && cellOutcome is not null &&
                    _supplierHandoffs.TryGetValue(prepared,out var supplier) ?
                    completion=>CaptureAdmittedSupplier(prepared,supplier,completion,recovery,cellOutcome) :
                historyDirection==0 && _visibleEstimateMode=="summary" && cellOutcome is not null && StandaloneSummaryGroupWriter(prepared) ?
                    completion=>CaptureAdmittedSummaryGroup(prepared,completion,recovery,cellOutcome) :
                field is not ("price" or "cost_price") || cellOutcome is null ? null :
                historyDirection==0 && _visibleEstimateMode == "materials" ? completion => CaptureAdmittedMaterialGroup(prepared, completion, recovery, cellOutcome) :
                discountImage is not null && (historyDirection==0 || checkedInverseBasis is not null) ?
                    completion => CaptureAdmittedDiscount(prepared, completion, recovery, cellOutcome, discountImage,checkedInverseBasis) : null,
                awaitingReconciliation: () =>
                {
                    uncertainPaint=true;
                    if(ScopedQueueIntentCurrent(prepared,connectionString,nonce,cursor.ProtocolEpoch))_serverConflict=true;
                    NotifyPendingCellOutcome(cellOutcome,PendingCellOutcome.Uncertain);
                }, rejectedBeforeDrain: () =>
                {
                    rejectedPaint = true;
                    NotifyPendingCellOutcome(cellOutcome, PendingCellOutcome.Rejected);
                });
            confirmed = outcome.Confirmed;
            unknown = outcome.Unknown;
            failure = outcome.Failure;
            directConflict = outcome.DirectConflict;
            ownerRefused = outcome.OwnerRefused;
            // Unlike provisional cell paint, this optional observer also sees an own receipt found by reconciliation.
            NotifyPendingCellOutcome(writeSettled, unknown ? PendingCellOutcome.Uncertain :
                confirmed is not null ? PendingCellOutcome.Confirmed : PendingCellOutcome.Rejected);
        }
        finally
        {
            if(!uncertainPaint || !unknown && confirmed is null)
                if(!rejectedPaint) NotifyPendingCellOutcome(cellOutcome, unknown ? PendingCellOutcome.Uncertain :
                    confirmed is not null ? PendingCellOutcome.Confirmed : PendingCellOutcome.Rejected);
            _scopedWritePending = false;
            var remaining = Interlocked.Decrement(ref _pendingWrites);
            if (ownerRefused)
            {
                // No FIFO ticket was reserved. Keep the original input, but
                // do not impose a SQL conflict/readback barrier on a new owner.
                _cellRecovery.RecordFailure(recovery, false, failure);
                if (reloadScheduled) _reloadTimer.Start();
                if (remaining == 0 && !_detached && IsLoaded && IsVisible &&
                    ReferenceEquals(admissionWindow, Window.GetWindow(this)) &&
                    ReferenceEquals(estimate, _estimate) &&
                    ScopedQueueIntentCurrent(prepared, connectionString, nonce, cursor.ProtocolEpoch))
                    SetStatus(failure!, true);
            }
            else if (remaining == 0)
            {
                if (confirmed is not null)
                {
                    RecordScopedFinancialHistory(prepared, confirmed, historyDirection, historySource: historySource, totalsInput: totalsInput,recovered:uncertainPaint);
                    _saveAwaitingReadback = true;
                    _saveError = null;
                    SyncTotalsEditAvailability();
                }
                else
                {
                    _saveError = failure ?? caption + ": запись не применена";
                    // Only a proved direct CAS or supplier membership refusal of this exact inverse
                    // retires its local history. A fence or unknown COMMIT is not a conflict.
                    if (!unknown && directConflict && historySource is not null &&
                        ScopedQueueIntentCurrent(prepared, connectionString, nonce, cursor.ProtocolEpoch) &&
                        history.Count != 0 && ReferenceEquals(history[^1].Command, historySource))
                    {
                        ClearScopedEstimateHistory();
                        _saveError = "Данные изменил другой сотрудник. Отмена или повтор не выполнены, история сброшена.";
                    }
                    if (unknown) _scopedUnresolved = new(prepared, recovery, historyDirection, HistorySource: historySource);
                    else _cellRecovery.RecordFailure(recovery, unknown, _saveError);
                    _serverConflict = true;
                    _saveAwaitingReadback = true;
                    SetStatus("Ошибка: " + _saveError, true);
                    _reloadTimer.Start(); // authoritative readback only; never replay
                }
            }
        }

        if (CollectDiscountNoteAfter(prepared)) { UpdateUndoButtons(); return; }
        if (confirmed is null) { UpdateUndoButtons(); return; }
        // A delayed/reconciled commit follows exactly the same publication
        // check as an immediate receipt. Keep the receipt if reload is deferred.
        if (summaryIdleRow is not null && _scopedConfirmedReadback is { } acknowledged &&
            ReferenceEquals(acknowledged.Command, prepared))
        {
            bool SameAcknowledgement() => _scopedConfirmedReadback is { } current &&
                ReferenceEquals(current.Command, acknowledged.Command) &&
                ReferenceEquals(current.Receipt, acknowledged.Receipt);
            // Let CellEditEnding's Loaded continuation finish before the
            // reload checks active editors. This is a Dispatcher turn, not a timer wait.
            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (SameAcknowledgement()) summaryIdleRow();
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (OperationCanceledException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return; // window teardown cannot turn a confirmed write into a failed save
            }
            if (!SameAcknowledgement()) { UpdateUndoButtons(); return; }
            if (_reloadCancellation is not null)
            {
                // Don't supersede an in-flight read. It may have started before
                // this acknowledgement, so retain the ordinary recovery watchdog.
                _reloadTimer.Start();
                UpdateUndoButtons();
                return;
            }
        }
        using (prepared.Adapter is SqlStandaloneTrashRestoreCommand restore && !restore.AffectsLiveContract(_contractId)
            ? StartupTrace.LiveMeasure("live_ui_trash_restore_anchor_reload") : null)
        using (trace?.Phase("identity_qty_readback"))
            await ReloadDocumentAsync();
        trace?.Sample(_scopedConfirmedReadback is null && !_saveAwaitingReadback ? "identity_qty_readback_idle" : "identity_qty_readback_pending");
        if (_scopedConfirmedReadback is not null) _reloadTimer.Start();
        UpdateUndoButtons();
    }

    // Both the single/batched financial route and the inline cell burst
    // must belong to this editor before any FIFO ticket is reserved.
    private bool ScopedQueueIntentCurrent(SqlWritePreparedCommand prepared, string connectionString, string nonce, Guid epoch) =>
        _scopedReadNonce == nonce && _sqlConnectionString == connectionString &&
        _scopedCursor is { IsPartial: false } cursor && cursor.ProtocolEpoch == epoch &&
        prepared.Intent.ClientSessionId == _scopedSession && prepared.Intent.ProtocolEpoch == epoch;

    private ContractCellSaveQueue GetOrCreateScopedQueue(string connectionString, Guid epoch) =>
        _scopedQueue ??= new ContractCellSaveQueue(new SqlWriteQueueMode(
            _scopedSession, epoch,
            submitted =>
            {
                using var worker = IdentityQuantityTrace(submitted)?.Phase("identity_qty_execute_prepared");
                return Task.FromResult(SqlWriteExecutor.ExecutePrepared(connectionString, submitted));
            }));

    private sealed record ScopedDispatchOutcome(SqlWriteExecutionResult? Confirmed, bool Unknown, string? Failure,
        bool DirectConflict = false, bool OwnerRefused = false);

    private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync(SqlWritePreparedCommand prepared,
        string connectionString, string nonce, Guid epoch, Func<bool>? ownerBeforeAdmission = null, Action? displayAccepted = null,
        Action<Task<ContractCellSaveQueue.Receipt>>? admitted = null,Action? awaitingReconciliation=null, Action? rejectedBeforeDrain=null)
    {
        var trace = IdentityQuantityTrace(prepared);
        using var dispatch = trace?.Phase("identity_qty_dispatch");
        string? failure = null;
        SqlWriteExecutionResult? confirmed = null;
        var unknown = false;
        var directConflict = false;
        try
        {
            // UI status and edit-availability changes in the handoff can run
            // synchronous callbacks. Refuse stale owners before taking a FIFO
            // ticket; after admission only the receipt/journal decides the outcome.
            if (ownerBeforeAdmission?.Invoke() == false)
            {
                trace?.Sample("identity_qty_owner_refused_admission");
                return new(null, false, "Команда не отправлена: смета или выделение изменились.", OwnerRefused: true);
            }
            if (!ScopedQueueIntentCurrent(prepared, connectionString, nonce, epoch))
            {
                trace?.Sample("identity_qty_owner_refused_intent");
                return new(null, false, "Правка не отправлена: контекст очереди S-01 изменился.");
            }
            // Keep the local reference: tab unload may drop the field while
            // this exact command is still in the shared FIFO.
            var queue = GetOrCreateScopedQueue(connectionString, epoch);
            using var reserve = trace?.Phase("identity_qty_reserve");
            var reservation = _scopedOrder.Reserve();
            Task<ContractCellSaveQueue.Receipt> completion;
            try
            {
                reserve?.Dispose();
                using var enqueue = trace?.Phase("identity_qty_enqueue");
                completion = queue.EnqueueScoped(prepared, reservation);
            }
            catch
            {
                // Release only an unused ticket; a transferred ticket belongs
                // to the FIFO. Failure before transfer cannot be a lost COMMIT.
                unknown = reservation.HasQueueAdmission;
                reservation.DiscardIfUnused();
                throw;
            }
            unknown = true; // an admitted task may have reached SQL
            using var publish = trace?.Phase("identity_qty_publish_admission");
            try { displayAccepted?.Invoke(); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            try { admitted?.Invoke(completion); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            publish?.Dispose();
            using var wait = trace?.Phase("identity_qty_receipt_wait");
            var receipt = await completion;
            Withdraw();
            wait?.Dispose();

            var execution = receipt.ScopedResult;
            unknown = receipt.RequiresScopedReconciliation(_scopedSession, prepared.Intent);
            trace?.Sample(unknown ? "identity_qty_receipt_unknown" : receipt.Saved ? "identity_qty_receipt_saved" : "identity_qty_receipt_not_saved");
            directConflict = !unknown && execution is { State: SqlWriteExecutionState.Rejected, Conflict: not null } &&
                SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, prepared.Intent, execution, journalOnly: false);
            directConflict |= !unknown && execution is { State: SqlWriteExecutionState.Rejected, Conflict: null } &&
                prepared.Adapter is SqlProcurementFieldCommand { MaterialSupplierTransition: not null } &&
                execution.ErrorType == nameof(SqlCostGroupOriginal.SupplierTransition.BeforeInverseMembershipChangedException) &&
                SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, prepared.Intent, execution, journalOnly: false);
            // Retire the unknown visual result immediately, even while the
            // journal/fence query or queue drain is waiting on the server.
            if(unknown)
                try { awaitingReconciliation?.Invoke(); }
                catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
            else if (!receipt.Saved)
                try { rejectedBeforeDrain?.Invoke(); }
                catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
            // An explicit FIFO refusal has no SQL dispatch and no possible
            // COMMIT. Preserve the entered input without inserting a fence.
            // Retire a failed queue even if journal reconciliation later fails.
            using var drain = trace?.Phase("identity_qty_drain");
            if (!receipt.Saved || unknown)
            {
                await queue.SealScopedAndDrainAsync();
                if (ReferenceEquals(_scopedQueue, queue)) _scopedQueue = null;
            }
            else await queue.WhenIdleAsync();
            drain?.Dispose();
            if (unknown)
            {
                using var reconcile = trace?.Phase("identity_qty_reconcile");
                // Journal lookup/fence only; a possible COMMIT is never replayed.
                execution = await Task.Run(() =>
                    SqlWriteExecutor.ReconcileOwnedSchema32(connectionString, nonce, prepared));
                unknown = !SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, prepared.Intent, execution, journalOnly: true) &&
                    !SqlWriteReceipt.IsConfirmed(_scopedSession, prepared.Intent, execution);
            }
            if (!unknown && execution is not null &&
                SqlWriteReceipt.IsConfirmed(_scopedSession, prepared.Intent, execution))
                confirmed = execution;
            else
                failure = receipt.Error ?? "SQL Server не подтвердил запись.";
        }
        catch (Exception ex) { Withdraw(); failure = ex.Message; }
        return new(confirmed, unknown, failure, directConflict);

        void Withdraw()
        {
            try { if (admitted is not null) RetireStandaloneMoney(prepared); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
    }

    private bool VerifyScopedFinancialReadback(EstimateLoad loaded, bool scopedContinuation)
    {
        TraceRequiredReadback(scopedContinuation?"verify_enter_continuation":"verify_enter_discontinuity");
        PublishScopedAreaReadback(loaded.Area);
        bool CurrentGroupProof(SummaryGroupReceiptProof proof)=>scopedContinuation && ReferenceEquals(proof.Cursor,loaded.ScopedCursor) &&
            proof.Owner==loaded.StructureIdentity && proof.Session==_scopedSession && proof.Nonce==_scopedReadNonce &&
            ReferenceEquals(proof.Numbers,loaded.Cells?.Numbers);
        if (_scopedCellReadbacks.Count != 0)
        {
            var groupTerminal=loaded.SummaryGroupProof is {} group && CurrentGroupProof(group) ? group.Writes
                .GroupBy(w=>w.Receipt.Changes[0].Target).Select(w=>w.Last()).ToArray():null;
            var exactSummaryGroups=groupTerminal is not null && groupTerminal.Length==_scopedCellReadbacks.Count && groupTerminal.All(w=>
                _scopedCellReadbacks.TryGetValue(w.Receipt.Changes[0].Target,out var held) &&
                ReferenceEquals(w.Adapter,held.Adapter) && ReferenceEquals(w.Receipt,held.Receipt));
            var exactPaletteFifo=loaded.VerifiedPaletteFifo is {Length:>0} paletteFifo &&
                paletteFifo.Length==_scopedCellReadbacks.Count && paletteFifo.All(w=>
                    _scopedCellReadbacks.TryGetValue(w.Receipt.Changes[0].Target,out var held) &&
                    ReferenceEquals(w.Adapter,held.Adapter) && ReferenceEquals(w.Receipt,held.Receipt));
            var matches = scopedContinuation && loaded.ScopedCursor?.ProtocolEpoch == _scopedCellReadbackEpoch &&
                (loaded.ParentExpenseReadback is not { } parent || parent.Writes.Length == _scopedCellReadbacks.Count &&
                    parent.Writes.All(w => w.Receipt.Changes is [var delta] &&
                        _scopedCellReadbacks.TryGetValue(delta.Target,out var cell) &&
                        ReferenceEquals(w.Adapter,cell.Adapter) && ReferenceEquals(w.Receipt,cell.Receipt))) &&
                (exactPaletteFifo || _scopedCellReadbacks.Values.All(cell => cell.Adapter is SqlSchema32NoteCommand {IsIndependentEstimatePalette:true}
                    ? ReferenceEquals(loaded.VerifiedPaletteReceipt,cell.Receipt)
                    : cell.Adapter is SqlEstimateIdentityCommand or SqlFinancialGraphCommand
                    ? loaded.IdentityBurstProof?.Contains(cell.Receipt.OperationId) == true
                    : cell.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true}
                    ? loaded.MaterialNoteReadbackOperation==cell.Receipt.OperationId || loaded.MaterialNoteBurstProof?.Contains(cell.Receipt.OperationId)==true ||
                        loaded.IdentityBurstProof?.Contains(cell.Receipt.OperationId)==true || ReferenceEquals(cell.Receipt,loaded.VerifiedNoteBeforeText)
                    : cell.Adapter is SqlProcurementFieldCommand {IsMaterialInvoiceFact:true} ? loaded.InvoiceTailReadback==cell.Receipt.OperationId
                    : cell.Adapter is SqlMaterialSupplierCreateCommand ? loaded.FirstSupplierBurstProof?.Contains(cell.Receipt.OperationId) == true
                    : cell.Adapter is SqlTotalsArticleCommand article
                    ? (loaded.ParentExpenseReadback?.Original ?? loaded.VerifiedMixedRootRead?.Original ?? loaded.VerifiedHeaderSeries ?? (article.RequiresParentSeriesProof ? null : loaded.ArticleOriginal)) is { } observed && article.MatchesIndependentArticle(cell.Receipt, observed)
                    : (cell.Adapter is not SqlPurchasePriceKeyCommand { HasDisplayedGroup: true } ||
                        loaded.EstimatePurchasePairProof == cell.Receipt.OperationId ||
                        exactSummaryGroups && (cell.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryNumericGroup:true} or
                            SqlPurchasePriceKeyCommand {IsIndependentEstimateNumericGroup:true})) &&
                        (cell.Adapter is SqlPurchasePriceKeyCommand { IsPreparedBulkEstimate: true }
                            ? ReferenceEquals(loaded.VerifiedBulkGroup,cell.Receipt) ||
                                exactSummaryGroups && cell.Adapter is SqlPurchasePriceKeyCommand {IsIndependentEstimateNumericGroup:true}
                            : cell.Adapter is SqlSchema32NoteCommand && loaded.IdentityBurstProof?.Contains(cell.Receipt.OperationId)==true ||
                              ReferenceEquals(cell.Receipt,loaded.VerifiedNumberBeforeText) || ReferenceEquals(cell.Receipt,loaded.VerifiedNoteBeforeText) ||
                              exactSummaryGroups && (cell.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryNumericGroup:true} or
                                  SqlPurchasePriceKeyCommand {IsIndependentEstimateNumericGroup:true}) ||
                              exactSummaryGroups && loaded.SummaryGroupProof?.MaterialsScalars==true &&
                                  cell.Adapter is SqlPurchasePriceKeyCommand {IsIndependentMaterialsLaneScalar:true} ||
                              cell.Adapter is SqlPurchasePriceKeyCommand {IsIndependentMaterialsLaneScalar:true,IsDirectExistingMaterialsPrice:true} &&
                                  loaded.MaterialFactMarkupReadbackOperation==cell.Receipt.OperationId ||
                              loaded.Cells is { } burstCells && burstCells.MatchesReceipt(cell.Adapter, cell.Receipt))));
            TraceRequiredReadback(matches?"verify_fifo_exact":"verify_fifo_refused",forced:true);
            _scopedCellReadbacks.Clear();
            _scopedCellReadbackEpoch = null;
            if (!matches)
                return RejectScopedHistoryReadback("Ячейки подтверждены журналом, но текущие данные отличаются. Обновите документ.");
        }
        if (_scopedStageReadbacks.Count != 0)
        {
            var matches = scopedContinuation && loaded.StageBurstReadback == true;
            TraceRequiredReadback(matches?"verify_stages_exact":"verify_stages_refused",forced:true);
            _scopedStageReadbacks.Clear();
            if (!matches)
                return RejectScopedHistoryReadback("Записи этапов подтверждены журналом, но текущие данные отличаются. Обновите документ.");
        }
        if (_scopedConfirmedReadback is not { } pending) return true;
        TraceRequiredReadback("verify_single_"+pending.Command.Adapter.GetType().Name,forced:true);
        if(pending.Command.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true})
            TraceRequiredReadback(loaded.SummaryIndependentWorkReadbackOperation==pending.Receipt.OperationId?
                "verify_summary_work_native_exact":"verify_summary_work_native_missing",forced:true);
        if (pending.Command.Adapter is SqlAreaBySystemCommand)
        {
            _scopedConfirmedReadback = null;
            return SettleScopedAreaReadback(pending.Command, pending.HistoryOwnerCurrent, scopedContinuation) ||
                RejectScopedHistoryReadback("Свёртка м² подтверждена журналом, но текущий состав отличается. Обновите КП.",
                    clearHistory: pending.HistoryOwnerCurrent || !scopedContinuation);
        }
        bool Matches(SqlWriteAppliedChange change)
        {
            if (pending.Command.Adapter is SqlSchema32NoteCommand {IsIndependentEstimatePalette:true})
                return ReferenceEquals(loaded.VerifiedPaletteReceipt,pending.Receipt);
            if (pending.Command.Adapter is SqlSchema32NoteCommand { IsMaterialNote: true })
                return loaded.MaterialNoteReadbackOperation == pending.Command.Intent.OperationId;
            if (pending.Command.Adapter is SqlSchema32NoteCommand text &&
                (text.IsDirectEstimateTextReadback || text.IsDirectEstimateColor))
                return loaded.Cells?.MatchesEstimateTextReceipt(text, pending.Receipt) == true;
            if (pending.Command.Adapter is SqlSchema32NoteCommand)
                return loaded.Cells?.Matches(change) == true;
            if (pending.Command.Adapter is ContractHeaderCommand)
                return loaded.ContractHeaderReadbackOperation == pending.Command.Intent.OperationId;
            if (pending.Command.Adapter is SqlServerWorkspace.SqlContractLockCommand)
                return MatchesScopedStructuralChange(loaded, change);
            if (pending.Command.Adapter is SqlMixedCellWriteCommand {IsOwnedSummaryWorkbook:true} ||
                pending.Command.Adapter is SqlEstimateIdentityCommand or SqlProcurementFieldCommand or SqlMaterialSupplierCreateCommand or SqlMaterialComponentUnitCommand or SqlSectionRenameCommand or SqlSectionOrderCommand or SqlPositionOrderCommand or SqlPositionIndentCommand or SqlPositionTransferCommand or SqlPositionToSectionCommand or SqlRootPositionInsertCommand or SqlExcelAppendCommand or SqlTrashForgetCommand or SqlStandaloneTrashRestoreCommand or SqlEmptyDopTrashRestoreCommand or SqlSystemSmrTransferCommand ||
                IsScopedStageCommand(pending.Command.Adapter))
                return MatchesScopedStructuralChange(loaded,change);
            if (pending.HistoryOwnerCurrent && pending.Command.Adapter is SqlTotalsArticleCommand { IsDirectOwnInverse:true } directArticle &&
                SqlTotalsArticlePolicy.TryFindMixedRootArticle(change.Target.Field,out _))
            {
                // The plain inverse still requires its existing dedicated read.
                // A company inverse may use this exact parent publication, or
                // its previously admitted canonical full-reader fallback.
                if(directArticle.IsIndependentArticle(change.Target.Field))
                    return loaded.DirectArticleInverseOperation==pending.Command.Intent.OperationId;
                if(directArticle.CanReadOwnArticle(change.Target.Field) &&
                    loaded.DirectArticleInverseOperation==pending.Command.Intent.OperationId) return true;
            }
            if (loaded.ArticleOriginal is not { } articles || articles.ContractId != _contractId ||
                change.Target.Entity != SqlWriteEntity.Contract || change.Target.Id != articles.ContractId) return false;
            if (pending.Command.Adapter is SqlTotalsArticleCommand articleCommand &&
                !articleCommand.MatchesReadbackOwner(articles)) return false;
            if (pending.Command.Adapter is SqlSmrModeCommand modeCommand)
                return loaded.ModeOriginal is { } nativeMode ? modeCommand.MatchesPublishedMode(nativeMode,articles,change) :
                    change.Target.Field == "smr_mode" && modeCommand.MatchesReadbackOwner(articles) && change.After.Equals(articles.SmrMode);
            if (pending.Command.Adapter is not SqlTotalsArticleCommand) return false;
            if (change.Target == articles.TransportNoteTarget) return change.After.Equals(articles.TransportNote);
            return SqlTotalsArticlePolicy.TryFind(change.Target.Field, out var article) &&
                change.After.Equals(articles.Value(article));
        }
        _scopedConfirmedReadback = null;
        if (pending.Command.Adapter is SqlProcurementFieldCommand { MaterialSupplierTransition: not null })
        {
            if (scopedContinuation && loaded.ScopedCursor?.ProtocolEpoch == pending.Command.Intent.ProtocolEpoch)
            {
                _saveAwaitingReadback = false;
                if(loaded.AddressedCostReadback is {Materials:{} material,Source.Materials.SupplierPublication:{} marker} &&
                    ReferenceEquals(marker.Command,pending.Command.Adapter) && ReferenceEquals(marker.Receipt,pending.Receipt) &&
                    _materialsSupplierPublication is null && ReferenceEquals(_materialsData,material.Data) &&
                    ReferenceEquals(_scopedMaterialsCursor,material.Cursor))
                    return true;
                SetStatus("Запись подтверждена SQL; состав групп будет сверён во вкладке «Материалы».", false);
                // SetDocument normally starts the Materials read. The
                // existing idle owner handles an abandoned/superseded load.
                return true;
            }
            _materialsSupplierPublication = null;
            return RejectScopedHistoryReadback("Не подтверждено поколение данных после записи поставщика.");
        }
        if (scopedContinuation && loaded.ScopedCursor?.ProtocolEpoch == pending.Command.Intent.ProtocolEpoch &&
            (pending.Command.Adapter is SqlSystemCopyCommand
                ? loaded.SystemCopyReadbackOperation == pending.Receipt.OperationId
                : pending.Command.Adapter is SqlSectionCreateCommand
                ? loaded.CreatedSystem?.Matches(loaded.Estimate, pending.Receipt, pending.Command.Intent.OperationId) == true
                : pending.Command.Adapter is SqlServerRateTransfer.OwnedCommand
                ? loaded.RateTransferReadbackOperation == pending.Receipt.OperationId
                : pending.Command.Adapter is SqlContractDiscountCommand discountCommand
                ? loaded.DiscountOriginal is { } discount && discount.ContractId == _contractId &&
                    discountCommand.MatchesReadback(discount, pending.Receipt)
                : pending.Command.Adapter is SqlFinancialGraphCommand financial
                    ? financial.IsAddressedFinancialRoot
                        ? loaded.FinancialRootHistoryOperation==pending.Receipt.OperationId
                        : financial.IsAddressedLinkedSale && loaded.LinkedSaleHistoryOperation==pending.Receipt.OperationId ||
                            (loaded.Financial ?? loaded.HistoricalKpSale) is { } currentFinancial && financial.MatchesReadback(currentFinancial.Original)
                : pending.Command.Adapter is SqlPurchasePriceKeyCommand number
                    ? number.IsPreparedBulkEstimate ? ReferenceEquals(loaded.VerifiedBulkGroup,pending.Receipt) :
                        number.IsOwnedSummarySupplierWorkCost
                        ? loaded.SummarySupplierWorkCostReadbackOperation == pending.Receipt.OperationId
                        : number.IsIndependentSummaryWork
                        ? loaded.SummaryIndependentWorkReadbackOperation == pending.Receipt.OperationId
                        : (number.IsIndependentSummaryMaterialPriceGroup || number.IsIndependentEstimateNumericGroup) && pending.HistoryOwnerCurrent && OrdinaryEstimateMoneyOwner
                        ? loaded.SummaryGroupProof is {Writes:[var materialGroup]} materialProof && CurrentGroupProof(materialProof) &&
                            ReferenceEquals(materialGroup.Adapter,number) && ReferenceEquals(materialGroup.Receipt,pending.Receipt)
                        : number.HasMaterialFactMarkupDependency
                        ? loaded.MaterialFactMarkupReadbackOperation == pending.Receipt.OperationId
                        : loaded.Cells is { } cells && number.MatchesOwnedReadback(pending.Receipt, cells.Numbers) &&
                            (!pending.HistoryOwnerCurrent || number.OwnedSummarySystemWorkId is null ||
                                loaded.SummaryGroupProof is {Writes:[var inverse]} groupUndo && CurrentGroupProof(groupUndo) &&
                                ReferenceEquals(inverse.Adapter,number) && ReferenceEquals(inverse.Receipt,pending.Receipt))
                    : pending.Receipt.Changes.All(Matches)))
        {
            if (pending.HistoryOwnerCurrent && pending.Command.Adapter is SqlSectionCreateCommand { ReplacesId:long oldSystem } &&
                loaded.CreatedSystem is {} created) RecordReplayId(_sectionReplayIds,oldSystem,created.Id);
            if (pending.HistoryOwnerCurrent && pending.Command.Adapter is SqlRootPositionInsertCommand { ReplacesBlank:long oldRow } &&
                loaded.CreatedPosition is long row && row>0) RecordReplayId(_blankReplayIds,oldRow,row);
            if (_historyInput is { } input && ReferenceEquals(input.Command, pending.Command))
                input.Verified = true;
            if (pending.Command.Adapter is SqlStageDeleteCommand { IsEmptyRest: true } or SqlStageRestoreCommand or SqlStandaloneTrashRestoreCommand or SqlEmptyDopTrashRestoreCommand &&
                Window.GetWindow(this) is MainWindow shell)
                shell.NotifyScopedTrashCaches(pending.Command.Adapter, this);
            return true;
        }
        // The receipt still proves the original commit. A later peer change
        // or missing authoritative target is not a reason to replay it.
        if (scopedContinuation && loaded.ScopedCursor?.ProtocolEpoch == pending.Command.Intent.ProtocolEpoch &&
            pending.Command.Adapter is (SqlStageDeleteCommand { IsEmptyRest: true } or SqlStageRestoreCommand { IsEmptyRestRestore: true }) &&
            Window.GetWindow(this) is MainWindow stageShell)
            stageShell.NotifyScopedTrashCaches(pending.Command.Adapter, this);
        return RejectScopedHistoryReadback("Запись подтверждена журналом, но текущие данные отличаются. Обновите документ.",
            clearHistory: !IsScopedHistoryNeutral(pending.Command.Adapter) &&
                (pending.HistoryOwnerCurrent || !scopedContinuation ||
                    loaded.ScopedCursor?.ProtocolEpoch != pending.Command.Intent.ProtocolEpoch));
    }

    private bool RejectScopedHistoryReadback(string message, bool clearHistory = true)
    {
        // Do not offer an inverse of a superseded or unproved publication.
        // An unrelated peer edit that leaves all our targets intact is not a barrier.
        TraceRequiredReadback("verify_history_rejected",forced:true);
        if (clearHistory) ClearScopedEstimateHistory();
        _saveError = message;
        _saveAwaitingReadback = true;
        _serverConflict = true;
        UpdateUndoButtons();
        SetStatus(_saveError, true);
        return false;
    }
}
