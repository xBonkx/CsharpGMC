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
            var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,contract,ct);
            return SqlPositionOrderOriginal.FromDisplayed(identity,document,checked((int)system));
        },default));
        Check(displayed.SameScope(original),"Displayed position order lost native SQL values or membership.");
        var roots=original.Entries.Where(e=>e.ParentId is null).OrderBy(e=>e.Order).ToArray();
        var children=original.Entries.Where(e=>e.ParentId==roots[0].Id).OrderBy(e=>e.Order).ToArray();
        Check(roots.Length==2 && children.Length==2,"Position tree shape changed.");
        var scopeProbe=Make(original,new[]{roots[1].Id,roots[0].Id,children[0].Id,children[1].Id});
        Check(scopeProbe.MatchesReadbackScope(original),"Original position scope was not recognized.");
        var indent=SqlPositionIndentCommand.CreateOwnedSchema32(nonce,original,
            Guid.NewGuid(),session,Guid.NewGuid(),roots[1].Id,true);
        SqlWriteExecutionResult ExecuteIndent(SqlPositionIndentCommand value)=>
            SqlWriteExecutor.Execute(cs,value.Intent,value);
        void SetIndentAdmission(bool enabled)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand("""
                UPDATE dbo.gmc_write_adapters SET enabled=@enabled
                WHERE kind=@kind AND protocol_version=2 AND enabled<>@enabled
                """,conn,tx);
            cmd.Parameters.Add("@enabled",SqlDbType.Bit).Value=enabled;
            cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlPositionIndentCommand.FixtureKind;
            Check(cmd.ExecuteNonQuery()==1,"Exact indent fixture admission unavailable.");
            tx.Commit();
        }
        Check(ExecuteIndent(indent).State==SqlWriteExecutionState.Rejected,
            "Indent fixture did not start disabled.");
        SetIndentAdmission(true);
        try
        {
            var indentAck=ExecuteIndent(indent);
            Check(SqlWriteReceipt.IsConfirmed(session,indent.Intent,indentAck),"Exact indent failed: "+indentAck.ErrorType);
            var expected=original.Entries.Select(e=>e.Id==roots[1].Id ? e with { ParentId=roots[0].Id } : e);
            Check(Capture().Entries.Select(e=>(e.Id,e.ParentId)).SequenceEqual(expected.Select(e=>(e.Id,e.ParentId))),
                "Exact indent changed an unexpected parent.");
            var peerDenied=false;
            try { _=indent.CreateInverse(peer,indentAck,Guid.NewGuid()); }
            catch(InvalidOperationException) { peerDenied=true; }
            Check(peerDenied,"Peer acquired the owner's inverse.");
            var staleIndent=SqlPositionIndentCommand.CreateOwnedSchema32(nonce,original,
                Guid.NewGuid(),session,Guid.NewGuid(),roots[1].Id,true);
            Check(!SqlWriteReceipt.IsConfirmed(session,staleIndent.Intent,ExecuteIndent(staleIndent)),"Stale indent was reapplied.");
            // A new forward outdent, not merely the inverse of indent.
            var indented=Capture();
            Check(indent.MatchesReadbackScope(indented) && !indent.MatchesReadbackScope(original),
                "Indent readback did not prove the intended parent change.");
            Check(!scopeProbe.MatchesReadbackScope(indented),
                "A later peer parent change was admitted as the old position order readback.");
            var outdent=SqlPositionIndentCommand.CreateOwnedSchema32(nonce,indented,
                Guid.NewGuid(),session,Guid.NewGuid(),roots[1].Id,false);
            var staleOutdent=SqlPositionIndentCommand.CreateOwnedSchema32(nonce,indented,
                Guid.NewGuid(),peer,Guid.NewGuid(),roots[1].Id,false);
            var outAck=ExecuteIndent(outdent);
            Check(SqlWriteReceipt.IsConfirmed(session,outdent.Intent,outAck),"Exact forward outdent failed.");
            var outdented=Capture();
            Check(outdent.MatchesReadbackScope(outdented) && !indent.MatchesReadbackScope(outdented),
                "A later parent change was accepted as the old indent readback.");
            Check(outdented.Entries.Single(e=>e.Id==roots[1].Id).ParentId is null &&
                outdented.Entries.Where(e=>e.Id!=roots[1].Id).Select(e=>(e.Id,e.ParentId))
                    .SequenceEqual(indented.Entries.Where(e=>e.Id!=roots[1].Id).Select(e=>(e.Id,e.ParentId))),
                "Forward outdent changed a peer parent.");
            Check(outAck.Receipt!.Changes.Count==original.Entries.Count+1 &&
                outAck.Receipt.Changes.Where(c=>c.Target.Field=="order").All(c=>
                    Equals(c.After.Value,outdented.Entries.Single(e=>e.Id==c.Target.Id).Order)),
                "Forward outdent lost native order receipt.");
            Check(!SqlWriteReceipt.IsConfirmed(peer,staleOutdent.Intent,ExecuteIndent(staleOutdent)) &&
                Capture().SameScope(outdented),"Stale peer outdent modified the hierarchy.");
            var undoOutdent=outdent.CreateInverse(session,outAck,Guid.NewGuid());
            var undoOutAck=ExecuteIndent(undoOutdent);
            Check(SqlWriteReceipt.IsConfirmed(session,undoOutdent.Intent,undoOutAck) &&
                Capture().SameScope(indented),"Outdent inverse lost native parent/order.");
            var redoOutdent=undoOutdent.CreateInverse(session,undoOutAck,Guid.NewGuid());
            var redoOutAck=ExecuteIndent(redoOutdent);
            Check(SqlWriteReceipt.IsConfirmed(session,redoOutdent.Intent,redoOutAck) &&
                Capture().SameScope(outdented),"Outdent redo lost native parent/order.");
            var restoreIndented=redoOutdent.CreateInverse(session,redoOutAck,Guid.NewGuid());
            Check(SqlWriteReceipt.IsConfirmed(session,restoreIndented.Intent,ExecuteIndent(restoreIndented)) &&
                Capture().SameScope(indented),"Outdent history could not restore original indent receipt.");
            var undoIndent=indent.CreateInverse(session,indentAck,Guid.NewGuid());
            Check(SqlWriteReceipt.IsConfirmed(session,undoIndent.Intent,ExecuteIndent(undoIndent)) &&
                Capture().SameScope(original),"Indent inverse did not restore native NULL parent and noncanonical order.");
        }
        catch { SetIndentAdmission(false); throw; }
        // Keep the disposable fixture enabled for the existing all-kinds freeze gate.
        Pass("s1_schema32_position_indent_exact_nullable_parent_and_order_inverse");
        var normal=new[]{roots[0].Id,children[0].Id,children[1].Id,roots[1].Id};
        var reordered=new[]{roots[1].Id,roots[0].Id,children[1].Id,children[0].Id};
        foreach (var invalid in new[]
        {
            new[] { children[0].Id, roots[0].Id, children[1].Id, roots[1].Id },
            new[] { roots[0].Id, children[0].Id, roots[1].Id, children[1].Id },
        })
        {
            try { _=Make(original,invalid); throw new Exception("Invalid group order reached the writer."); }
            catch (SqlWriteDependencyException) { }
        }
        Check(Capture().Entries.SequenceEqual(original.Entries),"Invalid group order changed source rows.");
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
        Check(command.MatchesReadbackScope(Capture()),
            "Own position order readback lost exact owner or membership after unrelated peer notes.");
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
        Check(!command.MatchesReadbackScope(maximum),"Superseded position membership admitted old order readback.");
        Check(!indent.MatchesReadbackScope(maximum),"Superseded position membership admitted old indent readback.");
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
        Check(large.MatchesReadbackScope(Capture()),"Maximum position order lost native scope.");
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

        // Existing procurement identity does not move or change price/quantity.
        // Same-system native order changes are independent of these rows.
        long procurementId;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("INSERT dbo.procurement(position_id,stage) VALUES(@id,N'plan'); SELECT CONVERT(bigint,SCOPE_IDENTITY());",conn,tx);
            seed.Parameters.Add("@id",SqlDbType.BigInt).Value=roots[1].Id;
            procurementId=Convert.ToInt64(seed.ExecuteScalar());
            tx.Commit();
        }
        string ProcurementEvidence()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT * FROM dbo.procurement WHERE id=@id FOR JSON PATH,INCLUDE_NULL_VALUES",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=procurementId;
            return (string)cmd.ExecuteScalar()!;
        },default));
        var procurementBefore=ProcurementEvidence();
        var beforeProtectedIndent=Capture();
        var protectedIndent=SqlPositionIndentCommand.CreateOwnedSchema32(nonce,beforeProtectedIndent,
            Guid.NewGuid(),session,Guid.NewGuid(),roots[1].Id,true);
        Check(!SqlWriteReceipt.IsConfirmed(session,protectedIndent.Intent,ExecuteIndent(protectedIndent)) &&
            Capture().SameScope(beforeProtectedIndent) && ProcurementEvidence()==procurementBefore,
            "Protected indent changed a linked procurement row.");
        var withProcurement=Make(Capture(),reordered);
        var procAck=Applied(withProcurement);
        Check(ProcurementEvidence()==procurementBefore,"Position reorder modified procurement.");
        Applied(withProcurement.CreateInverse(session,procAck,Guid.NewGuid()));
        Check(ProcurementEvidence()==procurementBefore,"Position order history modified procurement.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var remove=new SqlCommand("DELETE dbo.procurement WHERE id=@id AND position_id=@position",conn,tx);
            remove.Parameters.Add("@id",SqlDbType.BigInt).Value=procurementId;
            remove.Parameters.Add("@position",SqlDbType.BigInt).Value=roots[1].Id;
            Check(remove.ExecuteNonQuery()==1,"Missing procurement cleanup.");
            tx.Commit();
        }

        // Reuse the already seeded parent/stages and linked legal main with
        // a draft act; compare untouched child/peer documents and act lines.
        (int Document,long System) Find(string name)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT TOP(1) c.id,sy.id FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id WHERE c.name=@name ORDER BY sy.id",conn,tx);
            cmd.Parameters.Add("@name",SqlDbType.NVarChar,128).Value=name;
            using var reader=cmd.ExecuteReader();
            Check(reader.Read(),"Missing linked order fixture.");
            return (checked((int)SqlInteger.ReadInt64(reader,0)),SqlInteger.ReadInt64(reader,1));
        },default));
        string RelatedEvidence(int doc)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT (SELECT c.* FROM dbo.contracts c WHERE c.stage_of=@doc OR c.base_contract_id=@doc ORDER BY c.id FOR JSON PATH,INCLUDE_NULL_VALUES) documents,
                    (SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id
                     WHERE c.stage_of=@doc OR c.base_contract_id=@doc ORDER BY p.id FOR JSON PATH,INCLUDE_NULL_VALUES) linked_positions,
                    (SELECT a.* FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
                     WHERE c.id=@doc OR c.stage_of=@doc OR c.base_contract_id=@doc ORDER BY a.id FOR JSON PATH,INCLUDE_NULL_VALUES) acts,
                    (SELECT al.* FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id JOIN dbo.contracts c ON c.id=a.contract_id
                     WHERE c.id=@doc OR c.stage_of=@doc OR c.base_contract_id=@doc ORDER BY al.id FOR JSON PATH,INCLUDE_NULL_VALUES) lines
                FOR JSON PATH,INCLUDE_NULL_VALUES;
                """,conn,tx);
            cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;
            return (string)cmd.ExecuteScalar()!;
        },default));
        foreach(var name in new[]{"S1 stage parent","S1 linked KS main"})
        {
            var linked=Find(name);
            var linkedTag="S1 linked position order "+Guid.NewGuid().ToString("N");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var legalIndent=name=="S1 linked KS main";
                using var seed=new SqlCommand(legalIndent
                    ? "INSERT dbo.positions(system_id,name,[order]) VALUES(@system,@tag,5000),(@system,@tag,5001)"
                    : "INSERT dbo.positions(system_id,name,[order]) VALUES(@system,@tag,5000)",conn,tx);
                seed.Parameters.Add("@system",SqlDbType.BigInt).Value=linked.System;
                seed.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=linkedTag;
                Check(seed.ExecuteNonQuery()==(legalIndent?2:1),"Missing linked order roots.");
                tx.Commit();
            }
            var basis=Await(SqlPositionOrderOriginal.CaptureOwnedSchema32Async(cs,nonce,linked.Document,linked.System));
            var evidence=RelatedEvidence(linked.Document);
            var childrenOf=basis.Entries.ToLookup(e=>e.ParentId);
            var desired=childrenOf[null].OrderByDescending(e=>e.Order).ThenByDescending(e=>e.Id)
                .SelectMany(root=>new[]{root}.Concat(childrenOf[root.Id].OrderBy(e=>e.Order).ThenBy(e=>e.Id)))
                .Select(e=>e.Id).ToArray();
            var linkedOrder=Make(basis,desired);
            var linkedAck=Applied(linkedOrder);
            Check(RelatedEvidence(linked.Document)==evidence,"Position order changed child allocation or legal act.");
            Applied(linkedOrder.CreateInverse(session,linkedAck,Guid.NewGuid()));
            Check(RelatedEvidence(linked.Document)==evidence &&
                Await(SqlPositionOrderOriginal.CaptureOwnedSchema32Async(cs,nonce,linked.Document,linked.System)).Entries.SequenceEqual(basis.Entries),
                "Linked position inverse changed dependent data or lost native order.");
            if(name=="S1 linked KS main")
            {
                var parent=basis.Entries.Single(e=>e.Order==5000);
                var child=basis.Entries.Single(e=>e.Order==5001);
                var legalIndent=SqlPositionIndentCommand.CreateOwnedSchema32(nonce,basis,
                    Guid.NewGuid(),session,Guid.NewGuid(),child.Id,true);
                var legalAck=ExecuteIndent(legalIndent);
                Check(SqlWriteReceipt.IsConfirmed(session,legalIndent.Intent,legalAck) &&
                    Await(SqlPositionOrderOriginal.CaptureOwnedSchema32Async(cs,nonce,linked.Document,linked.System))
                        .Entries.Single(e=>e.Id==child.Id).ParentId==parent.Id &&
                    RelatedEvidence(linked.Document)==evidence,"Independent legal indent changed an act or owner.");
                var legalUndo=legalIndent.CreateInverse(session,legalAck,Guid.NewGuid());
                Check(SqlWriteReceipt.IsConfirmed(session,legalUndo.Intent,ExecuteIndent(legalUndo)) &&
                    Await(SqlPositionOrderOriginal.CaptureOwnedSchema32Async(cs,nonce,linked.Document,linked.System)).SameScope(basis) &&
                    RelatedEvidence(linked.Document)==evidence,"Legal indent inverse lost exact scope.");
            }
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                using var remove=new SqlCommand("DELETE dbo.positions WHERE system_id=@system AND name=@tag",conn,tx);
                remove.Parameters.Add("@system",SqlDbType.BigInt).Value=linked.System;
                remove.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=linkedTag;
                Check(remove.ExecuteNonQuery()==(name=="S1 linked KS main"?2:1),"Missing linked order cleanup.");
                tx.Commit();
            }
        }
        var protectedAnnex=Find("S1 linked KS annex");
        try
        {
            _=Await(SqlPositionOrderOriginal.CaptureOwnedSchema32Async(cs,nonce,protectedAnnex.Document,protectedAnnex.System));
            throw new Exception("Signed act live order was admitted.");
        }
        catch(SqlWriteDependencyException) { }
        Pass("s1_schema32_position_order_linked_stage_legal_draft_procurement_and_signed_guard");
        return new(outcomes.ToArray(),redo,Make(Capture(),reordered));
    }
}
