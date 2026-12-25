using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private SqlEstimateIdentityOriginal? MaterialsAreaQuantityIdentity(MaterialsRow row,SqlWriteFeedCursor cursor)
    {
        if(_materialsMode!="kp" || _inlineStagesOn || _scopedCellBurst is not null ||
            row is not {IsSub:true,IsGroup:false,HasChildren:false,Source:{} leaf,Parent:{Source:{} root}} ||
            row.PositionId!=leaf.Id || !ReferenceEquals(leaf,_materialsById.GetValueOrDefault(leaf.Id)) ||
            !ReferenceEquals(root,_materialsById.GetValueOrDefault(root.Id)) ||
            _scopedCursor is not {IsPartial:false} owner || !ReferenceEquals(owner,_scopedIdentityCursor) ||
            !cursor.IsSameCompletedCheckpoint(owner) || !ReferenceEquals(cursor,_materialsFeedBasis) ||
            _materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true ||
            _scopedEstimateIdentity is not {} native || native.Nonce!=_scopedReadNonce ||
            native.Owner.ContractId!=_contractId || native.Owner.ObjectId!=_objectId ||
            native.Owner.ProtocolEpoch!=owner.ProtocolEpoch ||
            _doc is not {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false} ||
            _estimate is not {Locked:false,MoneyFromStages:false} ||
            _materialsData is not {Locked:false} ||
            _materialsFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            !SqlEstimateIdentityCommand.SupportsMaterialAreaQuantity(native,leaf,root))return null;
        return native;
    }

    private async Task SubmitMaterialsAreaQuantityAsync(ScopedMaterialsEditor editor,SqlEstimateIdentityOriginal original,
        string input,Func<bool> capturedTab)
    {
        var row=editor.Row;var parent=row.Parent;
        var estimate=_estimate;var materials=editor.Snapshot;
        var session=_scopedSession;var connection=_sqlConnectionString;
        var recovery=_cellRecovery.Begin(editor.Ids,"qty",input,row.Name);
        var preparing=false;
        List<Action<PendingCellOutcome>> settle=[];
        bool Current()=>ReferenceEquals(estimate,_estimate) && session==_scopedSession &&
            connection==_sqlConnectionString && ReferenceEquals(parent,row.Parent) && capturedTab();
        try
        {
            if(estimate is null || parent is null || _scopedWritePending || !ScopedEstimateReady(estimate) || !Current())
                throw new SqlWriteDependencyException("Изменился исходный редактор площади.");
            var shown=new[]{row,parent};
            long childId=row.PositionId;
            _scopedWritePending=true;preparing=true;
            var (prepared,preview,displays)=await Task.Run(() =>
            {
                var command=SqlEstimateIdentityCommand.Create(original,"qty",[childId],input,Guid.NewGuid(),session);
                var nativeWriter=SqlWriteExecutor.Prepare(command.Intent,command);
                var areaPreview=command.PreviewMaterialAreaQuantity(estimate,materials,default)
                    ?? throw new SqlWriteDependencyException("Изменился полный исходный состав сводной площади.");
                var ids=command.Intent.Changes.Where(c=>c.Target.Field=="qty").Select(c=>c.Target.Id).ToHashSet();
                var sources=materials.Positions.Where(p=>ids.Contains(p.Id)).ToDictionary(p=>p.Id);
                var paintRows=ProjectMaterialsMoney(command.Intent.Changes,"qty",sources,shown,nativeWriter);
                foreach(var display in paintRows.Values)
                    if(display.PreparedMoneyBatch is {} batch)
                    { batch.NativeWriter=nativeWriter;batch.AreaQuantity=areaPreview; }
                return (nativeWriter,areaPreview,paintRows);
            });
            _scopedWritePending=false;preparing=false;
            if(!Current())throw new SqlWriteDependencyException("Изменились данные площади; ввод не отправлен.");
            void Paint()
            {
                // Both physical rows share one existing aggregate batch.
                // No parent edit baseline is advanced by a predicted value.
                if(!ReferenceEquals(preview.Basis,_estimate) || !ReferenceEquals(preview.Materials,_materialsData))return;
                var owner=new MaterialPaintOwner(_materialsFeedVisit,_contractId,_scopedReadNonce,_materialsData);
                foreach(var (target,display) in displays)
                    if(PaintMaterialsCell(target,display.MarkupText,MaterialDisplayCell.Markup,owner,display) is {} finish)
                    {
                        settle.Add(finish);
                        settle.Add(BeginCostTabIdentityPreview(target,"qty",display.QtyText));
                    }
            }
            await SubmitScopedCellAsync(prepared,editor.Ids,"Материалы: "+row.Name,"qty",input,
                ownerBeforeAdmission:()=>Current() && ScopedIdentityHandoffReady(),
                cellOutcome:outcome=>{foreach(var finish in settle)NotifyPendingCellOutcome(finish,outcome);},
                displayAccepted:Paint);
        }
        catch(Exception ex)
        {
            foreach(var finish in settle)NotifyPendingCellOutcome(finish,PendingCellOutcome.Rejected);
            _cellRecovery.RecordFailure(recovery,false,ex.Message);
            SetStatus(ex.Message,true);ScheduleCellRecoveryReport();
        }
        finally { if(preparing)_scopedWritePending=false; }
    }
}
