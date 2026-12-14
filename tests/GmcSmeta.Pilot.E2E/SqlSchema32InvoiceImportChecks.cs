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
        void Fault(bool on)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand(on ? $"""
                CREATE TRIGGER dbo.[{trigger}] ON dbo.procurement AFTER UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF NOT UPDATE(invoice_ref) RETURN;
                    IF EXISTS(SELECT 1 FROM inserted WHERE position_id={faultTarget})
                        UPDATE dbo.procurement SET responsible=N'fixture injected collateral'
                        WHERE position_id={faultTarget};
                END
                """ : $"DROP TRIGGER dbo.[{trigger}]; IF OBJECT_ID(N'dbo.{trigger}',N'TR') IS NOT NULL THROW 51000,N'Fixture trigger not removed',1;",conn,tx);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        SqlProcurementFieldOriginal Original(long id,SqlProcurementField field)=>
            SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,id)],field)[0];
        (string Business,long Audits) Snapshot()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT (SELECT position_id,invoice_ref,note,responsible,updated_by,updated_at FROM dbo.procurement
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
                SELECT p.id,s.name,p.name,p.unit,p.qty,pr.invoice_ref FROM dbo.positions p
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
                if(read.IsDBNull(5) || read.GetString(5)!="")
                    throw new InvalidDataException("Expected exact existing blank invoice fixture.");
                rows.Add(new(id,read.GetString(1),read.GetString(2),read.GetString(3),
                    decimal.Round(Convert.ToDecimal(read.GetValue(4),CultureInfo.InvariantCulture),6),
                    "","","","R46-"+id.ToString(CultureInfo.InvariantCulture),null,null,"",""));
            }
            return (Cursor:cursor,Rows:rows);
        },default));
        Check(seed.Rows.Count==2,"Need exactly two existing procurement rows.");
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
            var faulty=Prepare();
            Fault(true);
            try { Rejected(faulty,nameof(InvalidDataException)); }
            finally { Fault(false); }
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
                var faultyInverse=forward.CreateInverse(session,saved,Guid.NewGuid());
                Fault(true);
                try { Rejected(faultyInverse,nameof(InvalidDataException)); }
                finally { Fault(false); }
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
