using System.Data;
using System.IO;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class ShipmentsPane
{
    // Only receipts actually confirmed and published by this pane's session.
    // A historical or foreign fixed shipment is not silently made reversible.
    private sealed record OwnScopedFix(SqlServerShipments.OwnedShipmentFix Command,SqlWriteExecutionResult Result);
    private readonly Dictionary<long,OwnScopedFix> _ownScopedFixes=new();
    private sealed record ScopedFixState(long ShipmentId,SqlServerShipments.DraftFixOffer? Offer,string? Blocker,
        SqlServerShipments.OwnedDraftFixPlan.Acknowledgement? Ack=null);
    private ScopedFixState? _publishedScopedFix;

    private static bool ScopedFixPairEnabled(ObjectSnapshot obj)=>
        ScopedKindEnabled(obj,SqlShipmentFixAdmission.FixKind)&&ScopedKindEnabled(obj,SqlShipmentFixAdmission.UnfixKind);

    // Called entirely within the ordinary shipment Snapshot worker. The
    // pending receipt and history are frozen by the UI before starting it.
    private static ScopedFixState? ReadScopedFixState(SqlConnection conn,SqlTransaction tx,CancellationToken token,
        long objectId,ObjectSnapshot obj,SqlServerShipments.ShipmentInfo? current,
        IReadOnlyList<SqlServerShipments.ShipmentLineRow>? lines,IReadOnlyList<SqlServerShipmentPrintData.NativeLine>? printLines,
        ScopedShipmentPending? pending,IReadOnlyDictionary<long,OwnScopedFix> history)
    {
        if(current is null||lines is null||printLines is null||obj.Cursor is not {IsPartial:false} cursor)return null;
        SqlServerShipments.OwnedDraftFixPlan.Acknowledgement? ack=null;
        if(pending is {Result:not null}&&pending.TargetShipmentId==current.Id)
        {
            // Known COMMIT: failure to read protected proof retains pending
            // and requires the same readback, not a second write.
            if(pending.Command.Adapter is SqlServerShipments.OwnedShipmentFix fix)
                ack=fix.ReadAcknowledgement(conn,tx,pending.Result,cursor,token);
            else if(pending.Command.Adapter is SqlServerShipments.OwnedShipmentUnfix unfix)
                ack=unfix.ReadAcknowledgement(conn,tx,pending.Result,cursor,token);
        }
        if(!ScopedFixPairEnabled(obj))
            return new(current.Id,null,"Проведение и собственная отмена ведомости должны быть допущены вместе.",ack);
        if(current.Fixed)
        {
            if(ack is null&&history.TryGetValue(current.Id,out var own))
            {
                try{ack=own.Command.ReadAcknowledgement(conn,tx,own.Result,cursor,token);}
                catch(Exception ex) when(ex is SqlWriteDependencyException or DBConcurrencyException or InvalidDataException)
                {return new(current.Id,null,"Собственная квитанция выдачи не подтверждена.");}
                catch(SqlException ex) when(ex.Number is 207 or 208 or 8622)
                {return new(current.Id,null,"Не подтверждены нативные диапазоны собственной выдачи.");}
            }
            return new(current.Id,null,ack?.MatchesCurrent==true?null:
                "Отмена доступна только для своей неизменившейся фиксации в этой сессии.",ack);
        }

        if(current.Lines is <=0 or >SqlServerShipments.MaxOwnedDraftFixLines || lines.Count!=current.Lines || printLines.Count!=current.Lines)
            return new(current.Id,null,"Проведение доступно только для полного черновика от 1 до 64 строк.",ack);
        // Full selected shipment, not just visible or filtered rows.
        var byPosition=lines.Select(row=>row.PositionId).ToHashSet();
        if(byPosition.Count!=lines.Count)return new(current.Id,null,"Повторные строки ведомости.",ack);
        var recorded=lines.ToDictionary(row=>row.PositionId);
        var evidence=obj.Candidates.Where(row=>byPosition.Contains(row.PositionId))
            .Select(row=>new SqlServerShipments.RowWriteEvidence(row,recorded[row.PositionId])).ToArray();
        try
        {
            var offer=SqlServerShipments.ReadOwnedDraftFixOffer(conn,tx,token,objectId,cursor,current,printLines,evidence);
            return new(current.Id,offer,null,ack);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or DBConcurrencyException)
        {return new(current.Id,null,ex.Message,ack);}
        catch(SqlException ex) when(ex.Number is 207 or 208 or 8622)
        {return new(current.Id,null,"Не подтверждены нативные диапазоны выдачи.",ack);}
    }

    private bool CurrentScopedFixTarget(ScopedFixState state,SqlServerShipments.ShipmentInfo current,ObjectSnapshot basis)=>
        ReferenceEquals(_publishedScopedFix,state)&&state.ShipmentId==current.Id&&Equals(Current,current)&&
        current.Id==_shipmentId&&ReferenceEquals(_objectSnapshot,basis)&&ReferenceEquals(basis.Cursor,_scopedShipmentCursor)&&
        basis.Cursor is {IsPartial:false} cursor&&ScopedFixPairEnabled(basis)&&
        !HeaderDirty()&&!IsEditingFixed&&!HasShipmentGridEdit()&&
        (current.Fixed
            ? state.Ack is {MatchesCurrent:true} ack&&cursor.IsCompletedContinuationOf(ack.Cursor)&&
              _ownScopedFixes.TryGetValue(current.Id,out var own)&&
              SqlWriteReceipt.IsConfirmed(_scopedShipmentSession,own.Command.Intent,ack.Result)
            : state.Offer is {} offer&&cursor.IsCompletedContinuationOf(offer.Plan.Cursor));

    private void RefreshScopedFixButton()
    {
        if(_scopedNonce is null||FixedCheck is null)return;
        FixedCheck.IsEnabled=CanStartScopedWrite&&ReadAdmissionCurrent&&Current is {} current&&
            _objectSnapshot is {} basis&&_publishedScopedFix is {} state&&CurrentScopedFixTarget(state,current,basis);
        FixedCheck.ToolTip=FixedCheck.IsEnabled
            ? (Current?.Fixed==true?"Отменить свою подтверждённую выдачу.":"Провести весь подтверждённый черновик со складским остатком.")
            : _publishedScopedFix?.Blocker??"Выдача доступна после подтверждения полного состава, склада и собственной отмены.";
    }

    private async Task SetScopedFixedAsync(SqlServerShipments.ShipmentInfo current,bool fix)
    {
        if(!CanStartScopedWrite||!ReadAdmissionCurrent||!RequireSavedHeader()||
            _scopedNonce is not {} nonce||_objectSnapshot is not {} basis||
            _publishedScopedFix is not {} state||!CurrentScopedFixTarget(state,current,basis))
        {SetStatus(_publishedScopedFix?.Blocker??"Сначала обновите ведомость и подтвердите полный состав выдачи.");return;}
        bool CurrentTarget()=>CurrentScopedFixTarget(state,current,basis);
        if(fix)
        {
            if(state.Offer is not {} offer)return;
            if(string.IsNullOrWhiteSpace(current.Recipient)&&!Ask("Кому выдаём?","Получатель не указан. Всё равно выдать?"))return;
            if(!CanStartScopedWrite||!CurrentTarget())return;
            if(!Ask("Выдать на объект",$"Выдать на объект {current.Lines} поз. ({current.Date:dd.MM.yyyy})?\n\n"+
                "Позиции спишутся со склада и отразятся в закупках."))return;
            if(!CanStartScopedWrite||!CurrentTarget())return;
            var operation=Guid.NewGuid();
            var actor=ChangeLog.CurrentUser;
            await RunScopedShipmentPrepareAsync(()=>
            {
                var command=new SqlServerShipments.OwnedShipmentFix(offer.Plan,nonce,operation,_scopedShipmentSession,actor,offer.ObjectName);
                return Task.FromResult(SqlWriteExecutor.Prepare(command.Intent,command));
            },current.Id,"Ведомость проведена.",CurrentTarget);
        }
        else
        {
            if(state.Ack is not {} ack||!_ownScopedFixes.TryGetValue(current.Id,out var own)||
                basis.Cursor is not {} cursor)return;
            if(!Ask("Отменить выдачу","Отменить выдачу по этой ведомости?\n\nПозиции вернутся на склад."))return;
            if(!CanStartScopedWrite||!CurrentTarget())return;
            var operation=Guid.NewGuid();
            await RunScopedShipmentPrepareAsync(()=>
            {
                var inverse=own.Command.CreateUnfixFromAcknowledgement(ack,cursor,operation,_scopedShipmentSession);
                return Task.FromResult(SqlWriteExecutor.Prepare(inverse.Intent,inverse));
            },current.Id,"Выдача отменена: позиции возвращены на склад.",CurrentTarget);
        }
    }

    // Accept and retain history only after that exact native acknowledgement
    // was also published on the requested target and same Snapshot cursor.
    private bool VerifyScopedFixReadback(ScopedShipmentPending pending,ShipmentSnapshot snapshot)
    {
        var fix=pending.Command.Adapter as SqlServerShipments.OwnedShipmentFix;
        var inverse=pending.Command.Adapter as SqlServerShipments.OwnedShipmentUnfix;
        if(fix is null&&inverse is null)return false;
        var ack=snapshot.FixState?.Ack;
        var matched=snapshot.ShipmentId==pending.TargetShipmentId&&snapshot.FixState?.ShipmentId==pending.TargetShipmentId&&
            ack is {MatchesCurrent:true}&&ReferenceEquals(ack.Cursor,snapshot.Object.Cursor)&&
            SqlWriteReceipt.IsConfirmed(_scopedShipmentSession,pending.Command.Intent,ack.Result)&&
            snapshot.Object.Shipments.SingleOrDefault(row=>row.Id==pending.TargetShipmentId) is {} after&&after.Fixed==(fix is not null);
        // A confirmed Unfix has consumed its own Fix even when a peer changed
        // the subsequent projection. Never offer the same inverse twice.
        if(inverse is not null)_ownScopedFixes.Remove(pending.TargetShipmentId);
        else if(matched&&fix is not null)_ownScopedFixes[pending.TargetShipmentId]=new(fix,ack!.Result);
        return matched;
    }
}
