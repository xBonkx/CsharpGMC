using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>Separate bounded full tree on the owned synthetic catalog.</summary>
internal static class SqlSchema32SectionOrderChecks
{
    internal sealed record Result(string[] Outcomes,SqlSectionOrderCommand Confirmed,SqlSectionOrderCommand Delayed);
    internal static Result Run(string cs,string nonce,Guid session,Guid peer,int contract,long row,
        int foreignContract,long foreignRow,int signedContract,int linkedContract)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var outcomes=new List<string>();
        void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS "+name); }
        T Await<T>(Task<T> t)=>t.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlSectionOrderOriginal Capture(int? doc=null)=>Await(SqlSectionOrderOriginal.CaptureOwnedSchema32Async(cs,nonce,doc??contract));
        SqlSectionOrderCommand Make(SqlSectionOrderOriginal basis,IEnumerable<long> order,Guid? owner=null)=>
            SqlSectionOrderCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),owner??session,Guid.NewGuid(),order);
        SqlWriteExecutionResult Execute(SqlSectionOrderCommand command)=>SqlWriteExecutor.Execute(cs,command.Intent,command);
        SqlWriteExecutionResult Applied(SqlSectionOrderCommand command)
        {
            var result=Execute(command);
            Check(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,result),
                "Section order failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        void Refuse<T>(Action action) where T:Exception
        {
            try { action(); } catch(T) { return; }
            throw new InvalidOperationException("Ineligible section order accepted.");
        }
        var original=Capture();
        var roots=original.Entries.Where(e=>e.ParentId is null).OrderBy(e=>e.Order).ToArray();
        var children=original.Entries.Where(e=>e.ParentId==roots[0].Id).OrderBy(e=>e.Order).ToArray();
        Check(roots.Length==2 && children.Length==2,"Reorder fixture shape changed.");
        var normal=new[]{roots[0].Id,children[0].Id,children[1].Id,roots[1].Id};
        var reordered=new[]{roots[1].Id,roots[0].Id,children[1].Id,children[0].Id};
        var disabled=Make(original,reordered);
        Check(Execute(disabled).State==SqlWriteExecutionState.Rejected,"Disabled reorder executed.");
        Refuse<ArgumentException>(()=>Make(original,normal.Take(3)));
        Refuse<ArgumentException>(()=>Make(original,[roots[0].Id,roots[1].Id,children[0].Id,children[1].Id]));
        Refuse<SqlWriteDependencyException>(()=>Capture(signedContract));
        Refuse<SqlWriteDependencyException>(()=>Capture(linkedContract));
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=N'fixture32_section_order' AND protocol_version=2 AND enabled=0",conn,tx);
            Check(enable.ExecuteNonQuery()==1,"Exact reorder registration missing.");
            tx.Commit();
        }
        // A peer can normalize gapped native order values without changing
        // visible siblings. The displayed original must not be rebased.
        var displayed=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var document=EstimateReader.LoadSqlAsync(conn,contract,ct,tx,includeDiscount:true,captureNativeSectionOrders:true)
                .GetAwaiter().GetResult();
            var identity=SqlTotalsArticleOriginal.Read(conn,tx,contract,ct,schema32Fixture:true);
            return (Document:document, Order:SqlSectionOrderOriginal.FromDisplayed(identity,document), Identity:identity);
        },default));
        Check(displayed.Order.Entries.SequenceEqual(original.Entries),"Displayed native order mismatch.");
        var normalize=Make(original,normal,peer);
        var normalizeAck=Applied(normalize);
        var normalized=Capture();
        Check(SqlSectionOrderOriginal.MatchesDisplayedTree(normalized.Entries,normal.Select(id=>
            (id,original.Entries.Single(e=>e.Id==id).ParentId))) &&
            !normalized.Entries.SequenceEqual(original.Entries),"Expected native-only peer change.");
        var changedSection=normalized.Entries.First(e=>e.Order!=original.Entries.Single(o=>o.Id==e.Id).Order);
        var staleRenameBasis=SqlSectionRenameOriginal.FromDisplayed(displayed.Identity,displayed.Document,checked((int)changedSection.Id));
        var staleRename=SqlSectionRenameCommand.CreateOwnedSchema32(nonce,staleRenameBasis,Guid.NewGuid(),session,"stale section name");
        Check(SqlWriteExecutor.Execute(cs,staleRename.Intent,staleRename).State==SqlWriteExecutionState.Rejected &&
            Execute(Make(displayed.Order,reordered)).State==SqlWriteExecutionState.Rejected &&
            Capture().Entries.SequenceEqual(normalized.Entries),"Native-only peer change was silently rebased.");
        Applied(normalize.CreateInverse(peer,normalizeAck,Guid.NewGuid()));
        Check(Capture().Entries.SequenceEqual(original.Entries),"Normalization inverse lost native gaps.");
        Pass("s1_schema32_section_displayed_native_order_rejects_invisible_peer_change");

        var command=Make(original,reordered);
        var localNote=SqlSchema32NoteCommand.Create(nonce,SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,row)])[0],Guid.NewGuid(),peer,"peer note in reordered document");
        var foreignNote=SqlSchema32NoteCommand.Create(nonce,SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)foreignContract,foreignRow)])[0],Guid.NewGuid(),peer,"peer note in independent document");
        var scope=command.PrepareScope(command.Intent);
        Check(scope.ConflictsWith(localNote.PrepareScope(localNote.Intent)) &&
            !scope.ConflictsWith(foreignNote.PrepareScope(foreignNote.Intent)),"Reorder barrier not contract-local.");
        Check(SqlWriteReceipt.IsConfirmed(peer,localNote.Intent,SqlWriteExecutor.Execute(cs,localNote.Intent,localNote)),"Peer note failed.");
        var bootstrap=Await(SqlPositionFeedBootstrap.CaptureOwnedSchema32NotesAsync(cs,nonce,contract,[row]));
        var gate=new SqlNoteFeedPublicationGate(bootstrap.View,bootstrap.Cursor);
        var ack=Applied(command);
        Check(ack.Receipt?.Changes.Count==4 && Execute(command).AlreadyRecorded &&
            Capture().Entries.OrderBy(e=>e.Order).Select(e=>e.Id).SequenceEqual(reordered),
            "Reorder did not retain one exact complete receipt.");
        var feed=Await(SqlNoteFeedReadback.ReadOwnedSchema32Async(cs,nonce,gate.TryBegin()!));
        Check(feed.State==SqlNoteFeedRefreshState.RequiresResync && gate.Reject(feed) &&
            ReferenceEquals(bootstrap.Cursor,gate.Cursor),"Structural event silently advanced narrow feed.");
        gate.Close();
        Pass("s1_schema32_section_order_disabled_tree_scope_atomic_receipt_and_resync");

        var renameBasis=Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,roots[0].Id));
        var rename=SqlSectionRenameCommand.CreateOwnedSchema32(nonce,renameBasis,Guid.NewGuid(),peer,"peer retained name");
        Check(SqlWriteReceipt.IsConfirmed(peer,rename.Intent,SqlWriteExecutor.Execute(cs,rename.Intent,rename)),"Peer rename failed.");
        var inverse=command.CreateInverse(session,ack,Guid.NewGuid());
        var undone=Applied(inverse);
        Check(Capture().Entries.SequenceEqual(original.Entries) &&
            Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,roots[0].Id)).Name=="peer retained name" &&
            Equals(SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,row)])[0].OriginalNote.Value,"peer note in reordered document"),
            "Inverse changed another field or lost exact noncontiguous order.");
        var redo=inverse.CreateInverse(session,undone,Guid.NewGuid());
        var redone=Applied(redo);
        Check(Capture().Entries.OrderBy(e=>e.Order).Select(e=>e.Id).SequenceEqual(reordered),"Redo failed.");
        Pass("s1_schema32_section_order_exact_own_history_preserves_name_and_note");

        var stale=redo.CreateInverse(session,redone,Guid.NewGuid());
        var peerOrder=Make(Capture(),normal,peer);
        Applied(peerOrder);
        var before=Capture().Entries.ToArray();
        Check(Execute(stale).State==SqlWriteExecutionState.Rejected &&
            Capture().Entries.SequenceEqual(before),"Stale reorder partially overwrote peer order.");
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,stale.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            Execute(stale).State==SqlWriteExecutionState.ConfirmedFenced,"Stale reorder replayed.");
        Pass("s1_schema32_section_order_peer_overlap_refuses_whole_tree_and_fences");
        // Exercise the new maximum in the same owned fixture, without changing
        // the original four-section layout needed by the position-order scenario.
        var count=SqlSectionOrderOriginal.MaxSections-before.Length;
        var seedTag="S1 section order "+Guid.NewGuid().ToString("N");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                WITH numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<@count)
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                SELECT @doc,@tag,1000+n,N'',N'' FROM numbers OPTION(MAXRECURSION 1000);
                """,conn,tx);
            seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            seed.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=seedTag;
            seed.Parameters.Add("@count",SqlDbType.Int).Value=count;
            Check(seed.ExecuteNonQuery()==count,"Incomplete maximum section fixture.");
            tx.Commit();
        }
        var maximum=Capture();
        Check(maximum.Entries.Count==SqlSectionOrderOriginal.MaxSections,"Missing maximum section tree.");
        var childrenByRoot=maximum.Entries.ToLookup(e=>e.ParentId);
        var largeOrder=childrenByRoot[null].OrderByDescending(e=>e.Order).ThenByDescending(e=>e.Id)
            .SelectMany(root=>new[]{root}.Concat(childrenByRoot[root.Id].OrderBy(e=>e.Order).ThenBy(e=>e.Id)))
            .Select(e=>e.Id).ToArray();
        var large=Make(maximum,largeOrder);
        var largeScope=large.PrepareScope(large.Intent);
        Check(largeScope.Requests.Count+2<=SqlWriteScopeLocks.MaxRequests &&
            largeScope.ConflictsWith(localNote.PrepareScope(localNote.Intent)) &&
            !largeScope.ConflictsWith(foreignNote.PrepareScope(foreignNote.Intent)),
            "Maximum section plan lost its bounded contract-local fence.");
        var peerRenameBasis=Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,roots[0].Id));
        var peerRename=SqlSectionRenameCommand.CreateOwnedSchema32(nonce,peerRenameBasis,Guid.NewGuid(),peer,"large tree peer name");
        Check(largeScope.ConflictsWith(peerRename.PrepareScope(peerRename.Intent)),
            "Maximum section plan lost the rename fence.");
        Check(SqlWriteReceipt.IsConfirmed(peer,peerRename.Intent,SqlWriteExecutor.Execute(cs,peerRename.Intent,peerRename)),
            "Peer rename on large tree failed.");
        var largeAck=Applied(large);
        Check(largeAck.Receipt?.Changes.Count==maximum.Entries.Count &&
            Capture().Entries.OrderBy(e=>e.Order).Select(e=>e.Id).SequenceEqual(largeOrder),
            "Maximum section reorder lost the atomic receipt.");
        Applied(large.CreateInverse(session,largeAck,Guid.NewGuid()));
        Check(Capture().Entries.SequenceEqual(maximum.Entries) &&
            Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,roots[0].Id)).Name=="large tree peer name",
            "Maximum section inverse lost native order or peer name.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var cleanup=new SqlCommand("DELETE dbo.systems WHERE contract_id=@doc AND name=@tag",conn,tx);
            cleanup.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            cleanup.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=seedTag;
            Check(cleanup.ExecuteNonQuery()==count,"Maximum section fixture cleanup failed.");
            tx.Commit();
        }
        Check(Capture().Entries.SequenceEqual(before),"Maximum section fixture changed existing order.");
        Pass("s1_schema32_section_order_maximum_tree_atomic_receipt_and_inverse");
        return new(outcomes.ToArray(),redo,Make(Capture(),reordered));
    }
}
