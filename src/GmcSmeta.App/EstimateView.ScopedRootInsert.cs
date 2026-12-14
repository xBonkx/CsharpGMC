using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>? _scopedBlankRootOriginals;

    private bool CanStartScopedBlankRoot(EditableEstimateRow? row)
    {
        if (_scopedReadNonce is null || _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) != true ||
            _estimate is not { } snapshot || row is null ||
            !row.IsSystem || row.Source.SystemId<=0 ||
            _scopedStructureIdentity is not { Schema32Fixture:true,Kind:"kp",StageOf:null,AgreementId:null,BaseContractId:null,Form:"" } ||
            !ScopedStructureContextReady(snapshot) || !ScopedOrderViewReady ||
            EstimateGrid.SelectedItems.Count!=1 || !ReferenceEquals(EstimateGrid.SelectedItem,row) ||
            !CommandSelectionCurrent(new[] { row }))
            return false;
        return _scopedBlankRootOriginals is { } originals && originals.TryGetValue(row.Source.SystemId,out var original) &&
            original.Identity==_scopedStructureIdentity && original.Name==row.Source.Name &&
            original.ParentSystemId==row.ParentSystemId &&
            !snapshot.Rows.Any(source=>!source.IsSystem && source.SystemId==row.Source.SystemId);
    }

    private async Task InsertScopedBlankRootAsync()
    {
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) ||
            _estimate is not { } snapshot || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { } cursor || _scopedStructureIdentity is not { } identity ||
            EstimateGrid.SelectedItem is not EditableEstimateRow row || !CanStartScopedBlankRoot(row))
            return;
        try
        {
            var original=_scopedBlankRootOriginals![row.Source.SystemId];
            if (!ReferenceEquals(snapshot,_estimate) || !ReferenceEquals(cursor,_scopedCursor) ||
                _scopedReadNonce!=nonce || !CanStartScopedBlankRoot(row) ||
                original.Identity!=identity || original.Name!=row.Source.Name || original.ParentSystemId!=row.ParentSystemId)
                throw new SqlWriteDependencyException("Выделенный пустой раздел изменился. Обновите смету.");
            var command=SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),_scopedSession);
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent,command),
                "Добавление первой позиции", "root_position_creation", row.Name);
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
