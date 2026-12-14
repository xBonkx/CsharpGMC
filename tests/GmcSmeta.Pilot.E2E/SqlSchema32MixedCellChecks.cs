using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>One outer receipt and transaction for mixed existing fields on the
/// exact owned synthetic schema32. Never split the requested atomic paste.</summary>
internal static class SqlSchema32MixedCellChecks
{
    internal sealed record Result(string[] Outcomes, SqlMixedCellWriteCommand Confirmed, SqlMixedCellWriteCommand Delayed);

    internal static Result Run(string cs,string nonce,Guid session,Guid peer,int contract,long row,long procurementRow)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var outcomes=new List<string>();
        var id=row+550;
        void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS "+name); }
        T Await<T>(Task<T> t)=>t.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlNoteWriteBaseline Note(long target)=>SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,target)])[0];
        SqlPurchasePriceOriginal Number(long target,SqlPositionNumericField field)=>
            SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,target)],field)[0];
        SqlProcurementFieldOriginal Procurement(SqlProcurementField field)=>
            SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,procurementRow)],field)[0];
        SqlWriteExecutionResult Execute(SqlMixedCellWriteCommand cmd)=>SqlWriteExecutor.Execute(cs,cmd.Intent,cmd);
        SqlWriteExecutionResult Applied(SqlWriteIntent intent,ISqlWriteAdapter adapter)
        {
            var result=SqlWriteExecutor.Execute(cs,intent,adapter);
            Check(SqlWriteReceipt.IsConfirmed(intent.ClientSessionId,intent,result),
                "Mixed operation failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        void PeerNumber(SqlPositionNumericField field,string input)
        {
            var cmd=SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce,Number(id,field),Guid.NewGuid(),peer,input);
            Applied(cmd.Intent,cmd);
        }
        void PeerNote(string input)
        {
            var cmd=SqlSchema32NoteCommand.Create(nonce,Note(id),Guid.NewGuid(),peer,input);
            Applied(cmd.Intent,cmd);
        }
        void Enable(string kind,bool enabled)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind=@kind AND protocol_version=2",conn,tx);
            cmd.Parameters.Add("@enabled",SqlDbType.Bit).Value=enabled;
            cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=kind;
            Check(cmd.ExecuteNonQuery()==1,"Exact fixture kind missing.");
            tx.Commit();
        }
        long Journal(Guid operation)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@op",conn,tx);
            cmd.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=operation;
            return (long)cmd.ExecuteScalar()!;
        },default));
        long Audit()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' AND entity_id=@id",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            return (long)cmd.ExecuteScalar()!;
        },default));

        // One common Snapshot for displayed inputs, including the cursor.
        var basis=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlWriteNotificationFeed.CaptureCursor(conn,tx,ct,requireCompleteGuardCoverage:true);
            var positions=SqlPositionFeedProjection.Read(conn,tx,contract,[(id,SqlPositionFeedFields.Note|SqlPositionFeedFields.PurchasePrice)],ct,schema32Fixture:true);
            var cost=SqlProcurementFieldOriginal.ReadCurrent(conn,tx,[((long)contract,procurementRow)],SqlProcurementField.FactCost,schema32Fixture:true)[0];
            return (Cursor:cursor,Note:positions.Notes.Single(),Price:positions.Numbers.Single(),Cost:cost);
        },default));
        SqlMixedCellWriteCommand Initial()=>SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
            [new(basis.Note,"mixed schema32")],[new(basis.Price,"12*3")],[new(basis.Cost,"789.5")]);
        var disabled=Initial();
        Check(Execute(disabled).State==SqlWriteExecutionState.Rejected && Journal(disabled.Intent.OperationId)==0,
            "Disabled outer kind accepted mixed paste.");
        Enable(SqlMixedCellWriteCommand.FixtureKind,true);
        // Full buy screen native details use the existing mixed executor.
        var buy=Await(SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,contract));
        var detailFields=new[]{SqlProcurementField.Replacement,SqlProcurementField.Responsible,SqlProcurementField.DirectToSite};
        var detailOriginals=detailFields.Select(field=>buy.Originals[(procurementRow,field)]).ToArray();
        var inputs=new[]{"fixture replacement","fixture responsible","1"};
        SqlMixedCellWriteCommand Details()=>SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
            procurements:detailOriginals.Select((o,i)=>new SqlMixedCellWriteCommand.ProcurementEdit(o,inputs[i])));
        var staleDetails=Details();
        var peerDetail=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,detailOriginals[1],Guid.NewGuid(),peer,"peer responsible",DateTime.Today);
        var peerDetailAck=Applied(peerDetail.Intent,peerDetail);
        Check(Execute(staleDetails).State==SqlWriteExecutionState.Rejected &&
            Procurement(SqlProcurementField.Replacement).Value.Equals(detailOriginals[0].Value) &&
            Procurement(SqlProcurementField.DirectToSite).Value.Equals(detailOriginals[2].Value),
            "Stale detail group partially wrote.");
        var peerInverse=peerDetail.CreateInverse(peer,peerDetailAck,Guid.NewGuid());
        Applied(peerInverse.Intent,peerInverse);
        var details=Details();
        var detailAck=Applied(details.Intent,details);
        Check(detailAck.Receipt?.Changes.Count==3 &&
            details.AdvanceOwnedLogical(session,detailAck).Procurements.All(o=>o.SameEvidence(Procurement(o.Field))),
            "Detail mixed receipt lost exact native values.");
        var detailInverse=details.CreateInverse(session,detailAck,Guid.NewGuid());
        Applied(detailInverse.Intent,detailInverse);
        Check(detailOriginals.All(o=>o.SameEvidence(Procurement(o.Field))),"Detail inverse did not restore exact original.");
        Pass("s1_schema32_procurement_details_atomic_conflict_receipt_and_inverse");
        var group=Initial();
        Enable(SqlPurchasePriceKeyCommand.FixtureKind,false);
        try
        {
            Check(Execute(group).State==SqlWriteExecutionState.Rejected && Journal(group.Intent.OperationId)==0 &&
                Note(id).OriginalNote.Equals(basis.Note.OriginalNote),"Disabled constituent admitted mixed paste.");
        }
        finally { Enable(SqlPurchasePriceKeyCommand.FixtureKind,true); }
        group=Initial(); // new explicit operation, not retrying the rejected one
        var ack=Applied(group.Intent,group);
        Check(ack.Receipt?.Changes.Count==4 && Journal(group.Intent.OperationId)==1 && Execute(group).AlreadyRecorded &&
            Equals(Note(id).OriginalNote.Value,"mixed schema32") && Equals(Number(id,SqlPositionNumericField.PurchasePrice).Price.Value,36d) &&
            Equals(Procurement(SqlProcurementField.FactCost).Value.Value,789.5d),"Mixed group receipt or values mismatch.");
        var page=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,basis.Cursor,token:ct),default));
        Check(!page.RequiresResync && page.Notifications.Count==1 && page.Notifications[0].OperationId==group.Intent.OperationId,
            "Mixed write did not publish one outer notification.");
        Pass("s1_schema32_mixed_outer_and_constituent_admission_one_receipt_and_notification");

        PeerNumber(SqlPositionNumericField.Quantity,"8*9");
        var undo=group.CreateInverse(session,ack,Guid.NewGuid());
        var undone=Applied(undo.Intent,undo);
        var restored=Number(id,SqlPositionNumericField.PurchasePrice);
        Check(Note(id).OriginalNote.Equals(basis.Note.OriginalNote) && restored.Price.Equals(basis.Price.Price) &&
            restored.FormulaEvidence.Equals(basis.Price.FormulaEvidence) && Procurement(SqlProcurementField.FactCost).Value.Equals(basis.Cost.Value) &&
            Equals(Number(id,SqlPositionNumericField.Quantity).Price.Value,72d),"Mixed inverse lost own originals or peer formula.");
        var redo=undo.CreateInverse(session,undone,Guid.NewGuid());
        Applied(redo.Intent,redo);
        Pass("s1_schema32_mixed_own_undo_redo_preserves_peer_formula");

        SqlMixedCellWriteCommand Two(string note,string price)=>SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,
            Guid.NewGuid(),session,Guid.NewGuid(),[new(Note(id),note)],[new(Number(id,SqlPositionNumericField.PurchasePrice),price)]);
        var stale=Two("must roll back","44");
        PeerNumber(SqlPositionNumericField.PurchasePrice,"55");
        var audit=Audit();
        var rejected=Execute(stale);
        Check(rejected.State==SqlWriteExecutionState.Rejected && rejected.Conflict is { Isolated:false } &&
            Journal(stale.Intent.OperationId)==0 && Audit()==audit && Equals(Note(id).OriginalNote.Value,"mixed schema32"),
            "Mixed conflict leaked earlier note or audit.");
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,stale.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            Execute(stale).State==SqlWriteExecutionState.ConfirmedFenced,"Mixed rejected operation replayed.");
        Pass("s1_schema32_mixed_late_conflict_rolls_back_audit_and_fences");

        var unchanged=Two("mixed schema32","66");
        var unchangedAck=Applied(unchanged.Intent,unchanged);
        var inverse=unchanged.CreateInverse(session,unchangedAck,Guid.NewGuid());
        PeerNote("peer guard");
        Check(Execute(inverse).State==SqlWriteExecutionState.Rejected &&
            Equals(Number(id,SqlPositionNumericField.PurchasePrice).Price.Value,66d) &&
            Equals(Note(id).OriginalNote.Value,"peer guard"),"Mixed inverse lost unchanged constituent guard.");
        Pass("s1_schema32_mixed_unchanged_note_remains_inverse_guard");

        // Several distinct numeric field groups share a fixture kind but
        // still require that kind to be enabled; physical overlap is refused.
        var numeric=SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
            numbers:[new(Number(id,SqlPositionNumericField.Quantity),"4"),new(Number(id+1,SqlPositionNumericField.SalePrice),"17")]);
        Check(numeric.RequiredKinds.Count==1,"Numeric groups should use one admitted fixture kind.");
        Applied(numeric.Intent,numeric);
        try
        {
            _=SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
                numbers:[new(Number(id,SqlPositionNumericField.Quantity),"5"),new(Number(id,SqlPositionNumericField.SalePrice),"18")]);
            throw new Exception("Mixed physical formula overlap admitted.");
        }
        catch(ArgumentException) { }
        Pass("s1_schema32_mixed_single_constituent_kind_and_physical_overlap");
        return new(outcomes.ToArray(),redo,Two("delayed note","77"));
    }
}
