using System.Collections.ObjectModel;
using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Physical keys are scoped to this history and to their own namespace.
    private readonly Dictionary<long,long> _sectionReplayIds = [], _blankReplayIds = [];

    internal static void RecordReplayId(Dictionary<long,long> map,long oldId,long newId)
    {
        foreach (var key in map.Where(p=>p.Value==oldId).Select(p=>p.Key).ToArray()) map[key]=newId;
        map[oldId]=newId;
    }

    private async Task<bool> TryRunSectionHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous)
    {
        var adapter=previous.Command.Adapter;
        if (adapter is not (SqlSectionCreateCommand or SqlEstimateIdentityCommand { IsOwnSectionUndo:true })) return false;
        if (_estimate is not { Locked:false } snapshot || _scopedCursor is not { IsPartial:false } cursor ||
            _scopedReadNonce is not {} nonce || _scopedSystemCreateOriginal is not {} tree ||
            !ScopedStructureContextReady(snapshot) || !ScopedOrderViewReady)
            throw new SqlWriteDependencyException("Для отмены создания нужен подтверждённый порядок сметы.");
        var window=Window.GetWindow(this);
        var visit=_scopedEstimateVisit;
        var connection=_sqlConnectionString;
        var session=_scopedSession;
        var stack=undo?_scopedUndo:_scopedRedo;
        var identity=_scopedEstimateIdentity;
        bool Owner()=>!_detached && IsLoaded && IsVisible && IsEnabled && !_serverConflict &&
            _scopedEstimateVisit==visit && _scopedSession==session && _scopedReadNonce==nonce &&
            ReferenceEquals(window,Window.GetWindow(this)) && _sqlConnectionString==connection &&
            ReferenceEquals(snapshot,_estimate) && ReferenceEquals(tree,_scopedSystemCreateOriginal) &&
            ReferenceEquals(identity,_scopedEstimateIdentity) && ReferenceEquals(cursor,_scopedCursor) &&
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor)==true && _scopedFeedCursor.Version==cursor.Version &&
            stack.Count!=0 && ReferenceEquals(stack[^1].Command,previous.Command) &&
            ReferenceEquals(stack[^1].Result,previous.Result) && _publishedEstimateRevision==_serverRevision &&
            _visibleEstimateMode=="estimate" && !_inlineStagesOn && EstimateWriteStateCurrent() &&
            ScopedOrderViewReady && !HasActiveEstimateEdit() && !HasNestedCacheActivity;
        SqlWritePreparedCommand prepared;
        if (undo && adapter is SqlSectionCreateCommand creation && identity is not null &&
            tree.Sections.Count==creation.Before.Sections.Count+1)
        {
            var old=creation.Before.Sections.Select(s=>s.Id).ToHashSet();
            // The difference is only a candidate. The worker and locked writer
            // both require the original marker, generated ID and exact empty tree.
            var target=tree.Sections.Single(s=>!old.Contains(s.Id));
            prepared=await SqlEstimateIdentityCommand.PrepareSectionDeletionAsync(connection,identity,tree,
                target.Id,cursor,session,creation,previous.Result);
        }
        else if (!undo && adapter is SqlEstimateIdentityCommand deletion)
            prepared=await deletion.PrepareSectionRedoAsync(connection,session,previous.Result,tree,cursor,
                new Dictionary<long,long>(_sectionReplayIds));
        else throw new SqlWriteDependencyException("Состав разделов изменился. Отмена недоступна.");
        if (!Owner() || !ScopedHistoryReady(undo)) throw new SqlWriteDependencyException("Контекст истории изменился.");
        await SubmitScopedEstimateAsync(prepared,undo?"Отмена создания раздела":"Повтор создания раздела",
            undo?"section_deletion":SqlSectionCreateCommand.CreationField,"",undo?-1:1,ownerBeforeAdmission:Owner);
        return true;
    }

    // Undo of an unadmitted tail is local. For the ticket already in SQL,
    // latch the exact operation, never cancel or retry an uncertain COMMIT.
    private BlankBurst? _localSectionRedo;
    private bool PendingSectionHistoryReady(bool undo) =>
        _blankBurst is { StartsWithSection:true, Prompt:null } b && b.Current() &&
        !ReferenceEquals(b.PaintDocument,null) && ReferenceEquals(b.PaintDocument,_estimate) &&
        !_estimateReadbackPublicationPending && !HasNestedCacheActivity &&
        (undo ? !b.UndoActive && b.Active<b.Entries.Count : b.UndoActive || b.Cancelled.Count>0);

    private bool CanReplayLocalSection() => _blankBurst is null && _localSectionRedo is {} b &&
        b.Cancelled.Count>0 && b.Current() && ReferenceEquals(b.PaintDocument,_estimate) &&
        _estimate is {} doc && ScopedStructureContextReady(doc) && _scopedUndo.Count>0 &&
        _scopedUndo[^1].Command.Intent.OperationId==b.Entries[b.Active].Operation;

    private async Task<bool> TryPendingSectionHistoryAsync(bool undo)
    {
        if (_blankBurst is not { StartsWithSection:true } b)
        {
            if (undo || !CanReplayLocalSection() || _localSectionRedo is not {} replay ||
                _scopedReadNonce is not {} nonce) return false;
            _localSectionRedo=null;
            _blankBurst=replay;
            AttachSaveCloseGuard();
            try
            {
                RestoreLocalSectionStep(replay);
                await DrainSectionStepsAsync(replay,nonce,_scopedSession);
            }
            catch(Exception ex) { SetStatus(ex.Message,true); }
            finally { FinishSectionSteps(replay); }
            return true;
        }
        if (!PendingSectionHistoryReady(undo)) return true;
        if (undo)
        {
            var step=b.Entries[^1];
            if (b.Active==b.Entries.Count-1) b.UndoActive=true;
            else { b.Cancelled.Push(step); b.Entries.RemoveAt(b.Entries.Count-1); }
            var selected=ReferenceEquals(EstimateGrid.SelectedItem,step.Draft) && EstimateGrid.SelectedItems.Count==1;
            RemoveOwnedInsertDrafts([step.Draft]);
            if (selected && EstimateGrid.SelectedItem is null && ScopedInsertEditorMayFocus &&
                EstimateGrid.Items.OfType<EditableEstimateRow>().FirstOrDefault(r=>r.IsSystem &&
                    r.Source.SystemId==(b.Resolved.TryGetValue((int)(step.After??0),out var id)?id:step.After)) is {} anchor &&
                GridSelectionScope.SelectSingleRow(EstimateGrid,anchor))
                GridSelectionScope.RestoreCurrentCell(EstimateGrid,anchor,NameColumn);
        }
        else RestoreLocalSectionStep(b);
        UpdateUndoButtons();
        return true;
    }

    private void RestoreLocalSectionStep(BlankBurst b)
    {
        if (EstimateGrid.ItemsSource is not ObservableCollection<EditableEstimateRow> rows) return;
        var step=b.UndoActive ? b.Entries[b.Active] : b.Cancelled.Peek();
        if (b.Active==0 && b.UndoActive)
        {
            var index=b.Following is long next ? rows.ToList().FindIndex(r=>r.IsSystem && r.Source.SystemId==next) : rows.Count;
            if(index<0)return;
            rows.Insert(index,step.Draft);
        }
        else if(!PaintSectionStep(b,step,rows))return;
        if (b.UndoActive) b.UndoActive=false;
        else b.Entries.Add(b.Cancelled.Pop());
        if (step.Draft.IsSystem && ScopedInsertEditorMayFocus && GridSelectionScope.SelectSingleRow(EstimateGrid,step.Draft))
            GridSelectionScope.RestoreCurrentCell(EstimateGrid,step.Draft,NameColumn);
    }
}
