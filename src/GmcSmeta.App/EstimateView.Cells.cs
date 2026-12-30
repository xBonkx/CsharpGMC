using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
namespace GmcSmeta.App;

/// <summary>Правка ячеек таблицы: разрешение колонок, постановка сохранений в очередь, цена работы.</summary>
public partial class EstimateView
{
    // Do not reinterpret a pending manual-area edit against a newer displayed
    // original (or the legacy owner) if the scoped projection changes.
    private sealed record ScopedAreaEdit(EditableEstimateRow Row, DataGridColumn Column, TextBox? Editor,
        string Nonce, string Connection, int Contract, Guid Session, SqlWriteFeedCursor? Cursor,
        object? Original, long Visit);
    private ScopedAreaEdit? _scopedAreaEdit;

    // Text clearing uses the original shown at editor entry, including SQL
    // NULL, empty text and historical whitespace. An own FIFO receipt may
    // advance the displayed original; a different original must not authorize
    // a still-open editor to overwrite it.
    private sealed record ScopedTextEdit(EditableEstimateRow Row, DataGridColumn Column, TextBox Editor,
        string Nonce, string Connection, int Contract, Guid Session, SqlWriteFeedCursor Cursor,
        object Original, string InitialInput, bool PreserveUntouched);
    private ScopedTextEdit? _scopedTextEdit;
    private bool _scopedTextEditStarted;

    private sealed record EstimateTabDraft(EditableEstimateRow Row, DataGridColumn Column, FrameworkElement Element,
        EstimateDocument? Document, SqlWriteFeedCursor? Cursor, string Nonce, long Visit, Action? Restore)
    {
        internal long[]? GroupIds { get; init; }
        internal string? GroupField { get; init; }
        internal string? GroupInitialInput { get; init; }
        internal string GroupLabel { get; init; } = "";
        internal string? RecoveredGroupInput { get; set; }
    }
    private EstimateTabDraft? _estimateTabDraft, _cancelingEstimateTabDraft;

    private void CaptureEstimateTabDraft(DataGridPreparingCellForEditEventArgs e)
    {
        _estimateTabDraft = null;
        if (_scopedReadNonce is not { } nonce || e.Row.Item is not EditableEstimateRow row) return;
        static Action Restore(string value, Action<string> write) => () => write(value);
        // Numeric template bindings are Explicit and stage inputs are OneWay.
        // The text/area bindings can have updated their source before focus leaves.
        // Capture just that field, not the authoritative row or any accepted overlay.
        Action? reset = Field(e.Column) switch
        {
            "name" => Restore(row.Name, value => row.Name = value),
            "unit" => Restore(row.Unit, value => row.Unit = value),
            "note" => Restore(row.Note, value => row.Note = value),
            "basis" => Restore(row.Basis, value => row.Basis = value),
            "area_manual" => Restore(row.AreaUnitEditText, value => row.AreaUnitEditText = value),
            _ => null
        };
        _estimateTabDraft = new(row, e.Column, e.EditingElement, _estimate, _scopedCursor, nonce, _scopedEstimateVisit, reset)
        {
            GroupIds = row.IsGroup ? row.GroupMemberIds.ToArray() : null,
            GroupField = row.IsGroup ? Field(e.Column) : null,
            GroupInitialInput = row.IsGroup ? GridEditInteraction.FindTextEditor(e.EditingElement)?.Text : null,
            GroupLabel = row.Source.Name
        };
    }

    private bool EstimateGroupDraftCurrent(EstimateTabDraft draft) => ReferenceEquals(draft.Document, _estimate) &&
        ReferenceEquals(draft.Cursor, _scopedCursor) && draft.Nonce == _scopedReadNonce && draft.Visit == _scopedEstimateVisit &&
        draft.GroupIds is { } ids && ids.SequenceEqual(draft.Row.GroupMemberIds) && Field(draft.Column) == draft.GroupField &&
        (_scopedFormulaEdit is not {GroupFifo:not null} group || !ReferenceEquals(group.Row,draft.Row) ||
            !ReferenceEquals(group.Column,draft.Column) || EstimateGroupFifoOriginalCurrent(group));

    private bool PreserveEstimateGroupDraft(EstimateTabDraft draft, string input)
    {
        if (draft.GroupIds is not { Length: > 1 } ids || draft.GroupField is not { } field ||
            draft.GroupInitialInput is not { } initial || CostEditorUnchanged(null, initial, input)) return false;
        return PreserveComplexCostDraft(ids, field, input, draft.GroupLabel, draft.RecoveredGroupInput,
            value => draft.RecoveredGroupInput = value, "Правка не отправлена: исходная группа КП изменилась во время ввода.");
    }

    private bool CancelEstimateTabDraft(Func<bool> ownerCurrent)
    {
        if (_estimateTabDraft is not { } draft ||
            !ReferenceEquals(draft.Element, GridEditInteraction.EditingCellContent(EstimateGrid)) ||
            !ReferenceEquals(draft.Row, EstimateGrid.CurrentCell.Item) || draft.Column != EstimateGrid.CurrentCell.Column)
            return false;
        bool Owner() => ownerCurrent() && ReferenceEquals(draft.Document, _estimate) && ReferenceEquals(draft.Cursor, _scopedCursor) &&
            draft.Nonce == _scopedReadNonce && draft.Visit == _scopedEstimateVisit;
        if (!Owner()) return false;
        _cancelingEstimateTabDraft = draft;
        try { return GridEditInteraction.TryCancelTabEditor(EstimateGrid, Owner, _ => draft.Restore?.Invoke()); }
        finally { if (ReferenceEquals(_cancelingEstimateTabDraft, draft)) _cancelingEstimateTabDraft = null; }
    }


    // Native Escape must restore the exact clean identity draft just like
    // tab cancellation, not invalidate the entire published estimate.
    private bool TryRestoreCancelledScopedIdentityDraft(DataGridCellEditEndingEventArgs e)
    {
        var field = Field(e.Column);
        if (e.EditAction != DataGridEditAction.Cancel || field is not ("name" or "unit") ||
            _inlineStageColumns.Contains(e.Column) ||
            e.Row.Item is not EditableEstimateRow { IsSystem: false, IsVirtual: false, IsSub: false, IsAreaSummary: false, OutOfKp: false } row ||
            _estimateTabDraft is not { Restore: { } restore, Document: { Locked: false } document } draft ||
            _scopedTextEdit is not { } text ||
            GridEditInteraction.FindTextEditor(e.EditingElement) is not { } editor ||
            editor.GetBindingExpression(TextBox.TextProperty) is not { } binding ||
            binding.ParentBinding.Mode != System.Windows.Data.BindingMode.TwoWay ||
            binding.ParentBinding.Path?.Path != (field == "name" ? nameof(EditableEstimateRow.Name) : nameof(EditableEstimateRow.Unit)))
            return false;

        var source = row.Source;
        var originalValue = field == "name" ? source.Name : source.Unit;
        bool Owner() => ReferenceEquals(_estimateTabDraft, draft) && ReferenceEquals(_scopedTextEdit, text) &&
            ReferenceEquals(draft.Row, row) && ReferenceEquals(draft.Column, e.Column) &&
            ReferenceEquals(draft.Element, e.EditingElement) && ReferenceEquals(draft.Document, _estimate) &&
            ReferenceEquals(draft.Cursor, _scopedCursor) && draft.Nonce == _scopedReadNonce && draft.Visit == _scopedEstimateVisit &&
            ReferenceEquals(text.Row, row) && ReferenceEquals(text.Column, e.Column) && ReferenceEquals(text.Editor, editor) &&
            text.Nonce == _scopedReadNonce && text.Connection == _sqlConnectionString &&
            text.Contract == _contractId && text.Session == _scopedSession && ReferenceEquals(text.Cursor, _scopedCursor) &&
            ReferenceEquals(_scopedIdentityCursor, _scopedCursor) &&
            ReferenceEquals(text.Original, DisplayedTextOriginal(row.Id, field)) &&
            ReferenceEquals(row.Source, source) && RowViewIndex.ByPositionId.TryGetValue(row.Id, out var currentRow) &&
            ReferenceEquals(currentRow, row) && ReferenceEquals(editor.DataContext, row) &&
            ReferenceEquals(EstimateGrid.CurrentCell.Item, row) && ReferenceEquals(EstimateGrid.CurrentCell.Column, e.Column) &&
            ReferenceEquals(GridEditInteraction.EditingCellContent(EstimateGrid), e.EditingElement) &&
            ReferenceEquals(editor.GetBindingExpression(TextBox.TextProperty), binding);
        bool Ready() => Owner() && _visibleEstimateMode == "estimate" && EstimateTablePanel.IsLoaded && EstimateTablePanel.IsVisible &&
            Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId, _objectId, this) &&
            _publishedEstimateRevision.Length != 0 && ScopedEstimateReady(document) &&
            !HasUnsettledCacheWrites && _scopedCellBurst is null && _scopedAreaEdit is null && _scopedFormulaEdit is null;

        if (!Ready()) return false;
        restore(); // Field-only restoration captured before editing; no row-wide reset.
        if (!Owner()) return true; // A synchronous callback retired this editor; do not touch its replacement.
        if (!Ready() || (field == "name" ? row.Name : row.Unit) != originalValue) return false;
        binding.UpdateTarget(); // LostFocus must not write the discarded draft back.
        if (!Owner()) return true;
        if (!Ready() || editor.Text != originalValue) return false;
        _estimateTabDraft = null;
        EndScopedTextEdit();
        return true;
    }

    private static bool IsEstimateTextField(string? field) => field is "note" or "basis" or "name" or "unit";

    // An addressed note/plan reservation can exist before its immutable FIFO
    // command is prepared. Cancelling a DIFFERENT, unsubmitted purchase draft
    // must not invalidate that authoritative revision or discard its reservation.
    private bool TryRestoreCancelledAddressedPurchaseDraft(DataGridCellEditEndingEventArgs e)
    {
        if(e.EditAction!=DataGridEditAction.Cancel || !ReferenceEquals(e.Column,PurchaseColumn) || _inlineStageColumns.Contains(e.Column) ||
            e.Row.Item is not EditableEstimateRow {IsPendingInsert:false,IsTypeHeader:false,IsSystem:false,IsVirtual:false,IsGroup:false,
                IsSub:false,IsAreaSummary:false,OutOfKp:false,UneditedRootMoney:true} row ||
            _estimateTabDraft is not {Restore:null,Document:{Locked:false} document} draft ||
            _scopedCellBurst is not {AddressedPurchaseLane:true,CompanyRows:{} roots} burst || roots.Count==0 ||
            roots.Contains(row.Id) || burst.Pending.Any(p=>p.Id==row.Id) || burst.Accepted.Any(a=>a.Id==row.Id) ||
            !AddressedPurchaseEditorReady(row,out var basis,out var proof) || basis is null || proof is null ||
            GridEditInteraction.FindTextEditor(e.EditingElement) is not {} editor || editor.GetBindingExpression(TextBox.TextProperty) is not {} binding ||
            binding.ParentBinding.Mode!=System.Windows.Data.BindingMode.TwoWay ||
            binding.ParentBinding.UpdateSourceTrigger!=System.Windows.Data.UpdateSourceTrigger.Explicit ||
            binding.ParentBinding.Path?.Path!=nameof(EditableEstimateRow.PurchaseText))return false;

        var source=row.Source;
        var original=EstimateVisualPolicy.Money(source.PurchasePrice);
        var gridSource=EstimateGrid.ItemsSource;
        bool Owner()=>ReferenceEquals(_estimateTabDraft,draft) && ReferenceEquals(draft.Row,row) && ReferenceEquals(draft.Column,e.Column) &&
            ReferenceEquals(draft.Element,e.EditingElement) && ReferenceEquals(document,_estimate) && ReferenceEquals(draft.Cursor,_scopedCursor) &&
            draft.Nonce==_scopedReadNonce && draft.Visit==_scopedEstimateVisit && ReferenceEquals(row.Source,source) &&
            ReferenceEquals(gridSource,EstimateGrid.ItemsSource) && ReferenceEquals(EstimateGrid.ItemContainerGenerator.ItemFromContainer(e.Row),row) &&
            ReferenceEquals(EstimateGrid.CurrentCell.Item,row) && ReferenceEquals(EstimateGrid.CurrentCell.Column,e.Column) &&
            ReferenceEquals(GridEditInteraction.EditingCellContent(EstimateGrid),e.EditingElement) && ReferenceEquals(editor.DataContext,row) &&
            ReferenceEquals(editor.GetBindingExpression(TextBox.TextProperty),binding);
        bool Ready()=>Owner() && _visibleEstimateMode=="estimate" && EstimateTablePanel.IsLoaded && EstimateTablePanel.IsVisible &&
            Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId,_objectId,this) &&
            ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(roots,burst.CompanyRows) && !roots.Contains(row.Id) &&
            !burst.Pending.Any(p=>p.Id==row.Id) && !burst.Accepted.Any(a=>a.Id==row.Id) && ScopedCellBurstCurrent(burst) &&
            AddressedPurchaseEditorReady(row,out var currentBasis,out var currentProof) && ReferenceEquals(currentBasis,basis) &&
            ReferenceEquals(currentProof,proof) && row.UneditedRootMoney && row.PurchaseText==original;

        if(!Ready())return false;
        binding.UpdateTarget(); // The Explicit source was never submitted. Restore this field only.
        if(!Owner())return true; // Synchronous binding callbacks retired this exact editor; do not touch a replacement.
        if(!Ready() || editor.Text!=original)return false;
        _estimateTabDraft=null;
        _scopedAreaEdit=null;
        EndScopedTextEdit();
        EndEstimateFormulaEdit();
        StartupTrace.Mark("addressed_purchase_cancel_local_restored");
        return true;
    }

    private object? DisplayedTextOriginal(long id, string field)
    {
        if (field is "name" or "unit") return _scopedEstimateIdentity;
        if (_scopedCellBurst?.Text.GetValueOrDefault((id, field)) is { } own) return own;
        if (_scopedCells is not { } cells) return null;
        return field == "note" ? cells.Notes.GetValueOrDefault(id) :
            cells.AdditionalText.GetValueOrDefault((id, field));
    }

    private object? DisplayedAreaOriginal(long id) =>
        _scopedEstimateIdentity is { } identity && identity.Supports(id, "area_manual")
            ? identity.Rows[id] : _scopedCells?.Numbers.GetValueOrDefault((id, "area_manual"));

    private static string AreaOriginalText(object original) => original switch
    {
        SqlEstimateIdentityOriginal.Row row => SqlScopedNumericCell.DisplayEvidence(row.Manual, null),
        SqlScopedNumericCell cell => cell.InputText,
        _ => throw new InvalidOperationException("Missing native area original.")
    };

    private void BeginScopedTextEdit(DataGridPreparingCellForEditEventArgs e)
    {
        EndScopedTextEdit();
        _scopedTextEditStarted = false;
        var field = Field(e.Column);
        if (!IsEstimateTextField(field) || _inlineStageColumns.Contains(e.Column) ||
            e.Row.Item is not EditableEstimateRow { IsPendingInsert: false } row ||
            _scopedReadNonce is not { } nonce) return;
        _scopedTextEditStarted = true;
        if (field is null || _scopedCursor is not { IsPartial: false } cursor ||
            !CanEditScopedCell(row, field) || DisplayedTextOriginal(row.Id, field) is not { } original ||
            GridEditInteraction.FindTextEditor(e.EditingElement) is not { } editor) return;
        _scopedTextEdit = new(row, e.Column, editor, nonce, _sqlConnectionString, _contractId,
            _scopedSession, cursor, original, editor.Text, e.EditingEventArgs is not TextCompositionEventArgs);
        editor.Unloaded += ScopedTextEditor_Unloaded;
    }

    private void ScopedTextEditor_Unloaded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _scopedTextEdit?.Editor)) EndScopedTextEdit();
    }

    private void EndScopedTextEdit()
    {
        if (_scopedTextEdit is { } textEdit) textEdit.Editor.Unloaded -= ScopedTextEditor_Unloaded;
        _scopedTextEdit = null;
        // Keep the entry mode until the next PreparingCellForEdit. An
        // unloaded editor must not acquire permission to use legacy saving.
    }

    private void EstimateGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        using var admissionTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_beginning_edit");
        _estimateGroupFifoOpening=null;
        if (_estimateProjectionPublishing || _estimateReadbackPublicationPending)
        {
            e.Cancel = true;
            return;
        }
        if (e.Row.Item is not EditableEstimateRow row) { e.Cancel = true; return; }
        if (row.IsPendingInsert)
        {
            e.Cancel = !CanEditPendingInsert(row, Field(e.Column));
            return;
        }
        if (_inlineStageColumns.Contains(e.Column))
        {
            e.Cancel = !CanEditInlineStage(row, e.Column, out _);
            return;
        }
        var field=Field(e.Column);
        if(_refreshing && field=="price" && _scopedCellBurst is {CrossNotesJoined:true} &&
            ReferenceEquals(sender,EstimateGrid) && ReferenceEquals(EstimateGrid.ItemContainerGenerator.ItemFromContainer(e.Row),row) &&
            _estimate is {Locked:false} joinedEstimate && EstimateEditorPolicy.CellAllowed(field,row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,row.IsAreaSummary,
                false,joinedEstimate.SmrMode=="pos",joinedEstimate.BasisAllowed,_serverConflict,0))
            TryContinueJoinedNoteReadback(row,row.Id,field,"estimate");
        // The existing group FIFO also adopts one physical leaf of a
        // different expanded Same group after an exact own pair receipt.
        if (_refreshing && (row.IsGroup || _scopedCellBurst?.GroupLane is {Mode:"estimate"} ||
            row.DisplayIndentLevel==1 && _doc.CompanyId is null &&
            _scopedCellBurst is {PurchasePair:not null,GroupLane:null} && field is ("qty" or "price" or "purchase_price")))
            TryContinueEstimateGroupFifoReadback(row,field);
        if (_refreshing && _scopedCellBurst is {FinancialRootBasis:not null} && (FinancialRootEditorReady(row,field,out _) ||
            field=="note" && FinancialRootNoteEditorReady(row,out _,out _) ||
            field is ("name" or "unit") && FinancialRootIdentityEditorReady(row,field,out _,out _)))
            TryContinueScopedInputReadback("estimate",row.Id,financialField:field);
        if (_refreshing && field=="price" && _scopedCellBurst?.LinkedPriceSeries?.RootOnlyPrice==true &&
            LinkedPriceSeriesEditorReady(row,out _,out _))
            TryContinueScopedInputReadback("estimate",row.Id);
        if (_refreshing && _scopedCellBurst is {AddressedPurchaseLane:true} &&
            (field=="purchase_price" && AddressedPurchaseEditorReady(row,out _,out _) ||
             field=="note" && AddressedNoteEditorReady(row,out _,out _)))
            TryContinueScopedInputReadback("estimate",row.Id);
        if (_refreshing && _scopedCellBurst is {} group && SameGroupQuantityEditorReady(group,row,field,readingOwn:true))
            TryContinueScopedInputReadback("estimate",row.Id);
        // Only a new real editor may interrupt its own read-only ACK snapshot. Never
        // do this in CanExecute or formula/text getters (they also run during layout).
        if (_refreshing && !DeferredFinancialPending && _scopedCellBurst is { Running:false, CostTabOwner:null, PurchasePair:null, FinancialRootBasis:null } burst &&
            (!burst.Accepted.Any(input=>input.Id==row.Id) || field is "name" or "unit" &&
                _scopedEstimateIdentity is {} mixed && ConfirmedRootNumbersBeforeText(burst,mixed,row.Id,"estimate") ||
                ConfirmedRootTextsBeforeNumber(burst,row.Id,field,"estimate") || ConfirmedMixedNoteEditor(burst,row.Id,field,"estimate")) && _estimate is {Locked:false} &&
            !row.IsVirtual && !row.IsSystem && !row.IsSub && !row.IsGroup && !row.IsAreaSummary && !row.OutOfKp &&
            RowViewIndex.ByPositionId.TryGetValue(row.Id,out var displayed) && ReferenceEquals(row,displayed) &&
            // Ordinary names/units can supersede only their own exact text
            // receipt prefix, never a financial or grouped readback.
            (field is ("name" or "unit") ? IdentityBurstReady(_scopedEstimateIdentity,row.Id,field,"estimate",resumingRead:true) :
                ConfirmedMixedNoteEditor(burst,row.Id,field,"estimate") || IndependentRootCandidate(burst,row.Id,field,"estimate",confirmed:true) || OrdinaryEstimateMoneyOwner &&
                (ConfirmedRootTextsBeforeNumber(burst,row.Id,field,"estimate") || !OrdinaryIdentityTextPrefix(burst) && field is ("qty" or "price" or "work_price")) &&
                _scopedCells is { } cells && (CanProjectIndependentLeaf(row.Source,field!,cells) || field=="purchase_price" &&
                    ConfirmedRootTextsBeforeNumber(burst,row.Id,field,"estimate") && HasPublishedIndependentLeaf(row.Id,burst.Cursor,burst.Nonce) &&
                    MixedRootNumber("estimate",row.Id,field) is {} purchase && row.Source.PurchasePrice==
                        (purchase.Value.Value is double raw?Money.FromDouble(raw):(decimal?)null))))
            TryContinueScopedInputReadback("estimate",allowQuantityReadToFinish:field is "name" or "unit");
        e.Cancel = !CanEditEstimateCell(row, field);
        if(!e.Cancel && CaptureEstimateGroupFifoOpening(row,e.Column,field)==false)e.Cancel=true;
    }

    private bool CanEditEstimateCell(EditableEstimateRow row, string? field,GroupFifoEditorOwner? groupFifo=null)
    {
        if (_scopedReadNonce is not null) return CanEditScopedCell(row, field,groupFifo);
        if (!ActiveEstimateWriter() || _visibleEstimateMode != "estimate" ||
            !(row.IsGroup ? EstimateGrid.Items.Contains(row) : ContainsEstimateRow(row)) ||
            _cellSaveQueue.Blocked || _saveError is not null)
            return false;
        if (!EstimateEditorPolicy.CellAllowed(field, row.IsVirtual, row.IsSystem, row.IsSub,
                row.IsGroup, row.IsAreaSummary, _estimate?.Locked == true, _estimate?.SmrMode == "pos",
                _estimate?.BasisAllowed == true, _serverConflict, Volatile.Read(ref _pendingWrites)))
            return false;
        if (field is "basis" or "area_manual" &&
            !new SqlConnectionStringBuilder(_sqlConnectionString).InitialCatalog
                .StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
        {
            SetStatus("Новые поля м²/Обоснование пока редактируются только в GmcSmetaPilot_*.", true);
            return false;
        }
        return true;
    }

    private void EstimateGrid_PreparingCellForEdit(object sender,
        DataGridPreparingCellForEditEventArgs e)
    {
        using var prepareTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_prepare_cell");
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_prepare_draft")) CaptureEstimateTabDraft(e);
        // Even a cancelled edit can leave transient TwoWay binding values.
        // Require a full reconciliation before taking the tab cache shortcut.
        // Owned virtual drafts already require a full structural readback.
        // Invalidating the frozen revision here would reject their own insert.
        // Scoped stage cells use a one-way template and exact immutable
        // allocation originals. They cannot invalidate their own admission.
        if (e.Row.Item is not EditableEstimateRow { IsPendingInsert: true } &&
            _scopedReadNonce is null)
            _publishedEstimateRevision = "";
        // A displayed automatic or rounded area is not the native override.
        // In the scoped editor show the frozen nullable scalar instead, so
        // opening an untouched cell cannot create a manual value or round one.
        _scopedAreaEdit = null;
        if (_scopedReadNonce is { } areaNonce && Field(e.Column) == "area_manual" &&
            e.Row.Item is EditableEstimateRow { IsPendingInsert: false } areaRow)
        {
            var areaOriginal = DisplayedAreaOriginal(areaRow.Id);
            var areaEditor = GridEditInteraction.FindTextEditor(e.EditingElement);
            _scopedAreaEdit = new(areaRow, e.Column, areaEditor, areaNonce, _sqlConnectionString,
                _contractId, _scopedSession, _scopedCursor, areaOriginal, _scopedEstimateVisit);
            if (areaOriginal is not null)
            {
                areaRow.AreaUnitEditText = AreaOriginalText(areaOriginal);
                areaEditor?.SetCurrentValue(TextBox.TextProperty, AreaOriginalText(areaOriginal));
            }
        }
        // Every editable cell, including the Name/Price template columns,
        // must focus the actual TextBox on the first edit activation.
        GridEditInteraction.FocusTextEditor(EstimateGrid, e);
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_prepare_text")) BeginScopedTextEdit(e);
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_prepare_formula")) BeginEstimateFormulaEdit(e);
    }

    private void EstimateGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        using var inputTiming = GridEditInteraction.MeasureCellCommit(sender, e);
        if(sender is DataGrid acceptedGrid && GridEditInteraction.TryFinishAcceptedCellEdit(acceptedGrid,e))return;
        var endingBox=GridEditInteraction.FindTextEditor(e.EditingElement);
        var directOrigin=_directFormulaOrigins.Original(e,endingBox);
        if(directOrigin?.GroupFifoCancelled==true)return;
        void ResolveNativeDirectEditor(string raw)
        {
            e.Cancel=false;
            if(directOrigin is null || sender is not DataGrid grid || endingBox?.Text!=raw)return;
            GridEditInteraction.MarkAcceptedCellEdit(grid,e);
            if(directOrigin.NativeFinishQueued)return;
            directOrigin.NativeFinishQueued=true;
            var visit=_scopedEstimateVisit;var document=_estimate;var cursor=_scopedCursor;
            GridEditInteraction.FinishRowAfterCellEdit(grid,e,System.Windows.Threading.DispatcherPriority.Loaded,
                ()=>!_detached && visit==_scopedEstimateVisit && ReferenceEquals(grid,EstimateGrid) &&
                    ReferenceEquals(document,_estimate) && ReferenceEquals(cursor,_scopedCursor) && _visibleEstimateMode=="estimate");
        }
        void DirectHandedOff(string raw)
        {
            if(directOrigin is null)return;
            directOrigin.HandedOffInput=raw;
            ResolveNativeDirectEditor(raw);
        }
        if(directOrigin is {OtherRoute:false} old && endingBox is not null)
        {
            if(old.HandedOffInput is not null || !ReferenceEquals(old,_scopedFormulaEdit))
            {
                // A stale event belongs to this editor's exact old input, not
                // to the current editor. Retain unsent text before native close.
                if(!PreserveRetiredDirectFormula(old,endingBox.Text)){e.Cancel=true;return;}
                if(e.EditAction==DataGridEditAction.Commit)ResolveNativeDirectEditor(endingBox.Text);
                return;
            }
            // Reentrant WPF callbacks before actual reservation must not
            // submit a second ticket. The outer event retains the input.
            if(old.Committing){e.Cancel=true;return;}
            if(old.GroupFifo is not null && !EstimateGroupFifoOriginalCurrent(old))
            {
                if(!PreserveRetiredDirectFormula(old,endingBox.Text)){e.Cancel=true;return;}
                if(e.EditAction==DataGridEditAction.Commit)ResolveNativeDirectEditor(endingBox.Text);
                if(ReferenceEquals(old,_scopedFormulaEdit))EndEstimateFormulaEdit();
                return;
            }
        }
        if (_estimateTabDraft is { GroupIds.Length: > 1 } group && ReferenceEquals(group.Row, e.Row.Item) &&
            ReferenceEquals(group.Column, e.Column) && ReferenceEquals(group.Element, e.EditingElement) &&
            (!EstimateGroupDraftCurrent(group) || _serverConflict || _scopedUnresolved is not null) &&
            GridEditInteraction.FindTextEditor(e.EditingElement) is { } groupEditor)
        {
            PreserveEstimateGroupDraft(group, groupEditor.Text);
            if (e.EditAction == DataGridEditAction.Commit)
            {
                e.Cancel = true;
                SetStatus("Исходная группа КП изменилась. Ввод не отправлен.", true);
                return;
            }
        }
        if (e.EditAction != DataGridEditAction.Commit)
        {
            if(e.EditAction==DataGridEditAction.Cancel && directOrigin is {HandedOffInput:null,OtherRoute:false,TrackedNumeric:true} cancelledCross &&
                _scopedCellBurst is {SupersededOwnRead.JoinedTarget:not null} joinedBurst && e.Row.Item is EditableEstimateRow joinedRow &&
                ReferenceEquals(cancelledCross.Row,joinedRow) && ReferenceEquals(cancelledCross.Column,e.Column) &&
                ReferenceEquals(cancelledCross.Editor,endingBox) && Field(e.Column)=="price" &&
                CrossTabNoteEditor(joinedBurst,joinedRow,joinedRow.Id,"price","estimate") is not null &&
                endingBox?.GetBindingExpression(TextBox.TextProperty) is {} joinedBinding &&
                joinedBinding.ParentBinding.UpdateSourceTrigger==System.Windows.Data.UpdateSourceTrigger.Explicit)
            {
                // Cancel only the unsubmitted target; the old note receipts
                // and mandatory readback survive. Retire duplicate native events.
                cancelledCross.GroupFifoCancelled=true;
                if(_estimateTabDraft is {} joinedDraft && ReferenceEquals(joinedDraft.Row,joinedRow) && ReferenceEquals(joinedDraft.Column,e.Column) &&
                    ReferenceEquals(joinedDraft.Element,e.EditingElement))_estimateTabDraft=null;
                if(ReferenceEquals(cancelledCross,_scopedFormulaEdit))EndEstimateFormulaEdit();
                joinedBinding.UpdateTarget();
                _reloadTimer.Start();
                return;
            }
            if(e.EditAction==DataGridEditAction.Cancel && directOrigin is {GroupFifo:not null,HandedOffInput:null,OtherRoute:false} cancelledGroup &&
                EstimateGroupFifoOriginalCurrent(cancelledGroup) &&
                endingBox?.GetBindingExpression(TextBox.TextProperty) is {} cancelledGroupBinding &&
                cancelledGroupBinding.ParentBinding.UpdateSourceTrigger==System.Windows.Data.UpdateSourceTrigger.Explicit)
            {
                // Escape discards only this unsubmitted group. The previous
                // group still owns its accepted preview and pending readback.
                cancelledGroup.GroupFifoCancelled=true;
                if(_estimateTabDraft is {} currentDraft && ReferenceEquals(currentDraft.Row,cancelledGroup.Row) &&
                    ReferenceEquals(currentDraft.Column,e.Column) && ReferenceEquals(currentDraft.Element,e.EditingElement))
                    _estimateTabDraft=null;
                if(ReferenceEquals(cancelledGroup,_scopedFormulaEdit))EndEstimateFormulaEdit();
                cancelledGroupBinding.UpdateTarget();
                return;
            }
            if (e.EditAction == DataGridEditAction.Cancel && _cancelingEstimateTabDraft is { } draft &&
                ReferenceEquals(draft.Row, e.Row.Item) && ReferenceEquals(draft.Column, e.Column) &&
                ReferenceEquals(draft.Element, e.EditingElement))
            {
                // The exact local field has been restored. Do not clear the
                // row-wide pending price/color slots or start a new SQL read.
                if (ReferenceEquals(_estimateTabDraft, draft))
                {
                    _estimateTabDraft = null;
                    _scopedAreaEdit = null;
                    EndScopedTextEdit();
                    EndEstimateFormulaEdit();
                }
                return;
            }
            if(TryDiscardReturnedTerminalNote(e))return;
            if(TryDiscardUntouchedReturnedParentQuantity(e,endingBox))return;
            if (TryRestoreCancelledScopedIdentityDraft(e)) return;
            if (TryRestoreCancelledAddressedPurchaseDraft(e)) return;
            _scopedAreaEdit = null;
            EndScopedTextEdit();
            EndEstimateFormulaEdit();
            if (_scopedReadNonce is not null && !_inlineStageColumns.Contains(e.Column))
            {
                // Financial numeric TextBoxes bind Explicit. Escape on a
                // previously reserved root must discard only this editor, not
                // clear row-wide previews belonging to earlier own receipts.
                if (e.EditAction==DataGridEditAction.Cancel && !_refreshing && !_detached && !_serverConflict &&
                    e.Row.Item is EditableEstimateRow reserved && Field(e.Column) is string reservedField && reservedField is ("price" or "purchase_price" or "qty") &&
                    FinancialRootEditorReady(reserved,reservedField,out var reservedBasis) &&
                    TryFinancialRootProjection(reservedBasis!,reserved.Id,reservedField,out _,out _,out var latest) && latest is not null &&
                    GridEditInteraction.FindTextEditor(e.EditingElement) is {} reservedBox &&
                    ReferenceEquals(reservedBox.DataContext,reserved) &&
                    reservedBox.GetBindingExpression(TextBox.TextProperty) is {} reservedBinding &&
                    reservedBinding.ParentBinding.UpdateSourceTrigger==System.Windows.Data.UpdateSourceTrigger.Explicit)
                {
                    reservedBinding.UpdateTarget();
                    return;
                }
                // CellEditEnding precedes WPF rollback. Only reset a clean,
                // published model whose editor cannot update the source again.
                if (e.EditAction == DataGridEditAction.Cancel && !_refreshing && !_detached &&
                    !_serverConflict &&
                    (!HasUnsettledCacheWrites && _scopedCellBurst is null ||
                     _scopedCellBurst?.CompanyRows is not null && e.Row.Item is EditableEstimateRow other &&
                        (Field(e.Column) == "qty" && CompanyEstimateQuantity(other) ||
                         FinancialRootEditorReady(other,Field(e.Column),out _))) &&
                    _publishedEstimateRevision.Length != 0 && _publishedEstimateRevision == _serverRevision &&
                    e.Row.Item is EditableEstimateRow { IsSystem: false, IsVirtual: false } cancelled &&
                    Field(e.Column) is ("price" or "qty" or "purchase_price" or "work_price" or "note" or "basis") &&
                    _rows.Contains(cancelled) &&
                    _scopedCellBurst?.LastFinancialReservation?.ContainsKey(cancelled.Id)!=true &&
                    GridEditInteraction.FindTextEditor(e.EditingElement) is { } box &&
                    ReferenceEquals(box.DataContext, cancelled) &&
                    box.GetBindingExpression(TextBox.TextProperty) is { } binding &&
                    cancelled.TryReuseAuthoritative(cancelled.Source))
                {
                    binding.UpdateTarget(); // LostFocus must not write the discarded text back.
                    return;
                }
                _publishedEstimateRevision = "";
                RequestRefresh(); // uncertain owner or a pending preview needs authoritative readback
            }
            return;
        }
        using var ownerTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_commit_owner_checks");
        var row = e.Row.Item as EditableEstimateRow;
        var field = Field(e.Column);
        var editor = GridEditInteraction.FindTextEditor(e.EditingElement);
        // Fail before any competing route, even when the stale event now
        // advertises a different row kind, column or editor.
        if ((_scopedTextEditStarted || (_scopedReadNonce is not null && IsEstimateTextField(field) &&
                row is { IsPendingInsert: false } && !_inlineStageColumns.Contains(e.Column))) &&
            (row is not { IsPendingInsert: false, IsSystem: false, IsTypeHeader: false } ||
             field is null || !IsEstimateTextField(field) || _inlineStageColumns.Contains(e.Column) ||
             _scopedTextEdit is not { } textEdit || !ReferenceEquals(textEdit.Row, row) ||
             !ReferenceEquals(textEdit.Column, e.Column) || !ReferenceEquals(textEdit.Editor, editor) ||
             textEdit.Nonce != _scopedReadNonce || textEdit.Connection != _sqlConnectionString ||
             textEdit.Contract != _contractId || textEdit.Session != _scopedSession ||
             !ReferenceEquals(textEdit.Cursor, _scopedCursor) ||
             !ReferenceEquals(textEdit.Original, DisplayedTextOriginal(row.Id, field))))
        {
            e.Cancel = true;
            SetStatus("Исходный текст S-01 изменился. Отмените ввод и повторите после сверки.", true);
            return;
        }
        // A refresh, signature or conflict may arrive between begin and commit.
        // Area input was prepared from a specific native nullable FLOAT. Never
        // use an independently refreshed original to authorize that old input.
        var areaCommit = _scopedAreaEdit;
        var ordinaryRootArea = !_inlineStagesOn && _doc is { Kind: "kp", IsStage: false } &&
            areaCommit?.Row is { IsSub: false, Source.ParentPositionId: null };
        bool AreaCommitCurrent() =>
            !(row is not { IsPendingInsert: false, IsSystem: false, IsTypeHeader: false } ||
              field != "area_manual" || _inlineStageColumns.Contains(e.Column) || editor is null ||
              areaCommit is not { } pinned || !ReferenceEquals(areaCommit, _scopedAreaEdit) ||
              !ReferenceEquals(e.Row.Item, row) || !ReferenceEquals(pinned.Row, row) ||
              !ReferenceEquals(pinned.Column, e.Column) || !ReferenceEquals(pinned.Editor, editor) ||
              pinned.Nonce != _scopedReadNonce || pinned.Connection != _sqlConnectionString ||
              pinned.Contract != _contractId || pinned.Session != _scopedSession ||
              ordinaryRootArea && pinned.Visit != _scopedEstimateVisit ||
              pinned.Cursor is not { IsPartial: false } || !ReferenceEquals(pinned.Cursor, _scopedCursor) ||
              pinned.Original is null ||
              !ReferenceEquals(pinned.Original, DisplayedAreaOriginal(row.Id)));
        if ((_scopedAreaEdit is not null || (_scopedReadNonce is not null && field == "area_manual" &&
                row is { IsPendingInsert: false } && !_inlineStageColumns.Contains(e.Column))) && !AreaCommitCurrent())
        {
            e.Cancel = true;
            SetStatus("Исходная площадь S-01 изменилась. Отмените ввод и повторите после сверки.", true);
            return;
        }
        if (row is null || row.IsSystem) return;
        var formulaCommit = _scopedFormulaEdit;
        if(formulaCommit?.GroupFifo is not null && !ReferenceEquals(directOrigin,formulaCommit))
        { e.Cancel=true;return; }
        var textCommit = _scopedTextEdit;
        bool TextCommitCurrent() => textCommit is null ||
            (ReferenceEquals(textCommit, _scopedTextEdit) && ReferenceEquals(textCommit.Editor, editor) &&
             ReferenceEquals(textCommit.Row, row) && ReferenceEquals(textCommit.Column, e.Column) &&
             textCommit.Nonce == _scopedReadNonce && textCommit.Session == _scopedSession &&
             textCommit.Connection == _sqlConnectionString && textCommit.Contract == _contractId &&
             ReferenceEquals(textCommit.Cursor, _scopedCursor) && field is not null &&
             ReferenceEquals(textCommit.Original, DisplayedTextOriginal(row.Id, field)));
        bool FormulaCommitCurrent() => formulaCommit is null ||
            (ReferenceEquals(formulaCommit, _scopedFormulaEdit) &&
             formulaCommit.Nonce == _scopedReadNonce && formulaCommit.Connection == _sqlConnectionString &&
             formulaCommit.Contract == _contractId && formulaCommit.Session == _scopedSession &&
             ReferenceEquals(formulaCommit.Cursor, _scopedCursor) &&
             (formulaCommit.GroupFifo is null || EstimateGroupFifoOriginalCurrent(formulaCommit)));
        ownerTiming?.Dispose();
        bool resolved,formulaUnchanged;
        string? scopedFormulaInput;
        if(directOrigin is not null)directOrigin.Committing=true;
        try
        {
            using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_commit_formula"))
                resolved=ResolveEstimateFormulaEdit(e,out formulaUnchanged,out scopedFormulaInput);
        }
        finally {if(directOrigin is not null)directOrigin.Committing=false;}
        if (!resolved)
        {
            if(directOrigin is not null && !ReferenceEquals(directOrigin,_scopedFormulaEdit) && endingBox is not null)
                PreserveRetiredDirectFormula(directOrigin,endingBox.Text);
            e.Cancel=true;return;
        }
        // Restoring an untouched formula's display text can synchronously close
        // or replace the editor. Do not let the old event enter another route.
        if (formulaCommit is not null && !FormulaCommitCurrent()) { e.Cancel = true; return; }
        if (_inlineStageColumns.Contains(e.Column))
        {
            if (GridEditInteraction.FindTextEditor(e.EditingElement) is not { } stageEditor ||
                !SaveInlineStageCell(row, e.Column, stageEditor.Text)) e.Cancel = true;
            return;
        }
        if (field is null || editor is null) return;
        if (row.IsTypeHeader) return;

        // CellEditEnding fires BEFORE WPF writes its binding. Capture the editor's exact text,
        // including an unfinished formula, rather than reading the previous model value.
        var input = scopedFormulaInput ?? editor.Text;
        if (row.IsPendingInsert)
        {
            if (!CommitPendingInsertCell(row, field, input)) e.Cancel = true;
            else if (field is ("price" or "qty" or "purchase_price" or "work_price") && ReferenceEquals(editor.DataContext, row))
                editor.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            return;
        }
        bool admitted;
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_commit_admission"))
            admitted=CanEditEstimateCell(row,field,formulaCommit?.GroupFifo);
        if (!admitted)
        {
            e.Cancel = true;
            return;
        }
        if (_scopedReadNonce is not null)
        {
            // Merely opening a historical note/basis/name/unit must not trim
            // it, convert NULL to empty text or add an unnecessary FIFO item.
            // A changed input (including an explicit clear) still uses the
            // existing field policy and exact transactional writer.
            if (IsEstimateTextField(field) && _scopedTextEdit is { PreserveUntouched: true } text &&
                string.Equals(input, text.InitialInput, StringComparison.Ordinal))
            {
                EndScopedTextEdit();
                return;
            }
            // No mutation or history for an untouched native override. In
            // particular an old FLOAT need not round-trip through NumberText.
            if (field == "area_manual" && _scopedAreaEdit is { Original: { } areaOriginal } &&
                string.Equals(input, AreaOriginalText(areaOriginal), StringComparison.Ordinal))
            {
                _scopedAreaEdit = null;
                return;
            }
            if (formulaUnchanged)
            {
                if(directOrigin is not null)DirectHandedOff(editor.Text); // exact untouched native editor
                EndEstimateFormulaEdit();
                return;
            }
            using var submitTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_commit_submit");
            var directRaw=editor.Text;
            if(directOrigin is not null)directOrigin.Committing=true;
            try
            {
                if (field == "area_manual" && (ordinaryRootArea || string.IsNullOrWhiteSpace(input)))
                {
                    // The shared handoff invokes this guard synchronously, after
                    // status callbacks but before reserving a FIFO ticket.
                    var areaRefused = true;
                    bool AreaOwnerCurrent()
                    {
                        areaRefused = _detached || !EstimateTablePanel.IsLoaded || !EstimateTablePanel.IsVisible ||
                            areaCommit?.Visit != _scopedEstimateVisit || !AreaCommitCurrent() ||
                            !TextCommitCurrent() || !FormulaCommitCurrent();
                        return !areaRefused;
                    }
                    e.Cancel = !TrySubmitScopedCell(row, field, input, AreaOwnerCurrent) || areaRefused;
                }
                else
                    e.Cancel = !TrySubmitScopedCell(row, field, input,
                        (directOrigin?.GroupFifo is not null || CanEditIdentityCell(row, field) || field=="note" && AddressedNoteEditorReady(row,out _,out _))
                        ? () => TextCommitCurrent() && FormulaCommitCurrent() &&
                            (field != "area_manual" || AreaCommitCurrent()) : null,
                        financialEditorCurrent:() => TextCommitCurrent() && FormulaCommitCurrent(),
                        directEditorAccepted:directOrigin is not null?()=>DirectHandedOff(directRaw):null);
            }
            finally {if(directOrigin is not null)directOrigin.Committing=false;}
            if(!e.Cancel && directOrigin is {HandedOffInput:null})directOrigin.OtherRoute=true;
            else if(e.Cancel && directOrigin is {HandedOffInput:null} && !ReferenceEquals(directOrigin,_scopedFormulaEdit))
                PreserveRetiredDirectFormula(directOrigin,directRaw);
            submitTiming?.Dispose();
            using var cleanupTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_commit_cleanup");
            // The writer already admitted this intent. Reentrant UI updates
            // may replace the editor; do not touch the new edit or retry.
            if (!e.Cancel && scopedFormulaInput is not null)
            {
                if (FormulaCommitCurrent())
                {
                    // The accepted input may have been normalized by the
                    // formula resolver. Retag only the same owned editor.
                    if(directOrigin?.HandedOffInput is not null)directOrigin.HandedOffInput=scopedFormulaInput;
                    editor.SetCurrentValue(TextBox.TextProperty, scopedFormulaInput);
                    if(directOrigin?.HandedOffInput is not null && FormulaCommitCurrent())ResolveNativeDirectEditor(scopedFormulaInput);
                }
            }
            if (!e.Cancel && field == "area_manual" && ReferenceEquals(areaCommit, _scopedAreaEdit)) _scopedAreaEdit = null;
            if (!e.Cancel && IsEstimateTextField(field)) EndScopedTextEdit();
            if (!e.Cancel && IsEstimateFormulaColumn(e.Column) && FormulaCommitCurrent())
                EndEstimateFormulaEdit();
            return;
        }
        if (field == "area_manual" &&
            !AreaCellPresentation.TryParseManual(input, out _))
        {
            e.Cancel = true;
            SetStatus("Недопустимая площадь. Введи положительное число, формулу или очисти поле.", true);
            return;
        }
        // Opening and closing a mixed-price group is not a request to
        // overwrite all member prices with the display word «разные».
        if (EstimateEditorPolicy.IsMixedPricePlaceholder(row.IsGroup, field, input)) return;
        if (row.IsGroup) QueueGroupSave(row, field, input);
        else QueueSave(row.Id, field, input);
        if (field is ("price" or "qty" or "purchase_price" or "work_price") && ReferenceEquals(editor.DataContext, row))
            editor.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    private static string? Field(DataGridColumn column) => column.Header?.ToString() switch
    {
        "Наименование" => "name",
        "Ед." => "unit",
        "Кол-во" => "qty",
        "Цена" => "price",
        "Закупка" => "purchase_price",
        "Работа за ед." => "work_price",
        "Примечание" => "note",
        "м² за ед." => "area_manual",
        "Обоснование" or "Код работ" => "basis",
        _ => null
    };

    /// <summary>Скидка на всю смету (apply_discount): процент, СМР вместе, целые рубли.</summary>
    private async void Discount_Click(Func<bool> ownerCurrent)
    {
        if (!ownerCurrent() || _estimate is not {Locked:false} estimate) return;
        var scoped=_scopedReadNonce is not null;
        var scopedReady=scoped && ScopedDiscountReady(estimate);
        var scopedPriceReady=scoped && ScopedPriceDiscountReady(estimate);
        if (scoped)
        {
            if (!scopedReady && !scopedPriceReady)
            { SetStatus("Скидка недоступна: обновите смету.",true); return; }
        }
        else if (_doc.IsStage || !CanChangeHeader(estimate, _serverRevision, false))
        { SetStatus("Сначала завершите сохранение и обновите смету.",true); return; }
        var totals=estimate.Totals;
        var baselineRevision=_serverRevision;
        var targetConnection=_sqlConnectionString;
        var targetContract=_contractId;
        bool SameTarget() => _sqlConnectionString==targetConnection && _contractId==targetContract;
        var canApply=scoped
            ? scopedReady || scopedPriceReady
            : SqlSchemaCompatibility.Schema31WritesAllowed(_sqlConnectionString)&&estimate.SupportsFinalDiscount&&!_doc.IsStage;
        var dialog=new EstimateDiscountDialog(new(
            totals.Total+totals.DiscountAmount,totals.Total,totals.Materials,totals.Smr,
            estimate.SmrMode=="percent",totals.DiscountPercent,canApply), totalOnly:scoped && !scopedPriceReady)
            {Owner=Window.GetWindow(this)};
        if(dialog.ShowDialog()!=true||dialog.Result is not {Changed:true} result)return;
        if(!SameTarget())
        { SetStatus("Смета изменилась. Откройте окно скидки заново.",true);return; }
        if (scoped)
        {
            if (result.OnTotal)
            {
                await ApplyScopedDiscountAsync(estimate,result,targetConnection,targetContract,ownerCurrent);
                return;
            }
            if (!scopedPriceReady || !ScopedPriceDiscountReady(estimate))
            { SetStatus("Скидка на расценки недоступна: обновите смету.",true); return; }
            await ApplyScopedPriceDiscountAsync(estimate,result,targetConnection,targetContract,ownerCurrent);
            return;
        }
        if(!CanChangeHeader(estimate, baselineRevision, false))
        { SetStatus("Смета изменилась. Откройте окно скидки заново.",true);return; }
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Сохранение… ({pending})", false);
        await _writeLock.WaitAsync();
        try
        {
            if (!SameTarget() || _serverConflict || _detached || baselineRevision != _serverRevision ||
                !ReferenceEquals(estimate, _estimate) || !ActiveEstimateWriter())
                throw new DBConcurrencyException("Смета изменилась после подтверждения скидки.");
            var saved=await Task.Run(()=>result.OnTotal
                ? SqlServerActs.SaveContractDiscount(targetConnection,targetContract,result.Percent,baselineRevision)
                : SqlServerEditorOps.ApplyDiscount(targetConnection,targetContract,result.Percent,result.Smr,
                    result.WholeRubles,baselineRevision));
            if (!SameTarget()) return;
            if (!saved.Saved) { _saveError = saved.Error ?? "Скидка не применена"; _serverConflict = true; }
            else
            {
                _serverRevision = saved.Revision;
                _saveAwaitingReadback = true;
                SetStatus($"Скидка применена", false);
            }
        }
        catch (Exception ex) { _serverConflict = true; _saveAwaitingReadback = true; _saveError = ex.Message; }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? "Готово ✓" : "Ошибка: " + _saveError, _saveError is not null);
                _reloadTimer.Start();
            }
        }
    }

    /// <summary>Выделенные верхние позиции → новые разделы.</summary>
    private async void ToSections_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate?.Locked != false) return;
        if (_scopedReadNonce is not null)
        {
            await PromoteScopedPositionAsync();
            return;
        }
        if (_serverConflict)
        {
            SetStatus("Сначала обнови смету: данные изменились.", true);
            return;
        }
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid)) return;
        var revision = _serverRevision;
        if (!CanAppendImport(revision) || HasUnsettledCacheWrites) return;
        var rows = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (rows.Length == 0 || rows.Any(r => r.IsSystem || r.IsVirtual || r.IsAreaSummary ||
            r.Id <= 0 || r.Source.ParentPositionId is not null || r.Source.OutOfKp || !_rows.Contains(r)) ||
            rows.Select(r => r.Source.SystemId).Distinct().Count() != 1)
        {
            SetStatus("Выделите верхние строки сметы.", true);
            return;
        }
        var selected = rows.Select(r => (long)r.Id).Distinct().ToArray();
        var systemId = rows[0].Source.SystemId;
        await RunEstimateMutationAsync("Преобразование в разделы…",
            currentRevision => currentRevision != revision
                ? SqlServerDatabase.SaveResult.Fail("Смета изменилась. Повторите преобразование.", currentRevision)
                : SqlServerEditorOps.PositionsToSections(
                    _sqlConnectionString, _contractId, systemId, selected, revision),
            $"Разделов создано: {selected.Length} ✓", () => CommandSelectionCurrent(rows));
    }

    // Resolve by the owning system ID, never by row order or the displayed name.
    private EditableEstimateRow? CopySourceSystem(EditableEstimateRow? selected)
    {
        if (selected is null || selected.IsVirtual || !_rows.Contains(selected)) return null;
        var id = SystemCopySource.Resolve(selected.Source, _rows
            .Where(r => r.IsSystem && !r.IsVirtual).Select(r => r.Source));
        return id is int systemId
            ? _rows.FirstOrDefault(r => r.IsSystem && !r.IsVirtual && r.Source.SystemId == systemId)
            : null;
    }

    private bool CanStartPriceLike() => _scopedReadNonce is not null
        ? _estimate is { Locked: false } snapshot && ScopedEstimateReady(snapshot) &&
            EstimateWriteStateCurrent() && _visibleEstimateMode == "estimate" && !_inlineStagesOn
        : ActiveEstimateWriter() && PriceLikeBatchPlan.CanStart(
            _estimate?.Locked, _serverConflict, HasUnsettledCacheWrites, _detached, _serverRevision);

    private async Task SavePriceLikeAsync(long sourceId, string field,
        PriceLikeBatchPlan.Plan expectedPlan, Func<bool> selectionCurrent)
    {
        // Preserve the exact revision and source the user saw, not a later queue revision.
        if (!CanStartPriceLike() || sourceId <= 0 || field is not ("price" or "purchase_price") ||
            !selectionCurrent() || HasActiveEstimateEdit() || !PriceLikeBatchPlan.PositivePrice(expectedPlan.Price)) return;
        var revision = _serverRevision;
        var snapshot = _estimate;
        if (snapshot is null || !snapshot.PositionsInOrder.Any(row => row.Id == sourceId && !row.IsSystem)) return;
        if (_scopedReadNonce is not null)
        {
            await SaveScopedPriceLikeAsync(sourceId, field, expectedPlan, snapshot, selectionCurrent);
            return;
        }
        var connection = _sqlConnectionString;
        var contractId = _contractId;
        // One operation on the same queue as ordinary cell writes: no stale
        // revision and no interleaving of a bulk edit with single-cell edits.
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Перенос цены… ({pending} операций)", false);
        await _writeLock.WaitAsync();
        try
        {
            if (!CommandWriteCurrent(snapshot, revision) || _saveAwaitingReadback ||
                connection != _sqlConnectionString || contractId != _contractId ||
                !selectionCurrent() || HasActiveEstimateEdit())
            {
                _saveError ??= "Смета или выбор изменились во время ожидания. Повторите перенос цены после обновления.";
                return;
            }
            var result = await Task.Run(() => SqlServerPriceLike.SetPriceLike(
                connection, contractId, sourceId, field, revision, expectedPlan));
            if (!result.Saved)
            {
                _saveError = result.Error ?? "Не удалось перенести цену.";
                if (result.Revision != revision) _serverConflict = true;
                return;
            }
            _serverRevision = result.Revision;
            _saveAwaitingReadback = true;
            SetStatus($"Перенесена цена у {result.Changed} одинаковых позиций ✓", false);
        }
        catch (Exception ex)
        {
            // Connection may have failed after commit acknowledgement was lost;
            // require authoritative reload before attempting another batch.
            _serverConflict = true;
            _saveError = ex.Message;
        }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? "Цены сохранены ✓" :
                    "Ошибка переноса: " + _saveError, _saveError is not null);
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        }
    }
}
