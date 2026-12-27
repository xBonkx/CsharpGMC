using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool ScopedExcelReplacementContextReady(EstimateDocument snapshot) =>
        _scopedEstimateIdentity is { } original && original.Owner.ContractId==_contractId &&
        original.Owner.ObjectId==_objectId && original.Nonce==_scopedReadNonce &&
        original.Owner.ProtocolEpoch==_scopedCursor?.ProtocolEpoch &&
        (_scopedStructureIdentity==original.Owner || _scopedStructureIdentity is null &&
            original.EstimateCells && (original.Owner.Kind!="kp" || original.Owner.Form!="" || snapshot.MoneyFromStages)) &&
        !snapshot.Locked && ScopedEstimateReady(snapshot) && EstimateWriteStateCurrent() &&
        _visibleEstimateMode=="estimate" && !HasActiveEstimateEdit() && !_inlineStagesOn;

    private bool CanStartScopedExcelReplacement(IReadOnlyList<EditableEstimateRow> selection) =>
        _estimate is { } snapshot && ScopedExcelReplacementContextReady(snapshot) && ScopedOrderViewReady &&
        !HasNestedCacheActivity && CommandSelectionCurrent(selection) &&
        _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true &&
        _scopedEstimateIdentity is { } original && original.Owner.ProtocolEpoch==_scopedCursor?.ProtocolEpoch &&
        _scopedEstimateFinancial is {} financial && FinancialBasisCurrent(financial,_scopedCursor) &&
        SqlEstimateIdentityCommand.SupportsExcelReplacementFinancial(original,financial.Original) &&
        selection.All(row=>!row.IsSystem && !row.IsSub && !row.Source.OutOfKp &&
            (!snapshot.MoneyFromStages || ReplacementShownPriceCurrent(row,financial.Original))) &&
        SqlEstimateIdentityCommand.SupportsExcelReplacement(original,selection.Select(row=>(long)row.Id).ToArray());

    private static bool ReplacementShownPriceCurrent(EditableEstimateRow row,SqlFinancialGraphOriginal financial)
    {
        var cells=financial.Graph.Cells;
        bool Number(string field,decimal shown)=>cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,field),out var value) &&
            (value.Value is double native && double.IsFinite(native) ? Money.FromDouble(native)==shown : value.Value is null && shown==0m);
        return Number("price",row.Source.Price) && Number("qty",row.Source.Qty) &&
            cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"purchase_price"),out var purchase) &&
            (purchase.Value is double value && double.IsFinite(value) ? Money.FromDouble(value)==row.Source.PurchasePrice :
                purchase.Value is null && row.Source.PurchasePrice is null);
    }

    private async Task ReplaceScopedExcelRowsAsync(ClipboardMenuAvailability? menu)
    {
        if (_estimate is not { NativePositionOrders: { } orders } snapshot ||
            _scopedCursor is not { IsPartial:false } cursor || _scopedReadNonce is not { } nonce ||
            _scopedEstimateIdentity is not { } original || _scopedEstimateFinancial is not { } financial) return;
        var selected=EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        var primary=EstimateGrid.SelectedItem;
        var visit=_scopedEstimateVisit;
        var owner=_scopedSession;
        var connection=_sqlConnectionString;
        var window=Window.GetWindow(this);
        var sequence=ClipboardMenuMetadata.Sequence;
        bool BeforeAdmission() => !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
            sequence!=0 && sequence==ClipboardMenuMetadata.Sequence && ReferenceEquals(snapshot,_estimate) &&
            ReferenceEquals(cursor,_scopedCursor) && ReferenceEquals(original,_scopedEstimateIdentity) &&
            ReferenceEquals(financial,_scopedEstimateFinancial) && ReferenceEquals(window,Window.GetWindow(this)) &&
            _scopedReadNonce==nonce && _scopedSession==owner && _scopedEstimateVisit==visit && _sqlConnectionString==connection &&
            ReferenceEquals(primary,EstimateGrid.SelectedItem) && CommandSelectionCurrent(selected) &&
            !snapshot.Locked && !_serverConflict && _publishedEstimateRevision==_serverRevision &&
            _visibleEstimateMode=="estimate" && !_inlineStagesOn && EstimateWriteStateCurrent() &&
            ScopedOrderViewReady && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true;
        bool Current() => BeforeAdmission() && ScopedEstimateReady(snapshot);
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) || !Current() || !CanStartScopedExcelReplacement(selected))
        {
            SetStatus("Выберите отдельные обычные строки в загруженной смете.",true);
            return;
        }
        if(!TryReadRowsClipboard(menu,"замену",out var clipboard)) return;
        var (text,token)=clipboard;
        if(!EstimateClipboardPolicy.IsExternalText(ClipboardIsOurs,ClipboardTextAtCopy,text,ClipboardTokenAtCopy,token) ||
            menu is { } shown && !shown.AcceptsActual(false,!string.IsNullOrWhiteSpace(text)) || !Current())
        {
            SetStatus("Скопируйте таблицу из Excel и повторите замену.",true);
            return;
        }
        try
        {
            var table=await Task.Run(()=>PastedPositions.Parse(text!));
            if(!Current()) return;
            var selection=selected.ToHashSet(ReferenceEqualityComparer.Instance);
            var ordered=_rows.Where(selection.Contains).ToArray();
            var ids=selected.Select(row=>row.Id).ToHashSet();
            // The pairs follow the estimate from top to bottom, as in the
            // old editor, even if rows were clicked in a different order.
            var selectedOrdinals=snapshot.PositionsInOrder.Select((row,i)=>(row.Id,Ordinal:i+1)).Where(row=>ids.Contains(row.Id)).ToArray();
            if(ordered.Length!=selected.Length || table.Count==0 || !ordered.Select(row=>row.Id).SequenceEqual(selectedOrdinals.Select(row=>row.Id)) ||
                ordered.Any(row=>!orders.TryGetValue(row.Id,out var native) ||
                native.Order is null || native.SystemId!=row.Source.SystemId))
                throw new SqlWriteDependencyException("Изменился порядок выбранных строк.");
            var sections=ordered.Any(row=>row.Source.SystemId!=ordered[0].Source.SystemId)
                ? SqlSectionOrderOriginal.FromDisplayed(original.Owner,snapshot) : null;
            var dialog=new ReplaceDialog(ordered.Select(row=>new ReplaceDialog.ReplaceRowData(row.Source.Name,row.Source.Unit,
                    row.Source.Qty,row.Source.Price,row.Source.PurchasePrice,row.Source.Price!=0m)).ToArray(),
                table.Select(row=>new ReplaceDialog.ReplaceRowData(row.Name,row.Unit,row.Qty,row.Price,row.PurchasePrice,
                    row.Price!=0m)).ToArray(), []) {Owner=window};
            if(dialog.ShowDialog()!=true || !Current()) return;
            var choices=dialog.ComputeResult();
            var caption=ExcelReplacementRange(selectedOrdinals.Select(r=>r.Ordinal),choices.Count);
            var historyCaption=dialog.SameCount?$"Замена строк из Excel: {choices.Count}":
                $"Замена строк из Excel: {ordered.Length} → {choices.Count}";
            bool SameSurface()=>!_detached && IsLoaded && IsVisible && EstimateTablePanel.IsVisible &&
                _visibleEstimateMode=="estimate" && ReferenceEquals(snapshot,_estimate) &&
                ReferenceEquals(window,Window.GetWindow(this)) && _scopedReadNonce==nonce &&
                _scopedSession==owner && _scopedEstimateVisit==visit && _sqlConnectionString==connection;
            await WithExcelReplacementProgressAsync(new EstimateOperationStatus(EstimateOperationNotice,SameSurface),caption,
                async (admitted,settled)=>
                {
                    if(!Current()) return;
                    SqlWritePreparedCommand prepared;
                    if(!dialog.SameCount)
                    {
                        var incoming=choices.Select(r=>new CopiedRow(r.Name??"",r.Unit??"шт",r.Qty??0m,r.Price??0m,
                            r.PurchasePrice,"","",null)).ToArray();
                        prepared=await SqlEstimateIdentityCommand.PrepareResizeAsync(connection,original,
                            ordered.Select(r=>((long)r.Id,orders[r.Id].Order!.Value)).ToArray(),incoming,cursor,owner,sections,financial.Original);
                    }
                    else
                    {
                        var updates=choices.Select((row,i)=>new SqlEstimateIdentityCommand.ExcelReplacement(
                            new(ordered[i].Id,row.Name,row.Unit,row.Qty,row.Price,row.PurchasePrice),orders[ordered[i].Id].Order!.Value)).ToArray();
                        prepared=await SqlEstimateIdentityCommand.PrepareExcelReplacementAsync(connection,original,financial.Original,
                            updates,cursor,owner,sections);
                    }
                    if(Current()) await SubmitScopedEstimateAsync(prepared,historyCaption,"excel_replace","Замена из буфера обмена",
                        ownerBeforeAdmission:BeforeAdmission,displayAccepted:admitted,cellOutcome:settled);
                });
        }
        catch(Exception error) { if(Current()) SetStatus("Замена из Excel: "+error.Message,true); }
    }
    // These are physical position ordinals in the full KP (not database IDs or the
    // endpoints of a possibly disjoint selection). The same native pass checks pairing order.
    internal static string ExcelReplacementRange(IEnumerable<int> ordinals,int incoming)
    {
        var spans=new List<string>(4);
        int first=0,last=0,count=0,runs=0;
        void Finish()
        {
            if(++runs<=4)spans.Add(first==last?$"{first}":$"{first}–{last}");
        }
        foreach(var n in ordinals)
        {
            if(n<=last)throw new ArgumentException("Порядок выделенных позиций изменился.",nameof(ordinals));
            if(count==0 || n!=last+1){if(count!=0)Finish();first=n;}
            last=n;count++;
        }
        if(count==0 || incoming<=0)throw new ArgumentException("Пустая замена Excel.");
        Finish();
        var more=runs>spans.Count?$" (+{runs-spans.Count} диапаз.)":"";
        return $"Замена Excel: позиции КП по порядку {string.Join(", ",spans)}{more}; строк {count} → {incoming}";
    }

    internal static async Task WithExcelReplacementProgressAsync(EstimateOperationStatus notice,string caption,
        Func<Action,Action<PendingCellOutcome>,Task> execute)
    {
        // Presentation only; preparation is not a write. Only the existing FIFO admission
        // changes the phase; unknown, rejection and confirmation all retire this notice.
        using(notice)
        {
            notice.Show(caption+" · проверяем исходные строки…");
            await execute(()=>notice.Show(caption+" · ожидаем подтверждение SQL…"),_=>notice.Dispose());
        }
    }

    private async Task<bool> TryRunScopedExcelReplacementHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous)
    {
        if(previous.Command.Adapter is not SqlEstimateIdentityCommand {IsExcelReplacementHistory:true} command)return false;
        if(_estimate is not { } snapshot || _scopedCursor is not {IsPartial:false} cursor ||
            _scopedEstimateIdentity is not {} identity || !command.MatchesExcelReplacementOwner(identity))
            throw new SqlWriteDependencyException("Дождитесь сверки исходной сметы.");
        var summary=_visibleEstimateMode=="summary" && _summaryWorkbookRows.TryGetValue(command,out _);
        var summaryVisit=_summaryFeedVisit;var summaryCursor=_scopedSummaryCursor;var summaryData=_costSummaryData;
        bool Surface()=>summary ? _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && _summaryMode=="kp" &&
            ScopedSummaryUnfiltered && !HasGridEdit(SummaryGrid) && !_summaryCellWorkerActive && !_summaryReadOnlyShape &&
            SummaryDisplayCurrent && summaryVisit==_summaryFeedVisit && ReferenceEquals(summaryCursor,_scopedSummaryCursor) &&
            summaryCursor is {IsPartial:false} && summaryCursor.IsCompletedContinuationOf(cursor) &&
            _summaryFeedObserved?.IsCompletedContinuationOf(summaryCursor)==true && _summaryFeedKinds?.Contains(command.Kind)==true &&
            ReferenceEquals(summaryData,_costSummaryData) && ReferenceEquals(_scopedIdentityCursor,cursor) :
            _visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible;
        bool Ready()=>Surface() && (summary ? ScopedSummaryInputReady(snapshot) : ScopedExcelReplacementContextReady(snapshot));
        var caption=command.IsPositionRemoval
            ? command.Intent.Changes.Count==1?"удаления позиции":$"удаления позиций ({command.Intent.Changes.Count})"
            : "замены Excel";
        if(!Ready())throw new SqlWriteDependencyException("Вернитесь в исходную смету и дождитесь сверки "+caption+".");
        var owner=Window.GetWindow(this);var visit=_scopedEstimateVisit;var session=_scopedSession;
        var nonce=_scopedReadNonce;var connection=_sqlConnectionString;var steps=undo?_scopedUndo:_scopedRedo;
        bool Current()=>steps.Count!=0 && ReferenceEquals(steps[^1].Command,previous.Command) &&
            ReferenceEquals(steps[^1].Result,previous.Result) && ReferenceEquals(snapshot,_estimate) &&
            ReferenceEquals(cursor,_scopedCursor) && ReferenceEquals(identity,_scopedEstimateIdentity) &&
            ReferenceEquals(owner,Window.GetWindow(this)) && visit==_scopedEstimateVisit && session==_scopedSession &&
            nonce==_scopedReadNonce && connection==_sqlConnectionString && !_inlineStagesOn &&
            Surface() && !snapshot.Locked &&
            !_detached && IsLoaded && IsVisible && IsEnabled &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && _publishedEstimateRevision==_serverRevision &&
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor)==true && _scopedFeedKinds?.Contains(command.Kind)==true;
        // Preflight is idle. Only the reserved FIFO handoff owns pendingWrites=1.
        // Requiring that handoff before reserving it silently refused every inverse.
        bool Handoff()=>Current() && ScopedIdentityHandoffReady();
        var removal=command.IsPositionRemoval;
        if(removal && _scopedPositionRemovalPreparing)return true;
        if(removal)_scopedPositionRemovalPreparing=true;
        try
        {
            if(removal)UpdateUndoButtons();
            var inverse=await Task.Run(()=>command.CreateInverse(session,previous.Result,Guid.NewGuid()));
            if(!Current() || !Ready())return true;
            if(_summaryWorkbookRows.TryGetValue(command,out _))_summaryWorkbookRows.GetOrCreateValue(inverse);
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(inverse.Intent,inverse),(undo?"Отмена ":"Повтор ")+caption,
                command.IsPositionRemoval?"position_deletion":"excel_replace",caption,undo?-1:1,ownerBeforeAdmission:Handoff,
                recoveryPositions:inverse.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position).Select(c=>c.Target.Id).Distinct().ToArray());
            return true;
        }
        finally
        {
            if(removal)
            {
                _scopedPositionRemovalPreparing=false;
                ScheduleMaterialsPrewarm();
                UpdateUndoButtons();
            }
        }
    }

}
