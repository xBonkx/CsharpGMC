using System.Threading;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CanStartScopedPositionToSection(IReadOnlyList<EditableEstimateRow> selection) =>
        _estimate is { } current && _scopedSystemCreateOriginal is { } original &&
        ScopedStructureContextReady(current) && PositionToSectionSelectionCurrent(current,original,selection);

    // Shared exact selection/native shape proof, independent of the command's
    // own pending-write reservation. Menu availability remains idle-only.
    private bool PositionToSectionSelectionCurrent(EstimateDocument current,SqlSectionCreateCommand.Original original,
        IReadOnlyList<EditableEstimateRow> selection)
    {
        if(selection.Count==0 || current.MoneyFromStages || !ReferenceEquals(current,_estimate) ||
            !ReferenceEquals(original,_scopedSystemCreateOriginal) || original.Identity!=_scopedStructureIdentity ||
            _scopedFeedKinds?.Contains(SqlPositionToSectionCommand.FixtureKind)!=true ||
            !ScopedOrderViewReady || HasNestedCacheActivity)
            return false;
        var sources=selection.Select(row=>(long)row.Source.SystemId).Distinct().ToArray();
        if(selection.Count>SqlPositionToSectionCommand.MaxSelection(original) ||
            !SqlPositionToSectionCommand.TryPlanSections(original.Sections,sources,out _,out _) ||
            !CommandSelectionCurrent(selection) ||
            !selection.Any(r=>ReferenceEquals(EstimateGrid.SelectedItem,r)) ||
            !selection.Any(r=>ReferenceEquals(EstimateGrid.CurrentItem,r)) ||
            current.NativePositionOrders is not { } orders || orders.Count!=current.Positions ||
            selection.Any(row=>row is not {IsVirtual:false,IsSystem:false,IsSub:false,IsAreaSummary:false,IsGroup:false,IsTypeHeader:false}
                || row.Source.ParentPositionId is not null || row.Source.OutOfKp
                || string.IsNullOrWhiteSpace(row.Name) || row.Name.Length>255))
            return false;
        var sourceById=selection.ToDictionary(row=>(long)row.Id,row=>row.Source.SystemId);
        var ids=sourceById.Keys.ToHashSet();
        var members=orders.Where(p=>ids.Contains(p.Key) || p.Value.ParentId is int parent && ids.Contains(parent)).ToArray();
        if(ids.Count!=selection.Count || members.Length<ids.Count || !SqlPositionToSectionCommand.FitsMemberScope(original,ids.Count,members.Length) ||
            members.Any(p=>{
                var rootId=p.Value.ParentId is int parent && ids.Contains(parent) ? (long)parent : (long)p.Key;
                return !sourceById.TryGetValue(rootId,out var source) || p.Value.SystemId!=source ||
                    p.Value.Order is null || p.Value.Outside!=false || p.Value.StageSource is not null;
            }))
            return false;
        var memberIds=members.Select(p=>(long)p.Key).ToHashSet();
        return !orders.Any(p=>!memberIds.Contains(p.Key) && p.Value.ParentId is int parent && memberIds.Contains(parent)
            || p.Value.StageSource is long stage && memberIds.Contains(stage)) &&
            !current.Rows.Any(p=>p.IsAreaSummary && memberIds.Contains(p.Id));
    }

    private async Task PromoteScopedPositionAsync()
    {
        var selection=EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if(!CanStartScopedPositionToSection(selection) || _estimate is not { } document ||
            _scopedSystemCreateOriginal is not { } original || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not {IsPartial:false} shown) return;
        var sources=selection.Select(row=>row.Source).ToArray();
        var selected=selection.Select((row,i)=>(Id:(long)row.Id,Name:sources[i].Name)).ToArray();
        var visit=_scopedEstimateVisit; var owner=_scopedSession;
        var connection=_sqlConnectionString; var window=Window.GetWindow(this);
        bool OwnerCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled && EstimateActionSurface(false) &&
            ReferenceEquals(window,Window.GetWindow(this)) && ReferenceEquals(document,_estimate) &&
            visit==_scopedEstimateVisit && owner==_scopedSession && _scopedReadNonce==nonce && _sqlConnectionString==connection &&
            _scopedCursor is {IsPartial:false} current && current.IsCompletedContinuationOf(shown) &&
            original.Identity.ContractId==_contractId && original.Identity.ProtocolEpoch==current.ProtocolEpoch &&
            !document.Locked && !_inlineStagesOn && !_serverConflict && _serverRevision==_publishedEstimateRevision &&
            _deferredFinancialReadback is null && _saveError is null && !_saveAwaitingReadback &&
            _reloadCancellation is null && !_refreshing && EstimateWriteStateCurrent() && !HasActiveEstimateEdit() &&
            !selection.Where((row,i)=>!ReferenceEquals(row.Source,sources[i])).Any() &&
            PositionToSectionSelectionCurrent(document,original,selection);
        bool Ready() => OwnerCurrent() && ScopedEstimateReady(document);
        // SubmitScopedEstimateAsync has already set _scopedWritePending and
        // incremented _pendingWrites before invoking this callback. Refuse all
        // other pending/recovery owners; allow precisely this one reservation.
        bool BeforeAdmission() => OwnerCurrent() && _scopedWritePending &&
            Volatile.Read(ref _pendingWrites)==1 && ScopedQueuePending==0 &&
            _scopedUnresolved is null && _scopedQueue?.Blocked!=true;
        if(!GridEditInteraction.TryCommitEditor(EstimateGrid) || !Ready()) return;
        var label=selected.Length==1 ? "Превратить в раздел" : "Превратить в разделы";
        var question=selected.Length==1 ? $"Создать раздел «{selected[0].Name}» и перенести в него выбранную позицию?" :
            $"Создать отдельный раздел для каждой выбранной позиции ({selected.Length})?";
        question+=" Если есть комплектующие, они станут отдельными строками в новом разделе.";
        if(MessageBox.Show(window,question,label,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes ||
            !Ready()) return;
        try
        {
            var command=await SqlPositionToSectionCommand.CaptureAsync(connection,nonce,shown,original,document,selected,owner,Guid.NewGuid());
            if(!Ready()) return;
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent,command),
                label,SqlPositionToSectionCommand.Field,selected.Length==1 ? selected[0].Name : $"Позиций: {selected.Length}",ownerBeforeAdmission:BeforeAdmission);
        }
        catch(Exception ex) { if(Ready()) SetStatus(ex.Message,true); }
    }

    private async Task<bool> TryRunScopedPositionToSectionHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous)
    {
        if(previous.Command.Adapter is not SqlPositionToSectionCommand promote) return false;
        if(!ScopedHistoryReady(undo) || _estimate is not { } document || !ScopedStructureContextReady(document) ||
            _scopedReadNonce is not { } nonce || _scopedCursor is not {IsPartial:false} shown || undo==promote.IsUndo)
            throw new SqlWriteDependencyException("Изменилась смета или история преобразования.");
        var window=Window.GetWindow(this); var connection=_sqlConnectionString;
        var visit=_scopedEstimateVisit; var owner=_scopedSession; var stack=undo?_scopedUndo:_scopedRedo;
        bool SameHistory() => !_detached && IsLoaded && IsEnabled && IsVisible && EstimateTablePanel.IsVisible &&
            ReferenceEquals(window,Window.GetWindow(this)) && ReferenceEquals(document,_estimate) &&
            visit==_scopedEstimateVisit && owner==_scopedSession && nonce==_scopedReadNonce && connection==_sqlConnectionString &&
            _scopedCursor?.IsCompletedContinuationOf(shown)==true && !_serverConflict &&
            _publishedEstimateRevision==_serverRevision && !_inlineStagesOn && EstimateWriteStateCurrent() &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && stack.Count>0 &&
            _scopedFeedKinds?.Contains(SqlPositionToSectionCommand.FixtureKind)==true &&
            ReferenceEquals(stack[^1].Command,previous.Command) && ReferenceEquals(stack[^1].Result,previous.Result);
        var ids=await promote.ResolveAsync(connection,owner,previous.Result,shown);
        if(!SameHistory() || !ScopedHistoryReady(undo))
            throw new SqlWriteDependencyException("Изменилась смета или история преобразования.");
        var command=promote.CreateInverse(owner,previous.Result,Guid.NewGuid(),ids);
        await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent,command),
            undo?"Отмена преобразования в раздел":"Повтор преобразования в раздел",SqlPositionToSectionCommand.Field,"",
            undo?-1:1,ownerBeforeAdmission:SameHistory);
        return true;
    }
}
