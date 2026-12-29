using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using FinancialReservation = GmcSmeta.Core.Db.SqlFinancialGraphCommand.FinancialRootSeries.Reservation;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record EstimateFormulaPick(EditableEstimateRow Row, DataGridColumn Column, decimal Value,
        ScopedEstimateFormulaPickBasis? Basis);
    private readonly record struct ScopedEstimateFormulaPickBasis(SqlWriteFeedCursor Cursor, SqlScopedNumericCell? Number,
        InlineStagesSnapshot? StageSnapshot, SqlServerStages.StageTableRow? StageRow);
    // A real group editor captures its complete selector and original publication,
    // not whichever group happens to be mounted when WPF later ends the edit.
    private sealed record GroupFifoEditorOwner(EditableEstimateRow Row,DataGridColumn Column,string Field,long[] Ids,
        EstimateDocument Document,ScopedCells? Native,SqlEstimateIdentityOriginal Identity,object? Source,string Key,long Visit,
        SqlWriteFeedCursor Cursor,string Nonce,string Connection,Guid Session,long ProjectionVersion)
    {
        internal ScopedFinancialBasis? CompanyBasis {get;init;}
        internal ScopedCells? CompanyOriginals {get;init;}
        internal CostGroupReservation? CompanyPredecessor {get;init;}
        internal ScopedCells? CompanyProjectedOriginals {get;init;}
        internal EstimateRow[]? CompanySources {get;init;}
        internal decimal? CompanyAmount {get;init;}
    }
    private GroupFifoEditorOwner? _estimateGroupFifoOpening;
    // Keep only the bounded logical originals accepted when this editor opened.
    // Never use a later Snapshot (or a peer's newly published value) to clear a formula.
    private sealed record ScopedFormulaEdit(EditableEstimateRow Row, DataGridColumn Column, TextBox Editor,
        string Nonce, string Connection, int Contract, Guid Session, SqlWriteFeedCursor Cursor,
        long[] Ids, ScopedFormulaOriginal[] Originals, ScopedFinancialBasis? Financial,
        string InitialInput, string DisplayInput, bool PreserveUntouched)
    {
        internal bool DirectNumeric {get;init;}
        internal string? GroupFormulaText {get;init;}
        internal GroupFifoEditorOwner? GroupFifo {get;init;}
        internal bool TrackedNumeric => DirectNumeric || GroupFifo is not null;
        internal bool GroupFifoCancelled {get;set;}
        internal string? DirectLabel {get;init;}
        internal string? HandedOffInput,RecoveredInput;
        internal bool Committing,OtherRoute,NativeFinishQueued;
    }
    private readonly GridEditInteraction.EditorOrigins<ScopedFormulaEdit> _directFormulaOrigins=new();
    private readonly record struct ScopedFormulaOriginal(object Owner, SqlWriteValue Value, SqlWriteValue Formula)
    {
        // A group pins every native operand, but never displays an individual member's text.
        internal string InputText => SqlScopedNumericCell.DisplayEvidence(Value, Formula);
        internal bool SameOwner(ScopedFormulaOriginal current) => ReferenceEquals(Owner, current.Owner);
    }
    private ScopedFormulaEdit? _scopedFormulaEdit;
    private bool _formulaWasScoped;
    private long _formulaEditGeneration;
    private TextBox? _formulaEditor;
    private EditableEstimateRow? _formulaRow;
    private DataGridColumn? _formulaColumn;
    private string? _formulaRevision;
    private InlineStagesSnapshot? _formulaStageSnapshot;
    private readonly Dictionary<int, EstimateFormulaPick> _formulaPicks = new();
    private EstimateFormulaAdorner? _formulaAdorner;
    private AdornerLayer? _formulaLayer;
    private bool _formulaScrollRefreshQueued;

    private bool IsEstimateFormulaColumn(DataGridColumn column) =>
        Field(column) is "qty" or "price" or "purchase_price" or "work_price" ||
        _inlineStageColumns.Contains(column);

    private string SavedEstimateFormula(EditableEstimateRow row, DataGridColumn column)
    {
        var index = _inlineStageColumns.IndexOf(column);
        if (index >= 0)
            return TryGetInlineStageDisplayRow(row.Id, out var source)
                ? source.StageFormulas.ElementAtOrDefault(index) ?? "" : "";
        return Field(column) is { } field ? EstimateCellFormula.Read(row.Source.Formulas, field) : "";
    }

    private bool TryGetDisplayedFormulaNumber(long id, string field, out SqlScopedNumericCell number)
    {
        if (TryGetConfirmedBurstNumber(id, field, out number)) return true;
        if (_scopedCells is { } cells && cells.Numbers.TryGetValue((id, field), out number!)) return true;
        number = null!;
        return false;
    }

    private bool TryGetFormulaEditorOriginal(long id, string field, ScopedFinancialBasis? financial,
        out ScopedFormulaOriginal original,GroupFifoEditorOwner? pinnedGroup=null)
    {
        original = default;
        if((pinnedGroup?.CompanyProjectedOriginals??pinnedGroup?.CompanyOriginals) is {} company)
        {
            // Opening/Enter verify the whole immutable owner once, before this
            // loop. Rechecking its N-member selector per member is quadratic.
            if(company.Numbers.GetValueOrDefault((id,field)) is not {} native)return false;
            original=new(native,native.Value,native.FormulaEvidence);
            return true;
        }
        // A later editor on the same physical root sees the exact latest
        // projected native value/key, and pins that reservation identity.
        // SQL still rebases only through the own confirmed predecessor.
        if(financial is not null &&
            TryFinancialRootProjection(financial,id,field,out var value,out var map,out var latest) && latest is not null)
        {
            original=new(latest,value,SqlFormulaKeyEvidence.Read(map,field));
            return true;
        }
        if (field == "qty" && NeedsIdentityQuantity(id) && _scopedEstimateIdentity is { } identity &&
            identity.Rows.TryGetValue(id, out var identityRow))
        {
            var formula = SqlFormulaKeyEvidence.Read(identityRow.Formulas, field);
            original = new(identity, identityRow.Quantity, formula);
            return true;
        }
        if (financial is not null)
            return TryGetFinancialFormulaOriginal(financial, id, field, out original);
        // A pending literal belongs to its own editor only, never to a numbered formula pick.
        if (_scopedCellBurst is { } burst && RepeatEstimateNumber(burst,id,field)?.ProjectedNumber is { } projected)
        { original = new(projected, projected.Value, projected.FormulaEvidence); return true; }
        if (!TryGetDisplayedFormulaNumber(id, field, out var number)) return false;
        original = new(number, number.Value, number.FormulaEvidence);
        return true;
    }

    private bool DirectEstimateNumericCandidate(EditableEstimateRow row,string field)=>
        field is ("qty" or "price" or "work_price" or "purchase_price") && OrdinaryEstimateMoneyOwner &&
        row is {IsPendingInsert:false,IsVirtual:false,IsGroup:false,IsSystem:false,IsSub:false,IsAreaSummary:false,OutOfKp:false,Source.ParentPositionId:null} &&
        row.Id>0 && ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row) &&
        (FinancialRootEditorReady(row,field,out _) || field is ("qty" or "price") && PhysicalRootMoneyView && _doc.CompanyId is null &&
         _scopedCells is {} cells && cells.Numbers.ContainsKey((row.Id,field)) &&
         HasPublishedIndependentLeaf(row.Id,_scopedCursor,_scopedReadNonce) && !CanEditIdentityCell(row,field) &&
         !NeedsFinancialEditorGraph([row.Id],field));

    private bool PreserveRetiredDirectFormula(ScopedFormulaEdit origin,string raw)
    {
        // A handed-off value is already owned by its FIFO/recovery; never
        // manufacture another attempt for it. A changed old raw editor is
        // report-only and must never be resubmitted against the new cursor.
        if(!origin.TrackedNumeric || origin.OtherRoute || origin.GroupFifoCancelled || origin.Contract!=_contractId ||
            origin.Nonce!=_scopedReadNonce || origin.Connection!=_sqlConnectionString || origin.Session!=_scopedSession ||
            (origin.GroupFifo is {} owner
                ? owner.Row.IsGroup
                    ? origin.Ids.Length<2 || origin.Ids.Length>SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers || origin.Ids.Any(memberId=>memberId<=0) ||
                        Field(origin.Column) is not ("price" or "purchase_price")
                    : origin.Ids.Length!=1 || origin.Ids[0]<=0 || Field(origin.Column) is not ("qty" or "price" or "purchase_price" or "work_price")
                : origin.Ids is not [var singleId] || singleId<=0 || Field(origin.Column) is not ("qty" or "price" or "purchase_price" or "work_price")))return false;
        if(raw==origin.HandedOffInput || origin.HandedOffInput is null && origin.PreserveUntouched && raw==origin.InitialInput)return true;
        return PreserveComplexCostDraft(origin.Ids,Field(origin.Column)!,raw,origin.DirectLabel??"Позиция",origin.RecoveredInput,
            value=>origin.RecoveredInput=value,"Правка не отправлена: исходная ячейка КП изменилась во время ввода.");
    }

    private bool? CaptureEstimateGroupFifoOpening(EditableEstimateRow row,DataGridColumn column,string? field)
    {
        if(field is null)return null;
        var company=_doc.CompanyId is not null?(row.IsGroup?CompanyEstimateGroupNative(row,field):CompanyEstimateGroupScalarNative(row,field)):null;
        if(_doc.CompanyId is not null ? company is null : !EstimateGroupFifoEditorReady(row,field))return null;
        if(_estimate is not {} document || _doc.CompanyId is null && _scopedCells is null || _scopedEstimateIdentity is not {} identity ||
            _scopedCursor is not {} cursor || _scopedReadNonce is not {} nonce)return false;
        var owner=new GroupFifoEditorOwner(row,column,field,row.IsGroup?row.GroupMemberIds.ToArray():[(long)row.Id],document,_scopedCells,identity,
            EstimateGrid.ItemsSource,EstimateGroupFifoKey(row),_scopedEstimateVisit,cursor,nonce,_sqlConnectionString,_scopedSession,
            EstimateGridRowUpdates.PublicationVersionFor(EstimateGrid));
        if(company is {} native)
        {
            owner=owner with {CompanyBasis=native.Financial,CompanyOriginals=native.Numbers,
                CompanySources=native.Sources,CompanyAmount=native.Amount};
            if(row.IsGroup && CompanyEstimateSerialPredecessor(row,field) is {} predecessor &&
                predecessor.Prepared?.Adapter is SqlPurchasePriceKeyCommand previous)
            {
                try
                {
                    owner=owner with {CompanyPredecessor=predecessor,
                        CompanyProjectedOriginals=RebaseCostGroupMaterialOriginals(native.Numbers,owner.Ids,field,previous)};
                }
                catch(SqlWriteDependencyException){return false;}
            }
            if(!CompanyEstimateGroupOpeningCurrent(owner))return false;
        }
        if(!EstimateGroupFifoOwnerCurrent(owner))return false;
        _estimateGroupFifoOpening=owner;
        return true;
    }

    private bool EstimateGroupFifoOwnerCurrent(GroupFifoEditorOwner owner) =>
        ReferenceEquals(owner.Document,_estimate) &&
        (owner.CompanyBasis is null || OrdinaryEstimateMoneyOwner && owner.Identity.Owner.CompanyId==_doc.CompanyId &&
            ReferenceEquals(owner.CompanyBasis,_scopedEstimateFinancial) && FinancialBasisCurrent(owner.CompanyBasis,owner.Cursor) && owner.CompanyBasis.Original.Identity==owner.Identity.Owner &&
            ReferenceEquals(_scopedIdentityCursor,owner.Cursor) && owner.CompanyOriginals is not null) &&
        ReferenceEquals(owner.Native,_scopedCells) && ReferenceEquals(owner.Identity,_scopedEstimateIdentity) &&
        ReferenceEquals(owner.Source,EstimateGrid.ItemsSource) && owner.Visit==_scopedEstimateVisit &&
        owner.Nonce==_scopedReadNonce && owner.Session==_scopedSession && owner.Connection==_sqlConnectionString &&
        ReferenceEquals(owner.Cursor,_scopedCursor) && owner.Key==EstimateGroupFifoKey(owner.Row) &&
        owner.ProjectionVersion==EstimateGridRowUpdates.PublicationVersionFor(EstimateGrid) &&
        Field(owner.Column)==owner.Field && (owner.Row.IsGroup?owner.Row.GroupMemberIds.SequenceEqual(owner.Ids):
            owner.Ids is [var physical] && owner.Row.Id==physical && EstimateGroupPhysicalMounted(owner.Row)) &&
        GridSelectionScope.IsCurrentRow(EstimateGrid,owner.Row);

    private bool EstimateGroupFifoOriginalCurrent(ScopedFormulaEdit edit) =>
        edit.GroupFifo is {} owner && EstimateGroupFifoOwnerCurrent(owner) &&
        ReferenceEquals(owner.Row,edit.Row) && ReferenceEquals(owner.Column,edit.Column) &&
        ReferenceEquals(owner.Ids,edit.Ids) && ReferenceEquals(edit.Editor.DataContext,edit.Row) &&
        edit.Contract==_contractId;

    private void BeginEstimateFormulaEdit(DataGridPreparingCellForEditEventArgs e)
    {
        var groupFifo=_estimateGroupFifoOpening;
        _estimateGroupFifoOpening=null;
        if(_scopedFormulaEdit is {TrackedNumeric:true,Committing:false} retired)
            PreserveRetiredDirectFormula(retired,retired.Editor.Text);
        _directFormulaOrigins.Remember(null,null,null,e);
        EndEstimateFormulaEdit();
        _formulaWasScoped = false;
        if (e.Row.Item is not EditableEstimateRow row || !IsEstimateFormulaColumn(e.Column)) return;
        var field = Field(e.Column);
        _formulaWasScoped = _scopedReadNonce is not null && !row.IsPendingInsert &&
            !_inlineStageColumns.Contains(e.Column) && field is not null;
        if (GridEditInteraction.FindTextEditor(e.EditingElement) is not { } editor) return;
        if (_formulaWasScoped)
        {
            if (_scopedReadNonce is not { } nonce || _scopedCursor is not { IsPartial: false } cursor ||
                field is null || !CanEditScopedCell(row, field,groupFifo)) return;
            if((groupFifo is not null || EstimateGroupFifoEditorReady(row,field)) &&
                (groupFifo is null || !ReferenceEquals(groupFifo.Row,row) || !ReferenceEquals(groupFifo.Column,e.Column) ||
                    !EstimateGroupFifoOwnerCurrent(groupFifo)))return;
            var ids = groupFifo?.Ids ?? (row.IsGroup ? row.GroupMemberIds.ToArray() : new[] { (long)row.Id });
            var financial = EstimateFormulaFinancialBasis(ids,field);
            var originals = new ScopedFormulaOriginal[ids.Length];
            for (var i = 0; i < ids.Length; i++)
            {
                if (!TryGetFormulaEditorOriginal(ids[i], field, financial, out var original,groupFifo)) return;
                originals[i] = original;
            }
            var generation = _formulaEditGeneration;
            var connection = _sqlConnectionString;
            var contract = _contractId;
            var session = _scopedSession;
            bool ScopedActivationCurrent() =>
                generation == _formulaEditGeneration && _formulaWasScoped &&
                nonce == _scopedReadNonce && connection == _sqlConnectionString &&
                contract == _contractId && session == _scopedSession &&
                ReferenceEquals(cursor, _scopedCursor) &&
                ReferenceEquals(financial, EstimateFormulaFinancialBasis(ids,field)) &&
                ReferenceEquals(row, e.Row.Item) &&
                ReferenceEquals(editor, GridEditInteraction.FindTextEditor(e.EditingElement)) && CanEditScopedCell(row, field,groupFifo);
            // Typed activation already contains the user's replacement input.
            // Otherwise a single cell starts from native formula/NULL/FLOAT evidence.
            var preserveUntouched = e.EditingEventArgs is not TextCompositionEventArgs;
            var displayInput = editor.Text;
            string? groupFormulaText=null;
            if(row.IsGroup && CostGroupMaterialField(field))
            {
                var groupFormula=new UniformMaterialGroupFormula();
                foreach(var member in originals)groupFormula.Add(member.Value,member.Formula);
                groupFormulaText=groupFormula.Text;
            }
            // A repeated group starts with its latest typed literal/formula,
            // not the old Snapshot or a rounded pending-cell placeholder.
            var repeatedLiteral=groupFifo?.CompanyProjectedOriginals is not null && originals.All(o=>
                o.Value.Equals(originals[0].Value) && o.Formula.Equals(originals[0].Formula))?originals[0].InputText:null;
            if (preserveUntouched && (!row.IsGroup || groupFormulaText is not null || repeatedLiteral is not null))
            {
                // Text and selection callbacks can close or replace this edit.
                var nativeText=row.IsGroup?(groupFormulaText??repeatedLiteral)!:originals[0].InputText;
                if(!OpenNativeNumericEditor(e,editor,nativeText,ScopedActivationCurrent))return;
            }
            _scopedFormulaEdit = new(row, e.Column, editor, nonce, connection, contract,
                session, cursor, ids, originals, financial, editor.Text, displayInput, preserveUntouched)
            {DirectNumeric=DirectEstimateNumericCandidate(row,field),GroupFifo=groupFifo,DirectLabel=row.Source.Name,
                GroupFormulaText=groupFormulaText};
            if(_scopedFormulaEdit.TrackedNumeric)_directFormulaOrigins.Remember(_scopedFormulaEdit,row,e.Column,e);
            editor.Unloaded += EstimateFormula_Unloaded;
        }
        // Group editors already accept ordinary arithmetic through the shared
        // numeric writer; don't introduce numbered-pick behavior on virtual rows.
        if (row.IsVirtual) return;
        _formulaEditor = editor;
        _formulaRow = row;
        _formulaColumn = e.Column;
        _formulaStageSnapshot = _inlineStageColumns.Contains(e.Column) ? _inlineStagesData : null;
        _formulaRevision = _formulaWasScoped ? null : _formulaStageSnapshot?.Revision ?? _serverRevision;
        var saved = _formulaWasScoped ? "" : SavedEstimateFormula(row, e.Column);
        if (saved.Length != 0 && e.EditingEventArgs is not TextCompositionEventArgs)
        {
            editor.Text = saved;
            editor.SelectAll();
        }
        editor.ToolTip = "Начните с =, выбирайте числовые ячейки и вводите + − * /. Enter — сохранить, Esc — отменить.";
        editor.TextChanged += EstimateFormula_TextChanged;
        if (!_formulaWasScoped) editor.Unloaded += EstimateFormula_Unloaded;
    }

    private void EstimateFormula_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Text != "=" || !EstimateGrid.IsKeyboardFocusWithin ||
            Keyboard.FocusedElement is TextBox || _formulaEditor is not null || _scopedFormulaEdit is not null ||
            EstimateGrid.CurrentCell.Column is not { } column || !IsEstimateFormulaColumn(column)) return;
        var item = EstimateGrid.CurrentCell.Item;
        var nonce = item is EditableEstimateRow { IsPendingInsert: false } && !_inlineStageColumns.Contains(column)
            ? _scopedReadNonce : null;
        var cursor = _scopedCursor;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var session = _scopedSession;
        // BeginEdit synchronously runs focus/selection handlers. The first
        // '=' belongs to this cell, not a second editor opened by a handler.
        var expectedGeneration = _formulaEditGeneration + 1;
        // For an owned cell, WPF must not apply the original input to a
        // text column before the selected cell and editor are verified.
        if (nonce is not null) e.Handled = true;
        if (!(nonce is null ? EstimateGrid.BeginEdit(e) : EstimateGrid.BeginEdit())) return;
        var editor = _formulaEditor ?? _scopedFormulaEdit?.Editor;
        if (editor is null) return;
        bool TriggerCurrent() => nonce is null ? !_formulaWasScoped :
            (expectedGeneration == _formulaEditGeneration && _scopedFormulaEdit is { } pinned &&
             ReferenceEquals(pinned.Editor, editor) && ReferenceEquals(pinned.Row, item) &&
             ReferenceEquals(pinned.Column, column) && ReferenceEquals(EstimateGrid.CurrentCell.Item, item) &&
             ReferenceEquals(EstimateGrid.CurrentCell.Column, column) && nonce == _scopedReadNonce &&
             connection == _sqlConnectionString && contract == _contractId && session == _scopedSession &&
             ReferenceEquals(cursor, _scopedCursor));
        if (!TriggerCurrent()) return;
        var generation = _formulaEditGeneration;
        e.Handled = true;
        editor.Text = "=";
        if (!TriggerCurrent() || !EstimateFormulaEditorCurrent(editor, generation)) return;
        editor.CaretIndex = 1;
        if (TriggerCurrent() && EstimateFormulaEditorCurrent(editor, generation)) editor.Focus();
    }

    private void EstimateFormula_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_formulaEditor is not { } editor || !editor.Text.TrimStart().StartsWith("=") ||
            e.OriginalSource is not DependencyObject hit ||
            VisualAncestor<DataGridCell>(hit) is not { } cell ||
            !cell.IsDescendantOf(EstimateGrid) ||
            cell.DataContext is not EditableEstimateRow row) return;
        if (ReferenceEquals(row, _formulaRow) && ReferenceEquals(cell.Column, _formulaColumn)) return;
        e.Handled = true;
        if (_scopedCellBurst is not null)
        {
            SetStatus("Дождитесь сверки ячеек перед выбором ссылок в формуле.", true);
            return;
        }
        if (row.IsSystem || row.IsVirtual || (_formulaWasScoped &&
                (row.IsPendingInsert || !ContainsEstimateRow(row) || !EstimateGrid.Columns.Contains(cell.Column))) ||
            ReadEstimateFormulaValue(row, cell.Column) is not decimal value)
        {
            SetStatus("Для формулы выберите числовую ячейку позиции.", true);
            return;
        }
        var basis = _formulaWasScoped ? CaptureScopedEstimateFormulaPick(row, cell.Column) : null;
        if (_formulaWasScoped && basis is null)
        {
            SetStatus("Исходные значения формулы S-01 изменились. Отмените ввод и повторите после сверки.", true);
            return;
        }
        var generation = _formulaEditGeneration;
        var candidate = new EstimateFormulaPick(row, cell.Column, value, basis);
        bool PickCurrent() => EstimateFormulaEditorCurrent(editor, generation) &&
            (!_formulaWasScoped || (_scopedCellBurst is null && ScopedEstimateFormulaPickCurrent(candidate)));

        // Focus and selection can synchronously reopen or refresh an editor.
        // Never register a token against the replacement edit or a newer source.
        editor.Focus();
        if (!PickCurrent()) return;
        var text = editor.Text;
        var trimmed = text.TrimStart();
        if (!trimmed.StartsWith("=")) return;
        // A pick may replace the expression, but never its leading '='.
        var minimumStart = editor.Text.Length - trimmed.Length + 1;
        var start = Math.Max(minimumStart, editor.SelectionStart);
        var end = Math.Max(start, editor.SelectionStart + editor.SelectionLength);
        editor.Select(start, end - start);
        if (!PickCurrent() || !string.Equals(editor.Text, text, StringComparison.Ordinal) ||
            editor.SelectionStart != start || editor.SelectionLength != end - start) return;

        // An explicit new click may create a fresh token, but must never
        // change what an existing token in the editor refers to.
        var existing = _formulaPicks.FirstOrDefault(p =>
            ReferenceEquals(p.Value.Row, candidate.Row) && ReferenceEquals(p.Value.Column, candidate.Column) &&
            (!_formulaWasScoped || ScopedEstimateFormulaPickCurrent(p.Value)));
        var index = existing.Key;
        if (index == 0)
        {
            index = _formulaPicks.Count + 1;
            _formulaPicks[index] = candidate;
        }
        var token = $"[{index}]";
        editor.SelectedText = token;
        if (!EstimateFormulaEditorCurrent(editor, generation)) return;
        editor.CaretIndex = start + token.Length;
        if (EstimateFormulaEditorCurrent(editor, generation)) editor.SelectionLength = 0;
    }

    private bool EstimateFormulaEditorCurrent(TextBox editor, long generation) =>
        generation == _formulaEditGeneration &&
        (ReferenceEquals(editor, _formulaEditor) || ReferenceEquals(editor, _scopedFormulaEdit?.Editor));

    private ScopedEstimateFormulaPickBasis? CaptureScopedEstimateFormulaPick(EditableEstimateRow row, DataGridColumn column)
    {
        if (_scopedCursor is not { IsPartial: false } cursor) return null;
        if (_inlineStageColumns.Contains(column))
            return _inlineStagesData is { } stage && TryGetInlineStageDisplayRow(row.Id, out var stageRow)
                ? new(cursor, null, stage, stageRow) : null;

        SqlScopedNumericCell? number = null;
        if (Field(column) is { } field && TryGetDisplayedFormulaNumber(row.Id, field, out var original))
            number = original;
        // The row instance owns its immutable source. Native scalar originals
        // witness map/FLOAT changes; computed fields keep the published cursor.
        return new(cursor, number, null, null);
    }

    private bool ScopedEstimateFormulaPickCurrent(EstimateFormulaPick pick)
    {
        if (pick.Row.IsPendingInsert || !_rows.Contains(pick.Row) ||
            !EstimateGrid.Columns.Contains(pick.Column) || pick.Basis is not { } saved ||
            CaptureScopedEstimateFormulaPick(pick.Row, pick.Column) is not { } current ||
            !ReferenceEquals(saved.Cursor, current.Cursor) ||
            !ReferenceEquals(saved.Number, current.Number) ||
            !ReferenceEquals(saved.StageSnapshot, current.StageSnapshot) ||
            !ReferenceEquals(saved.StageRow, current.StageRow))
            return false;
        return ReadEstimateFormulaValue(pick.Row, pick.Column) == pick.Value;
    }

    private decimal? ReadEstimateFormulaValue(EditableEstimateRow row, DataGridColumn column)
    {
        var index = _inlineStageColumns.IndexOf(column);
        if (index >= 0)
        {
            if (!TryGetInlineStageDisplayRow(row.Id, out var source)) return null;
            return index < source.PerStage.Length ? source.PerStage[index] : source.Rest;
        }
        return column.Header?.ToString() switch
        {
            "Кол-во" => row.Source.Qty,
            "Цена" => row.IsSub ? null : row.Source.Price,
            "Закупка" => row.Source.PurchasePrice,
            "Сумма" => row.IsSub ? null : row.Source.Amount,
            "Работа за ед." => row.Source.WorkPrice,
            "Работа всего" => row.DisplayWorkAmount,
            "м² за ед." => NumberText.Parse(row.AreaUnitDisplay),
            "м² всего" => NumberText.Parse(row.AreaTotalDisplay),
            _ => null
        };
    }

    private void EstimateFormula_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_formulaEditor is not { } editor || !ReferenceEquals(sender, editor)) return;
        IReadOnlyList<int> refs = editor.Text.TrimStart().StartsWith("=")
            ? EstimateCellFormula.References(editor.Text) : Array.Empty<int>();
        if (refs.Count == 0)
        {
            _formulaAdorner?.Update(Array.Empty<EstimateFormulaAdorner.Reference>());
            return;
        }
        if (_formulaAdorner is null)
        {
            _formulaLayer = AdornerLayer.GetAdornerLayer(EstimateGrid);
            if (_formulaLayer is null) return;
            _formulaAdorner = new EstimateFormulaAdorner(EstimateGrid);
            _formulaLayer.Add(_formulaAdorner);
        }
        _formulaAdorner.Update(refs.Where(_formulaPicks.ContainsKey).Select(i =>
        {
            var pick = _formulaPicks[i];
            return new EstimateFormulaAdorner.Reference(i, pick.Row, pick.Column);
        }).ToArray());
    }

    private void RefreshEstimateFormulaHighlightsAfterScroll()
    {
        if (_formulaAdorner is null || _formulaScrollRefreshQueued) return;
        _formulaScrollRefreshQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _formulaScrollRefreshQueued = false;
            _formulaAdorner?.InvalidateVisual();
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private bool SameScopedPlainNumber(ScopedFormulaEdit edit) =>
        !_inlineStagesOn && _estimate is { MoneyFromStages: false } &&
        _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
        edit.Row is { IsVirtual: false, IsGroup: false, IsSub: false, IsAreaSummary: false, Source.ParentPositionId: null } &&
        ((edit.Originals is [{ Owner: SqlScopedNumericCell number, InputText: var nativeInput }] &&
        number.Identity is { ParentId: null, StageSourceId: null, ComponentNumeric: false } &&
        number.FormulaEvidence.Value is null &&
        number.Value.Value is double native && native >= 0d && native <= (double)NumberText.MaxNumber &&
        string.Equals(edit.InitialInput, nativeInput, StringComparison.Ordinal) &&
        NumberText.SamePlainLiteral(nativeInput, edit.Editor.Text)) || SameFinancialRootQuantityLiteral(edit) ||
        SameFinancialRootProjectedLiteral(edit));

    // Merely reformatting the same native quantity must not reserve a root.
    // Replacing an actual qty formula by its evaluated numeric value is a real
    // change, even if the FLOAT is bit-identical.
    private bool SameFinancialRootQuantityLiteral(ScopedFormulaEdit edit) =>
        Field(edit.Column)=="qty" && edit.Financial is {} basis &&
        edit.Ids is [var id] && basis.FinancialRoots?.CanReserve(basis.Original,id,"qty")==true &&
        edit.Originals is [{Owner:SqlEstimateIdentityOriginal identity,InputText:var nativeInput}] &&
        ReferenceEquals(identity,_scopedEstimateIdentity) && identity.Rows.TryGetValue(id,out var row) &&
        SqlFormulaKeyEvidence.Read(row.Formulas,"qty").Value is null &&
        row.Quantity.Value is double native && native>=0d && native<=(double)NumberText.MaxNumber &&
        edit.InitialInput==nativeInput && NumberText.SamePlainLiteral(nativeInput,edit.Editor.Text);

    private bool SameFinancialRootProjectedLiteral(ScopedFormulaEdit edit) =>
        Field(edit.Column) is string field && field is ("price" or "purchase_price" or "qty") && edit.Financial is {} basis &&
        edit.Ids is [var id] && edit.Originals is [{Owner:FinancialReservation pinned,InputText:var nativeInput}] &&
        TryFinancialRootProjection(basis,id,field,out var value,out var map,out var latest) && ReferenceEquals(pinned,latest) &&
        SqlFormulaKeyEvidence.Read(map,field).Value is null && value.Value is double native &&
        native>=0d && native<=(double)NumberText.MaxNumber && edit.InitialInput==nativeInput &&
        NumberText.SamePlainLiteral(nativeInput,edit.Editor.Text);

    private bool ResolveEstimateFormulaEdit(DataGridCellEditEndingEventArgs e, out bool unchanged, out string? scopedInput)
    {
        unchanged = false;
        scopedInput = null;
        TextBox? scopedEditor = null;
        var field = Field(e.Column);
        var scoped = e.Row.Item is EditableEstimateRow { IsPendingInsert: false } &&
            !_inlineStageColumns.Contains(e.Column) && IsEstimateFormulaColumn(e.Column) &&
            (_formulaWasScoped || _scopedReadNonce is not null);
        // A replaced row or column must not reinterpret a previously owned
        // editor as a draft, stage editor or legacy numeric input.
        if (_formulaWasScoped && !scoped)
        {
            SetStatus("Контекст формулы S-01 изменился. Отмените ввод и повторите после сверки.", true);
            return false;
        }
        if (scoped)
        {
            if (_scopedFormulaEdit is not { } pinned || field is null ||
                !ReferenceEquals(pinned.Row, e.Row.Item) || !ReferenceEquals(pinned.Column, e.Column) ||
                !ReferenceEquals(pinned.Editor, GridEditInteraction.FindTextEditor(e.EditingElement)) ||
                pinned.Nonce != _scopedReadNonce || pinned.Connection != _sqlConnectionString ||
                pinned.Contract != _contractId || pinned.Session != _scopedSession ||
                !ReferenceEquals(pinned.Cursor, _scopedCursor) || !CanEditScopedCell(pinned.Row, field,pinned.GroupFifo) ||
                pinned.GroupFifo is not null && !EstimateGroupFifoOriginalCurrent(pinned) ||
                !(pinned.Row.IsGroup ? pinned.Row.GroupMemberIds.SequenceEqual(pinned.Ids) :
                    pinned.Ids.Length == 1 && pinned.Ids[0] == pinned.Row.Id) ||
                !ReferenceEquals(pinned.Financial, EstimateFormulaFinancialBasis(pinned.Ids,field)) ||
                // The exact frozen financial graph owns every initial group
                // operand. An idle group on that same basis needs no second
                // pass through every member's raw formula JSON.
                !(pinned.Row.IsGroup && pinned.Financial is not null && _scopedCellBurst is null &&
                    pinned.Originals.All(original=>ReferenceEquals(original.Owner,pinned.Financial))) &&
                pinned.Originals.Where((original, i) =>
                    !TryGetFormulaEditorOriginal(pinned.Ids[i], field, pinned.Financial, out var current,pinned.GroupFifo) ||
                    !original.SameOwner(current)).Any())
            {
                SetStatus("Исходные значения формулы S-01 изменились. Отмените ввод и повторите после сверки.", true);
                return false;
            }
            // A plain literal or empty replacement is a real clear, but merely
            // opening a native value (including explicit JSON null) is not.
            unchanged = pinned.PreserveUntouched &&
                (string.Equals(pinned.Editor.Text, pinned.InitialInput, StringComparison.Ordinal) ||
                 SameScopedPlainNumber(pinned) ||
                 pinned.GroupFormulaText is {} groupText && CostEditorUnchanged(groupText,pinned.DisplayInput,pinned.Editor.Text) ||
                 Field(pinned.Column)=="price" && pinned.DirectNumeric && pinned.Originals is [var sale] &&
                    NativeSaleEditorUnchanged(sale,pinned.Editor.Text));
            if (unchanged)
            {
                // CellEditEnding precedes WPF's binding commit. Restore the
                // original presentation so an untouched formula is not shown
                // as raw edit text without a corresponding server readback.
                pinned.Editor.SetCurrentValue(TextBox.TextProperty, pinned.DisplayInput);
                return true;
            }
            scopedEditor = pinned.Editor;
        }
        // Virtual groups deliberately have no numbered-pick editor, but their
        // explicitly entered arithmetic must use the same resolver. Otherwise
        // an expression such as =5 is parsed as a literal and clears the formula.
        var editor = scopedEditor ?? _formulaEditor;
        if (editor is null || (!scoped && !ReferenceEquals(e.Column, _formulaColumn))) return true;
        if (editor.Text.TrimStart().StartsWith("="))
        {
            var stage = _inlineStageColumns.Contains(e.Column);
            // Own receipts advance the server revision during a stage edit.
            // Formula picks use the frozen projected distribution, not stale SQL.
            var stageCurrent = stage && _formulaStageSnapshot is not null &&
                ReferenceEquals(_formulaStageSnapshot, _inlineStagesData) &&
                _formulaRow is { } row && CanEditInlineStage(row, e.Column, out _);
            var pending = System.Threading.Volatile.Read(ref _pendingWrites);
            (string? Input, string? Error) resolved;
            if (scoped)
            {
                // The exact editor/cursor/originals were checked above. Picks
                // become literal constants, not persisted cross-row references.
                // Keep their displayed projection settled and never substitute
                // a newer value; pure arithmetic may use the admitted FIFO burst.
                const string staleFormula = "Исходные значения формулы S-01 изменились. Отмените ввод и повторите после сверки.";
                var references = EstimateCellFormula.References(editor.Text);
                if (_serverConflict || (references.Count != 0
                    ? _scopedCellBurst is not null || pending != 0
                    : _scopedCellBurst is null && pending != 0))
                {
                    SetStatus(staleFormula, true);
                    return false;
                }
                var values = new Dictionary<int, decimal>(references.Count);
                foreach (var index in references)
                {
                    if (!_formulaPicks.TryGetValue(index, out var pick) ||
                        !ScopedEstimateFormulaPickCurrent(pick))
                    {
                        SetStatus(staleFormula, true);
                        return false;
                    }
                    values.Add(index, pick.Value);
                }
                resolved = EstimateCellFormula.ResolveInput(editor.Text, values, stage: false);
            }
            else
            {
                var values = _formulaPicks.ToDictionary(p => p.Key, p => p.Value.Value);
                resolved = EstimateCellFormula.ResolveCommit(editor.Text, values,
                    _formulaRevision, stageCurrent ? _formulaStageSnapshot!.Revision : _serverRevision,
                    _serverConflict || stage && !stageCurrent, stageCurrent ? 0 : pending, stage);
            }
            if (resolved.Input is null)
            {
                SetStatus(resolved.Error!, true);
                return false;
            }
            // Only the accepted submission may replace the editor text.
            // Rejection must preserve the user's exact numbered references.
            if (scoped) scopedInput = resolved.Input;
            else editor.Text = resolved.Input;
        }
        // A rejected scoped commit keeps the original and the editor until
        // cancel/unload; a second attempt cannot recapture a newer baseline.
        if (!scoped) EndEstimateFormulaEdit();
        return true;
    }

    private void EstimateFormula_Unloaded(object sender, RoutedEventArgs e)
    {
        if(_scopedFormulaEdit is {TrackedNumeric:true,Committing:false} retired && ReferenceEquals(retired.Editor,sender))
            PreserveRetiredDirectFormula(retired,retired.Editor.Text);
        if (ReferenceEquals(sender, _formulaEditor) ||
            ReferenceEquals(sender, _scopedFormulaEdit?.Editor)) EndEstimateFormulaEdit();
    }

    private void EndEstimateFormulaEdit()
    {
        _formulaEditGeneration++;
        if (_formulaEditor is { } editor)
        {
            editor.TextChanged -= EstimateFormula_TextChanged;
            editor.Unloaded -= EstimateFormula_Unloaded;
        }
        if (_scopedFormulaEdit is { } scoped && !ReferenceEquals(scoped.Editor, _formulaEditor))
            scoped.Editor.Unloaded -= EstimateFormula_Unloaded;
        _scopedFormulaEdit = null;
        // Keep _formulaWasScoped until the next PreparingCellForEdit, so a
        // protocol loss/unload cannot route the old editor into legacy saving.
        _formulaEditor = null;
        _formulaRow = null;
        _formulaColumn = null;
        _formulaRevision = null;
        _formulaStageSnapshot = null;
        _formulaPicks.Clear();
        if (_formulaAdorner is not null) _formulaLayer?.Remove(_formulaAdorner);
        _formulaAdorner = null;
        _formulaLayer = null;
    }
}
