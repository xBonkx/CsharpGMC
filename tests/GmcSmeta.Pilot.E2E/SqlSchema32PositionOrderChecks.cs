using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32PositionOrderChecks
{
    internal sealed record Result(string[] Outcomes,SqlPositionOrderCommand Confirmed,SqlPositionOrderCommand Delayed);
    internal static Result Run(string cs,string nonce,Guid session,Guid peer,int contract,long outsideRow)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var outcomes=new List<string>();
        void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS "+name); }
        T Await<T>(Task<T> t)=>t.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var sections=Await(SqlSectionOrderOriginal.CaptureOwnedSchema32Async(cs,nonce,contract));
        var system=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT id FROM dbo.systems WHERE contract_id=@doc AND name=N'Order root B'",conn,tx);
            cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            return Convert.ToInt64(cmd.ExecuteScalar());
        },default));
        var largeSystem=sections.Entries.Single(e=>e.ParentId is null && e.Id!=system).Id;
        SqlPositionOrderOriginal Capture(long? id=null)=>Await(SqlPositionOrderOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,id??system));
        SqlPositionOrderCommand Make(SqlPositionOrderOriginal basis,IEnumerable<long> order,Guid? owner=null)=>
            SqlPositionOrderCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),owner??session,Guid.NewGuid(),order);
        SqlWriteExecutionResult Execute(SqlPositionOrderCommand command)=>SqlWriteExecutor.Execute(cs,command.Intent,command);
        SqlWriteExecutionResult Applied(SqlPositionOrderCommand command)
        {
            var result=Execute(command);
            Check(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,result),
                "Position order failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        var original=Capture();
        var displayed=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var document=EstimateReader.LoadSqlAsync(conn,contract,ct,tx,includeDiscount:true,captureNativeSectionOrders:true)
                .GetAwaiter().GetResult();
            var identity=SqlTotalsArticleOriginal.Read(conn,tx,contract,ct,schema32Fixture:true);
            return SqlPositionOrderOriginal.FromDisplayed(identity,document,checked((int)system));
        },default));
        Check(displayed.SameScope(original),"Displayed position order lost native SQL values or membership.");
        var roots=original.Entries.Where(e=>e.ParentId is null).OrderBy(e=>e.Order).ToArray();
        var children=original.Entries.Where(e=>e.ParentId==roots[0].Id).OrderBy(e=>e.Order).ToArray();
        Check(roots.Length==2 && children.Length==2,"Position tree shape changed.");
        var normal=new[]{roots[0].Id,children[0].Id,children[1].Id,roots[1].Id};
        var reordered=new[]{roots[1].Id,roots[0].Id,children[1].Id,children[0].Id};
        Check(Execute(Make(original,reordered)).State==SqlWriteExecutionState.Rejected,"Disabled position order executed.");
        var largeCount=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT COUNT(*) FROM dbo.positions WHERE system_id=@id",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=largeSystem;
            return Convert.ToInt32(cmd.ExecuteScalar());
        },default));
        if(largeCount>SqlPositionOrderOriginal.MaxPositions)
        {
            try { _=Capture(largeSystem); throw new Exception("Oversized position scope admitted."); }
            catch(SqlWriteDependencyException) { }
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=N'fixture32_position_order' AND protocol_version=2 AND enabled=0",conn,tx);
            Check(enable.ExecuteNonQuery()==1,"Exact position order registration missing.");
            tx.Commit();
        }
        var command=Make(displayed,reordered);
        SqlSchema32NoteCommand Note(long id,string input)=>SqlSchema32NoteCommand.Create(nonce,
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,id)])[0],Guid.NewGuid(),peer,input);
        var local=Note(roots[1].Id,"local peer note");
        var outside=Note(outsideRow,"other section peer note");
        var scope=command.PrepareScope(command.Intent);
        Check(scope.ConflictsWith(local.PrepareScope(local.Intent)) &&
            !scope.ConflictsWith(outside.PrepareScope(outside.Intent)),
            "Position reorder scope is not section-local.");
        Check(SqlWriteReceipt.IsConfirmed(peer,local.Intent,SqlWriteExecutor.Execute(cs,local.Intent,local)) &&
            SqlWriteReceipt.IsConfirmed(peer,outside.Intent,SqlWriteExecutor.Execute(cs,outside.Intent,outside)),
            "Peer note writes failed.");
        var boot=Await(SqlPositionFeedBootstrap.CaptureOwnedSchema32NotesAsync(cs,nonce,contract,[roots[1].Id]));
        var gate=new SqlNoteFeedPublicationGate(boot.View,boot.Cursor);
        var ack=Applied(command);
        Check(ack.Receipt?.Changes.Count==4 && Execute(command).AlreadyRecorded &&
            Capture().Entries.OrderBy(e=>e.Order).Select(e=>e.Id).SequenceEqual(reordered),
            "Position order lost exact complete receipt.");
        var feed=Await(SqlNoteFeedReadback.ReadOwnedSchema32Async(cs,nonce,gate.TryBegin()!));
        Check(feed.State==SqlNoteFeedRefreshState.RequiresResync && gate.Reject(feed) &&
            ReferenceEquals(boot.Cursor,gate.Cursor),"Position structural notification consumed by narrow feed.");
        gate.Close();
        Pass("s1_schema32_position_order_bounded_section_scope_atomic_receipt_and_resync");

        var inverse=command.CreateInverse(session,ack,Guid.NewGuid());
        var undone=Applied(inverse);
        Check(Capture().Entries.SequenceEqual(original.Entries) &&
            Equals(SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,roots[1].Id)])[0].OriginalNote.Value,"local peer note") &&
            Equals(SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,outsideRow)])[0].OriginalNote.Value,"other section peer note"),
            "Position reorder undo changed foreign values or lost exact order.");
        var redo=inverse.CreateInverse(session,undone,Guid.NewGuid());
        var redone=Applied(redo);
        Check(Capture().Entries.OrderBy(e=>e.Order).Select(e=>e.Id).SequenceEqual(reordered),"Position redo failed.");
        var stale=redo.CreateInverse(session,redone,Guid.NewGuid());
        var staleDisplayed=Make(displayed,reordered);
        Applied(Make(Capture(),normal,peer));
        var before=Capture().Entries.ToArray();
        // The original displayed tree remains immutable, even when a later
        // peer operation restored the same visual sibling order.
        if(!displayed.Entries.SequenceEqual(before))
            Check(Execute(staleDisplayed).State==SqlWriteExecutionState.Rejected &&
                Capture().Entries.SequenceEqual(before),"Displayed original was silently rebased.");
        Check(Execute(stale).State==SqlWriteExecutionState.Rejected && Capture().Entries.SequenceEqual(before) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,stale.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            Execute(stale).State==SqlWriteExecutionState.ConfirmedFenced,"Stale position order overwrote peer or replayed.");
        Pass("s1_schema32_position_order_exact_history_peer_overlap_and_fence");

        // Extend the same owned fixture to the exact common limit, exercise
        // one complete atomic reorder and inverse, then restore its shape.
        var count=SqlPositionOrderOriginal.MaxPositions-before.Length;
        var seedTag="S1 order "+Guid.NewGuid().ToString("N");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                WITH numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<@count)
                INSERT dbo.positions(system_id,name,[order])
                SELECT @system,@tag,1000+n FROM numbers OPTION(MAXRECURSION 0);
                """,conn,tx);
            seed.Parameters.Add("@system",SqlDbType.BigInt).Value=system;
            seed.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=seedTag;
            seed.Parameters.Add("@count",SqlDbType.Int).Value=count;
            Check(seed.ExecuteNonQuery()==count,"Incomplete maximum reorder fixture.");
            tx.Commit();
        }
        var maximum=Capture();
        Check(maximum.Entries.Count==SqlPositionOrderOriginal.MaxPositions,"Missing maximum reorder tree.");
        var childrenByRoot=maximum.Entries.ToLookup(e=>e.ParentId);
        var largeOrder=childrenByRoot[null].OrderByDescending(e=>e.Order).ThenByDescending(e=>e.Id)
            .SelectMany(root=>new[]{root}.Concat(childrenByRoot[root.Id].OrderBy(e=>e.Order).ThenBy(e=>e.Id)))
            .Select(e=>e.Id).ToArray();
        var large=Make(maximum,largeOrder);
        var largeScope=large.PrepareScope(large.Intent);
        Check(largeScope.Requests.Count==scope.Requests.Count &&
            largeScope.Requests.Count+2<=SqlWriteScopeLocks.MaxRequests &&
            largeScope.ConflictsWith(local.PrepareScope(local.Intent)) &&
            !largeScope.ConflictsWith(outside.PrepareScope(outside.Intent)),
            "Maximum reorder widened the section-local scope or exceeded the common budget.");
        var largeAck=Applied(large);
        Check(largeAck.Receipt?.Changes.Count==maximum.Entries.Count &&
            Capture().Entries.OrderBy(e=>e.Order).Select(e=>e.Id).SequenceEqual(largeOrder),
            "Maximum reorder lost atomic receipt.");
        Applied(large.CreateInverse(session,largeAck,Guid.NewGuid()));
        Check(Capture().Entries.SequenceEqual(maximum.Entries),"Maximum reorder inverse lost native order.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var cleanup=new SqlCommand("DELETE dbo.positions WHERE system_id=@system AND name=@tag",conn,tx);
            cleanup.Parameters.Add("@system",SqlDbType.BigInt).Value=system;
            cleanup.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=seedTag;
            Check(cleanup.ExecuteNonQuery()==count,"Maximum reorder fixture cleanup failed.");
            tx.Commit();
        }
        Check(Capture().Entries.SequenceEqual(before),"Maximum reorder fixture changed existing positions.");
        Pass("s1_schema32_position_order_maximum_tree_atomic_receipt_and_inverse");
        return new(outcomes.ToArray(),redo,Make(Capture(),reordered));
    }
}
