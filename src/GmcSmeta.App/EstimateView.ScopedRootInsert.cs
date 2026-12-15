using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>? _scopedPositionInsertOriginals;

    private void PrepareScopedInsertedPositionSelection(EstimateLoad loaded,bool continuous)
    {
        if(!continuous || loaded.CreatedPosition is not (>0 and <=int.MaxValue) ||
            _scopedConfirmedReadback is not { } pending ||
            pending.Command.Adapter is not SqlRootPositionInsertCommand { RemovesRoot:false } ||
            loaded.ScopedCursor?.ProtocolEpoch!=pending.Command.Intent.ProtocolEpoch ||
            !pending.Receipt.Changes.All(change=>MatchesScopedStructuralChange(loaded,change))) return;
        _focusAfterReload=(int)loaded.CreatedPosition.Value;
        _focusSystemAfterReload=null;
        _editAfterReload=true;
    }

    private bool CanStartScopedPositionInsert(EditableEstimateRow? row,bool component=false)
    {
        if (_scopedReadNonce is null || _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) != true ||
            _estimate is not { } snapshot || row is null ||
            row.Source.SystemId<=0 ||
            _scopedStructureIdentity is not { Schema32Fixture:true,Kind:"kp",StageOf:null,AgreementId:null,BaseContractId:null,Form:"" } ||
            !ScopedStructureContextReady(snapshot) || !ScopedOrderViewReady ||
            EstimateGrid.SelectedItems.Count!=1 || !ReferenceEquals(EstimateGrid.SelectedItem,row) ||
            !CommandSelectionCurrent(new[] { row }))
            return false;
        if(_scopedPositionInsertOriginals is not { } originals || !originals.TryGetValue(row.Source.SystemId,out var original) ||
            original.Identity!=_scopedStructureIdentity ||
            (original.Members?.Count??0)>=SqlPositionOrderOriginal.MaxPositions ||
            original.Members?.Any(entry=>entry.StageSource is not null)==true) return false;
        var section=_rows.FirstOrDefault(item=>item.IsSystem && item.Source.SystemId==row.Source.SystemId);
        if(section is null || original.Name!=section.Source.Name || original.ParentSystemId!=section.ParentSystemId) return false;
        if(!row.IsSystem && original.Members?.Any(entry=>entry.Id==row.Id && entry.ParentId==row.Source.ParentPositionId &&
            (entry.Outside==true)==row.Source.OutOfKp)!=true) return false;
        if(!component) return true;
        if(row.IsSystem || row.Source.OutOfKp) return false;
        var parent=row.Source.ParentPositionId??row.Id;
        return _rows.Any(item=>!item.IsSystem && item.Id==parent && !item.IsAreaSummary && !item.Source.OutOfKp);
    }

    private async Task InsertScopedPositionAsync(bool component=false)
    {
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) ||
            _estimate is not { } snapshot || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { } cursor || _scopedStructureIdentity is not { } identity ||
            EstimateGrid.SelectedItem is not EditableEstimateRow row || !CanStartScopedPositionInsert(row,component))
            return;
        try
        {
            var original=_scopedPositionInsertOriginals![row.Source.SystemId];
            if (!ReferenceEquals(snapshot,_estimate) || !ReferenceEquals(cursor,_scopedCursor) ||
                _scopedReadNonce!=nonce || !CanStartScopedPositionInsert(row,component) || original.Identity!=identity)
                throw new SqlWriteDependencyException("Выделение или раздел изменились. Обновите смету.");
            long? after=row.IsSystem?null:row.Id;
            long? parent=component?row.Source.ParentPositionId??row.Id:null;
            var command=SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),_scopedSession,after,parent);
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent,command),
                component?"Добавление комплектующей":"Добавление позиции", "root_position_creation", row.Name);
        }
        catch(Exception ex) { SetStatus(ex.Message,true); }
    }

    private async Task<bool> TryRunScopedRootHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous)
    {
        if(previous.Command.Adapter is not SqlRootPositionInsertCommand root) return false;
        if(!ScopedHistoryReady(undo) || _estimate is not { } snapshot ||
            _scopedReadNonce is not { } nonce || _scopedCursor is not { } cursor ||
            !ScopedStructureContextReady(snapshot) || undo==root.RemovesRoot)
            throw new SqlWriteDependencyException("Контекст отмены вставки изменился.");
        var cs=_sqlConnectionString;
        var owner=_scopedSession;
        var id=await root.ResolveConfirmedNativeIdAsync(cs,owner,previous.Result,cursor);
        if(!ScopedHistoryReady(undo) || !ReferenceEquals(snapshot,_estimate) ||
            !ReferenceEquals(cursor,_scopedCursor) || _scopedReadNonce!=nonce ||
            _sqlConnectionString!=cs || _scopedSession!=owner || !ScopedStructureContextReady(snapshot) ||
            (undo?_scopedUndo:_scopedRedo)[^1]!=previous)
            throw new SqlWriteDependencyException("История или смета изменились.");
        var command=undo?root.CreateUndo(owner,previous.Result,Guid.NewGuid(),id):
            root.CreateRedo(owner,previous.Result,Guid.NewGuid());
        await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent,command),
            undo?"Отмена вставки":"Повтор вставки","root_position_creation","",undo?-1:1);
        return true;
    }
}
