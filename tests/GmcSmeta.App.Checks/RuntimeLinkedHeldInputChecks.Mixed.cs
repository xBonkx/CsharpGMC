using System.Data;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeLinkedHeldInputChecks
{
    // Match the native wait to OUR held position key, not another blocked
    // request on a busy server. Absence of DMV evidence is a failed test.
    private const string MixedPositionWaitSql="""
        SELECT COUNT_BIG(*) FROM sys.dm_exec_requests r
        JOIN sys.dm_tran_locks w ON w.request_session_id=r.session_id AND w.resource_database_id=DB_ID()
        JOIN sys.dm_tran_locks h ON h.request_session_id=@@SPID AND h.resource_database_id=w.resource_database_id
            AND h.resource_type=w.resource_type AND h.resource_associated_entity_id=w.resource_associated_entity_id
            AND h.resource_description=w.resource_description
        JOIN sys.partitions p ON p.hobt_id=h.resource_associated_entity_id AND p.object_id=OBJECT_ID(N'dbo.positions')
        WHERE r.database_id=DB_ID() AND r.blocking_session_id=@@SPID AND r.wait_type LIKE N'LCK[_]M[_]%'
            AND w.resource_type=N'KEY' AND w.request_status IN (N'WAIT',N'CONVERT')
            AND h.request_status=N'GRANT' AND h.request_mode IN (N'U',N'X',N'RangeS-U',N'RangeX-X');
        """;

    private static void VerifyMixedHistory(EstimateView page,string connection,string nonce,Guid session,NativeImage before,
        NativeImage terminal,IReadOnlyList<SqlWriteChange> expected,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] forwards,
        Func<bool,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[]> history,
        Func<NativeImage> load,Func<bool> idle,Action<Func<bool>,string> until)
    {
        var seen=new HashSet<Guid>();
        var graph=terminal.Graph;
        void Durable((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int index,bool inverse)
        {
            var (cmd,res)=step;var change=expected[index];
            Need(cmd.Adapter is SqlEstimateIdentityCommand writer&&writer.IsLinkedIndependentQuantity&&
                writer.IsLinkedRestCopyQuantity==(index==0)&&cmd.Intent.ProtocolEpoch==before.Cursor.ProtocolEpoch&&
                cmd.Intent.ClientSessionId==session&&seen.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes.Where(ch=>!ch.Expected.Equals(ch.Desired)).ToArray() is [var d]&&
                d.Target==change.Target&&d.Expected.Equals(inverse?change.Desired:change.Expected)&&
                d.Desired.Equals(inverse?change.Expected:change.Desired),"mismatched mixed own history operation");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,res);
            using var artifact=new SqlCommand("SELECT generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@id AND client_session_id=@sid AND outcome=1",conn,tx);
            artifact.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=cmd.Intent.OperationId;
            artifact.Parameters.Add("@sid",SqlDbType.UniqueIdentifier).Value=session;
            Need(res.Receipt!.GeneratedIdentity is {} owned&&artifact.ExecuteScalar() is byte[] persisted&&persisted.SequenceEqual(owned)&&
                ((SqlEstimateIdentityCommand)cmd.Adapter).DecodeProof(owned,new SqlWriteGeneratedIds.RequestIdentity(cmd.Intent)).Keys.SequenceEqual(new[]{change.Target.Id}),
                "missing or foreign native mixed receipt artifact");
            tx.Commit();
        }
        Durable(forwards[0],0,false);Durable(forwards[1],1,false);
        void Reverse(bool undo,int index)
        {
            int prior=history(true).Length;
            string name=undo?"UndoButton":"RedoButton";
            Need(page.FindName(name) is Button {IsEnabled:true},"mixed own history unavailable: "+name);
            ((Button)page.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            until(()=>idle()&&history(true).Length==prior+(undo?-1:1),name);
            var step=history(!undo)[^1];Durable(step,index,undo);
            var c=expected[index];graph=graph.ProjectCell(undo?new(c.Target,c.Desired,c.Expected):c);
            var state=load();
            Need(SqlLinkedFinancialGraph.Same(state.Graph,graph)&&state.StageDto.Totals==before.StageDto.Totals&&
                state.Journal-before.Journal==seen.Count && Get(page,"_estimate") is EstimateDocument shown&&shown.Totals==state.Parent.Totals,
                name+" changed another position, copy, stage, receipt or displayed total");
        }
        // Both adapters must independently support the entire own history
        // cycle. A new disposable fixture is required on rejection/unknown.
        Reverse(true,1);Reverse(true,0);
        Need(SqlLinkedFinancialGraph.Same(graph,before.Graph),"first restore incomplete");
        Reverse(false,0);Reverse(false,1);
        Need(SqlLinkedFinancialGraph.Same(graph,terminal.Graph),"full Redo changed another native value");
        Reverse(true,1);Reverse(true,0);
        var final=load();
        Need(seen.Count==8&&history(true).Length==0&&SqlLinkedFinancialGraph.Same(final.Graph,before.Graph)&&
            final.Parent.Totals==before.Parent.Totals&&final.StageDto.Totals==before.StageDto.Totals&&final.Journal-before.Journal==8,
            "two native edits, both Redos and exact final own restoration were not proved");
    }
}
