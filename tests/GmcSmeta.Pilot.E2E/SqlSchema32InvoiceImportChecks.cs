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
                SELECT (SELECT position_id,invoice_ref,note,CONVERT(varbinary(max),replacement) AS replacement_native,responsible,due_date,paid_date,supplier_id,cost_price,updated_by,updated_at FROM dbo.procurement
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
        if (LinkedNotePilotEnabled)
            VerifyLinkedNoteBeforeSlot(cs, nonce, contract, first);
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
        var mixedRows=new[]{seed.Rows[0] with { PositionId=null },seed.Rows[1]};
        var mixedPreview=Await(SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,contract,mixedRows,seed.Cursor,default));
        Check(mixedPreview.Decisions.SequenceEqual(preview.Decisions) &&
            mixedPreview.Targets.SequenceEqual(preview.Targets) &&
            mixedPreview.NativeTargetProof==preview.NativeTargetProof &&
            SqlServerProcurement.RequireOwnedInvoiceInputs(mixedPreview).Keys.ToHashSet().SetEquals(ids),
            "Unique legacy composite match must resolve to the same exact invoice targets.");
        SqlServerProcurement.OwnedSheetInvoiceWrite Prepare(SqlServerProcurement.OwnedSheetPlan? reviewed=null)=>
            Await(SqlServerProcurement.PrepareOwnedSheetInvoicesAsync(
                cs,nonce,reviewed??preview,Guid.NewGuid(),session,Guid.NewGuid()));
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
        void FaultRejected(SqlServerProcurement.OwnedSheetInvoiceWrite op,bool journalFault=false,string? unchangedInvoice=null)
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
                using var inject=new SqlCommand(journalFault ? $"""
                    CREATE TRIGGER dbo.[{trigger}] ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM inserted WHERE operation_id=CONVERT(uniqueidentifier,'{op.Intent.OperationId:D}'))
                            UPDATE dbo.procurement SET responsible=N'fixture injected collateral',
                                due_date=CONVERT(date,'20300102',112)
                            WHERE position_id={faultTarget};
                    END
                    """ : $"""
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
                    try
                    {
                        _=journalFault ? op.ApplyAndRecord(conn,fault,op.Intent) : op.Apply(conn,fault,op.Intent);
                    }
                    catch(InvalidDataException ex) when(ex.Message==
                        "Сохранённые реквизиты или соседние поля отличаются от операции импорта.")
                    { rejected=true; }
                    Check(rejected,"Invoice terminal native proof accepted collateral.");
                    if(journalFault)
                    {
                        using var recorded=new SqlCommand(
                            "SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@op",conn,fault);
                        recorded.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=op.Intent.OperationId;
                        Check(Equals(recorded.ExecuteScalar(),1L),"Fault did not reach the outer journal INSERT.");
                    }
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
                        var position=SqlInteger.ReadInt64(read,1);
                        Check(expected.TryGetValue(id,out var desired)
                            ? desired.Equals(SqlWriteValue.From(read.GetString(2)))
                            : journalFault && unchangedInvoice is not null && position==second &&
                                read.GetString(2)==unchangedInvoice,
                            "Missing actual invoice DML or unchanged invoice before the rollback.");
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
            FaultRejected(Prepare(),journalFault:true);
            // The same ordinary executor and own inverse must also accept
            // a mixed explicit/composite workbook without rewriting its IDs.
            var forward=Prepare(mixedPreview);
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
                FaultRejected(forward.CreateInverse(session,saved,Guid.NewGuid()),journalFault:true);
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
                // A full Excel row can also carry a matching manual note on
                // a READY target. It must not be rewritten or owned by Undo.
                var fullRows=new[]{seed.Rows[0] with { PositionId=null,Note="fixture peer invoice note" },seed.Rows[1]};
                var fullPreview=Await(SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,contract,fullRows,seed.Cursor,default));
                Check(fullPreview.Decisions.All(d=>d.State=="READY"),"Expected READY full Excel rows.");
                var full=Prepare(fullPreview);
                var fullSaved=Confirm(full);
                Check(fullSaved.Receipt?.Changes.Count==2 &&
                    ids.All(id=>Equals(Original(id,SqlProcurementField.InvoiceRef).Value.Value,
                        seed.Rows.Single(r=>r.PositionId==id).InvoiceRef)) &&
                    Equals(Original(first,SqlProcurementField.Note).Value.Value,"fixture peer invoice note"),
                    "Full Excel import wrote a matching manual note or lost an invoice.");
                var fullUndo=full.CreateInverse(session,fullSaved,Guid.NewGuid());
                var fullUndone=Confirm(fullUndo);
                Check(fullUndone.Receipt?.Changes.Count==2 &&
                    ids.All(id=>Equals(Original(id,SqlProcurementField.InvoiceRef).Value.Value,"")) &&
                    Equals(Original(first,SqlProcurementField.Note).Value.Value,"fixture peer invoice note"),
                    "Full Excel own inverse did not preserve the matching note.");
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
            Enable(true);
            // Existing invoice on the second row is a reviewed no-op, not an
            // operation target. Reuse the same actual executor and own inverse.
            const string retainedInvoice="R46 retained invoice";
            var keep=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,
                Original(second,SqlProcurementField.InvoiceRef),Guid.NewGuid(),peer,retainedInvoice,DateTime.Today);
            var kept=SqlWriteExecutor.Execute(cs,keep.Intent,keep);
            Check(SqlWriteReceipt.IsConfirmed(peer,keep.Intent,kept),"Retained invoice seed failed.");
            try
            {
                var retainedRows=new[]{seed.Rows[0],seed.Rows[1] with { InvoiceRef=retainedInvoice }};
                SqlServerProcurement.OwnedSheetPlan ReviewRetained()=>Await(
                    SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,contract,retainedRows,seed.Cursor,default));
                var reviewed=ReviewRetained();
                Check(reviewed.Decisions[0].State=="READY" && reviewed.Decisions[1].State=="UNCHANGED",
                    "Expected the original READY/UNCHANGED sheet decisions.");
                var mixed=Prepare(reviewed);
                Check(mixed.Intent.Changes.Count==1 && mixed.PositionIds.SequenceEqual(new[]{first}),
                    "Unchanged workbook row entered the mutation or receipt.");
                // The journal trigger mutates the non-written reviewed row.
                // Its complete native hash must still reject the whole operation.
                FaultRejected(mixed,journalFault:true,unchangedInvoice:retainedInvoice);
                var peerNote=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,
                    Original(second,SqlProcurementField.Note),Guid.NewGuid(),peer,"R46 retained peer note",DateTime.Today);
                var peerNoteSaved=SqlWriteExecutor.Execute(cs,peerNote.Intent,peerNote);
                Check(SqlWriteReceipt.IsConfirmed(peer,peerNote.Intent,peerNoteSaved),"Retained peer note failed.");
                try
                {
                    Rejected(mixed);
                    // The updated note is reviewed as an already-matching
                    // ancillary field on the untouched row, not a new write.
                    retainedRows[1]=retainedRows[1] with { Note="R46 retained peer note" };
                    var current=Prepare(ReviewRetained());
                    Check(current.Intent.Changes.Count==1 && current.PositionIds.SequenceEqual(new[]{first}),
                        "Matching ancillary field on an unchanged row entered the write.");
                    var before=Snapshot();
                    var result=Run(current);
                    Check(SqlWriteReceipt.IsConfirmed(session,current.Intent,result) &&
                        result.Receipt?.Changes.Count==1 &&
                        Equals(Original(first,SqlProcurementField.InvoiceRef).Value.Value,seed.Rows[0].InvoiceRef),
                        "Mixed READY/UNCHANGED import failed.");
                    string RetainedRow(string json)
                    {
                        using var data=System.Text.Json.JsonDocument.Parse(json);
                        return data.RootElement.EnumerateArray().Single(row=>
                            row.GetProperty("position_id").GetInt64()==second).GetRawText();
                    }
                    var after=Snapshot();
                    Check(after.Audits==before.Audits+1 && RetainedRow(after.Business)==RetainedRow(before.Business),
                        "Unchanged invoice row or its audit metadata was written.");
                    var later=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,
                        Original(second,SqlProcurementField.InvoiceRef),Guid.NewGuid(),peer,"R46 later peer invoice",DateTime.Today);
                    var laterSaved=SqlWriteExecutor.Execute(cs,later.Intent,later);
                    Check(SqlWriteReceipt.IsConfirmed(peer,later.Intent,laterSaved),"Later peer invoice failed.");
                    try
                    {
                        var ownUndo=current.CreateInverse(session,result,Guid.NewGuid());
                        var ownUndone=Run(ownUndo);
                        Check(SqlWriteReceipt.IsConfirmed(session,ownUndo.Intent,ownUndone) &&
                            ownUndone.Receipt?.Changes.Count==1 &&
                            Equals(Original(first,SqlProcurementField.InvoiceRef).Value.Value,"") &&
                            Equals(Original(second,SqlProcurementField.InvoiceRef).Value.Value,"R46 later peer invoice"),
                            "Own invoice inverse touched or depended on the unchanged row.");
                    }
                    finally
                    {
                        var restore=later.CreateInverse(peer,laterSaved,Guid.NewGuid());
                        Check(SqlWriteReceipt.IsConfirmed(peer,restore.Intent,
                            SqlWriteExecutor.Execute(cs,restore.Intent,restore)),"Later peer invoice cleanup failed.");
                    }
                }
                finally
                {
                    var restore=peerNote.CreateInverse(peer,peerNoteSaved,Guid.NewGuid());
                    Check(SqlWriteReceipt.IsConfirmed(peer,restore.Intent,
                        SqlWriteExecutor.Execute(cs,restore.Intent,restore)),"Retained peer note cleanup failed.");
                }
            }
            finally
            {
                var restore=keep.CreateInverse(peer,kept,Guid.NewGuid());
                Check(SqlWriteReceipt.IsConfirmed(peer,restore.Intent,
                    SqlWriteExecutor.Execute(cs,restore.Intent,restore)),"Retained invoice cleanup failed.");
            }
            // The same adapter accepts a separate homogeneous DATE cohort.
            // If necessary, seed an exact native price: legacy Excel would
            // otherwise copy positions.purchase_price into an empty fact.
            var missingCosts=ids.Select(id=>Original(id,SqlProcurementField.FactCost))
                .Where(o=>o.Value.Value is null).ToArray();
            var seedCost=missingCosts.Length==0 ? null : SqlProcurementFieldCommand.CreateOwnedSchema32Group(
                nonce,missingCosts,Guid.NewGuid(),session,missingCosts.ToDictionary(o=>o.PositionId,_=>"12"),
                default,Guid.NewGuid());
            var costAck=seedCost is null ? null : SqlWriteExecutor.Execute(cs,seedCost.Intent,seedCost);
            Check(seedCost is null || SqlWriteReceipt.IsConfirmed(session,seedCost.Intent,costAck),
                "Missing exact fixture cost originals for due-date import.");
            try
            {
                var untouched=ids.SelectMany(id=>new[]{SqlProcurementField.PaidDate,SqlProcurementField.Stage,
                    SqlProcurementField.InvoiceRef,SqlProcurementField.FactCost}
                    .Select(field=>Original(id,field))).ToArray();
                var dates=seed.Rows.Select((row,i)=>row with { InvoiceRef="", DueDate=new DateTime(2026,12,21+i,17,30,0) }).ToArray();
                var datesPreview=Await(SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,contract,dates,seed.Cursor,default));
                var datesWrite=Prepare(datesPreview);
                Check(datesWrite.Field==SqlProcurementField.DueDate,"Expected exact due-date cohort, not invoice.");
                var datesSaved=Confirm(datesWrite);
                var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,datesWrite.Intent);
                Check(SqlWriteReceipt.IsConfirmed(session,datesWrite.Intent,recovered) &&
                    datesSaved.Receipt!.Changes.All(c=>c.Target.Field=="due_date" && c.Before.Value is null) &&
                    dates.All(r=>Equals(Original(r.PositionId!.Value,SqlProcurementField.DueDate).Value.Value,r.DueDate!.Value.Date)) &&
                    untouched.All(o=>o.SameEvidence(Original(o.PositionId,o.Field))),
                    "Date import or recovery changed anything besides the two raw SQL DATEs.");
                var inverse=datesWrite.CreateInverse(session,recovered,Guid.NewGuid());
                var datesUndone=Confirm(inverse);
                Check(datesUndone.Receipt!.Changes.All(c=>c.Target.Field=="due_date" && c.After.Value is null) &&
                    ids.All(id=>Original(id,SqlProcurementField.DueDate).Value.Value is null) &&
                    untouched.All(o=>o.SameEvidence(Original(o.PositionId,o.Field))),
                    "Own date inverse did not preserve collateral or restore exact SQL NULL.");

                const string manualNote="R46 retained manual note";
                const string desiredNote="R46 новое примечание\r\n(паспорт)";
                var beforeNote=Original(first,SqlProcurementField.Note).Value;
                var manual=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,Original(second,SqlProcurementField.Note),
                    Guid.NewGuid(),peer,manualNote,DateTime.Today);
                var manualAck=SqlWriteExecutor.Execute(cs,manual.Intent,manual);
                Check(SqlWriteReceipt.IsConfirmed(peer,manual.Intent,manualAck),"Note-only fixture manual note was not saved.");
                try
                {
                    var notes=new[]{seed.Rows[0] with { InvoiceRef="", Note="  "+desiredNote+"  " },
                        seed.Rows[1] with { InvoiceRef="", Note=manualNote.ToUpperInvariant() }};
                    var noted=Await(SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,contract,notes,seed.Cursor,default));
                    var noteWrite=Prepare(noted);
                    Check(noteWrite.Field==SqlProcurementField.Note && noteWrite.PositionIds.SequenceEqual(new[]{first}) &&
                        noted.Decisions[0].State=="READY" && noted.Decisions[1].State=="UNCHANGED",
                        "Note-only import did not freeze the old READY/UNCHANGED match.");
                    var peerEdit=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,Original(second,SqlProcurementField.Note),
                        Guid.NewGuid(),peer,manualNote+" edited",DateTime.Today);
                    var peerEdited=SqlWriteExecutor.Execute(cs,peerEdit.Intent,peerEdit);
                    Check(SqlWriteReceipt.IsConfirmed(peer,peerEdit.Intent,peerEdited),"Note fixture peer edit was not saved.");
                    try { Rejected(noteWrite); }
                    finally
                    {
                        var undoPeer=peerEdit.CreateInverse(peer,peerEdited,Guid.NewGuid());
                        Check(SqlWriteReceipt.IsConfirmed(peer,undoPeer.Intent,
                            SqlWriteExecutor.Execute(cs,undoPeer.Intent,undoPeer)),"Note fixture peer edit cleanup failed.");
                    }
                    var refreshed=Await(SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,contract,notes,seed.Cursor,default));
                    var committedNote=Prepare(refreshed);
                    SqlWriteExecutionResult RunSingleNote(SqlServerProcurement.OwnedSheetInvoiceWrite op)
                    {
                        var result=Run(op);
                        Check(SqlWriteReceipt.IsConfirmed(session,op.Intent,result) && result.Receipt?.Changes.Count==1 &&
                            result.Receipt.Changes[0].Target.Field=="note","Expected one actual note receipt.");
                        return result;
                    }
                    var noteWritten=RunSingleNote(committedNote);
                    var noteRecovery=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,committedNote.Intent);
                    var beforeReplay=Snapshot();
                    Check(RunSingleNote(committedNote).AlreadyRecorded && Snapshot()==beforeReplay,
                        "Exact note receipt replay wrote business data or a duplicate audit.");
                    Check(SqlWriteReceipt.IsConfirmed(session,committedNote.Intent,noteRecovery) &&
                        noteWritten.Receipt!.Changes[0].Before.Equals(beforeNote) &&
                        Equals(Original(first,SqlProcurementField.Note).Value.Value,desiredNote) &&
                        Equals(Original(second,SqlProcurementField.Note).Value.Value,manualNote) &&
                        untouched.All(o=>o.SameEvidence(Original(o.PositionId,o.Field))),"Note apply or ACK changed collateral.");
                    var inverseNote=committedNote.CreateInverse(session,noteRecovery,Guid.NewGuid());
                    var undoneNote=RunSingleNote(inverseNote);
                    Check(Original(first,SqlProcurementField.Note).Value.Equals(beforeNote) &&
                        Equals(Original(second,SqlProcurementField.Note).Value.Value,manualNote),"Note Undo modified the retained row.");
                    var redoNote=inverseNote.CreateInverse(session,undoneNote,Guid.NewGuid());
                    var redoneNote=RunSingleNote(redoNote);
                    Check(Equals(Original(first,SqlProcurementField.Note).Value.Value,desiredNote),"Exact note Redo was lost.");
                    _=RunSingleNote(redoNote.CreateInverse(session,redoneNote,Guid.NewGuid()));
                }
                finally
                {
                    var restoreManual=manual.CreateInverse(peer,manualAck,Guid.NewGuid());
                    Check(SqlWriteReceipt.IsConfirmed(peer,restoreManual.Intent,
                        SqlWriteExecutor.Execute(cs,restoreManual.Intent,restoreManual)),"Note fixture manual cleanup failed.");
                }
                // A separate existing-row Replacement workbook uses the same
                // exact executor and leaves the reviewed manual row outside DML.
                const SqlProcurementField replacement=SqlProcurementField.Replacement;
                const string retainedReplacement="Ручной аналог";
                const string desiredReplacement="Аналог после сверки";
                var originalReplacement=Original(first,replacement).Value;
                Check(originalReplacement.Value is string text && string.IsNullOrWhiteSpace(text),
                    "Expected the blank native Replacement on the initial fixture row.");
                var manualReplacement=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,Original(second,replacement),
                    Guid.NewGuid(),peer,retainedReplacement,default);
                var manualReplacementAck=SqlWriteExecutor.Execute(cs,manualReplacement.Intent,manualReplacement);
                Check(SqlWriteReceipt.IsConfirmed(peer,manualReplacement.Intent,manualReplacementAck),
                    "Fixture manual Replacement seed did not save.");
                try
                {
                    var protectedFields=untouched.Concat(ids.SelectMany(id=>new[]{SqlProcurementField.Note,SqlProcurementField.OrderRef,SqlProcurementField.DueDate}
                        .Select(field=>Original(id,field)))).ToArray();
                    var replacements=new[]{seed.Rows[0] with { InvoiceRef="", Replacement="  "+desiredReplacement+"  " },
                        seed.Rows[1] with { InvoiceRef="", Replacement=retainedReplacement.ToUpperInvariant() }};
                    SqlServerProcurement.OwnedSheetInvoiceWrite ReplacementWrite()=>Prepare(Await(
                        SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,contract,replacements,seed.Cursor,default)));
                    var stale=ReplacementWrite();
                    var changedPeer=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,Original(second,replacement),
                        Guid.NewGuid(),peer,retainedReplacement+" изменён",default);
                    var peerAck=SqlWriteExecutor.Execute(cs,changedPeer.Intent,changedPeer);
                    Check(SqlWriteReceipt.IsConfirmed(peer,changedPeer.Intent,peerAck),"Peer Replacement did not save.");
                    try { Rejected(stale); }
                    finally
                    {
                        var restore=changedPeer.CreateInverse(peer,peerAck,Guid.NewGuid());
                        Check(SqlWriteReceipt.IsConfirmed(peer,restore.Intent,SqlWriteExecutor.Execute(cs,restore.Intent,restore)),
                            "Peer Replacement cleanup failed.");
                    }
                    var replacementForward=ReplacementWrite();
                    var receipt=Run(replacementForward);
                    var recoveredReplacement=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,replacementForward.Intent);
                    var beforeReplay=Snapshot();
                    Check(replacementForward.Field==replacement && replacementForward.PositionIds.SequenceEqual(new[]{first}) &&
                        SqlWriteReceipt.IsConfirmed(session,replacementForward.Intent,receipt) && receipt.Receipt?.Changes.Count==1 &&
                        receipt.Receipt.Changes[0].Target.Field=="replacement" && receipt.Receipt.Changes[0].Before.Equals(originalReplacement) &&
                        SqlWriteReceipt.IsConfirmed(session,replacementForward.Intent,recoveredReplacement) &&
                        Equals(Original(first,replacement).Value.Value,desiredReplacement) &&
                        Equals(Original(second,replacement).Value.Value,retainedReplacement) &&
                        protectedFields.All(o=>o.SameEvidence(Original(o.PositionId,o.Field))) &&
                        Run(replacementForward).AlreadyRecorded && Snapshot()==beforeReplay,
                        "Replacement write/ACK/replay changed something besides the exact requested value.");
                    var inverseReplacement=replacementForward.CreateInverse(session,recoveredReplacement,Guid.NewGuid());
                    var undoReplacement=Run(inverseReplacement);
                    Check(SqlWriteReceipt.IsConfirmed(session,inverseReplacement.Intent,undoReplacement) &&
                        Original(first,replacement).Value.Equals(originalReplacement) &&
                        Equals(Original(second,replacement).Value.Value,retainedReplacement) &&
                        protectedFields.All(o=>o.SameEvidence(Original(o.PositionId,o.Field))),
                        "Own Replacement inverse did not preserve the manual and collateral fields.");
                }
                finally
                {
                    var restore=manualReplacement.CreateInverse(peer,manualReplacementAck,Guid.NewGuid());
                    Check(SqlWriteReceipt.IsConfirmed(peer,restore.Intent,SqlWriteExecutor.Execute(cs,restore.Intent,restore)),
                        "Manual Replacement fixture cleanup was not confirmed.");
                }
            }
            finally
            {
                if(seedCost is not null && costAck is not null)
                {
                    var undoSeed=seedCost.CreateInverse(session,costAck,Guid.NewGuid());
                    Check(SqlWriteReceipt.IsConfirmed(session,undoSeed.Intent,SqlWriteExecutor.Execute(cs,undoSeed.Intent,undoSeed)),
                        "Date fixture cost cleanup failed.");
                }
            }
        }
        finally { Enable(false); }
    }

    internal static bool LinkedNotePilotEnabled =>
        Environment.GetEnvironmentVariable("GMC_S01_LINKED_NOTE_PILOT") == "1";

    private const string LinkedNoteKind = SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind;

    private static T LinkedAwait<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();

    private static void LinkedCheck(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("R31.01: " + message);
    }

    // Only the explicit disposable fixture run may temporarily represent the
    // old 43-kind manifest or enable this new disabled-by-default registration.
    private static void SetLinkedNoteRegistration(string cs, string nonce, bool? enabled)
    {
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        SqlWriteScopeLocks.Acquire(conn, tx, new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]));
        using var cmd = new SqlCommand("""
            IF @enabled IS NULL
                DELETE dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=0;
            ELSE IF EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2)
                UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind=@kind AND protocol_version=2;
            ELSE IF @enabled=0
                INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,0);
            IF (SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WHERE kind=@kind
                    AND protocol_version=2 AND enabled=@enabled)<>CASE WHEN @enabled IS NULL THEN 0 ELSE 1 END
                OR (SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters)<>CASE WHEN @enabled IS NULL THEN 43 ELSE 44 END
                THROW 51007,'Unexpected R31 fixture registry state',1;
            """, conn, tx);
        cmd.Parameters.Add("@enabled", SqlDbType.Bit).Value = (object?)enabled ?? DBNull.Value;
        cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = LinkedNoteKind;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private static T LinkedRead<T>(string cs, string nonce, Func<SqlConnection, SqlTransaction, CancellationToken, T> action) =>
        LinkedAwait(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, action, default));

    private static void VerifyLinkedNoteBeforeSlot(string cs, string nonce, int contract, long existing)
    {
        var before = LinkedRead(cs, nonce, (conn, tx, ct) =>
        {
            using var cmd = new SqlCommand("""
                SELECT COL_LENGTH(N'dbo.gmc_write_operations',N'generated_identity'),
                    COUNT_BIG(*),COUNT_BIG(CASE WHEN kind=@kind AND protocol_version=2 AND enabled=0 THEN 1 END),
                    (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)
                FROM dbo.gmc_write_adapters;
                """, conn, tx);
            cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = LinkedNoteKind;
            long count;
            using (var read = SqlReadCancellation.ExecuteReader(cmd, ct))
            {
                LinkedCheck(read.Read() && read.IsDBNull(0) && read.GetInt64(1) == 44 && read.GetInt64(2) == 1,
                    "Pre-slot control requires the fresh exact manifest with the new kind disabled.");
                count = read.GetInt64(3);
                LinkedCheck(!read.Read() && !read.NextResult(), "Ambiguous pre-slot control.");
            }
            return (Cursor: SqlWriteNotificationFeed.CaptureCursor(conn, tx, ct, requireCompleteGuardCoverage: true), Count: count);
        });
        try
        {
            SetLinkedNoteRegistration(cs, nonce, null);
            var prior = LinkedAwait(SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs, nonce, contract, displayed: before.Cursor));
            LinkedCheck(prior.Originals.TryGetValue((existing, SqlProcurementField.Note), out var oldNote) &&
                prior.LinkedNoteOriginals.Count == 0 && prior.Snapshot.LinkedNoteNonce is null,
                "Exact old-43 manifest did not retain ordinary Note admission or exposed a new row.");

            SetLinkedNoteRegistration(cs, nonce, false);
            var disabled = LinkedAwait(SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs, nonce, contract, displayed: before.Cursor));
            SetLinkedNoteRegistration(cs, nonce, true);
            var slotMissing = LinkedAwait(SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs, nonce, contract, displayed: before.Cursor));
            LinkedCheck(disabled.Snapshot.LinkedNoteNonce is null && slotMissing.Snapshot.LinkedNoteNonce is null &&
                disabled.LinkedNoteOriginals.Count == 0 && slotMissing.LinkedNoteOriginals.Count == 0 &&
                slotMissing.Originals.TryGetValue((existing, SqlProcurementField.Note), out var currentNote) &&
                oldNote!.SameEvidence(currentNote) && slotMissing.Snapshot.Rows.Select(r => r.ProcurementId)
                    .SequenceEqual(prior.Snapshot.Rows.Select(r => r.ProcurementId)),
                "Enabled adapter without the optional protected slot changed existing admission or exposed creation.");
            var after = LinkedRead(cs, nonce, (conn, tx, ct) =>
            {
                using var cmd = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;", conn, tx);
                return Convert.ToInt64(SqlReadCancellation.Scalar(cmd, ct), CultureInfo.InvariantCulture);
            });
            LinkedCheck(after == before.Count, "Pre-slot checks unexpectedly wrote an operation receipt.");
        }
        finally { SetLinkedNoteRegistration(cs, nonce, false); }
        Console.WriteLine("PASS s1_schema32_r31_prior_manifest_and_no_slot_stay_read_only_for_creation");
    }

    internal static void VerifyLinkedNoteAfterSlot(string cs, string nonce, Guid owner, Guid peer)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        // R36 already seeded and exercised this plain standalone document.
        // Its sibling root has no child or procurement; leave the main grid,
        // unrelated fixture rows and the existing R56 identity slot alone.
        var contract = LinkedRead(cs, nonce, (conn, tx, ct) =>
        {
            using var cmd = new SqlCommand("""
                SELECT id FROM dbo.contracts WHERE name=N'S1 R36 blank root success'
                    AND COL_LENGTH(N'dbo.gmc_write_operations',N'generated_identity')=-1;
                """, conn, tx);
            using var read = SqlReadCancellation.ExecuteReader(cmd, ct);
            LinkedCheck(read.Read(), "Expected dedicated R36 document and existing R56 slot.");
            var id = checked((int)SqlInteger.ReadInt64(read, 0));
            LinkedCheck(id > 0 && !read.Read() && !read.NextResult(), "Ambiguous dedicated document.");
            return id;
        });
        SetLinkedNoteRegistration(cs, nonce, true);
        try
        {
            var basis = LinkedAwait(SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs, nonce, contract));
            var original = basis.LinkedNoteOriginals.Values.Single();
            var position = original.Row.PositionId;
            var otherRoot = basis.Snapshot.Rows.Single(row => row.PositionId != position && row.ParentPositionId is null);
            LinkedCheck(otherRoot.SystemId == original.Row.SystemId, "Fault requires a distinct root in the same fixture system.");
            SqlServerProcurement.OwnedLinkedNoteCreate Prepare(Guid session, string note) =>
                SqlServerProcurement.OwnedLinkedNoteCreate.Prepare(nonce, basis, original, Guid.NewGuid(), session, note)
                ?? throw new InvalidOperationException("Unexpected no-op.");
            var op = Prepare(owner, "R31 note  Ω");
            var stale = Prepare(peer, "R31 peer must not overwrite");
            var fault = Prepare(owner, "R31 rolled back");
            (long? Id, string? Note, string Name, long? Parent, long Audits, long Journal) Evidence(Guid operation) =>
                LinkedRead(cs, nonce, (conn, tx, ct) =>
                {
                    using var cmd = new SqlCommand("""
                        SELECT pr.id,pr.note,p.name,p.parent_id,
                            (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p),
                            (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation)
                        FROM dbo.positions p LEFT JOIN dbo.procurement pr ON p.id=pr.position_id WHERE p.id=@p;
                        """,conn,tx);
                    cmd.Parameters.Add("@p", SqlDbType.BigInt).Value = position;
                    cmd.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operation;
                    using var read = SqlReadCancellation.ExecuteReader(cmd, ct);
                    LinkedCheck(read.Read(), "Native evidence is missing.");
                    var result = (read.IsDBNull(0) ? (long?)null : SqlInteger.ReadInt64(read,0),
                        read.IsDBNull(1) ? null : read.GetString(1), read.GetString(2),
                        read.IsDBNull(3) ? (long?)null : SqlInteger.ReadInt64(read,3), read.GetInt64(4), read.GetInt64(5));
                    LinkedCheck(!read.Read() && !read.NextResult(), "Native evidence is ambiguous.");
                    return result;
                });
            SqlWriteExecutionResult Execute(SqlServerProcurement.OwnedLinkedNoteCreate command) =>
                SqlWriteExecutor.Execute(cs, command.Intent, command);

            var before = Evidence(op.Intent.OperationId);
            LinkedCheck(before.Id is null && before.Parent is null && before.Journal == 0 && before.Name == original.Row.Name &&
                SqlServerProcurement.OwnedLinkedNoteCreate.Prepare(nonce, basis, original, Guid.NewGuid(), owner, " \t ") is null,
                "First Note requires the exact missing row; blank input is a no-op.");

            SetLinkedNoteRegistration(cs, nonce, false);
            SetLinkedNoteRegistration(cs, nonce, null);
            LinkedCheck(Execute(op).State == SqlWriteExecutionState.Rejected && Evidence(op.Intent.OperationId) == before,
                "Old manifest executed a retained new-kind intent.");
            SetLinkedNoteRegistration(cs, nonce, false);
            LinkedCheck(Execute(op).State == SqlWriteExecutionState.Rejected && Evidence(op.Intent.OperationId) == before,
                "Disabled exact kind executed a retained intent.");
            SetLinkedNoteRegistration(cs, nonce, true);

            var prepared = SqlWriteExecutor.Prepare(fault.Intent, fault);
            using (var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
            using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
                var pending = SqlWritePreparation.Read(conn, tx, prepared.ExecutionScope, prepared.Intent,
                    admitMissing: true, schema32FixtureNonce: nonce);
                LinkedCheck(pending.State == SqlWriteJournalState.NotRecorded, "Fault operation was unexpectedly terminal.");
                // Move the original root into another owner's component
                // group after the audit. The injected trigger and DML roll back.
                var id = position.ToString(CultureInfo.InvariantCulture);
                var parent = otherRoot.PositionId.ToString(CultureInfo.InvariantCulture);
                using var inject = new SqlCommand($"""
                    CREATE TRIGGER dbo.gmc_fixture_r31_audit_move ON dbo.change_log AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM inserted WHERE entity=N'procurement' AND entity_id={id})
                            UPDATE dbo.positions SET parent_id={parent} WHERE id={id};
                    END
                    """, conn, tx);
                inject.ExecuteNonQuery();
                try
                {
                    var rejected = false;
                    try { _ = fault.Apply(conn, tx, fault.Intent); }
                    catch (InvalidDataException ex) when (ex.Message ==
                        "Созданная закупка не совпадает с исходной позицией или примечанием.") { rejected = true; }
                    using var proof = new SqlCommand("""
                        SELECT COUNT_BIG(*) FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                        WHERE pr.position_id=@position AND pr.note=N'R31 rolled back'
                          AND p.parent_id=@parent;
                        """, conn, tx);
                    proof.Parameters.Add("@position", SqlDbType.BigInt).Value = position;
                    proof.Parameters.Add("@parent", SqlDbType.BigInt).Value = otherRoot.PositionId;
                    LinkedCheck(rejected && Equals(proof.ExecuteScalar(), 1L), "Post-audit native proof missed a real parent move.");
                }
                finally { tx.Rollback(); }
            }
            LinkedCheck(Evidence(fault.Intent.OperationId) == before, "Fault left business, audit or journal data.");
            foreach (var corruptPayload in new[] { false, true })
            {
                var journalFault = Prepare(owner, "R31 journal rollback");
                using (var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
                using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
                    var command = SqlWriteExecutor.Prepare(journalFault.Intent, journalFault);
                    var prior = SqlWritePreparation.Read(conn, tx, command.ExecutionScope, command.Intent,
                        admitMissing: true, schema32FixtureNonce: nonce);
                    LinkedCheck(prior.State == SqlWriteJournalState.NotRecorded, "Journal fault requires exact admission.");
                    var operation = journalFault.Intent.OperationId.ToString("D");
                    var change = corruptPayload
                        ? $"UPDATE dbo.gmc_write_operations SET generated_identity=CONVERT(varbinary(max),0x00)+SUBSTRING(generated_identity,2,DATALENGTH(generated_identity)) WHERE operation_id='{operation}'"
                        : $"UPDATE dbo.procurement SET note=note+N' ' WHERE position_id={position.ToString(CultureInfo.InvariantCulture)}";
                    using var trigger = new SqlCommand($"""
                        CREATE TRIGGER dbo.gmc_fixture_r31_journal_note ON dbo.gmc_write_operations AFTER INSERT AS
                        BEGIN
                          SET NOCOUNT ON;
                          IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{operation}') {change};
                        END
                        """, conn, tx);
                    trigger.ExecuteNonQuery();
                    var refused = false;
                    try { _ = journalFault.ApplyAndRecord(conn, tx, journalFault.Intent); }
                    catch (InvalidDataException ex) when (ex.Message ==
                        "Созданная закупка не совпадает с исходной позицией или примечанием.") { refused = true; }
                    finally { tx.Rollback(); }
                    LinkedCheck(refused, "Terminal proof accepted journal-trigger changes.");
                }
                LinkedCheck(Evidence(journalFault.Intent.OperationId) == before, "Journal fault left a row or receipt.");
            }


            var ack = Execute(op);
            var receipt = SqlWriteReceipt.RequireConfirmed(owner, op.Intent, ack);
            var directPayload = receipt.GeneratedIdentity ?? throw new InvalidDataException("R31 direct ACK lacks generated evidence.");
            var generated = op.DecodeProtectedId(directPayload, ack);
            var inserted = Evidence(op.Intent.OperationId);
            LinkedCheck(generated > 0 && inserted == (generated, op.Note, before.Name, before.Parent, before.Audits + 1, 1L),
                "First Note did not create exactly one linked native row and one audit.");

            var directReadback = LinkedAwait(SqlServerProcurement.ReadOwnedLinkedNoteCreationAsync(cs, nonce,
                contract, op, ack, default, basis.Cursor, basis.Cursor));
            LinkedCheck(op.MatchesReadback(directReadback, owner, ack), "Direct ACK lacks the exact native readback.");

            var recovered = SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, op.Intent);
            var nativeId = LinkedRead(cs, nonce, (conn, tx, ct) => op.DecodeProtectedId(
                SqlWriteGeneratedIds.Read(conn, tx, op.Intent, 1, ct) ??
                    throw new InvalidDataException("R31 recovered ACK lacks protected generated evidence."), recovered));
            var readback = LinkedAwait(SqlServerProcurement.ReadOwnedLinkedNoteCreationAsync(cs, nonce,
                contract, op, recovered, default, basis.Cursor, basis.Cursor));
            LinkedCheck(recovered.AlreadyRecorded && nativeId == generated &&
                op.MatchesReadback(readback, owner, recovered) && !SqlWriteReceipt.IsConfirmed(peer, op.Intent, recovered) &&
                Execute(op).AlreadyRecorded && Evidence(op.Intent.OperationId) == inserted,
                "Fresh connection did not recover the same protected ID or replay changed native/audit data.");
            LinkedCheck(Execute(stale).State == SqlWriteExecutionState.Rejected &&
                Evidence(stale.Intent.OperationId) == (generated, op.Note, before.Name, before.Parent, before.Audits + 1, 0L),
                "Independent retained absent link overwrote new procurement or wrote a second receipt.");
        }
        finally { SetLinkedNoteRegistration(cs, nonce, false); }
    }
}
