using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    // Freeze the actual editor owner at opening, not at a late Unloaded /
    // LostFocus event. Its raw text is report-only, never a new write intent.
    private sealed record ActInputOwner(string Connection,string Nonce,Guid Session,int Contract,long Act,
        Window Window,SqlWriteFeedCursor Cursor,SqlWriteFeedCursor? Observed,SqlServerActs.ActSheetData Sheet,
        ScopedActInputs Inputs,object? Source,long Generation,long Attachment);
    private sealed class ActBoundDraft(ActInputOwner owner,TextBox editor,KsRowVm? row,string label)
    {
        internal readonly ActInputOwner Owner=owner;
        internal readonly TextBox Editor=editor;
        internal readonly KsRowVm? Row=row;
        internal readonly string Label=label,Initial=editor.Text;
        internal string Text=editor.Text;
        internal bool Retired,Committing;
        internal string? AcceptedEditorText;
    }
    private ActBoundDraft? _ownedQuantityDraft;
    private readonly GridEditInteraction.EditorOrigins<ActBoundDraft> _ownedQuantityOrigins=new();
    private readonly Dictionary<ActChargeKind,ActBoundDraft> _ownedChargeDrafts=[];

    private ActInputOwner? CaptureActInputOwner() => _scopedReadNonce is { } nonce &&
        ScopedReadCursor is {IsPartial:false} cursor && _sheet is { } sheet && _scopedInputs is { } inputs &&
        sheet.NativeOwner==((long)_contractId,_actId) && Window.GetWindow(this) is {IsLoaded:true} owner
        ? new(_connectionString,nonce,_scopedSession,_contractId,_actId,owner,cursor,_scopedActFeedCursor,
            sheet,inputs,ActGrid.ItemsSource,_actLoadGeneration,_exportAttachmentGeneration) : null;

    private bool ActInputOwnerCurrent(ActInputOwner owner,bool exactAttachment=true) =>
        owner.Connection==_connectionString && owner.Nonce==_scopedReadNonce && owner.Session==_scopedSession &&
        owner.Contract==_contractId && owner.Act==_actId && owner.Generation==_actLoadGeneration &&
        ReferenceEquals(owner.Cursor,ScopedReadCursor) && ReferenceEquals(owner.Observed,_scopedActFeedCursor) &&
        ReferenceEquals(owner.Sheet,_sheet) && ReferenceEquals(owner.Inputs,_scopedInputs) &&
        ReferenceEquals(owner.Source,ActGrid.ItemsSource) &&
        (!exactAttachment || owner.Attachment==_exportAttachmentGeneration && IsLoaded) &&
        (Window.GetWindow(this) is not { } host ? !exactAttachment : ReferenceEquals(host,owner.Window));

    private void OpenOwnedQuantityDraft(TextBox editor,KsRowVm row,DataGridPreparingCellForEditEventArgs e)
    {
        _ownedQuantityDraft=CaptureActInputOwner() is { } owner
            ? new(owner,editor,row,$"Позиция ID {row.PositionId}, раздел ID {row.SystemId}, «{row.Name}»") : null;
        _ownedQuantityOrigins.Remember(_ownedQuantityDraft,row,e.Column,e);
    }

    private void OpenOwnedChargeDraft(ActChargeKind kind)
    {
        if(_ownedChargeDrafts.Remove(kind,out var old)) PreserveActDraft(old);
        var box=ChargeEditor(kind);
        if(!_building && box.IsEnabled && _scopedInputs?.Charges.ContainsKey(kind)==true && CaptureActInputOwner() is { } owner)
            _ownedChargeDrafts[kind]=new(owner,box,null,ChargeLabel(kind));
    }

    private void TrackActDraft(ActBoundDraft? draft,TextBox box)
    {
        if(!_building && draft is {Retired:false} && ReferenceEquals(draft.Editor,box) &&
            (draft.Row is null ? box.IsKeyboardFocusWithin : ReferenceEquals(draft.Owner.Source,ActGrid.ItemsSource) &&
                ReferenceEquals(draft.Row,ActGrid.CurrentCell.Item))) draft.Text=box.Text;
    }

    private void PreserveActDraft(ActBoundDraft? draft)
    {
        if(draft is null || draft.Retired) return;
        draft.Retired=true;
        if(draft.Text==draft.Initial) return;
        var owner=draft.Owner;
        RememberActRecoveryText($"Договор ID {owner.Contract}, КС-2 ID {owner.Act}\n{draft.Label}\n"+
            $"Введено (не отправлено): {draft.Text}\nИсходный редактор закрыт или изменился. Сверьте с SQL перед вводом.");
    }

    private void PreserveRetiredActDrafts()
    {
        PreserveActDraft(_ownedQuantityDraft);
        _ownedQuantityDraft=null;
        foreach(var draft in _ownedChargeDrafts.Values) PreserveActDraft(draft);
        // Retired charge bindings are tombstones until LostFocus or a new
        // actual focus session; a late event cannot enter a legacy writer.
    }

    private bool RequireOwnedQuantityDraft(DataGridCellEditEndingEventArgs e,KsRowVm row,TextBox editor,ActBoundDraft? draft)
    {
        if(draft is null || !ReferenceEquals(_ownedQuantityOrigins.Original(e,editor),draft)) return false;
        if(!draft.Retired && ReferenceEquals(draft,_ownedQuantityDraft) && ReferenceEquals(draft.Row,row) && ReferenceEquals(draft.Editor,editor) && ActInputOwnerCurrent(draft.Owner)) return true;
        PreserveActDraft(draft);
        // Cancel only the same stale cell after its current WPF commit event.
        // A successor editor, even on the same row, owns a different draft.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(()=>
        {
            if(ReferenceEquals(_ownedQuantityOrigins.Original(e,editor),draft) &&
                ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(ActGrid)),editor))
            {
                if(ActGrid.CancelEdit(DataGridEditingUnit.Cell) &&
                    ReferenceEquals(ActGrid.ItemsSource,draft.Owner.Source) && ReferenceEquals(ActGrid.CurrentCell.Item,row) &&
                    ReferenceEquals(ActGrid.CurrentCell.Column,e.Column) && GridEditInteraction.EditingCellContent(ActGrid) is null &&
                    ActGrid.Items is System.ComponentModel.IEditableCollectionView {IsEditingItem:true} view &&
                    ReferenceEquals(view.CurrentEditItem,row)) ActGrid.CancelEdit(DataGridEditingUnit.Row);
                SignalActCellInput();
            }
        }));
        return false;
    }

    private bool IsOwnedQuantityOrigin(DataGridCellEditEndingEventArgs e) =>
        _ownedQuantityOrigins.Contains(GridEditInteraction.FindTextEditor(e.EditingElement));

    // The local reservation (not SQL acknowledgement) owns this exact raw
    // input now. Normalize the one-way editor only after that reservation;
    // never detach a successor which opened during a synchronous WPF event.
    private void AcceptNativeQuantityEditor(DataGridCellEditEndingEventArgs e,ActBoundDraft draft,KsRowVm row,string raw)
    {
        draft.AcceptedEditorText=raw;
        draft.Retired=true;
        try
        {
            var box=draft.Editor;
            bool SameEditor()=>ReferenceEquals(_ownedQuantityDraft,draft) &&
                ReferenceEquals(_ownedQuantityOrigins.Original(e,box),draft) && ActInputOwnerCurrent(draft.Owner);
            if(!SameEditor() || box.Text!=raw)return;
            var normalized=row.Now;
            box.SetCurrentValue(TextBox.TextProperty,normalized);
            if(!SameEditor() || box.Text!=normalized)return;
            draft.AcceptedEditorText=normalized;
            GridEditInteraction.MarkAcceptedCellEdit(ActGrid,e);
            GridEditInteraction.FinishRowAfterCellEdit(ActGrid,e,System.Windows.Threading.DispatcherPriority.Loaded,
                ()=>ActInputOwnerCurrent(draft.Owner));
        }
        catch(Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        finally
        {
            // UI finalization must never interrupt registration before the
            // already reserved command reaches the common SQL writer.
            try { if(ReferenceEquals(_ownedQuantityDraft,draft)) DetachQuantityEditor(); }
            catch(Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
    }

    private bool FinishAcceptedQuantityOrigin(ActBoundDraft draft,TextBox editor)
    {
        if(draft.AcceptedEditorText is not { } accepted) return false;
        if(editor.Text!=accepted)
        {
            var owner=draft.Owner;
            RememberActRecoveryText($"Договор ID {owner.Contract}, КС-2 ID {owner.Act}\n{draft.Label}\n"+
                $"Введено (не отправлено): {editor.Text}\nИсходный редактор уже передал прежний ввод; сверить с SQL.");
        }
        return true; // never replay an accepted reservation from an old template
    }

    private void RememberActRecoveryText(string text)
    {
        if(string.IsNullOrEmpty(text)) return;
        if(LastRejectedQuantity.Tag is not string old) LastRejectedQuantity.Tag=text;
        else if(!old.Contains(text,StringComparison.Ordinal)) LastRejectedQuantity.Tag=old+"\n\n"+text;
        LastRejectedQuantity.Visibility=Visibility.Visible;
    }

    // Called synchronously on the exact failed/uncertain ACK, before queue
    // drain or journal-only SQL. Never leave a speculative financial picture
    // on screen while the user is waiting for reconciliation.
    private void WithdrawScopedActPreview(ScopedPending pending,ActCellBurst? burst,Action? restorePayable,bool unknown)
    {
        if(burst is not null)
        {
            burst.Closing=burst.Failed=true;
            burst.Draft=null;
            CaptureActCellRecovery(burst);
        }
        if(pending.DisplayOwner is not { } owner || !ActInputOwnerCurrent(owner,exactAttachment:false)) return;
        PreserveRetiredActDrafts();
        var building=_building;
        _building=true;
        try
        {
            // Cancel only an editor belonging to this frozen input source.
            // The unsubmitted text was retained before either CancelEdit.
            ActGrid.CancelEdit(DataGridEditingUnit.Cell);
            ActGrid.CancelEdit(DataGridEditingUnit.Row);
            DetachQuantityEditor();
            EditorRoot.IsEnabled=false;
            restorePayable?.Invoke();
            if(_rows is { } rows)
                foreach(var row in rows)
                {
                    row.WithdrawQuantityPreview();
                    RefreshActSameGroupQuantity(row);
                }
            if(burst is not null)
                foreach(var (row,amount) in burst.SectionBefore) row.Amount=amount;
            FillTiles();
            if(_totals is null && Current is { } act)
            {
                MatValue.Text=Money.Format(act.Materials); TotalValue.Text=Money.Format(act.Total);
                SmrInput.Text=FormatChargeInput(act.Smr); TrInput.Text=FormatChargeInput(act.Transport);
                PnrInput.Text=FormatChargeInput(act.Pnr); TotalValue.ToolTip=null;
            }
            if(unknown)
            {
                TotalTaxLine.Text="Ожидание сверки SQL";
                TotLine.Text="Последний подтверждённый снимок · исход записи уточняется";
            }
        }
        catch(Exception)
        {
            // A visual rollback failure must not delay the journal lookup or
            // leave a fabricated current total visible.
            EditorRoot.IsEnabled=false;
            MatValue.Text=TotalValue.Text="—";
            TotalValue.ToolTip=null;
            TotalTaxLine.Text="Ожидание сверки SQL";
            TotLine.Text="Предварительные итоги недоступны · Ожидание сверки";
        }
        finally { _building=building; }
    }
}
