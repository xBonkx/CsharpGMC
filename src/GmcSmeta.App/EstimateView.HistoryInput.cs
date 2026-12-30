using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // The pending inverse owns the reader. These are local editor values only:
    // no writer, revision or receipt is carried across the publication.
    private sealed record HistoryCell(object Row, DataGridColumn Column, long Id, string Field,
        SqlMaterialMarkupOriginal Original, string Literal);
    private sealed record HistoryValue(HistoryCell Cell, string Text);
    private sealed class HistoryInput(SqlWritePreparedCommand command, ScopedFinancialBasis basis,
        DataGrid grid, string mode, object items, int visit)
    {
        internal readonly SqlWritePreparedCommand Command = command;
        internal readonly ScopedFinancialBasis Basis = basis;
        internal readonly DataGrid Grid = grid;
        internal readonly object Items = items;
        internal readonly string Mode = mode;
        internal readonly int Visit = visit;
        internal readonly List<HistoryValue> Values = [];
        internal HistoryCell? Editing;
        internal TextBox? Editor;
        internal bool Verified, Reloaded;
    }

    private HistoryInput? _historyInput;
    private bool HasHistoryInput => _historyInput is { } input &&
        (input.Values.Count != 0 || input.Editing is not null);
    private static readonly ConditionalWeakTable<object,HistoryValue> HistoryValues = new();
    private static string? HistoryInputText(object row,string field) =>
        HistoryValues.TryGetValue(row,out var value) && value.Cell.Field==field ? value.Text : null;

    private static void NotifyHistoryValue(HistoryCell cell)
    {
        if (cell.Row is MaterialsRow m)
            m.NotifyIdentityPreview(cell.Field switch { "qty"=>nameof(m.PreviewQtyText),
                "price"=>nameof(m.PendingSaleText), _=>nameof(m.PendingCostText) });
        if (cell.Row is SummaryRow s)
            s.NotifyIdentityPreview(cell.Field switch { "qty"=>nameof(s.PreviewQtyText),
                "price"=>nameof(s.PreviewSalePriceText), _=>nameof(s.PreviewCostText) });
    }

    private void StartHistoryInput(SqlWritePreparedCommand command)
    {
        if (HasHistoryInput || _scopedCellBurst is not null || !WaitingOwnerReady ||
            command.Adapter is not SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} ||
            _visibleEstimateMode is not ("materials" or "summary")) return;
        bool materials = _visibleEstimateMode=="materials";
        var grid = materials ? MaterialsGrid : SummaryGrid;
        var basis = materials ? _scopedMaterialsFinancial : _scopedSummaryFinancial;
        if (grid?.ItemsSource is not {} items || !grid.IsVisible || basis?.FinancialRoots is null ||
            !FinancialRootBasisCurrent(basis,_visibleEstimateMode)) return;
        var input = new HistoryInput(command,basis,grid,_visibleEstimateMode,items,
            materials ? _materialsFeedVisit : _summaryFeedVisit);
        _historyInput = input;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromMilliseconds(50) };
        timer.Tick += Check;
        timer.Start();
        void Check(object? sender,EventArgs args)
        {
            FinishHistoryInput(input);
            if (!ReferenceEquals(_historyInput,input)) timer.Stop();
        }
    }

    private bool HistoryInputCurrent(HistoryInput input) =>
        WaitingOwnerReady && IsVisible && IsEnabled && input.Grid.IsVisible &&
        _visibleEstimateMode==input.Mode && input.Visit==(input.Mode=="materials" ? _materialsFeedVisit : _summaryFeedVisit) &&
        _scopedSession==input.Command.Intent.ClientSessionId && _scopedReadNonce==input.Basis.Original.FixtureNonce &&
        _contractId==input.Basis.Original.Identity.ContractId && _objectId==input.Basis.Original.Identity.ObjectId &&
        _scopedCursor?.IsCompletedContinuationOf(input.Basis.Cursor)==true &&
        Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId,_objectId,this);

    private static string? HistoryField(DataGridColumn column,bool materials) =>
        materials ? ScopedMaterialsField(column.Header?.ToString()??"") :
            ScopedSummaryNumericField(SummaryColumnKey(column));

    private static long HistoryPosition(object row) => row switch
    {
        MaterialsRow {IsGroup:false,IsSystemHeader:false,IsWork:false,IsSub:false,HasChildren:false,
            Source:{ParentId:null,IsAreaSummary:false}} m => m.PositionId,
        SummaryRow {Kind:"pos",IsTransport:false,IsFact:false,IsWork:false,HasKids:false,
            SupplierMixed:false,SupplierGroupKey:null,MemberIds:[var id]} s when id==s.PositionId => id,
        _ => 0
    };

    private bool TryBeginHistoryInput(DataGrid grid,DataGridBeginningEditEventArgs e)
    {
        if (_historyInput is not {} input || !ReferenceEquals(grid,input.Grid)) return false;
        if (input.Verified && !CacheReadOrWriteInProgress && !NestedCacheAsyncInProgress &&
            !HasUnsettledCacheWrites && input.Editing is null)
        {
            FinishHistoryInput(input);
            if (_historyInput is null) return false;
        }
        bool materials=input.Mode=="materials";
        long id=HistoryPosition(e.Row.Item);
        if (e.Cancel || !HistoryInputCurrent(input) || input.Editing is not null || id<=0 ||
            input.Values.Count>=SqlWriteQueueMode.MaxPendingCommands ||
            !ReferenceEquals(input.Items,grid.ItemsSource) || grid.IsReadOnly || e.Column.IsReadOnly ||
            (materials ? _materialsMode!="kp" : _summaryMode!="kp") ||
            input.Command.Intent.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==id) ||
            input.Values.Any(v=>v.Cell.Id==id) ||
            HistoryField(e.Column,materials) is not {} field || field is not ("qty" or "price" or "purchase_price") ||
            input.Basis.FinancialRoots is not {} roots || !roots.Operands.TryGetValue(id,out var original) ||
            !roots.CanReserve(input.Basis.Original,id,field) || FinancialRootOperand(original,field) is not {} raw)
            return false;
        try
        {
            var literal=SqlScopedNumericCell.DisplayEvidence(raw,SqlFormulaKeyEvidence.Read(original.Plan.Formulas,field));
            input.Editing=new(e.Row.Item,e.Column,id,field,original,literal);
        }
        catch (System.IO.InvalidDataException) { return false; }
        return true;
    }

    private bool PrepareHistoryInput(DataGrid grid,DataGridPreparingCellForEditEventArgs e)
    {
        if (_historyInput is not {Editing:{} cell} input || !ReferenceEquals(grid,input.Grid) ||
            !ReferenceEquals(e.Row.Item,cell.Row) || !ReferenceEquals(e.Column,cell.Column)) return false;
        input.Editor=GridEditInteraction.FindTextEditor(e.EditingElement);
        GridEditInteraction.FocusTextEditor(grid,e,trackAcceptedEditor:true);
        if (input.Editor is {} box) OpenNativeNumericEditor(e,box,cell.Literal,()=>ReferenceEquals(input.Editing,cell));
        return true;
    }

    private bool EndHistoryInput(DataGrid grid,DataGridCellEditEndingEventArgs e)
    {
        if (_historyInput is not {Editing:{} cell} input || !ReferenceEquals(grid,input.Grid) ||
            !ReferenceEquals(e.Row.Item,cell.Row) || !ReferenceEquals(e.Column,cell.Column)) return false;
        if (e.EditAction==DataGridEditAction.Commit)
        {
            var editor=GridEditInteraction.FindTextEditor(e.EditingElement);
            if (e.Cancel || editor is null || !ReferenceEquals(input.Editor,editor) ||
                !ReferenceEquals(input.Items,grid.ItemsSource))
            { e.Cancel=true; return true; }
            var text=editor.Text;
            if (!CostEditorUnchanged(cell.Literal,null,text))
            {
                if (!input.Basis.FinancialRoots!.TryProject(input.Basis.Original,cell.Id,cell.Field,text,null,out _))
                {
                    e.Cancel=true;
                    SetStatus("Проверьте число. Esc отменяет ввод.",true);
                    return true;
                }
                var value=new HistoryValue(cell,text);
                input.Values.Add(value);
                HistoryValues.Add(cell.Row,value);
                NotifyHistoryValue(cell);
                SetStatus("Ввод принят. После сверки проверим исходные значения и сохраним правки.",false);
            }
            GridEditInteraction.MarkAcceptedCellEdit(grid,e);
        }
        input.Editor=null;
        input.Editing=null;
        GridEditInteraction.FinishRowAfterCellEdit(grid,e,DispatcherPriority.Loaded,
            ()=>ReferenceEquals(input.Items,grid.ItemsSource),()=>FinishHistoryInput(input));
        return true;
    }

    private void FinishHistoryInput(HistoryInput input)
    {
        if (!ReferenceEquals(input,_historyInput) ||
            !_detached && (input.Editing is not null || HasGridEdit(input.Grid))) return;
        bool current=HistoryInputCurrent(input);
        if (current && (_scopedWritePending || CacheReadOrWriteInProgress || _scopedConfirmedReadback is not null ||
            _saveAwaitingReadback || NestedCacheAsyncInProgress)) return;
        // A foreground editor may have prevented the cost worker from publishing.
        // Re-read that tab once after Enter/Escape, never overwrite a live editor.
        var basis=input.Mode=="materials" ? _scopedMaterialsFinancial : _scopedSummaryFinancial;
        if (current && input.Verified && input.Values.Count>0 && !input.Reloaded &&
            (basis is null || !FinancialRootBasisCurrent(basis,input.Mode)))
        {
            input.Reloaded=true;
            if (input.Mode=="materials") _=LoadMaterialsAsync(force:true);
            else _=LoadCostSummaryAsync(force:true);
            return;
        }
        _historyInput=null;
        foreach (var value in input.Values)
        {
            var cell=value.Cell;
            HistoryValues.Remove(cell.Row);
            NotifyHistoryValue(cell);
            try
            {
                if (input.Verified && HistoryInputCurrent(input) && SubmitHistoryValue(input,value,basis)) continue;
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            const string reason="После сверки изменились данные или условия ввода. Значение осталось в несохранённых правках.";
            _cellRecovery.RecordFailure(_cellRecovery.Begin([cell.Id],cell.Field,value.Text,
                input.Mode=="materials" ? "Материалы" : "Сводная"),false,reason);
            SetStatus(reason,true);
        }
        if (HasCellRecovery) ScheduleCellRecoveryReport();
        UpdateUndoButtons();
    }

    private bool SubmitHistoryValue(HistoryInput input,HistoryValue value,ScopedFinancialBasis? basis)
    {
        var cell=value.Cell;
        bool materials=input.Mode=="materials";
        if (basis?.FinancialRoots is not {} roots || !FinancialRootBasisCurrent(basis,input.Mode) ||
            !basis.Cursor.IsCompletedContinuationOf(input.Basis.Cursor) ||
            basis.Original.Identity!=input.Basis.Original.Identity || !roots.Operands.TryGetValue(cell.Id,out var now) ||
            !SqlFinancialGraphCommand.SameFinancialRootOperands(cell.Original,now) ||
            !roots.CanReserve(basis.Original,cell.Id,cell.Field) || _scopedReadNonce is not {} nonce ||
            _scopedCursor is not {} owner) return false;
        var row=input.Grid.Items.Cast<object>().SingleOrDefault(r=>HistoryPosition(r)==cell.Id);
        var column=input.Grid.Columns.SingleOrDefault(c=>c.Visibility==Visibility.Visible && !c.IsReadOnly &&
            HistoryField(c,materials)==cell.Field);
        if (column is null || input.Grid.IsReadOnly) return false;
        if (row is SummaryRow s && _summaryMode=="kp" && _summaryFeedObserved is {} observed &&
            SummaryCellAllowed(s,SummaryColumnKey(column)) &&
            CaptureSummaryEdit(s,column,nonce,basis.Cursor,owner,observed) is {FinancialRoot:not null} edit)
            return TryQueueSummaryFinancialRoot(edit,value.Text)==true;
        if (row is not MaterialsRow m || _materialsMode!="kp" || _materialsData is not {} data ||
            ScopedMaterialsTargets(m,cell.Field,inline:true) is not [var id] || id!=cell.Id ||
            MaterialsFinancialRootOperand(m,cell.Field,basis.Cursor) is not {} offer) return false;
        var editor=new ScopedMaterialsEditor(m,column,cell.Field,_scopedMaterialsCells,basis.Cursor,nonce,
            _contractId,[id],ScopedMaterialsInput(m,cell.Field),_scopedMaterialsSupplier,_scopedMaterialsInvoiceFact,
            _materialsFeedVisit,data,ScopedMaterialsFinancialSale(m,cell.Field,basis.Cursor),null)
        {
            FinancialRoot=offer,ParentCursor=owner,Observed=_materialsFeedObserved,
            Connection=_sqlConnectionString,Session=_scopedSession,RecoveryLabel=m.Name
        };
        return TryQueueMaterialsFinancialRoot(editor,value.Text)==true;
    }
}
