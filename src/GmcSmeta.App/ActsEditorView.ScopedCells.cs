using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    // UI bookkeeping only. Every Enter reserves and submits to the existing FIFO immediately;
    // only receipt publication is sequenced here. The authoritative document is never edited.
    private sealed class ActCellBurst(ScopedActInputs inputs,SqlServerActs.ActSheetData sheet,
        SqlWriteFeedCursor observed,long generation,long attachment)
    {
        internal readonly ScopedActInputs Inputs=inputs;
        internal readonly SqlServerActs.ActSheetData Sheet=sheet;
        internal readonly SqlWriteFeedCursor Observed=observed;
        internal readonly long Generation=generation, Attachment=attachment;
        internal readonly List<ActCellEntry> Entries=[];
        internal readonly List<ScopedConfirmedAct> Proofs=[];
        internal readonly Dictionary<KsRowVm,string> SectionBefore=[];
        internal readonly TaskCompletionSource Settled=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource NextInput=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationTokenSource? Reading;
        internal bool Closing,Failed,Publishing,ExactProjecting;
        internal (TextBox Editor,long Position,string Text)? UntouchedEditor;
        internal long? ResumePosition;
        internal string? Recovery;
        internal (SqlServerActs.ActInfo Owner, SqlServerActs.ActInfo Data, int Through)? Draft;
    }
    private sealed record ActCellEntry(ActCellBurst Burst,ScopedPending Pending,SqlWriteTarget Target,Task Prior)
    {
        internal TaskCompletionSource Done { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private ActCellBurst? _actCells;
    private static bool PlainActCellHeader(SqlActChargeOriginal basis) =>
        !basis.SpecialFinancialCharge && !basis.FullRestOnly && basis.Identity is
            {Signed:false,Form:"",DocumentKind:"main",BaseContractId:null,ExplicitGroup:null,GroupFingerprint:null,
             SpecialForm:null,LinkedInitialNet:null,GrossAdjustmentCents:0};

    private bool CanContinueActCells(SqlWriteTarget target) => _actCells is {Closing:false} b &&
        IsLoaded && IsVisible && _scopedEditable && !_signed && !_loadingAct && !_building && !_loadFailed &&
        !_actLoadRequired && !_exportInProgress && !_signingAct && !_scopedExtraQuantityPreparing &&
        _scopedFormulaQuantityPreparation is null && _ownedLinkedAct is null && _scopedQueue is {Blocked:false} &&
        Current is {Signed:false} act && _details is {Signed:false,ContractLocked:false} &&
        b.Sheet.NativeOwner==(act.ContractId,act.Id) && _contractId==act.ContractId && _actId==act.Id &&
        ReferenceEquals(b.Inputs,_scopedInputs) && ReferenceEquals(b.Sheet,_sheet) &&
        ReferenceEquals(b.Observed,_scopedActFeedCursor) && ReferenceEquals(b.Entries[0].Pending.Cursor,ScopedReadCursor) &&
        (_scopedActLaunchCursor is null || b.Entries[0].Pending.Cursor.IsCompletedContinuationOf(_scopedActLaunchCursor)) &&
        KsReadRevisionPolicy.IsSameGeneration(b.Generation,b.Attachment,_actLoadGeneration,_exportAttachmentGeneration) &&
        ScopedPendingOwnerCurrent(b.Entries[0].Pending) && b.Entries.Count<SqlWriteQueueMode.MaxPendingCommands &&
        b.Entries.All(e=>e.Target!=target);

    private bool CanAdmitActCell(SqlActChargeOriginal basis,SqlWriteTarget target) =>
        PlainActCellHeader(basis) && CanContinueActCells(target);
    private bool CanOpenScopedQuantity(KsRowVm row) => !row.IsSection && (ScopedCanSubmit
        ? _scopedInputs?.Quantities.ContainsKey(row.PositionId)==true || ScopedExtraQuantityRowAvailable(row)
        : !row.OutOfKp && !NeedsScopedQuantityGraph([row.PositionId],false) &&
            _scopedInputs?.Quantities.TryGetValue(row.PositionId,out var basis)==true &&
            CanAdmitActCell(basis.Header,basis.Rows[0].Target));

    private ActCellEntry RegisterActCell(ScopedPending pending,SqlWriteTarget target)
    {
        var b=_actCells??=new(_scopedInputs!,_sheet!,_scopedActFeedCursor!,_actLoadGeneration,_exportAttachmentGeneration);
        var e=new ActCellEntry(b,pending,target,b.Entries.LastOrDefault()?.Done.Task??Task.CompletedTask);
        b.Entries.Add(e);
        b.Reading?.Cancel(); // only an obsolete SELECT, never an admitted write
        SignalActCellInput();
        return e;
    }
    private void SignalActCellInput()
    {
        if(_actCells is not { } b) return;
        var prior=b.NextInput;
        b.NextInput=new(TaskCreationOptions.RunContinuationsAsynchronously);
        prior.TrySetResult();
    }
    private void ParkUntouchedActEditor(ActCellBurst b)
    {
        if(b.UntouchedEditor is not { } idle || !ReferenceEquals(_qtyEditor,idle.Editor) ||
            idle.Editor.Text!=idle.Text ||
            ActGrid.CurrentCell.Item is not KsRowVm row || row.PositionId!=idle.Position) return;
        var focused=idle.Editor.IsKeyboardFocusWithin;
        b.UntouchedEditor=null;
        if(!ActGrid.CancelEdit(DataGridEditingUnit.Cell)) return;
        ActGrid.CancelEdit(DataGridEditingUnit.Row);
        if(focused) b.ResumePosition=idle.Position;
    }

    private void RestoreActCellCaret(ActCellBurst b)
    {
        if(b.ResumePosition is not long id || b.Failed || _loadFailed || !IsVisible || !IsLoaded ||
            !ScopedCanSubmit || !ActGrid.IsKeyboardFocusWithin || !ScopedPendingOwnerCurrent(b.Entries[0].Pending) ||
            _rows?.FirstOrDefault(r=>r.PositionId==id && !r.IsSection) is not { } row ||
            !CanOpenScopedQuantity(row) || !ActGrid.Items.Contains(row)) return;
        var col=ActGrid.Columns.FirstOrDefault(c=>c.Header?.ToString()=="В этом акте" && c.Visibility==Visibility.Visible);
        if(col is null) return;
        ActGrid.ScrollIntoView(row,col);
        if(GridSelectionScope.SelectSingleCell(ActGrid,new(row,col))) ActGrid.BeginEdit();
    }

    private bool ScopedActCellDraftActive() => _qtyEditor is not null || ScopedChargeHasPendingInput();

    private void CaptureActCellRecovery(ActCellBurst b)
    {
        var confirmed=b.Proofs.Select(p=>p.Receipt.OperationId).ToHashSet();
        var inputs=b.Entries.Select(e=>(confirmed.Contains(e.Pending.Command.Intent.OperationId) ?
            "Подтверждено SQL; не повторять" : "Сверить с сервером")+
            $" · {e.Pending.Command.Intent.OperationId:N}: {e.Pending.Input}").ToList();
        // The active draft was bound at editor opening; a changed current
        // row/focus is not evidence that it belongs to this failed burst.
        foreach(var draft in _ownedChargeDrafts.Values.Append(_ownedQuantityDraft).OfType<ActBoundDraft>())
            if(draft.Text!=draft.Initial && ReferenceEquals(draft.Owner.Sheet,b.Sheet) &&
                ReferenceEquals(draft.Owner.Cursor,b.Entries[0].Pending.Cursor))
                inputs.Add(draft.Label+" (не отправлено): "+draft.Text);
        b.Recovery=string.Join("\n",inputs);
        RememberActRecoveryText($"Договор ID {b.Entries[0].Pending.ContractId}, КС-2 ID {b.Entries[0].Pending.ActId}\n"+b.Recovery);
    }

    private void ShowSectionCellDelta(KsRowVm row,SqlActQuantityCommand.Original basis,SqlWritePreparedCommand write)
    {
        try
        {
            if(basis.Rows is not [var native] || _details is not {SmrBySystem:false,SectionAmountsJson:""} ||
                _isPosSmr || _sheet?.NativeOwner!=((long)_contractId,_actId)) return;
            var section=GridViewportOffsets.RealizedRows(ActGrid).Select(c=>c.Item).OfType<KsRowVm>()
                .FirstOrDefault(r=>r.IsSection && r.SystemId==row.SystemId);
            if(section is null) return;
            var i=SqlWriteReceipt.FindTarget(write.Intent,native.Target);
            if(i<0) return;
            var change=write.Intent.Changes[i];
            var price=Money.FromDouble(native.HistoricalPrice??(double)native.Price.Value!);
            decimal Line(SqlWriteValue v)=>v.Value is double q ? LineAmount(Money.FromDouble(q),price) : 0m;
            _actCells?.SectionBefore.TryAdd(section,section.Amount);
            var old=section.Amount.Length==0 ? 0m : NumberText.Parse(section.Amount);
            if(old is decimal baseline)
            {
                var value=baseline+Line(change.Desired)-Line(change.Expected);
                section.Amount=value==0m ? "" : Money.Format(value);
            }
        }
        catch(Exception) { /* Only a visible provisional section; its native original remains untouched. */ }
    }

    private void ShowActCellTotals(ActCellEntry e)
    {
        try
        {
            if(e.Burst.Closing || Current is not {Signed:false} current) return;
            var burst=e.Burst;
            var draft=burst.Draft is { } p && ReferenceEquals(p.Owner,current) && p.Through==burst.Entries.Count-1
                ? p.Data : null;
            // A header charge never changes the lines. A complete exact draft can supply the
            // material total; another quantity still needs the unrounded native graph.
            if(current.RowsExact && (e.Pending.Command.Adapter is SqlActQuantityCommand ||
                draft is null && burst.Entries.Any(x=>x.Pending.Command.Adapter is SqlActQuantityCommand)))
            {
                if(!TryShowPreparedExactActCellTotals(e,current)) _=ShowExactActCellTotalsAsync(e,current);
                return;
            }
            if(draft is null && burst.Entries.Count!=1) return;
            draft??=current;
            if(KsQuantityPreview.PendingTotals(draft,e.Pending.Command,e.Burst.Sheet) is not { } amounts) return;
            var change=e.Pending.Command.Intent.Changes.Single(c=>c.Target==e.Target);
            var delta=e.Pending.Command.Adapter is SqlActQuantityCommand ?
                (change.Desired.Value is null ? 0 : 1)-(change.Expected.Value is null ? 0 : 1) : 0;
            PublishActCellTotals(e,current,amounts,draft.Lines+delta);
        }
        catch(Exception) { /* Provisional amounts never affect an admitted SQL command. */ }
    }

    private void PublishActCellTotals(ActCellEntry e, SqlServerActs.ActInfo current, KsFinancialPolicy.Amounts amounts, int lines)
    {
        e.Burst.Draft=(current,current with {Materials=amounts.Materials,Smr=amounts.Smr,Transport=amounts.Transport,
            Pnr=amounts.Pnr,Total=amounts.Gross,Vat=amounts.Vat,Lines=lines},e.Burst.Entries.Count);
        ShowProvisionalTotals(amounts,_isPosSmr);
    }

    private bool TryShowPreparedExactActCellTotals(ActCellEntry e,SqlServerActs.ActInfo current)
    {
        var burst=e.Burst;
        var quantities=burst.Entries.Where(x=>x.Pending.Command.Adapter is SqlActQuantityCommand)
            .Select(x=>(x.Pending.Command,x.Target)).ToArray();
        if(KsQuantityPreview.PreparedExactMaterials(current,burst.Sheet,quantities,burst.Inputs.Quantities) is not {} material)return false;
        var wanted=burst.Entries.Where(x=>x.Pending.Command.Adapter is not SqlActQuantityCommand)
            .ToDictionary(x=>x.Target,x=>x.Pending.Command.Intent.Changes.Single(c=>c.Target==x.Target));
        if(FinishExactActCellTotals(current,burst.Inputs,wanted,material.Materials,material.Lines) is not {} result)return false;
        PublishActCellTotals(e,current,result.Amounts,result.Lines);
        return true;
    }

    private static (KsFinancialPolicy.Amounts Amounts,int Lines)? FinishExactActCellTotals(SqlServerActs.ActInfo current,
        ScopedActInputs inputs,Dictionary<SqlWriteTarget,SqlWriteChange> wanted,decimal materials,int lines)
    {
        decimal Charge(ActChargeKind kind,decimal old) =>
            inputs.Charges.TryGetValue(kind,out var basis) &&
            wanted.Remove(SqlActChargeCommand.Target(basis),out var edit) && edit.Desired.Value is double d
            ? Money.FromDouble(d) : old;
        var projected=KsFinancialPolicy.Calculate(materials,Charge(ActChargeKind.Smr,current.Smr),
            Charge(ActChargeKind.Transport,current.Transport),Charge(ActChargeKind.Pnr,current.Pnr),
            current.VatRate,current.VatOnTop,current.GrossAdjustmentCents,current.DiscountPercent,current.ManualTotalCents);
        return wanted.Count==0 ? (projected,lines) : null;
    }

    private async Task ShowExactActCellTotalsAsync(ActCellEntry e,SqlServerActs.ActInfo current)
    {
        var burst=e.Burst;
        if(burst.ExactProjecting) return;
        burst.ExactProjecting=true;
        var sheet=burst.Sheet;
        try
        {
            do
            {
            e=burst.Entries[^1];
            var edits=burst.Entries.ToArray();
            var result=await Task.Run<(KsFinancialPolicy.Amounts Amounts,int Lines)?>(()=>
            {
                var wanted=edits.ToDictionary(x=>x.Target,x=>x.Pending.Command.Intent.Changes.Single(c=>c.Target==x.Target));
                var before=new KsFinancialPolicy.MaterialAccumulator(current.RowsExact,current.RoundRows);
                var after=new KsFinancialPolicy.MaterialAccumulator(current.RowsExact,current.RoundRows);
                foreach(var row in sheet.Positions)
                {
                    if(row.LineId.HasValue)
                    {
                        if(row.NativeLineBits is not { } bits) return null;
                        var qty=KsFinancialPolicy.NativeDecimal(BitConverter.Int64BitsToDouble(bits.Qty));
                        var price=KsFinancialPolicy.NativeDecimal(BitConverter.Int64BitsToDouble(bits.Price));
                        before.Add(qty,price);
                        if(!e.Burst.Inputs.Quantities.TryGetValue(row.PositionId,out var basis) ||
                            !wanted.Remove(basis.Rows[0].Target,out var edit)) after.Add(qty,price);
                        else if(edit.Desired.Value is double q) after.Add(KsFinancialPolicy.NativeDecimal(q),price);
                    }
                    else if(e.Burst.Inputs.Quantities.TryGetValue(row.PositionId,out var basis) &&
                        wanted.Remove(basis.Rows[0].Target,out var edit) && edit.Desired.Value is double q)
                        after.Add(KsFinancialPolicy.NativeDecimal(q),KsFinancialPolicy.NativeDecimal((double)basis.Rows[0].Price.Value!));
                }
                if(before.Count!=current.Lines || before.Total!=current.Materials) return null;
                return FinishExactActCellTotals(current,e.Burst.Inputs,wanted,after.Total,after.Count);
            });
            if(result is { } ready && ReferenceEquals(_actCells,e.Burst) && !e.Burst.Closing &&
                ReferenceEquals(e,e.Burst.Entries[^1]) && ReferenceEquals(Current,current))
                PublishActCellTotals(e,current,ready.Amounts,ready.Lines);
            } while(ReferenceEquals(_actCells,burst) && !burst.Closing && !ReferenceEquals(e,burst.Entries[^1]) &&
                ReferenceEquals(Current,current));
        }
        catch(Exception) { /* Optional display; server readback remains mandatory. */ }
        finally { burst.ExactProjecting=false; }
    }

    // Bound at construction, like the FIFO transport; a check can supply a held, DB-free native reader.
    private readonly Func<ScopedPending,ScopedConfirmedAct,CancellationToken,Task<ActLoadSnapshot>> _readActCellSnapshot;
    private async Task<ActLoadSnapshot> PrefetchActCellsAsync(ScopedPending p,ScopedConfirmedAct proof,CancellationToken ct)
    {
        var read=await ReadOwnedActSnapshotAsync(p.ConnectionString,p.Nonce,p.ContractId,p.ActId,true,true,
            ct,displayed:_scopedActFeedCursor,requiredDisplayed:p.Cursor,
            launchCursor:_scopedActLaunchCursor,confirmedReadback:proof,expectedAgreementId:_scopedActAgreementId);
        if(read.Sheet is not { } sheet || read.Rules is not { } rules) return read;
        var rows=await Task.Run(()=>new ObservableCollection<KsRowVm>(PrepareActGridRows(sheet,read.Details,
            rules.Has(sheet.Form,"round_rows"),ct)),ct);
        return read with {PreparedRows=rows};
    }
}
