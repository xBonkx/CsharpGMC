using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A passive observer in the same disposable fixture, on its OWN connection.
// It never obtains a business lock or changes SQL data. A prepared ticket is
// not a native SQL wait; unrelated, ambiguous or stale requests cannot admit B.
internal sealed class FilteredSummaryHeldObserver : IDisposable
{
    private readonly SqlConnection conn;
    private readonly SqlWriteFeedCursor floor;
    private readonly string nonce;
    private readonly int holder,database;
    private string? last;
    internal sealed record Request(int Session,int RequestId,int Database,int Blocker,int? HostProcess,string Status,
        string Command,string WaitType,string WaitResource,int WaitMs,int CpuMs,int ElapsedMs,int Start,int End,string Statement)
    {
        internal string Path => Statement.Contains("UPDATE p SET [work_sell]=r.ap",StringComparison.OrdinalIgnoreCase) &&
            Statement.Contains("FROM dbo.positions p JOIN @requested r ON r.id=p.id WHERE r.changed=1",StringComparison.OrdinalIgnoreCase)
                ?"owned-work-sell-update":
            Statement.Contains("JOIN dbo.positions p ON p.id=requested.position_id",StringComparison.OrdinalIgnoreCase) &&
            Statement.Contains("p.[work_sell]",StringComparison.OrdinalIgnoreCase) &&
            Statement.Contains("requested.ordinal",StringComparison.OrdinalIgnoreCase) &&
            Statement.Contains("dbo.gmc_write_protocol",StringComparison.OrdinalIgnoreCase)
                ?"owned-work-sell-originals":"unproved";
    }

    internal FilteredSummaryHeldObserver(string connection,string nonce,SqlWriteFeedCursor floor,int holder)
    {
        this.nonce=nonce;this.floor=floor;this.holder=holder;
        conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce,"GMC S01 filtered wait observation");
        try
        {
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
            if(!cursor.IsSameCompletedCheckpoint(floor))throw new InvalidOperationException("Held observer checkpoint differs.");
            using var identity=new SqlCommand("SELECT DB_ID(),@@SPID",conn,tx);
            using(var reader=identity.ExecuteReader())
            {
                if(!reader.Read())throw new InvalidOperationException("Held observer identity missing.");
                database=Convert.ToInt32(reader.GetValue(0));
                if(database<=4 || holder==Convert.ToInt32(reader.GetValue(1)) || reader.Read() || reader.NextResult())
                    throw new InvalidOperationException("Held observer must use a separate exact database session.");
            }
            tx.Commit();
        }
        catch{conn.Dispose();throw;}
    }

    internal void HolderLocks()
    {
        using var cmd=new SqlCommand("""
            SELECT l.resource_type,l.resource_associated_entity_id,l.resource_description,l.request_mode,l.request_status,
                COALESCE(OBJECT_NAME(p.object_id,l.resource_database_id),N'')
            FROM sys.dm_tran_locks l
            LEFT JOIN sys.partitions p ON p.hobt_id=l.resource_associated_entity_id
            WHERE l.request_session_id=@holder AND l.resource_database_id=DB_ID()
            ORDER BY l.resource_type,l.resource_associated_entity_id,l.resource_description;
            """,conn){CommandTimeout=2};
        cmd.Parameters.Add("@holder",SqlDbType.Int).Value=holder;
        int positionLocks=0;
        using var reader=cmd.ExecuteReader();
        while(reader.Read())
        {
            var type=reader.GetString(0).Trim();var mode=reader.GetString(3).Trim();var state=reader.GetString(4).Trim();var table=reader.GetString(5);
            Console.WriteLine($"FILTERED_GROUP_HOLDER_LOCK holder={holder} type={type} entity={reader.GetInt64(1)} resource={(reader.IsDBNull(2)?"":reader.GetString(2))} mode={mode} status={state} table={table}");
            if((type is "KEY" or "RID") && (mode is "U" or "RangeS-U" or "X") && state=="GRANT" &&
                table.Equals("positions",StringComparison.OrdinalIgnoreCase))positionLocks++;
        }
        if(reader.NextResult() || positionLocks==0)throw new InvalidOperationException("No granted native position lock for actual holder.");
    }

    internal Request? Sample(long elapsed,string dispatcher,bool exactTicket,bool forceLog=false)
    {
        using var cmd=new SqlCommand("""
            SELECT r.session_id,r.request_id,r.database_id,COALESCE(r.blocking_session_id,0),s.host_process_id,
                r.status,r.command,COALESCE(r.wait_type,N''),COALESCE(r.wait_resource,N''),r.wait_time,
                r.cpu_time,r.total_elapsed_time,COALESCE(r.statement_start_offset,-1),COALESCE(r.statement_end_offset,-1),
                CASE WHEN t.text IS NOT NULL AND r.statement_start_offset>=0 AND
                    (r.statement_end_offset=-1 OR r.statement_end_offset>=r.statement_start_offset)
                    THEN SUBSTRING(t.text,r.statement_start_offset/2+1,
                        (CASE WHEN r.statement_end_offset=-1 THEN DATALENGTH(t.text) ELSE r.statement_end_offset END
                         -r.statement_start_offset)/2+1)
                    ELSE N'' END
            FROM sys.dm_exec_requests r JOIN sys.dm_exec_sessions s ON s.session_id=r.session_id
            OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) t
            WHERE s.is_user_process=1 AND r.session_id<>@@SPID AND r.session_id<>@holder
            ORDER BY r.session_id,r.request_id;
            """,conn){CommandTimeout=2};
        cmd.Parameters.Add("@holder",SqlDbType.Int).Value=holder;
        var requests=new List<Request>();
        using(var reader=cmd.ExecuteReader())
        {
            while(reader.Read())
                requests.Add(new(Convert.ToInt32(reader.GetValue(0)),reader.GetInt32(1),Convert.ToInt32(reader.GetValue(2)),
                    Convert.ToInt32(reader.GetValue(3)),reader.IsDBNull(4)?null:Convert.ToInt32(reader.GetValue(4)),
                    reader.GetString(5),reader.GetString(6),reader.GetString(7),reader.GetString(8),reader.GetInt32(9),
                    reader.GetInt32(10),reader.GetInt32(11),reader.GetInt32(12),reader.GetInt32(13),
                    reader.IsDBNull(14)?"":reader.GetString(14)));
            if(reader.NextResult())throw new InvalidOperationException("Ambiguous held observer result.");
        }
        var shape=dispatcher+"; exact_ticket="+exactTicket+"; "+string.Join("|",requests.Select(r=>
            $"{r.Session}/{r.RequestId}/{r.Database}/{r.Blocker}/{r.Status}/{r.Command}/{r.WaitType}/{r.WaitResource}/{r.Start}/{r.End}/{r.Path}"));
        if(forceLog || shape!=last)
        {
            last=shape;
            Console.WriteLine($"FILTERED_GROUP_WAIT elapsed_ms={elapsed} holder={holder} db={database} {dispatcher} exact_ticket={exactTicket} requests={requests.Count}");
            foreach(var r in requests)
            {
                var statement=r.Statement.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');
                // Log the exact offset and full recognized work statement.
                // Long, unrelated metadata statements are diagnostic only.
                if(r.Path=="unproved" && statement.Length>1500)statement=statement[..1500]+" [prefix only]";
                Console.WriteLine($"FILTERED_GROUP_REQUEST session={r.Session} request={r.RequestId} db={r.Database} host_process={r.HostProcess} blocker={r.Blocker} status={r.Status} command={r.Command} wait={r.WaitType} resource={r.WaitResource} wait_ms={r.WaitMs} cpu_ms={r.CpuMs} elapsed_ms={r.ElapsedMs} start_bytes={r.Start} end_bytes={r.End} statement_chars={r.Statement.Length} path={r.Path} statement={statement}");
            }
        }
        var direct=requests.Where(r=>exactTicket&&r.Database==database&&r.HostProcess==Environment.ProcessId&&
            r.Blocker==holder&&r.Status.Equals("suspended",StringComparison.OrdinalIgnoreCase)&&
            r.WaitType.StartsWith("LCK_",StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(r.WaitResource)&&
            r.Path!="unproved").ToArray();
        return direct.Length==1?direct[0]:null;
    }

    // Only the native held transaction may own the observation window. Read a
    // fresh, bounded journal count on this independent Snapshot before B and
    // again immediately before releasing the held A rows.
    internal bool JournalEmpty()
    {
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx){CommandTimeout=2};
        bool empty=cursor.IsSameCompletedCheckpoint(floor)&&Convert.ToInt64(cmd.ExecuteScalar())==0;
        tx.Commit();return empty;
    }

    public void Dispose()=>conn.Dispose();
}
