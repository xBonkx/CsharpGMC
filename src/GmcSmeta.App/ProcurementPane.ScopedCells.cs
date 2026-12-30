using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    private readonly string? _scopedBuyNonce;
    private SqlServerProcurement.ScopedBuySnapshot? _scopedBuySnapshot;
    // Keep only the last observed watermark across detach/failed refresh;
    // the full projection cursor must not advance after a sparse ACK.
    private SqlWriteFeedCursor? _scopedBuyHistoryCursor;
    private SqlServerProcurement.BuyEditScope? _lastBuyEditScope;
    private bool _preparingSparseBuy;
    private readonly Guid _scopedBuySession = Guid.NewGuid();
    private readonly OrderedWriteGate _scopedBuyOrder = new();
    private sealed record ScopedBuyDetailDraft(int ContractId, long PositionId, string Text);
    private sealed record ScopedBuyPending(SqlWritePreparedCommand Command, SqlWriteFeedCursor Cursor,
        Window Owner, int Direction = 0, SqlWriteExecutionResult? Result = null, ScopedBuyHistory? HistorySource = null,
        bool Inline = false, int InlineVisit = 0, bool JournalRecovery = false,
        long SelectionVersion = 0, DataGridCellInfo SelectionAnchor = default, SqlServerProcurement.BuyEditScope? ReviewedRows = null,
        ScopedBuyDetailDraft? DetailDraft = null, string? RecoveryInput = null);
    private sealed record ScopedBuyHistory(SqlWritePreparedCommand Command, SqlWriteExecutionResult Result,
        SqlWriteFeedCursor Cursor, SqlServerProcurement.BuyEditScope? ReviewedRows,
        SqlServerProcurement.OwnedFirstReceipt.Acknowledgement? FirstReceipt = null);
    private readonly List<ScopedBuyHistory> _scopedBuyUndo = new();
    private readonly List<ScopedBuyHistory> _scopedBuyRedo = new();
    private ScopedBuyPending? _pendingScopedBuy;
    // Keep at most one independent cell's original intent while the first
    // write owns the SQL queue. It is not a second outstanding SQL operation.
    private sealed record DeferredScopedBuyInline(SqlWritePreparedCommand Predecessor,
        SqlProcurementFieldOriginal Original, SqlWritePreparedCommand Command, string Input, int Attachment, int Visit, bool PredecessorVerified = false);
    private DeferredScopedBuyInline? _deferredScopedBuyInline;
    private SqlWritePreparedCommand? _scopedBuyInlineEditorAfter;
    private bool _awaitingScopedBuyInlineAck;
    private IDisposable? _scopedBuyAncestorCloseGuard;
    internal bool HasPendingScopedBuyOutcome => _pendingScopedBuy is not null;

    private bool HasPublishedBuySnapshot => _scopedBuyNonce is null ? !string.IsNullOrEmpty(_revision) : _scopedBuySnapshot is not null;
    private bool CanStartScopedBuyAction => _scopedBuyNonce is not null && IsLoaded && IsVisible && IsEnabled &&
        !_batchBusy && !_buyFilterPending && !_needsReloadAfterAttach && _pendingScopedBuy is null &&
        _ordinaryReloadCancellation is null && _snapshotDay == DateTime.Today;
    private bool CanStartScopedBuyCell => CanStartScopedBuyAction &&
        _scopedBuySnapshot is { Originals.Count: > 0 };
    private bool CanStartScopedExtraDeletion => CanStartScopedBuyAction &&
        _scopedBuySnapshot is { WriteScope: true, ProjectionAdmitted: true } &&
        !GridEditInteraction.HasPendingEdit(BuyGrid);

    private bool CanOpenDeferredScopedBuyInline => _awaitingScopedBuyInlineAck && _deferredScopedBuyInline is null &&
        _pendingScopedBuy is { Inline: true } pending && pending.InlineVisit == _controlExportVisibilityGeneration && IsLoaded && IsVisible && IsEnabled &&
        !_buyFilterPending && !_needsReloadAfterAttach && _ordinaryReloadCancellation is null &&
        _snapshotDay == DateTime.Today && _scopedBuySnapshot is { Originals.Count: > 0 };

    private bool IsIndependentScopedBuyInline(long positionId, ScopedBuyPending pending) =>
        pending.Inline && pending.Command.Adapter is SqlProcurementFieldCommand scalar &&
        scalar.PositionIds.Count() == 1 && positionId != scalar.PositionIds.Single();

    private bool CanCaptureDeferredScopedBuyInline(long positionId) =>
        _pendingScopedBuy is { } pending && _deferredScopedBuyInline is null &&
        IsIndependentScopedBuyInline(positionId, pending) &&
        // Only a cell already admitted while ACK was in flight may finish
        // capturing its draft after an unknown result. New edits stay fenced.
        (CanOpenDeferredScopedBuyInline || ReferenceEquals(_scopedBuyInlineEditorAfter, pending.Command));

    private bool TryGetScopedBuyOriginal(ProcurementPreviewRow row, string field, out SqlProcurementFieldOriginal? original,
        bool allowDeferredInline = false)
    {
        original = null;
        var finishingDeferredEditor = allowDeferredInline &&
            (CanCaptureDeferredScopedBuyInline(row.PositionId) ||
             _pendingScopedBuy is null && _scopedBuyInlineEditorAfter is not null);
        if (!(CanStartScopedBuyCell || finishingDeferredEditor) || !CurrentBuyingRow(row) ||
            _scopedBuySnapshot is not { } basis) return false;
        SqlProcurementField? column = field switch
        {
            "cost_price" => SqlProcurementField.FactCost,
            "note" => SqlProcurementField.Note,
            "order_ref" => SqlProcurementField.OrderRef,
            "due_date" => SqlProcurementField.DueDate,
            "stage" => SqlProcurementField.Stage,
            "supplier" => SqlProcurementField.Supplier,
            "invoice_ref" => SqlProcurementField.InvoiceRef,
            _ => null
        };
        return column is { } f && basis.Originals.TryGetValue((row.PositionId, f), out original);
    }

    private bool CanStartLinkedNoteCell => CanStartScopedBuyAction &&
        _scopedBuySnapshot is { LinkedNoteOriginals.Count: > 0 };

    private bool TryGetLinkedNoteOriginal(ProcurementPreviewRow row, string field,
        out SqlServerProcurement.LinkedNoteOriginal? original)
    {
        original = null;
        return field == "note" && CanStartLinkedNoteCell && CurrentBuyingRow(row) &&
            _scopedBuySnapshot is { } basis &&
            basis.LinkedNoteOriginals.TryGetValue(row.PositionId, out original) &&
            original.Nonce == _scopedBuyNonce && ReferenceEquals(original.Row, row.SnapshotRow);
    }

    private bool TrySubmitLinkedNote(SqlServerProcurement.LinkedNoteOriginal original, string input)
    {
        if (!CanStartLinkedNoteCell || _scopedBuySnapshot is not { } basis) return false;
        var command = SqlServerProcurement.OwnedLinkedNoteCreate.Prepare(_scopedBuyNonce!, basis,
            original, Guid.NewGuid(), _scopedBuySession, input);
        return command is null || SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis);
    }

    private void UpdateScopedBuyGrid()
    {
        if (_scopedBuyNonce is not null)
        {
            BuyGrid.IsReadOnly = !CanOpenDeferredScopedBuyInline && _scopedBuyInlineEditorAfter is null &&
                (_batchBusy || _pendingScopedBuy is not null ||
                 _scopedBuySnapshot is not ({ Originals.Count: > 0 } or { LinkedNoteOriginals.Count: > 0 }));
            UpdateScopedSupplierButton();
            UpdateScopedBuyDetailControls();
            RequestOwnHistoryToolbarUpdate();
        }
    }

    private bool TrySubmitScopedBuyCell(SqlProcurementFieldOriginal original, string input) =>
        TryPrepareScopedBuyCell(original, input, inline: true, predecessor: null);

    private bool TryDeferScopedBuyInline(SqlProcurementFieldOriginal original, string input,
        SqlWritePreparedCommand predecessor)
    {
        if (!ReferenceEquals(predecessor, _scopedBuyInlineEditorAfter)) return false;
        if (_pendingScopedBuy is { JournalRecovery: true } pending &&
            ReferenceEquals(predecessor, pending.Command))
        {
            QueueUnsentScopedBuyInline(original, input, "Исход первой записи потребовал сверки.");
            return true;
        }
        if (_pendingScopedBuy is not null)
            return TryPrepareScopedBuyCell(original, input, inline: true, predecessor: predecessor);
        // A terminal refusal can settle the first operation while WPF still
        // has the successor open. Leave that cell as a copyable, unsent draft.
        RecoverUnsentScopedBuyInline(original, input, "Первая запись завершилась до приёма второй правки.");
        return true;
    }

    private bool TryPrepareScopedBuyCell(SqlProcurementFieldOriginal original, string input, bool inline,
        SqlWritePreparedCommand? predecessor, ScopedBuyDetailDraft? detailDraft = null)
    {
        if (!(predecessor is null ? CanStartScopedBuyCell :
                CanCaptureDeferredScopedBuyInline(original.PositionId) &&
                ReferenceEquals(predecessor, _pendingScopedBuy?.Command)) ||
            _scopedBuySnapshot is not { } basis ||
            !basis.Originals.TryGetValue((original.PositionId, original.Field), out var displayed) ||
            !ReferenceEquals(original, displayed) || basis.Cursor.ProtocolEpoch != original.ProtocolEpoch ||
            !IsLoaded) return false;
        try
        {
            SqlProcurementFieldCommand command;
            if (original.Field == SqlProcurementField.Supplier)
            {
                if (!SqlSupplierChoice.TryResolveDirectoryName(basis.Suppliers, input, out var choice))
                {
                    if (predecessor is not null)
                        throw new InvalidOperationException("Дождитесь сверки первой записи перед назначением нового поставщика.");
                    return SubmitScopedBuySupplierName([original], input, basis, inline);
                }
                command = SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(_scopedBuyNonce!, [original],
                    Guid.NewGuid(), _scopedBuySession, choice, Guid.NewGuid());
            }
            else command = SqlProcurementFieldCommand.CreateOwnedSchema32(_scopedBuyNonce!, original,
                Guid.NewGuid(), _scopedBuySession, input, _snapshotDay);
            if (predecessor is null) return SubmitScopedBuyCommand(command, basis, inline: inline, reviewedEdit: true, detailDraft: detailDraft);
            if (command.Intent.Changes.All(c => c.Expected.Equals(c.Desired))) return true;
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            if (prepared.DomainScope.ConflictsWith(predecessor.DomainScope))
            {
                SetStatus("Правка затрагивает те же данные. Дождитесь сверки первой записи.");
                return false;
            }
            _deferredScopedBuyInline = new(predecessor, original, prepared, input, _attachmentGeneration,
                _pendingScopedBuy!.InlineVisit);
            return true;
        }
        catch (Exception ex) { SetStatus("Неверная правка: " + ex.Message); return false; }
    }

    private bool SubmitScopedBuyCommand(SqlProcurementFieldCommand command, SqlServerProcurement.ScopedBuySnapshot basis,
        int direction = 0, bool inline = false, bool reviewedEdit = false, ScopedBuyDetailDraft? detailDraft = null) =>
        SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis, direction, inline: inline, reviewedEdit: reviewedEdit, detailDraft: detailDraft);

    private static HashSet<long> ScopedBuyEditIds(ISqlWriteAdapter adapter) => adapter switch
    {
        SqlProcurementFieldCommand scalar => scalar.PositionIds.ToHashSet(),
        SqlMaterialSupplierCreateCommand { IsProcurementAssignment: true } supplier => supplier.ProcurementPositionIds.ToHashSet(),
        SqlMixedCellWriteCommand mixed => mixed.OwnedLogicalKeys().Select(k => k.Id).ToHashSet(),
        SqlServerProcurement.OwnedFirstReceipt movement => [movement.PositionId],
        _ => []
    };

    private bool SubmitScopedBuyPrepared(SqlWritePreparedCommand command, SqlServerProcurement.ScopedBuySnapshot basis,
        int direction = 0, ScopedBuyHistory? historySource = null, bool inline = false, bool reviewedEdit = false,
        ScopedBuyDetailDraft? detailDraft = null, string? recoveryInput = null)
    {
        if (detailDraft is not null && (direction != 0 || inline || detailDraft.ContractId != basis.ContractId)) return false;
        if (basis.ReviewedRows is not null && !reviewedEdit && historySource?.ReviewedRows is null) return false;
        var structural = command.Adapter is SqlServerProcurement.OwnedExtraDelete or SqlServerProcurement.OwnedExtraCreate or SqlServerProcurement.OwnedExtraEdit;
        var linkedNote = command.Adapter is SqlServerProcurement.OwnedLinkedNoteCreate;
        var firstReceipt = command.Adapter is SqlServerProcurement.OwnedFirstReceipt;
        if (firstReceipt && (inline || HasUnsubmittedBuyDetails())) return false;
        if (!(structural || firstReceipt ? CanStartScopedExtraDeletion : linkedNote ? CanStartLinkedNoteCell : CanStartScopedBuyCell) || !ReferenceEquals(basis, _scopedBuySnapshot) ||
            command.Adapter is not (SqlProcurementFieldCommand or SqlMaterialSupplierCreateCommand { IsProcurementAssignment: true } or SqlMixedCellWriteCommand or SqlServerProcurement.OwnedSheetInvoiceWrite or SqlServerProcurement.OwnedExtraDelete or SqlServerProcurement.OwnedExtraCreate or SqlServerProcurement.OwnedExtraEdit or SqlServerProcurement.OwnedLinkedNoteCreate or SqlServerProcurement.OwnedFirstReceipt) ||
            command.Intent.ClientSessionId != _scopedBuySession || command.Intent.ProtocolEpoch != basis.Cursor.ProtocolEpoch ||
            basis.Cursor.IsPartial || _scopedBuyHistoryCursor is not { IsPartial: false } observed ||
            !observed.IsCompletedContinuationOf(basis.Cursor) ||
            Window.GetWindow(this) is not { IsLoaded: true } owner) return false;
        // A history command belongs to exactly the selected local step, not
        // whatever happens to be on the top of the stack when SQL returns.
        if (direction is not (0 or -1 or 1) ||
            (direction == 0 ? historySource is not null :
                historySource is null || !HasScopedBuyInverse(command.Adapter) ||
                !CanScopedBuyHistory(direction < 0) ||
                !ReferenceEquals(ScopedBuyHistoryTop(direction < 0), historySource))) return false;
        if (command.Intent.Changes.All(c => c.Expected.Equals(c.Desired))) return direction == 0;
        // Reserve and transfer on the UI action, before yielding to a tab
        // change or another edit. The queue performs SQL on its own worker.
        ContractCellSaveQueue queue;
        try
        {
            queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_scopedBuySession, basis.Cursor.ProtocolEpoch,
                c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString, c))));
        }
        catch (Exception ex) { SetStatus("Запись не отправлена: " + ex.Message); return false; }

        // A small screen can cross the overflow threshold before its COMMIT is reconciled.
        // Retain identities, not reparsed values, for that same immutable input.
        var reviewedRows = historySource?.ReviewedRows ?? basis.ReviewedRows;
        if (reviewedRows is null && (reviewedEdit || inline))
        {
            var ids = ScopedBuyEditIds(command.Adapter);
            reviewedRows = SqlServerProcurement.BuyEditScope.For(basis.Snapshot.Rows.Where(r => ids.Contains(r.PositionId)));
        }
        var pending = new ScopedBuyPending(command, basis.Cursor, owner, direction, HistorySource: historySource,
            Inline: inline, InlineVisit: _controlExportVisibilityGeneration,
            SelectionVersion: _scopedBuySelectionVersion, SelectionAnchor: BuyGrid.CurrentCell,
            ReviewedRows: reviewedRows, DetailDraft: detailDraft, RecoveryInput: recoveryInput);
        _pendingScopedBuy = pending;
        _scopedBuyAncestorCloseGuard = ReferenceWindowOperation.ProtectAncestorClose(owner, ScopedBuyOwnerClosing,
            includeWindow: true);
        OrderedWriteGate.Ticket? reservation = null;
        Task<ContractCellSaveQueue.Receipt> completion;
        try
        {
            reservation = _scopedBuyOrder.Reserve();
            completion = queue.EnqueueScoped(pending.Command, reservation);
        }
        catch (Exception ex)
        {
            reservation?.DiscardIfUnused();
            if (reservation is null || !reservation.HasQueueAdmission)
            {
                ClearScopedBuyPending();
                SetStatus("Запись не отправлена: " + ex.Message);
                return false;
            }
            // After transfer, only the FIFO owns the ticket. An exceptional
            // outcome is resolved by journal reconciliation, never resubmission.
            completion = Task.FromException<ContractCellSaveQueue.Receipt>(ex);
        }
        if (completion.IsCompletedSuccessfully && completion.Result is { Saved: false, UnknownCommit: false, ScopedResult: null } refusal &&
            !refusal.RequiresScopedReconciliation(_scopedBuySession, pending.Command.Intent))
        {
            _ = queue.SealScopedAndDrainAsync();
            ClearScopedBuyPending();
            SetStatus(refusal.Error ?? "Запись не отправлена.");
            return false;
        }
        _awaitingScopedBuyInlineAck = pending.Inline;
        _ = CompleteScopedBuyAsync(pending, FinishScopedBuyQueueAsync(queue, completion));
        return true;
    }

    private static async Task<ContractCellSaveQueue.Receipt> FinishScopedBuyQueueAsync(
        ContractCellSaveQueue queue, Task<ContractCellSaveQueue.Receipt> completion)
    {
        try { return await completion.ConfigureAwait(false); }
        finally { await queue.SealScopedAndDrainAsync().ConfigureAwait(false); }
    }

    private static string[] ScopedSupplierNames(SqlServerProcurement.ScopedBuySnapshot basis) =>
        basis.Suppliers?.Select(s => s.Name).ToArray() ?? [];

    private bool TryGetScopedSupplierSelection(ProcurementPreviewRow[] selected,
        out SqlProcurementFieldOriginal[] originals) =>
        TryGetScopedBulkField(selected, SqlProcurementField.Supplier, out originals);

    private async void PrepareScopedBuyRows_Click(object sender, RoutedEventArgs e)
    {
        if (_preparingSparseBuy || _scopedBuyNonce is not { } nonce ||
            _scopedBuySnapshot is not { WriteScope: true } basis ||
            basis.Snapshot.Rows.Count <= SqlFeedSnapshot.MaxLargeRows) return;
        var selected = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        var scope = SqlServerProcurement.BuyEditScope.For(selected.Select(r => r.SnapshotRow));
        var owner = Window.GetWindow(this);
        var visit = _controlExportVisibilityGeneration;
        var selection = _scopedBuySelectionVersion;
        var generation = _reloadGeneration;
        var attachment = _attachmentGeneration;
        var observed = _scopedBuyHistoryCursor;
        bool Current() => CanStartScopedBuyAction && !_categoryRefreshPending && !_controlExportBusy && !_ownedSheetPreviewBusy &&
            !HasUnsubmittedBuyDetails() && !GridEditInteraction.HasLayoutBlockingEdit(BuyGrid) &&
            owner is { IsLoaded: true, IsActive: true } && ReferenceEquals(owner, Window.GetWindow(this)) &&
            _buyCellSession is null && _buyEditSnapshot is null && visit == _controlExportVisibilityGeneration &&
            selection == _scopedBuySelectionVersion && generation == _reloadGeneration &&
            attachment == _attachmentGeneration && ReferenceEquals(basis, _scopedBuySnapshot) &&
            ReferenceEquals(observed, _scopedBuyHistoryCursor) && CurrentBuyingSelection(selected);
        if (scope is null || observed is null || !Current()) return;
        _preparingSparseBuy = true;
        _scopedBuyPollCancellation?.Cancel();
        try
        {
            var fresh = await SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(_connectionString, nonce,
                _contractId, displayed: observed, historyBasis: basis.Cursor, reviewedRows: scope);
            if (!Current()) return;
            RequireBuyLaunchContinuation(fresh.Cursor);
            if (!ReferenceEquals(scope, fresh.ReviewedRows))
            { SetStatus("Выбранные строки изменились или недоступны. Обновите закупки и выберите строки снова."); return; }
            var rows = await Task.Run(() => PrepareBuyRows(fresh.Snapshot, CancellationToken.None));
            if (!Current()) return;
            // The rebind can legitimately remove and restore the requested cells. A foreign
            // selection during a synchronous callback must not disappear as an unnoticed A→B→A.
            var anchor = GridSelectionScope.CaptureState<ProcurementPreviewRow>(BuyGrid, row => row.PositionId);
            var cells = anchor.Cells.ToHashSet();
            bool escaped = false;
            void ObserveSelection(object? _, SelectedCellsChangedEventArgs change)
            {
                if (change.AddedCells.Any(cell => cell.Item is not ProcurementPreviewRow row ||
                    !cells.Contains((row.PositionId,cell.Column)))) escaped = true;
            }
            bool ReviewCurrent(bool settled)
            {
                if (escaped || !IsLoaded || !IsVisible || !IsEnabled || owner is not { IsLoaded: true, IsActive: true } ||
                    !ReferenceEquals(owner,Window.GetWindow(this)) || visit != _controlExportVisibilityGeneration ||
                    attachment != _attachmentGeneration || _pendingScopedBuy is not null || !BuyReadAdmissionCurrent) return false;
                if (!settled) return true;
                var after = GridSelectionScope.CaptureState<ProcurementPreviewRow>(BuyGrid, row => row.PositionId);
                return after.CurrentId == anchor.CurrentId && ReferenceEquals(after.Column,anchor.Column) &&
                    cells.Count != 0 && cells.SetEquals(after.Cells);
            }
            // Publish first. No BeginEdit, key replay or write from pre-refresh input.
            BuyGrid.SelectedCellsChanged += ObserveSelection;
            try
            {
                if (await ReloadAsync(preserveStatus: true, requiredReadback: false,
                    prefetched: new(fresh, null), preparedRows: rows, reviewGuard: ReviewCurrent))
                    SetStatus("Данные обновлены. Проверьте значения и редактируйте подготовленные строки.");
                else if (IsLoaded && visit == _controlExportVisibilityGeneration)
                    SetStatus("Выбор или окно изменились. Подготовьте нужные строки заново.");
            }
            finally { BuyGrid.SelectedCellsChanged -= ObserveSelection; }
        }
        catch (Exception ex) { if (Current()) SetStatus("Не удалось подготовить строки: " + ex.Message); }
        finally { _preparingSparseBuy = false; UpdateScopedSupplierButton(); }
    }

    private void UpdateScopedSupplierButton()
    {
        if (_scopedBuyNonce is null) return;
        var selected = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        if (PrepareScopedBuyRowsButton is { } prepare)
        {
            var overflow = _scopedBuySnapshot is { WriteScope: true } b && b.Snapshot.Rows.Count > SqlFeedSnapshot.MaxLargeRows;
            prepare.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
            prepare.IsEnabled = overflow && !_preparingSparseBuy && CanStartScopedBuyAction &&
                selected.Length is > 0 and <= SqlNoteWriteBaseline.MaxRefreshPositions &&
                selected.All(r => r.SnapshotRow is { Work: false, ProcurementId: > 0 });
        }
        if (ProcurementSupplierButton is not null)
            ProcurementSupplierButton.IsEnabled = TryGetScopedSupplierSelection(selected, out _);
        if (ProcurementStatusButton is not null)
            ProcurementStatusButton.IsEnabled =
                TryGetScopedBulkField(selected, SqlProcurementField.Stage, out _) ||
                TryGetScopedBulkField(selected, SqlProcurementField.DueDate, out _) || CanOpenScopedReceipt(selected);
    }

    private void AssignScopedBuySupplier(ProcurementPreviewRow[]? selection = null)
    {
        if (_scopedBuyNonce is not { } nonce || _scopedBuySnapshot is not { } basis) return;
        var selected = selection ?? GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        if (!TryGetScopedSupplierSelection(selected, out var originals)) return;
        var initial = originals.Select(o => o.SupplierName ?? "").Distinct(StringComparer.Ordinal).ToArray();
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selectionVersion = _scopedBuySelectionVersion;
        var visit = _controlExportVisibilityGeneration;
        var owner = Window.GetWindow(this);
        var observed = _scopedBuyHistoryCursor;
        bool Current()
        {
            if (owner is not { IsLoaded: true } || !ReferenceEquals(owner, Window.GetWindow(this)) ||
                !ReferenceEquals(basis, _scopedBuySnapshot) || attachment != _attachmentGeneration ||
                generation != _reloadGeneration || visit != _controlExportVisibilityGeneration ||
                selectionVersion != _scopedBuySelectionVersion || !ReferenceEquals(observed, _scopedBuyHistoryCursor) ||
                !TryGetScopedSupplierSelection(selected, out var current) || !originals.SequenceEqual(current)) return false;
            return true;
        }
        if (!Current() || observed is not { IsPartial: false } || !observed.IsCompletedContinuationOf(basis.Cursor)) return;
        string? requestedName = null;
        try
        {
            SqlSupplierChoice? choice;
            var initialName = initial.Length == 1 ? initial[0] : "";
            if (basis.Suppliers is null)
            {
                var picker = new ProcurementSupplierPickerDialog(initialName,
                    (search, after, token) => SqlSupplierChoice.ReadDirectoryPageOwnedSchema32Async(
                        _connectionString, nonce, observed, search, after, token), Current) { Owner = owner };
                if (picker.ShowDialog() != true) return;
                choice = picker.Choice;
                requestedName = picker.RequestedName;
            }
            else
            {
                var dialog = new PromptDialog("Поставщик для выделенных", "Поставщик (новое имя — создать, пусто — очистить):",
                    initialName, affectedRows: originals.Length) { Owner = owner };
                dialog.EnableSupplierCompletion(ScopedSupplierNames(basis), initialRows: 32);
                if (dialog.ShowDialog() != true) return;
                if (!SqlSupplierChoice.TryResolveDirectoryName(basis.Suppliers, dialog.Value, out choice))
                    requestedName = dialog.Value;
            }
            if (!Current())
            {
                SetStatus("Выбор или данные изменились. Повторите назначение поставщика.");
                RecoverUnsentSupplierName(owner, requestedName);
                return;
            }
            if (requestedName is not null)
            {
                if (!SubmitScopedBuySupplierName(originals, requestedName, basis, inline: false))
                    SetStatus("Контекст закупок изменился.");
                return;
            }
            var command = SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce, originals,
                Guid.NewGuid(), _scopedBuySession, choice, Guid.NewGuid());
            if (!SubmitScopedBuyCommand(command, basis, reviewedEdit: true)) SetStatus("Контекст закупок изменился.");
        }
        catch (Exception ex) { SetStatus(ex.Message); RecoverUnsentSupplierName(owner, requestedName); }
    }

    private static readonly SqlProcurementField[] ScopedDetailFields =
        [SqlProcurementField.Replacement, SqlProcurementField.Responsible, SqlProcurementField.DirectToSite];

    private bool TryGetScopedBuyDetails(out SqlProcurementFieldOriginal[] originals)
    {
        originals = [];
        if (!CanStartScopedBuyCell || _scopedBuySnapshot is not { } basis ||
            _publishedBuyDetailInput is null || SelectedHistoryRow() is not { } row || !CurrentDetailTarget(row) ||
            row.SnapshotRow is not { ProcurementId: > 0 } native) return false;
        var found = new List<SqlProcurementFieldOriginal>(ScopedDetailFields.Length);
        foreach (var field in ScopedDetailFields)
        {
            if (!basis.Originals.TryGetValue((row.PositionId, field), out var original) ||
                original.PositionId != row.PositionId || original.Field != field ||
                original.ProcurementId != native.ProcurementId || original.ContractId != basis.ContractId ||
                original.ProtocolEpoch != basis.Cursor.ProtocolEpoch) return false;
            found.Add(original);
        }
        originals = found.ToArray();
        return true;
    }

    private void UpdateScopedBuyDetailControls()
    {
        if (_scopedBuyNonce is null || ReplacementDetail is null || SaveDetailButton is null) return;
        var enabled = TryGetScopedBuyDetails(out _);
        ReplacementDetail.IsEnabled = ResponsibleDetail.IsEnabled = DirectDetail.IsEnabled =
            SaveDetailButton.IsEnabled = enabled;
    }

    private void SaveScopedBuyDetails()
    {
        if (_scopedBuySnapshot is not { } basis || _publishedBuyDetailInput is not { } published ||
            GridEditInteraction.HasPendingEdit(BuyGrid) || !TryGetScopedBuyDetails(out var originals))
        { SetStatus("Поля относятся к другой позиции или пока недоступны."); return; }
        try
        {
            var input = ReadBuyDetailInput();
            var inputs = new[] { input.Replacement, input.Responsible, input.Direct ? "1" : "0" };
            var displayedInputs = new[] { published.Replacement, published.Responsible, published.Direct ? "1" : "0" };
            var edits = originals.Select((o,i) => (Original: o, Index: i))
                .Where(e => SqlProcurementFieldPolicy.HasChangedScreenInput(e.Original.Field, e.Original.Value,
                    displayedInputs[e.Index], inputs[e.Index], _snapshotDay))
                .Select(e => new SqlMixedCellWriteCommand.ProcurementEdit(e.Original, inputs[e.Index]))
                .ToArray();
            if (edits.Length == 0)
            {
                ReplacementDetail.Text = published.Replacement;
                ResponsibleDetail.Text = published.Responsible;
                DirectDetail.IsChecked = published.Direct;
                SetStatus("Нет изменений.");
                return;
            }
            // Keep the text the user entered, not the trimmed SQL payload.
            // A known refusal can reload the form, but must not lose that draft.
            var draft = new ScopedBuyDetailDraft(basis.ContractId, originals[0].PositionId,
                string.Join("\n\n", edits.Select(edit => edit.Original.Field switch
                {
                    SqlProcurementField.Replacement => "Замена:\n" + edit.Input,
                    SqlProcurementField.Responsible => "Ответственный:\n" + edit.Input,
                    SqlProcurementField.DirectToSite => "Сразу на объект: " + (edit.Input == "1" ? "да" : "нет"),
                    _ => throw new InvalidOperationException("Неизвестный реквизит закупки.")
                })));
            SqlWritePreparedCommand prepared;
            if (edits.Length == 1)
            {
                var scalar = SqlProcurementFieldCommand.CreateOwnedSchema32(_scopedBuyNonce!, edits[0].Original,
                    Guid.NewGuid(), _scopedBuySession, edits[0].Input, _snapshotDay);
                prepared = SqlWriteExecutor.Prepare(scalar.Intent, scalar);
            }
            else
            {
                var mixed = SqlMixedCellWriteCommand.CreateOwnedSchema32(_scopedBuyNonce!, Guid.NewGuid(), _scopedBuySession,
                    Guid.NewGuid(), procurements: edits, inputDay: _snapshotDay);
                prepared = SqlWriteExecutor.Prepare(mixed.Intent, mixed);
            }
            if (!SubmitScopedBuyPrepared(prepared, basis, reviewedEdit: true, detailDraft: draft))
                SetStatus("Контекст закупок изменился.");
        }
        catch (Exception ex) { SetStatus(ex.Message); }
    }

    private static void ShowRejectedScopedBuyDetails(ScopedBuyPending pending, string reason)
    {
        ShowScopedBuyDetailDraft(pending.Owner, pending.DetailDraft, reason);
        if (pending.RecoveryInput is { } input && pending.Owner.IsLoaded)
            ShowBuyRecoveryText(pending.Owner, reason + "\nСкопируйте ввод и сверьте текущие данные перед повтором.\n\n" + input);
    }

    private static void ShowScopedBuyDetailDraft(Window owner, ScopedBuyDetailDraft? draft, string reason)
    {
        if (draft is null || !owner.IsLoaded) return;
        ShowBuyRecoveryText(owner, $"Договор ID {draft.ContractId} · Позиция ID {draft.PositionId}\n" +
            reason + "\nСкопируйте нужные поля и сверьте их с текущими данными перед новым вводом.\n\n" + draft.Text);
    }

    private bool CanEditScopedBuyInvoice() => !GridEditInteraction.HasPendingEdit(BuyGrid) &&
        SelectedHistoryRow() is { } row && TryGetScopedBuyOriginal(row, "invoice_ref", out _);

    private void EditScopedBuyInvoice()
    {
        if (!CanEditScopedBuyInvoice() || _scopedBuySnapshot is not { } basis ||
            SelectedHistoryRow() is not { } row ||
            !TryGetScopedBuyOriginal(row, "invoice_ref", out var exact) || exact is null ||
            Window.GetWindow(this) is not { IsLoaded: true } owner) return;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selectionVersion = _scopedBuySelectionVersion;
        var visit = _controlExportVisibilityGeneration;
        var dialog = new PromptDialog("Номер счёта", "Номер счёта (пусто — очистить):", exact.InputText)
        { Owner = owner };
        if (dialog.ShowDialog() != true) return;
        // An unchanged trimmed value must not overwrite native text or create a recovery draft.
        if (dialog.Value == exact.InputText.Trim()) { SetStatus("Нет изменений."); return; }
        var draft = new ScopedBuyDetailDraft(basis.ContractId, exact.PositionId, "Номер счёта (пусто — очистить):\n" + dialog.RawValue);
        if (!ReferenceEquals(owner, Window.GetWindow(this)) || !ReferenceEquals(basis, _scopedBuySnapshot) || !ReferenceEquals(row, SelectedHistoryRow()) ||
            attachment != _attachmentGeneration || generation != _reloadGeneration ||
            selectionVersion != _scopedBuySelectionVersion || visit != _controlExportVisibilityGeneration ||
            !CanEditScopedBuyInvoice() ||
            !TryGetScopedBuyOriginal(row, "invoice_ref", out var current) || !ReferenceEquals(exact, current))
        {
            ShowScopedBuyDetailDraft(owner, draft, "Выбор или данные изменились. Номер счёта не отправлен.");
            return;
        }
        if (!TryPrepareScopedBuyCell(exact, dialog.Value, inline: false, predecessor: null, detailDraft: draft))
        {
            // Once admitted, the pending receipt owns recovery; an unknown ACK is not a refusal.
            if (_pendingScopedBuy is null)
                ShowScopedBuyDetailDraft(owner, draft, "Номер счёта не отправлен.");
        }
    }

    // Only adapters with the existing explicit inverse route may enter local
    // history. A newly admitted writer defaults to a barrier, not a fake Undo.
    private static bool HasScopedBuyInverse(ISqlWriteAdapter adapter) =>
        adapter is SqlProcurementFieldCommand or SqlMaterialSupplierCreateCommand { IsProcurementAssignment: true } or SqlMixedCellWriteCommand or
            SqlServerProcurement.OwnedSheetInvoiceWrite or SqlServerProcurement.OwnedExtraEdit or SqlServerProcurement.OwnedFirstReceipt;

    private ScopedBuyHistory? ScopedBuyHistoryTop(bool undo)
    {
        var stack = undo ? _scopedBuyUndo : _scopedBuyRedo;
        return stack.Count == 0 ? null : stack[^1];
    }

    internal event Action? OwnHistoryToolbarChanged;
    private bool _ownHistoryToolbarUpdateQueued;

    // WPF can raise editor/selection changes while it still owns the old
    // cell. Check the settled control state once after those callbacks.
    private void RequestOwnHistoryToolbarUpdate()
    {
        if (OwnHistoryToolbarChanged is null || _ownHistoryToolbarUpdateQueued) return;
        _ownHistoryToolbarUpdateQueued = true;
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            _ownHistoryToolbarUpdateQueued = false;
            OwnHistoryToolbarChanged?.Invoke();
        }));
    }

    internal bool CanUseOwnHistoryToolbar(bool undo) =>
        !_applyingBuySnapshot && !_restoringBuySelection && !_preparingSparseBuy && CanScopedBuyHistory(undo);

    internal void UseOwnHistoryToolbar(bool undo)
    {
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal ||
            Window.GetWindow(this) is not { IsLoaded: true, IsActive: true } ||
            !CanUseOwnHistoryToolbar(undo)) return;
        RunScopedBuyHistory(undo, ScopedBuyHistoryTop(undo));
    }

    private bool CanScopedBuyHistory(bool undo)
    {
        // Reuse the complete displayed/observed cursor and unsettled input
        // guard. In particular, Undo must not discard an unsubmitted detail.
        if (!ScopedBuyReportReady ||
            _scopedBuySnapshot is not { } basis || basis.ContractId != _contractId ||
            _scopedBuyHistoryCursor is not { } observed || ScopedBuyHistoryTop(undo) is not { } step ||
            !(step.Command.Adapter is SqlServerProcurement.OwnedExtraEdit or SqlServerProcurement.OwnedFirstReceipt
                ? CanStartScopedExtraDeletion : CanStartScopedBuyCell))
            return false;
        return HasScopedBuyInverse(step.Command.Adapter) &&
            (step.Command.Adapter is not SqlServerProcurement.OwnedFirstReceipt || step.FirstReceipt is { MatchesCurrent: true }) &&
            observed.IsCompletedContinuationOf(step.Cursor) &&
            step.Command.Intent.ProtocolEpoch == basis.Cursor.ProtocolEpoch &&
            SqlWriteReceipt.IsConfirmed(_scopedBuySession, step.Command.Intent, step.Result);
    }

    private void RunScopedBuyHistory(bool undo, ScopedBuyHistory? previous)
    {
        if (previous is null || !CanScopedBuyHistory(undo) ||
            !ReferenceEquals(ScopedBuyHistoryTop(undo), previous) || _scopedBuySnapshot is not { } basis)
        {
            SetStatus("История закупок изменилась или есть несохранённый ввод. Откройте меню заново.");
            return;
        }
        // Never replace the inverse's original with newly read peer data.
        SqlWritePreparedCommand inverse;
        try
        {
            // A sparse ACK can advance the observed cursor without making
            // untouched rows current. Only use the full published watermark
            // for a local rejection; absent evidence still goes through CAS.
            if (previous.Command.Adapter is not SqlServerProcurement.OwnedFirstReceipt &&
                ReferenceEquals(basis.Cursor, _scopedBuyHistoryCursor) &&
                !ScopedBuyFieldsMatch(previous.Command, previous.Result, basis, requireAll: false))
            {
                ClearScopedBuyHistory();
                UpdateHistoryButtons();
                SetStatus("Данные закупок изменились. Отмена или повтор не отправлены, история сброшена.");
                return;
            }
            if (previous.Command.Adapter is SqlProcurementFieldCommand command)
            {
                var scalar = command.CreateInverse(_scopedBuySession, previous.Result, Guid.NewGuid());
                inverse = SqlWriteExecutor.Prepare(scalar.Intent, scalar);
            }
            else if (previous.Command.Adapter is SqlMaterialSupplierCreateCommand { IsProcurementAssignment: true } supplier)
            {
                var scalar = supplier.CreateInverse(_scopedBuySession, previous.Result, Guid.NewGuid());
                inverse = SqlWriteExecutor.Prepare(scalar.Intent, scalar);
            }
            else if (previous.Command.Adapter is SqlMixedCellWriteCommand mixed)
            {
                var group = mixed.CreateInverse(_scopedBuySession, previous.Result, Guid.NewGuid());
                inverse = SqlWriteExecutor.Prepare(group.Intent, group);
            }
            else if (previous.Command.Adapter is SqlServerProcurement.OwnedSheetInvoiceWrite invoice)
            {
                var scalar = invoice.CreateInverse(_scopedBuySession, previous.Result, Guid.NewGuid());
                inverse = SqlWriteExecutor.Prepare(scalar.Intent, scalar);
            }
            else if (previous.Command.Adapter is SqlServerProcurement.OwnedExtraEdit edit)
            {
                var scalar = edit.CreateInverse(_scopedBuySession, previous.Result, Guid.NewGuid());
                inverse = SqlWriteExecutor.Prepare(scalar.Intent, scalar);
            }
            else if (previous.Command.Adapter is SqlServerProcurement.OwnedFirstReceipt movement &&
                previous.FirstReceipt is { MatchesCurrent: true } proof)
            {
                // Stored native proof belongs to this exact operation, not
                // today's row or the most recent movement in its history.
                var inverseMovement = movement.CreateInverse(_scopedBuySession, previous.Result, proof, Guid.NewGuid());
                inverse = SqlWriteExecutor.Prepare(inverseMovement.Intent, inverseMovement);
            }
            else throw new InvalidOperationException("Операция закупок необратима.");
            if (inverse.Intent.Changes.All(c => c.Expected.Equals(c.Desired)))
                throw new InvalidOperationException("Обратная операция не содержит изменений.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        {
            // No SQL was submitted. An unusable inverse is a local barrier,
            // not a reason to keep offering the same unsupported history step.
            ClearScopedBuyHistory();
            UpdateHistoryButtons();
            SetStatus("Точная отмена недоступна; история сброшена. " + ex.Message);
            return;
        }
        catch (Exception ex) { SetStatus(ex.Message); return; }
        try
        {
            if (!SubmitScopedBuyPrepared(inverse, basis, undo ? -1 : 1, previous))
                SetStatus("Контекст закупок изменился.");
        }
        catch (Exception ex) { SetStatus(ex.Message); }
    }

    private void ClearScopedBuyHistory()
    {
        _scopedBuyUndo.Clear();
        _scopedBuyRedo.Clear();
    }

    private void RecordScopedBuyHistory(ScopedBuyPending pending)
    {
        var result = pending.Result ?? throw new InvalidOperationException("Нет квитанции закупок.");
        var receipt = SqlWriteReceipt.RequireConfirmed(_scopedBuySession, pending.Command.Intent, result);
        if (!receipt.Changes.Any(c => !c.Before.Equals(c.After)) ||
            pending.Command.Adapter is SqlMaterialSupplierCreateCommand { IsProcurementAssignment: true } supplier &&
            !supplier.HasProcurementChanges(_scopedBuySession, result))
        {
            if (pending.Direction != 0)
                throw new InvalidOperationException("Обратная операция не изменила данные.");
            return;
        }
        if (_scopedBuyHistoryCursor is not { } observed || !observed.IsCompletedContinuationOf(pending.Cursor))
            throw new InvalidOperationException("Поколение истории закупок изменилось.");
        var ids = pending.ReviewedRows is null ? null : ScopedBuyEditIds(pending.Command.Adapter);
        var historyRows = pending.ReviewedRows?.Retain((id,_) => ids!.Contains(id));
        SqlServerProcurement.OwnedFirstReceipt.Acknowledgement? firstReceipt = null;
        if (pending.Command.Adapter is SqlServerProcurement.OwnedFirstReceipt)
            firstReceipt = _scopedBuySnapshot?.ConfirmedFirstReceipt is { MatchesCurrent: true } proof ? proof
                : throw new InvalidOperationException("Точное движение не подтверждено.");
        var entry = new ScopedBuyHistory(pending.Command, result, observed, historyRows, firstReceipt);
        if (pending.Direction == 0)
        {
            _scopedBuyRedo.Clear();
            Append(_scopedBuyUndo);
        }
        else
        {
            var source = pending.Direction < 0 ? _scopedBuyUndo : _scopedBuyRedo;
            if (source.Count == 0 || !ReferenceEquals(source[^1], pending.HistorySource))
                throw new InvalidOperationException("История закупок изменилась.");
            source.RemoveAt(source.Count - 1);
            Append(pending.Direction < 0 ? _scopedBuyRedo : _scopedBuyUndo);
        }
        void Append(List<ScopedBuyHistory> stack)
        {
            stack.Add(entry);
            if (stack.Count > 100) stack.RemoveAt(0);
        }
    }

    // SQL confirmation and local history are separate. A failed or superseded
    // projection cannot become a fresh Undo step, nor trigger another write.
    private void CompleteScopedBuyReadback(ScopedBuyPending pending, bool continuation, bool matches)
    {
        if (!ReferenceEquals(pending, _pendingScopedBuy))
            throw new InvalidOperationException("Контекст сверки закупок изменился.");
        SqlWriteReceipt.RequireConfirmed(_scopedBuySession, pending.Command.Intent,
            pending.Result ?? throw new InvalidOperationException("Нет квитанции закупок."));
        var historyRetained = continuation && matches;
        var irreversible = !HasScopedBuyInverse(pending.Command.Adapter);
        if (historyRetained && !irreversible)
        {
            try { RecordScopedBuyHistory(pending); }
            catch (InvalidOperationException) { historyRetained = false; }
        }
        if (!historyRetained || irreversible)
            ClearScopedBuyHistory();
        if (!pending.JournalRecovery && continuation && matches && _deferredScopedBuyInline is { } deferred &&
            ReferenceEquals(deferred.Predecessor, pending.Command))
            _deferredScopedBuyInline = deferred with { PredecessorVerified = true };
        ClearScopedBuyPending();
        SetStatus(!continuation
            ? "SQL подтвердил запись в прежней истории. Загружены текущие закупки; не повторяйте запись автоматически."
            : !matches
                ? "Запись подтверждена. Список уже изменён; история отмены сброшена, повторная запись не выполнялась."
                : pending.Command.Adapter is SqlServerProcurement.OwnedExtraCreate
                    ? "Докупленная позиция создана; она не входит в КП и КС."
                : irreversible
                    ? "Операция подтверждена SQL и сверкой данных. Точная отмена не предусмотрена; история сброшена."
                    : !historyRetained
                    ? "Запись подтверждена SQL. История отмены сброшена; не повторяйте ввод."
                    : pending.Command.Adapter is SqlServerProcurement.OwnedFirstReceipt movement
                        ? movement.MovementKind=="back"
                            ? movement.IsUndo ? "Возврат с объекта отменён; остатки сверены." : "Возврат с объекта проведён; остатки сверены."
                            : movement.IsUndo ? "Первый приход отменён; остатки сверены." : "Первый приход проведён; остатки сверены."
                        : "Запись закупок подтверждена SQL и сверкой данных.");
    }

    private void WakeScopedBuyAfterEditor()
    {
        RequestOwnHistoryToolbarUpdate();
        if (_pendingScopedBuy is not { Inline: true }) return;
        // CellEditEnding runs before WPF closes the editor. Do not attempt
        // readback in it or force a live editor to commit.
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (_buyEditSnapshot is not null || GridEditInteraction.EditingCellContent(BuyGrid) is not null) return;
            if (_pendingScopedBuy is not { Inline: true } pending) return;
            if (pending.Result is not null)
                _ = RecoverScopedBuyAsync();
            else if (!_awaitingScopedBuyInlineAck)
                // Release only WPF's idle row transaction so the operator
                // can explicitly reconcile an unknown first outcome.
                GridEditInteraction.FinishIdleRowEdit(BuyGrid);
        }));
    }

    private void AdvanceDeferredScopedBuyInline()
    {
        if (_deferredScopedBuyInline is not { } deferred) return;
        if (_pendingScopedBuy is { JournalRecovery: true } pending &&
            ReferenceEquals(deferred.Predecessor, pending.Command))
        {
            _deferredScopedBuyInline = null;
            QueueUnsentScopedBuyInline(deferred.Original, deferred.Input, "Исход первой записи потребовал сверки.");
            return;
        }
        if (_pendingScopedBuy is not null) return;
        _deferredScopedBuyInline = null;
        // No rebase, reparse or retry: the successor keeps the exact intent
        // captured in the editor even when the first readback refreshed it.
        try
        {
            if (deferred.PredecessorVerified && deferred.Attachment == _attachmentGeneration &&
                deferred.Visit == _controlExportVisibilityGeneration &&
                _scopedBuySnapshot is { } basis && basis.ContractId == _contractId &&
                basis.Originals.TryGetValue((deferred.Original.PositionId, deferred.Original.Field), out var current) &&
                deferred.Original.SameEvidence(current) &&
                SubmitScopedBuyPrepared(deferred.Command, basis, inline: true, reviewedEdit: true))
                return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        {
            RecoverDeferredScopedBuyInline(deferred, ex.Message);
            return;
        }
        RecoverDeferredScopedBuyInline(deferred, "Данные, окно или результат первой записи изменились.");
    }

    private void RecoverDeferredScopedBuyInline(DeferredScopedBuyInline deferred, string reason)
    {
        RecoverUnsentScopedBuyInline(deferred.Original, deferred.Input, reason);
    }

    private void RecoverUnsentScopedBuyInline(SqlProcurementFieldOriginal original, string input, string reason)
    {
        SetStatus($"Вторая правка закупок не отправлена (позиция {original.PositionId}).");
        QueueUnsentScopedBuyInline(original, input, reason);
    }

    private void QueueUnsentScopedBuyInline(SqlProcurementFieldOriginal original, string input, string reason) =>
        QueueScopedBuyRecovery($"{original.PositionId} · {original.Field}: {input}", reason);

    private void ScopedBuyOwnerClosing(object? sender, CancelEventArgs e)
    {
        if (_pendingScopedBuy is not null) e.Cancel = true;
    }

    private void ClearScopedBuyPending()
    {
        _scopedBuyAncestorCloseGuard?.Dispose();
        _scopedBuyAncestorCloseGuard = null;
        _pendingScopedBuy = null;
    }

    private bool RequireScopedBuyReadback(ScopedBuyPending pending, SqlServerProcurement.ScopedBuySnapshot current)
    {
        var result = pending.Result ?? throw new InvalidOperationException("Нет квитанции закупок.");
        if (pending.Command.Adapter is SqlServerProcurement.OwnedFirstReceipt movement)
            return movement.MatchesReadback(current, _scopedBuySession, result);
        if (pending.Command.Adapter is SqlServerProcurement.OwnedExtraDelete deletion)
            return deletion.MatchesReadback(current, _scopedBuySession, result);
        if (pending.Command.Adapter is SqlServerProcurement.OwnedExtraCreate creation)
            return creation.MatchesReadback(current, _scopedBuySession, result);
        if (pending.Command.Adapter is SqlServerProcurement.OwnedLinkedNoteCreate linked)
            return linked.MatchesReadback(current, _scopedBuySession, result);
        return ScopedBuyFieldsMatch(pending.Command, result, current, requireAll: true);
    }

    private bool ScopedBuyFieldsMatch(SqlWritePreparedCommand prepared, SqlWriteExecutionResult result,
        SqlServerProcurement.ScopedBuySnapshot current, bool requireAll)
    {
        if (prepared.Adapter is SqlServerProcurement.OwnedExtraEdit edit)
            return edit.MatchesReadback(current, _scopedBuySession, result);
        var expected = prepared.Adapter switch
        {
            SqlProcurementFieldCommand command => command.AdvanceConfirmed(_scopedBuySession, result),
            SqlMaterialSupplierCreateCommand { IsProcurementAssignment: true } supplier => supplier.AdvanceProcurementConfirmed(_scopedBuySession, result),
            SqlMixedCellWriteCommand mixed => mixed.AdvanceOwnedLogical(_scopedBuySession, result).Procurements,
            SqlServerProcurement.OwnedSheetInvoiceWrite invoice => invoice.AdvanceConfirmed(_scopedBuySession, result),
            _ => throw new InvalidOperationException("Неизвестная операция закупок.")
        };
        return expected.All(o => current.Originals.TryGetValue((o.PositionId, o.Field), out var actual) ?
            o.SameEvidence(actual) : !requireAll);
    }

    // Returning to either host may resume only a confirmed readback. An
    // unknown COMMIT requires the user's explicit refresh/recovery command.
    private bool ResumeScopedBuyPending()
    {
        if (_pendingScopedBuy is not { } pending) return false;
        if (pending.Result is not null) _ = RecoverScopedBuyAsync();
        else SetStatus("Исход записи неизвестен. Используйте «Сверить запись закупок»; повторная отправка запрещена.");
        return true;
    }

    private Task RecoverScopedBuyAsync() =>
        _pendingScopedBuy is { } pending && !_batchBusy
            ? CompleteScopedBuyAsync(pending) : Task.CompletedTask;

    private async Task CompleteScopedBuyAsync(ScopedBuyPending pending, Task<ContractCellSaveQueue.Receipt>? dispatch = null)
    {
        var nonce = _scopedBuyNonce ?? throw new InvalidOperationException("Нет допуска S-01.");
        var attachment = _attachmentGeneration;
        var visit = _controlExportVisibilityGeneration;
        bool RecoveryVisitCurrent() => IsLoaded && IsVisible &&
            attachment == _attachmentGeneration && visit == _controlExportVisibilityGeneration &&
            ReferenceEquals(pending.Owner, Window.GetWindow(this));
        _batchBusy = true;
        try
        {
            await Task.Yield();
            try
            {
                CancelBuyFilter();
                CancelMovementHistory();
                UpdateScopedBuyGrid();
                UpdateHistoryButtons();
                SetStatus(dispatch is not null ? "Фоновая запись закупок…" : "Сверка записи закупок…");
            }
            catch (Exception) when (dispatch is not null)
            {
                // A detached editor's presentation cannot release the owner
                // while the transferred queue is still running. Consume its
                // receipt and drain before exposing journal-only recovery.
                GmcSmeta.Core.StartupTrace.Mark("procurement_scoped_before_dispatch_presentation_failed");
            }
            var result = pending.Result;
            if (dispatch is not null)
            {
                var ack = await dispatch;
                _awaitingScopedBuyInlineAck = false;
                result = ack.ScopedResult;
                var unknown = ack.RequiresScopedReconciliation(_scopedBuySession, pending.Command.Intent);
                if (!unknown && !ack.Saved && result is null)
                {
                    ClearScopedBuyPending();
                    await TryReloadAsync(preserveStatus: true);
                    SetStatus(ack.Error ?? "Запись не отправлена.");
                    ShowRejectedScopedBuyDetails(pending, "Запись не отправлена.");
                    return;
                }
                if (unknown) result = null;
            }
            var queriedJournal = !SqlWriteReceipt.IsConfirmed(_scopedBuySession, pending.Command.Intent, result) &&
                !SqlWriteReceipt.IsConfirmedNonApplication(_scopedBuySession, pending.Command.Intent, result, journalOnly: dispatch is null);
            if (queriedJournal)
            {
                // Journal proof belongs to this visit, including non-inline writes.
                // It cannot settle another visit or authorize a retained second edit.
                pending = pending with { JournalRecovery = true };
                _pendingScopedBuy = pending;
                if (!RecoveryVisitCurrent()) return;
                result = await Task.Run(() => SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, nonce, pending.Command.Intent));
            }
            if (!ReferenceEquals(pending, _pendingScopedBuy)) return;
            if (SqlWriteReceipt.IsConfirmed(_scopedBuySession, pending.Command.Intent, result))
            {
                var confirmed = pending with { Result = result };
                _pendingScopedBuy = confirmed;
                if (confirmed.JournalRecovery && !RecoveryVisitCurrent()) return;
                if (ReferenceEquals(_scopedBuyInlineEditorAfter, confirmed.Command) &&
                    GridEditInteraction.EditingCellContent(BuyGrid) is not null)
                {
                    SetStatus("Первая правка подтверждена SQL. Завершите текущий ввод для сверки.");
                    return;
                }
                var beforePatch = _scopedBuySnapshot;
                var published = false;
                try { published = await TryPatchScopedBuyRowsAsync(confirmed); }
                catch (SqlException) when (confirmed.Direction != 0 &&
                    ReferenceEquals(confirmed, _pendingScopedBuy) && ReferenceEquals(beforePatch, _scopedBuySnapshot))
                {
                    // A provider error in the optional sparse read does not
                    // undo SQL's confirmed inverse. Try the normal full read,
                    // which still demands continuation of the admitted journal.
                }
                if (!published && (!confirmed.JournalRecovery || RecoveryVisitCurrent()) &&
                    ReferenceEquals(confirmed, _pendingScopedBuy) &&
                    !await ReloadAsync(preserveStatus: true))
                    SetStatus("SQL подтвердил запись. Используйте «Сверить запись закупок».");
            }
            else if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedBuySession, pending.Command.Intent, result,
                journalOnly: dispatch is null || queriedJournal))
            {
                if (pending.JournalRecovery && !RecoveryVisitCurrent()) return;
                // A rejected journal query does not prove that the earlier COMMIT failed.
                // Only a proven direct CAS conflict invalidates this exact inverse chain.
                // Keep history on unrelated refusals; never rebase an inverse on peer data.
                var inverseConflict = pending.Direction != 0 &&
                    result.State == SqlWriteExecutionState.Rejected &&
                    result.Conflict?.MatchesIntent(pending.Command.Intent) == true;
                if (inverseConflict) ClearScopedBuyHistory();
                ClearScopedBuyPending();
                await TryReloadAsync(preserveStatus: true);
                SetStatus(inverseConflict
                    ? "Закупки изменены другим сотрудником. Отмена или повтор не выполнены, история сброшена."
                    : pending.Command.Adapter is SqlServerProcurement.OwnedFirstReceipt movement
                        ? movement.MovementKind=="back"?"Возврат с объекта не выполнен. Строка или её движения не прошли проверку SQL; обновите закупки.":
                            "Операция прихода не выполнена. Строка или её движения не прошли проверку SQL; обновите закупки."
                        : "Запись не выполнена: " + result.ErrorType + ". Повторите ввод после обновления.");
                ShowRejectedScopedBuyDetails(pending, "Реквизиты этой попыткой не сохранены.");
            }
            else SetStatus("Исход записи неизвестен. Используйте «Сверить запись закупок»; повторная отправка запрещена.");
        }
        catch (Exception ex)
        {
            if (dispatch is not null)
            {
                if (_awaitingScopedBuyInlineAck && ReferenceEquals(pending, _pendingScopedBuy))
                    _pendingScopedBuy = pending with { JournalRecovery = true };
                _awaitingScopedBuyInlineAck = false;
            }
            SetStatus(_pendingScopedBuy is { Result: not null }
                ? "SQL подтвердил запись. Не повторяйте ввод; используйте «Сверить запись закупок»: " + ex.Message
                : ex.Message + (_pendingScopedBuy is not null ? " Используйте «Сверить запись закупок»." : ""));
        }
        finally
        {
            _batchBusy = false;
            AdvanceDeferredScopedBuyInline();
            UpdateScopedBuyGrid();
            UpdateHistoryButtons();
            if (_categoryRefreshPending && _pendingScopedBuy is null) RequestBuyFilter();
        }
    }
}
