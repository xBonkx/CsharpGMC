using System.Collections.ObjectModel;
using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // In a section burst After is the exact heading clicked, including for a blank append.
    // Only the readback of that heading can supply a positive SQL anchor.
    private bool CanExtendSection(BlankBurst b, EditableEstimateRow? target, bool subsection) =>
        target is { IsSystem:true, IsCollapsed:false } && b.Current() && !b.UndoActive && b.Prompt is null &&
        b.Entries.Count < SqlWriteQueueMode.MaxPendingCommands && !_estimateReadbackPublicationPending &&
        ReferenceEquals(b.PaintDocument,_estimate) && !HasNestedCacheActivity &&
        EstimateGrid.SelectedItems.Count == 1 && ReferenceEquals(EstimateGrid.SelectedItem,target) &&
        ReferenceEquals(EstimateGrid.CurrentItem,target) && EstimateGrid.Items.Contains(target) &&
        b.Entries.Any(e => e.Draft.IsSystem && (ReferenceEquals(e.Draft,target) ||
            !target.IsVirtual && b.Resolved.GetValueOrDefault(e.Draft.Id)==target.Source.SystemId)) &&
        _scopedFeedKinds?.Contains(subsection ? SqlSectionCreateCommand.FixtureKind : SqlRootPositionInsertCommand.FixtureKind)==true;

    private void PromptDependentSection(BlankBurst b)
    {
        if (EstimateGrid.SelectedItem is not EditableEstimateRow target || !CanExtendSection(b,target,true)) return;
        var gate = b.Prompt = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var prompt = new PromptDialog("Новый подраздел","Наименование подраздела","") { Owner=Window.GetWindow(this) };
            if (prompt.ShowDialog()!=true) return;
            b.Prompt=null;
            var anchor = b.Resolved.TryGetValue(target.Id,out var id) ? RowViewIndex.FindSection(checked((int)id)) : target;
            if (prompt.Value.Trim().Length is >=1 and <=255 && ReferenceEquals(_blankBurst,b) &&
                anchor is not null && CanExtendSection(b,anchor,true) && AppendSectionDraft(b,anchor,prompt.Value.Trim())) return;
            RecordUnsentSection(prompt.Value,"Данные или выбор изменились. Подраздел не отправлен.",_contractId);
        }
        finally { b.Prompt=null; gate.TrySetResult(); }
    }

    private bool AppendSectionDraft(BlankBurst b, EditableEstimateRow target, string? name)
    {
        if (EstimateGrid.ItemsSource is not ObservableCollection<EditableEstimateRow> rows) return false;
        int anchor=target.Source.SystemId;
        var local = name is null ? 0 : checked(_nextPendingInsertId--);
        var draft = name is null ? BlankInsertDraft(target,target,false,null) :
            new EditableEstimateRow(new EstimateRow(RowKind.System,1,0,local,
                false,"",name,"",0,0,0,null,false,"") { SystemId=local, ParentSystemId=target.ParentSystemId??anchor })
                { IsPendingInsert=true, DisplayNum="…" };
        var step = new BlankRequest(Guid.NewGuid(),anchor,draft);
        b.Entries.Add(step);
        if (!PaintSectionStep(b,step,rows)) { b.Entries.Remove(step); return false; }
        b.Cancelled.Clear();
        UpdateUndoButtons();
        if (draft.IsSystem && ScopedInsertEditorMayFocus && ReferenceEquals(EstimateGrid.SelectedItem,target) &&
            GridSelectionScope.SelectSingleRow(EstimateGrid,draft) && ReferenceEquals(EstimateGrid.SelectedItem,draft) &&
            GridSelectionScope.RestoreCurrentCell(EstimateGrid,draft,NameColumn))
            EstimateGrid.ScrollIntoView(draft,NameColumn);
        return true;
    }

    private static bool PaintSectionStep(BlankBurst b, BlankRequest step, IList<EditableEstimateRow> rows)
    {
        if (ReferenceEquals(step,b.Entries[0]))
        {
            var following=b.Following is long next ? rows.FirstOrDefault(r=>r.IsSystem && r.Source.SystemId==next) : null;
            if (b.Following.HasValue && following is null) return false;
            rows.Insert(following is null ? rows.Count : rows.IndexOf(following),step.Draft);
            return true;
        }
        var key=checked((int)step.After!.Value);
        var anchor=b.Resolved.TryGetValue(key,out var native) ? checked((int)native) : key;
        var heading=rows.FirstOrDefault(r=>r.IsSystem && r.Source.SystemId==anchor);
        if (heading is not { IsCollapsed:false }) return false;
        int index=rows.IndexOf(heading)+1;
        while (index<rows.Count && (!rows[index].IsSystem ||
            step.Draft.IsSystem && heading.Level==0 && rows[index].Level>0)) index++;
        rows.Insert(index,step.Draft);
        return true;
    }

    private void PublishSectionStep(BlankBurst b, EstimateLoad? loaded)
    {
        b.PaintDocument=null;
        var step=b.Entries[b.Active];
        if (loaded?.Estimate is not {} doc || _scopedConfirmedReadback is not {} ack ||
            ack.Command.Intent.OperationId!=step.Operation || !ack.HistoryOwnerCurrent ||
            ack.Command.Intent.ClientSessionId!=_scopedSession || ack.Receipt.OperationId!=step.Operation ||
            loaded.ScopedCursor?.ProtocolEpoch!=ack.Command.Intent.ProtocolEpoch || doc.ContractId!=_contractId ||
            !b.Current()) return;
        if (step.Draft.IsSystem)
        {
            if (b.JustRead is not {} read || read.Draft!=step.Draft.Id ||
                loaded.CreatedSystem is not {} proof || proof.Id!=read.Id || !proof.Matches(doc,ack.Receipt,step.Operation)) return;
            b.Resolved.Add(read.Draft,read.Id);
        }
        else
        {
            if (loaded.CreatedPosition is not long id || id is <=0 or >int.MaxValue ||
                ack.Command.Adapter is not SqlRootPositionInsertCommand { RemovesRoot:false } root ||
                root.FixtureNonce!=_scopedReadNonce || ack.Receipt.GeneratedIdentity is not {} payload ||
                doc.NativePositionOrders?.GetValueOrDefault((int)id).SystemId!=b.Native(step.After)) return;
            try { root.VerifyProtectedCreatedId(new(ack.Command.Intent),payload,null,id); }
            catch (System.IO.InvalidDataException) { return; }
            b.JustRead=(step.Draft.Id,id);
        }
        b.FirstVisual=b.Active+1;
        b.PaintDocument=doc;
    }

    private int? ConfirmedSectionSlot(EstimateDocument doc,int previousCount)
    {
        if (_blankBurst is not { StartsWithSection:true, JustRead:{} read } b ||
            b.FirstVisual!=b.Active+1 || !ReferenceEquals(b.PaintDocument,doc) || doc.Rows.Count!=previousCount+1) return null;
        var draft=b.Entries[b.Active].Draft;
        for (int i=0;i<doc.Rows.Count;i++)
        {
            var row=doc.Rows[i];
            if (draft.IsSystem ? row.IsSystem && row.SystemId==read.Id :
                !row.IsSystem && !row.IsAreaSummary && row.Id==read.Id) return i;
        }
        return null;
    }

    private (EditableEstimateRow Draft,EditableEstimateRow Native)? ConfirmedSectionStep()
    {
        if (_blankBurst is not { StartsWithSection:true, JustRead:{} read } b ||
            b.FirstVisual!=b.Active+1 || !ReferenceEquals(b.PaintDocument,_estimate)) return null;
        var draft=b.Entries[b.Active].Draft;
        var id=checked((int)read.Id);
        var native=draft.IsSystem ? RowViewIndex.FindSection(id) : RowViewIndex.ByPositionId.GetValueOrDefault(id);
        return native is not null && draft.Id==read.Draft ? (draft,native) : null;
    }

    private async Task DrainSectionStepsAsync(BlankBurst b,string nonce,Guid session)
    {
        while (true)
        {
            if (b.Prompt is {} prompt) await prompt.Task;
            int i=b.Active+1;
            if (i>=b.Entries.Count) return;
            if (b.FirstVisual!=i || !b.Current() || !ReferenceEquals(_blankBurst,b) ||
                _estimate is not {} doc || !ReferenceEquals(doc,b.PaintDocument) || !ScopedStructureContextReady(doc) ||
                _scopedConfirmedReadback is not null || _scopedCursor is not { IsPartial:false } cursor ||
                _scopedSystemCreateOriginal is not {} tree || tree.Identity!=_scopedStructureIdentity)
                throw new SqlWriteDependencyException("Предыдущая вставка не сверена. Зависимые строки не отправлены.");
            var step=b.Entries[i];
            var anchor=b.Native(step.After)!.Value;
            var positions=_scopedPositionInsertOriginals;
            bool Owner() => b.Current() && ReferenceEquals(_blankBurst,b) && ReferenceEquals(doc,_estimate) &&
                ReferenceEquals(cursor,_scopedCursor) && ReferenceEquals(tree,_scopedSystemCreateOriginal) &&
                ReferenceEquals(positions,_scopedPositionInsertOriginals) && _publishedEstimateRevision==_serverRevision &&
                !HasNestedCacheActivity;
            var expectedParent=b.Native(step.Draft.ParentSystemId);
            var name=step.Draft.Name;
            bool childStep=step.Draft.IsSystem;
            var prepared=await Task.Run(() =>
            {
                if (childStep)
                {
                    var child=new SqlSectionCreateCommand(nonce,tree,step.Operation,session,name,anchor,true);
                    if (child.CreatedParentId!=expectedParent)
                        throw new SqlWriteDependencyException("Родитель подраздела изменился.");
                    return SqlWriteExecutor.Prepare(child.Intent,child);
                }
                if (positions?.GetValueOrDefault(anchor) is not { RequiresProtectedIdentity:true } original ||
                    original.Identity!=tree.Identity || !tree.Sections.Any(s=>s.Id==anchor && s.Name==original.Name &&
                        s.ParentId==original.ParentSystemId))
                    throw new SqlWriteDependencyException("Раздел для позиции не подтверждён.");
                var row=SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,original,step.Operation,session,null,sectionStep:true);
                return SqlWriteExecutor.Prepare(row.Intent,row);
            });
            if (i>=b.Entries.Count || !ReferenceEquals(step,b.Entries[i])) continue;
            if (!Owner() || !ScopedEstimateReady(doc) || !ScopedQueueIntentCurrent(prepared,_sqlConnectionString,nonce,cursor.ProtocolEpoch)) throw new SqlWriteDependencyException("Смета изменилась.");
            b.Active=i;
            b.JustRead=null;
            await SubmitScopedEstimateAsync(prepared,step.Draft.IsSystem?"Создание подраздела":"Добавление позиции",
                step.Draft.IsSystem?SqlSectionCreateCommand.CreationField:"root_position_creation",step.Draft.Name,
                ownerBeforeAdmission:Owner);
        }
    }

    private void RecordUnsentSection(string name,string reason,long contract)
    {
        _cellRecovery.RecordFailure(_cellRecovery.BeginContract(checked((int)contract),
            SqlSectionCreateCommand.CreationField,name,"Создание подраздела"),false,reason);
        ScheduleCellRecoveryReport();
    }

    private void FinishSectionSteps(BlankBurst b)
    {
        foreach (var step in b.Entries.Skip(b.Active+1))
        {
            var draft=step.Draft;
            var attempt=_cellRecovery.BeginDraft(draft.Id,
                draft.IsSystem ? SqlSectionCreateCommand.CreationField : "root_position_creation",
                draft.Name,draft.IsSystem ? "Создание подраздела" : "Добавление пустой позиции");
            _cellRecovery.RecordFailure(attempt,false,"Предыдущая вставка не сверена. Запись не отправлена.");
        }
        if (b.Cancelled.Count>0 && b.FirstVisual==b.Entries.Count && b.Current()) _localSectionRedo=b;
        FinishBlankBurst(b);
        if (b.Active+1<b.Entries.Count) ScheduleCellRecoveryReport();
    }
}
