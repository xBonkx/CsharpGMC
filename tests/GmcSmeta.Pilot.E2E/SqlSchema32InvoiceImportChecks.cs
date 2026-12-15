using System.Data;
using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32InvoiceImportChecks
{
    internal static void Verify(string cs,string nonce,int contract,long first,long second,Guid session,Guid peer)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        if(first<=0 || second<=0 || first==second) throw new ArgumentOutOfRangeException(nameof(second));
        var ids=new[]{first,second};
        const string kind=SqlServerProcurement.OwnedSheetInvoiceWrite.FixtureKind;
        var faultTarget=second.ToString(CultureInfo.InvariantCulture);
        var trigger="gmc_fixture_invoice_rollback_"+Guid.NewGuid().ToString("N");
        T Await<T>(Task<T> t)=>t.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        void Enable(bool value)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@ok WHERE kind=@kind AND protocol_version=2",conn,tx);
            cmd.Parameters.Add("@ok",SqlDbType.Bit).Value=value;
            cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=kind;
            Check(cmd.ExecuteNonQuery()==1,"Exact owned invoice fixture kind missing.");
            tx.Commit();
        }
        SqlProcurementFieldOriginal Original(long id,SqlProcurementField field)=>
            SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,id)],field)[0];
        (string Business,long Audits) Snapshot()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT (SELECT position_id,invoice_ref,note,responsible,due_date,paid_date,supplier_id,cost_price,updated_by,updated_at FROM dbo.procurement
                    WHERE position_id IN(@a,@b) ORDER BY position_id FOR JSON PATH,INCLUDE_NULL_VALUES),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log
                    WHERE entity=N'procurement' AND entity_id IN(@a,@b));
                """,conn,tx);
            cmd.Parameters.Add("@a",SqlDbType.BigInt).Value=first;
            cmd.Parameters.Add("@b",SqlDbType.BigInt).Value=second;
            using var read=SqlReadCancellation.ExecuteReader(cmd,ct);
            if(!read.Read()) throw new InvalidDataException("Owned invoice evidence unavailable.");
            return (read.GetString(0),read.GetInt64(1));
        },default));
        long Journal(Guid operation)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@op",conn,tx);
            cmd.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=operation;
            return Convert.ToInt64(SqlReadCancellation.Scalar(cmd,ct),CultureInfo.InvariantCulture);
        },default));
        var seed=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlWriteNotificationFeed.CaptureCursor(conn,tx,ct,requireCompleteGuardCoverage:true);
            using var cmd=new SqlCommand("""
                SELECT p.id,s.name,p.name,p.unit,p.qty,pr.invoice_ref,pr.due_date,pr.paid_date FROM dbo.positions p
                JOIN dbo.systems s ON s.id=p.system_id JOIN dbo.procurement pr ON pr.position_id=p.id
                WHERE s.contract_id=@contract AND p.id IN(@a,@b) ORDER BY p.id;
                """,conn,tx);
            cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;
            cmd.Parameters.Add("@a",SqlDbType.BigInt).Value=first;
            cmd.Parameters.Add("@b",SqlDbType.BigInt).Value=second;
            using var read=SqlReadCancellation.ExecuteReader(cmd,ct);
            var rows=new List<SqlServerProcurement.SheetRow>();
            while(read.Read())
            {
                var id=SqlInteger.ReadInt64(read,0);
                if(read.IsDBNull(5) || read.GetString(5)!="" || !read.IsDBNull(6) || !read.IsDBNull(7))
                    throw new InvalidDataException("Expected existing blank invoice and nullable unassigned fixture dates.");
                rows.Add(new(id,read.GetString(1),read.GetString(2),read.GetString(3),
                    decimal.Round(Convert.ToDecimal(read.GetValue(4),CultureInfo.InvariantCulture),6),
                    "","","","R46-"+id.ToString(CultureInfo.InvariantCulture),null,null,"",""));
            }
            return (Cursor:cursor,Rows:rows);
        },default));
        Check(seed.Rows.Count==2,"Need exactly two existing procurement rows.");
        // A missing explicit ID must remain a row-level blocking diagnostic;
        // it must not enter the native proof query or authorize the valid row.
        var malformed=new[]{seed.Rows[0],seed.Rows[1] with { PositionId=long.MaxValue }};
        var beforePreview=Snapshot();
        var blockedPreview=Await(SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,contract,malformed,seed.Cursor,default));
        Check(blockedPreview.Decisions.Count==2 &&
            blockedPreview.Decisions[0].State=="READY" &&
            blockedPreview.Decisions[1] is { State:"BLOCKED",PositionId:long.MaxValue } &&
            blockedPreview.Targets.Count==1 && blockedPreview.Targets[0].Id==seed.Rows[0].PositionId &&
            blockedPreview.NativeTargetProof=="" && Snapshot()==beforePreview,
            "Missing explicit ID must produce a blocked preview without a writable proof.");
        try
        {
            _=SqlServerProcurement.RequireOwnedInvoiceInputs(blockedPreview);
            throw new InvalidOperationException("Blocked preview admitted a partial import.");
        }
        catch(SqlWriteDependencyException) { }
        var duplicateRows=new[]{seed.Rows[0],seed.Rows[0]};
        var duplicatePreview=Await(SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,contract,duplicateRows,seed.Cursor,default));
        Check(duplicatePreview.Decisions.Count==2 && duplicatePreview.Decisions.All(d=>d.State=="BLOCKED") &&
            duplicatePreview.Targets.Count==1 && duplicatePreview.NativeTargetProof=="" && Snapshot()==beforePreview,
            "Deduplicated preview read keys must not deduplicate input decisions or authorize a write.");
        var preview=Await(SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,contract,seed.Rows,seed.Cursor,default));
        SqlServerProcurement.OwnedSheetInvoiceWrite Prepare()=>Await(SqlServerProcurement.PrepareOwnedSheetInvoicesAsync(
            cs,nonce,preview,Guid.NewGuid(),session,Guid.NewGuid()));
        SqlWriteExecutionResult Run(SqlServerProcurement.OwnedSheetInvoiceWrite op)=>
            SqlWriteExecutor.Execute(cs,op.Intent,op);
        SqlWriteExecutionResult Confirm(SqlServerProcurement.OwnedSheetInvoiceWrite op)
        {
            var result=Run(op);
            Check(SqlWriteReceipt.IsConfirmed(session,op.Intent,result)&&result.Receipt?.Changes.Count==2,
                "Owned invoice group has no exact two-row receipt.");
            return result;
        }
        void Rejected(SqlServerProcurement.OwnedSheetInvoiceWrite op,string? error=null)
        {
            var before=Snapshot();
            var result=Run(op);
            Check(result.State==SqlWriteExecutionState.Rejected && result.Receipt is null &&
                (error is null || result.ErrorType==error) && Journal(op.Intent.OperationId)==0 && Snapshot()==before,
                "Owned invoice fault leaked fields, audit or receipt.");
        }
        void LinkedInverseRejected(SqlServerProcurement.OwnedSheetInvoiceWrite op)
        {
            var before=Snapshot();
            var prepared=SqlWriteExecutor.Prepare(op.Intent,op);
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            {
                using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
                var journal=SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                Check(journal.State==SqlWriteJournalState.NotRecorded,"Linked inverse needs a fresh admitted operation.");
                op.Validate(conn,fault,op.Intent);
                try
                {
                    using var movement=new SqlCommand("""
                        INSERT dbo.movements(position_id,kind,qty,doc)
                        VALUES(@id,N'in',1,N'R46 linked inverse fault');
                        """,conn,fault);
                    movement.Parameters.Add("@id",SqlDbType.BigInt).Value=second;
                    movement.ExecuteNonQuery();
                    var rejected=false;
                    try { _=op.Apply(conn,fault,op.Intent); }
                    catch(SqlWriteDependencyException ex) when(ex.Message=="Изменился исходный состав импорта.")
                    { rejected=true; }
                    Check(rejected,"Invoice inverse applied after one target became linked.");
                    using var proof=new SqlCommand("""
                        SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id IN(@a,@b)
                            AND invoice_ref<>N'';
                        """,conn,fault);
                    proof.Parameters.Add("@a",SqlDbType.BigInt).Value=first;
                    proof.Parameters.Add("@b",SqlDbType.BigInt).Value=second;
                    Check(Equals(proof.ExecuteScalar(),2L),"Linked rejection must precede invoice DML.");
                }
                finally { fault.Rollback(); }
            }
            Check(Journal(op.Intent.OperationId)==0 && Snapshot()==before,
                "Linked inverse fault retained business data, audit or receipt.");
        }
        void FaultRejected(SqlServerProcurement.OwnedSheetInvoiceWrite op)
        {
            var before=Snapshot();
            var prepared=SqlWriteExecutor.Prepare(op.Intent,op);
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            {
                using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
                var journal=SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                Check(journal.State==SqlWriteJournalState.NotRecorded,"Invoice fault needs a fresh admitted operation.");
                op.Validate(conn,fault,op.Intent);
                // Install only after real protocol admission and validation.
                // Roll back the extra trigger, DML and audit in this transaction;
                // do not run the real executor against a changed guard manifest.
                using var inject=new SqlCommand($"""
                    CREATE TRIGGER dbo.[{trigger}] ON dbo.procurement AFTER UPDATE AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF TRIGGER_NESTLEVEL()>1 OR NOT UPDATE(invoice_ref) RETURN;
                        IF EXISTS(SELECT 1 FROM inserted WHERE position_id={faultTarget})
                            UPDATE dbo.procurement SET responsible=N'fixture injected collateral',
                                due_date=CONVERT(date,'20300102',112)
                            WHERE position_id={faultTarget};
                    END
                    """,conn,fault);
                inject.ExecuteNonQuery();
                try
                {
                    var rejected=false;
                    try { _=op.Apply(conn,fault,op.Intent); }
                    catch(InvalidDataException ex) when(ex.Message==
                        "Сохранённые реквизиты или соседние поля отличаются от операции импорта.")
                    { rejected=true; }
                    Check(rejected,"Invoice post-DML native proof accepted collateral.");
                    // No exception from trigger or earlier admission can pass:
                    // both intended invoices and the non-NULL fault must exist
                    // inside the transaction before its explicit rollback.
                    using var proof=new SqlCommand("""
                        SELECT id,position_id,invoice_ref,responsible,due_date
                        FROM dbo.procurement WHERE position_id IN(@a,@b) ORDER BY position_id
                        """,conn,fault);
                    proof.Parameters.Add("@a",SqlDbType.BigInt).Value=first;
                    proof.Parameters.Add("@b",SqlDbType.BigInt).Value=second;
                    var expected=op.Intent.Changes.ToDictionary(c=>c.Target.Id,c=>c.Desired);
                    using var read=proof.ExecuteReader();
                    var actual=0;
                    while(read.Read())
                    {
                        var id=SqlInteger.ReadInt64(read,0);
                        Check(expected.TryGetValue(id,out var desired) &&
                            desired.Equals(SqlWriteValue.From(read.GetString(2))),
                            "Missing actual invoice DML before the rollback.");
                        if(SqlInteger.ReadInt64(read,1)==second)
                            Check(read.GetString(3)=="fixture injected collateral" &&
                                !read.IsDBNull(4) && read.GetDateTime(4)==new DateTime(2030,1,2),
                                "Fault trigger did not affect exact non-target text and nullable date.");
                        actual++;
                    }
                    Check(actual==2,"Both invoice changes must be visible before rollback.");
                }
                finally { fault.Rollback(); }
            }
            // Re-enter normal exact owned admission; a retained trigger would
            // fail here as well as preventing all future positive controls.
            Check(Journal(op.Intent.OperationId)==0 && Snapshot()==before,
                "Rollback-only invoice fault retained business data, audit or receipt.");
        }
        Enable(false);
        try { _=Prepare(); throw new InvalidOperationException("Disabled owned invoice prepare succeeded."); }
        catch(SqlWriteDependencyException) { }
        Enable(true);
        try
        {
            var disabled=Prepare();
            Enable(false);
            Rejected(disabled);
            Enable(true);
            FaultRejected(Prepare());
            var forward=Prepare();
            var saved=Confirm(forward);
            Check(seed.Rows.All(r=>Equals(Original(r.PositionId!.Value,SqlProcurementField.InvoiceRef).Value.Value,r.InvoiceRef)),
                "Valid multi-row import did not set both exact invoice refs.");
            var note=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,Original(first,SqlProcurementField.Note),
                Guid.NewGuid(),peer,"fixture peer invoice note",DateTime.Today);
            var noteSaved=SqlWriteExecutor.Execute(cs,note.Intent,note);
            Check(SqlWriteReceipt.IsConfirmed(peer,note.Intent,noteSaved),"Peer note not saved.");
            try
            {
                var disabledInverse=forward.CreateInverse(session,saved,Guid.NewGuid());
                Check(disabledInverse.Kind==kind,"Invoice inverse escaped its adapter kind.");
                Enable(false);
                Rejected(disabledInverse);
                Enable(true);
                FaultRejected(forward.CreateInverse(session,saved,Guid.NewGuid()));
                LinkedInverseRejected(forward.CreateInverse(session,saved,Guid.NewGuid()));
                // Freeze the inverse before an independent client edits one
                // of the exact invoice targets. No member may be reverted.
                var staleUndo=forward.CreateInverse(session,saved,Guid.NewGuid());
                var peerInvoice=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,
                    Original(second,SqlProcurementField.InvoiceRef),Guid.NewGuid(),peer,
                    "R57 peer invoice",DateTime.Today);
                var peerInvoiceSaved=SqlWriteExecutor.Execute(cs,peerInvoice.Intent,peerInvoice);
                Check(SqlWriteReceipt.IsConfirmed(peer,peerInvoice.Intent,peerInvoiceSaved),
                    "Peer invoice fixture edit failed.");
                Rejected(staleUndo,nameof(SqlWriteConflictException));
                Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,staleUndo.Intent).State==
                    SqlWriteExecutionState.ConfirmedFenced,"Stale invoice inverse did not fence.");
                var peerRestore=peerInvoice.CreateInverse(peer,peerInvoiceSaved,Guid.NewGuid());
                Check(SqlWriteReceipt.IsConfirmed(peer,peerRestore.Intent,
                    SqlWriteExecutor.Execute(cs,peerRestore.Intent,peerRestore)),
                    "Peer invoice fixture restore failed.");
                Check(Run(staleUndo).State==SqlWriteExecutionState.ConfirmedFenced,
                    "Fenced invoice inverse replayed after restoration.");
                var undo=forward.CreateInverse(session,saved,Guid.NewGuid());
                var undone=Confirm(undo);
                Check(ids.All(id=>Equals(Original(id,SqlProcurementField.InvoiceRef).Value.Value,"")) &&
                    Equals(Original(first,SqlProcurementField.Note).Value.Value,"fixture peer invoice note"),
                    "Own inverse did not preserve the later peer note.");
                var redo=undo.CreateInverse(session,undone,Guid.NewGuid());
                Check(redo.Kind==kind,"Invoice redo escaped its adapter kind.");
                Enable(false);
                Rejected(redo);
            }
            finally
            {
                var restore=note.CreateInverse(peer,noteSaved,Guid.NewGuid());
                var result=SqlWriteExecutor.Execute(cs,restore.Intent,restore);
                Check(SqlWriteReceipt.IsConfirmed(peer,restore.Intent,result),"Peer note fixture cleanup failed.");
            }
        }
        finally { Enable(false); }
    }
}
