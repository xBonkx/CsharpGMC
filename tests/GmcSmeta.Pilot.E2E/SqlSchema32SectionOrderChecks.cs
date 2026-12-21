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
        // A valid linked KP is structurally editable even though it remains
        // ineligible for ordinary financial writers. Its single-section tree
        // is not a reorder candidate.
        var linkedIdentity=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,linkedContract,ct),default));
        Check(linkedIdentity.AgreementId is not null && linkedIdentity.Kind=="kp","Linked KP structural identity missing.");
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
            var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,contract,ct);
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
        Check(command.MatchesReadbackScope(Capture()),"Own order readback lost exact structural scope.");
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
        Check(rename.MatchesReadbackScope(Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,roots[0].Id))),
            "Own rename readback lost exact structural scope.");
        Check(command.MatchesReadbackScope(Capture()),"Unrelated peer name invalidated order scope.");
        var inverse=command.CreateInverse(session,ack,Guid.NewGuid());
        var undone=Applied(inverse);
        Check(!rename.MatchesReadbackScope(Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,roots[0].Id))),
            "Peer order superseded the rename's native baseline but publication admitted it.");
        Check(Capture().Entries.SequenceEqual(original.Entries) &&
            Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,roots[0].Id)).Name=="peer retained name" &&
            Equals(SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,row)])[0].OriginalNote.Value,"peer note in reordered document"),
            "Inverse changed another field or lost exact noncontiguous order.");
        var redo=inverse.CreateInverse(session,undone,Guid.NewGuid());
        var redone=Applied(redo);
        Check(Capture().Entries.OrderBy(e=>e.Order).Select(e=>e.Id).SequenceEqual(reordered),"Redo failed.");
        Pass("s1_schema32_section_order_exact_own_history_preserves_name_and_note");

        // A historical empty (not NULL) name is valid native storage. The
        // regular prompt must repair it, and Undo must restore it exactly.
        var historicalId=roots[1].Id;
        SqlSectionRenameOriginal ReadHistorical()=>Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,historicalId));
        var retainedName=ReadHistorical().Name;
        void SeedHistoricalName(string name)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("UPDATE dbo.systems SET name=@name WHERE id=@id AND contract_id=@doc",conn,tx);
            seed.Parameters.Add("@name",SqlDbType.NVarChar,255).Value=name;
            seed.Parameters.Add("@id",SqlDbType.BigInt).Value=historicalId;
            seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            Check(seed.ExecuteNonQuery()==1,"Missing historical-name fixture.");
            tx.Commit();
        }
        try
        {
            foreach(var historicalName in new[]{"","  "})
            {
                SeedHistoricalName(historicalName);
                var historical=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                {
                    var document=EstimateReader.LoadSqlAsync(conn,contract,ct,tx,includeDiscount:true,captureNativeSectionOrders:true)
                        .GetAwaiter().GetResult();
                    var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,contract,ct);
                    return SqlSectionRenameOriginal.FromDisplayed(identity,document,checked((int)historicalId));
                },default));
                Check(historical.Name==historicalName && ReadHistorical().Name==historicalName,
                    "Historical name normalized before capture.");
                Refuse<ArgumentException>(()=>SqlSectionRenameCommand.CreateOwnedSchema32(nonce,historical,Guid.NewGuid(),session," "));
                var repair=SqlSectionRenameCommand.CreateOwnedSchema32(nonce,historical,Guid.NewGuid(),session,"repaired historical name");
                var repairAck=SqlWriteExecutor.Execute(cs,repair.Intent,repair);
                Check(SqlWriteReceipt.IsConfirmed(session,repair.Intent,repairAck) &&
                    repairAck.Receipt!.Changes.Single().Before.Equals(SqlWriteValue.From(historicalName)) &&
                    ReadHistorical().Name=="repaired historical name","Historical name repair lost exact original.");
                var repairUndo=repair.CreateInverse(session,repairAck,Guid.NewGuid());
                var repairUndoAck=SqlWriteExecutor.Execute(cs,repairUndo.Intent,repairUndo);
                Check(SqlWriteReceipt.IsConfirmed(session,repairUndo.Intent,repairUndoAck) &&
                    ReadHistorical().Name==historicalName,"Historical name Undo lost native empty/space value.");
                var repairRedo=repairUndo.CreateInverse(session,repairUndoAck,Guid.NewGuid());
                var repairRedoAck=SqlWriteExecutor.Execute(cs,repairRedo.Intent,repairRedo);
                Check(SqlWriteReceipt.IsConfirmed(session,repairRedo.Intent,repairRedoAck) &&
                    ReadHistorical().Name=="repaired historical name","Historical name Redo failed.");
            }
        }
        finally { SeedHistoricalName(retainedName); }
        Check(Capture().Entries.OrderBy(e=>e.Order).Select(e=>e.Id).SequenceEqual(reordered),
            "Historical name repair changed section ordering.");
        Pass("s1_schema32_section_historical_empty_name_exact_undo_redo");

        var stale=redo.CreateInverse(session,redone,Guid.NewGuid());
        var peerOrder=Make(Capture(),normal,peer);
        Applied(peerOrder);
        var before=Capture().Entries.ToArray();
        Check(Execute(stale).State==SqlWriteExecutionState.Rejected &&
            Capture().Entries.SequenceEqual(before),"Stale reorder partially overwrote peer order.");
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,stale.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            Execute(stale).State==SqlWriteExecutionState.ConfirmedFenced,"Stale reorder replayed.");
        Pass("s1_schema32_section_order_peer_overlap_refuses_whole_tree_and_fences");

        // Admit normally, then inject an audit trigger only within a rollback-only
        // owned transaction. Verify the adapter, not rejection by the outer guard.
        void AuditFault(ISqlWriteAdapter adapter,SqlWriteIntent intent,string body,string expectedError)
        {
            var prepared=SqlWriteExecutor.Prepare(intent,adapter);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                "Section audit fault requires a fresh admitted operation.");
            using var trigger=new SqlCommand("CREATE TRIGGER dbo.s1_fixture_section_after_audit ON dbo.change_log AFTER INSERT AS BEGIN SET NOCOUNT ON; "+body+" END;",conn,tx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=adapter.Apply(conn,tx,intent); }
            catch(Exception ex) when(ex.Message==expectedError) { refused=true; }
            finally { tx.Rollback(); }
            Check(refused,"Section adapter accepted audit mutation.");
        }
        var faultBasis=Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,roots[0].Id));
        var faultRename=SqlSectionRenameCommand.CreateOwnedSchema32(nonce,faultBasis,Guid.NewGuid(),session,"section fault target");
        var rootLiteral=roots[0].Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AuditFault(faultRename,faultRename.Intent,
            $"UPDATE dbo.systems SET name=N'section fault target ' WHERE id={rootLiteral} AND EXISTS(SELECT 1 FROM inserted WHERE entity=N'system' AND action=N'rename' AND entity_id={rootLiteral});",
            "Exact section rename readback failed.");
        Check(Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,roots[0].Id)).Name==faultBasis.Name,
            "Faulted rename changed native name.");
        var renameRetry=SqlWriteExecutor.Execute(cs,faultRename.Intent,faultRename);
        Check(SqlWriteReceipt.IsConfirmed(session,faultRename.Intent,renameRetry)&&!renameRetry.AlreadyRecorded,
            "Faulted rename left a receipt.");
        var renameUndo=faultRename.CreateInverse(session,renameRetry,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,renameUndo.Intent,SqlWriteExecutor.Execute(cs,renameUndo.Intent,renameUndo)),
            "Fault rename inverse failed.");

        var faultOrder=Make(Capture(),reordered);
        var changedTarget=faultOrder.Intent.Changes.First(c=>!c.Expected.Equals(c.Desired)).Target.Id;
        var changedLiteral=changedTarget.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AuditFault(faultOrder,faultOrder.Intent,
            $"UPDATE dbo.systems SET [order]=[order]+100 WHERE id={changedLiteral} AND EXISTS(SELECT 1 FROM inserted WHERE entity=N'system' AND action=N'reorder');",
            "Actual receipt does not match the exact submitted command.");
        Check(Capture().Entries.SequenceEqual(before),"Faulted reorder changed original tree.");
        // A structural dependency can change even if all order targets match.
        var childLiteral=children[0].Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var otherRootLiteral=roots[1].Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AuditFault(faultOrder,faultOrder.Intent,
            $"UPDATE dbo.systems SET parent_id={otherRootLiteral} WHERE id={childLiteral} AND EXISTS(SELECT 1 FROM inserted WHERE entity=N'system' AND action=N'reorder');",
            "Exact section order readback failed.");
        Check(Capture().Entries.SequenceEqual(before),"Faulted hierarchy proof changed original tree.");
        var orderRetry=Applied(faultOrder);
        Check(!orderRetry.AlreadyRecorded,"Faulted order left a receipt.");
        Applied(faultOrder.CreateInverse(session,orderRetry,Guid.NewGuid()));
        Check(Capture().Entries.SequenceEqual(before),"Faulted order inverse lost exact tree.");
        Pass("s1_schema32_section_rename_and_order_reject_post_audit_mutation");

        // Reparent an empty subsection in the existing valid linked KP. The
        // normal one-root linked fixture is restored before later scenarios.
        long linkedRoot, linkedTarget, linkedSub;
        var linkedTag="S1 reparent "+Guid.NewGuid().ToString("N");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                DECLARE @old bigint=(SELECT id FROM dbo.systems WHERE contract_id=@doc AND parent_id IS NULL);
                IF @old IS NULL THROW 51007,'Missing linked root',1;
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@doc,@tag,5000,N'',N'');
                DECLARE @target bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,parent_id,name,[order],heading,source_num)
                    VALUES(@doc,@old,@tag,5001,N'',N'');
                SELECT @old,@target,CONVERT(bigint,SCOPE_IDENTITY());
                """,conn,tx);
            seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=linkedContract;
            seed.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=linkedTag;
            using(var reader=seed.ExecuteReader())
            {
                Check(reader.Read(),"Missing linked reparent fixture.");
                linkedRoot=SqlInteger.ReadInt64(reader,0);
                linkedTarget=SqlInteger.ReadInt64(reader,1);
                linkedSub=SqlInteger.ReadInt64(reader,2);
                Check(!reader.Read()&&!reader.NextResult(),"Ambiguous linked reparent fixture.");
            }
            tx.Commit();
        }
        var linkedBasis=Capture(linkedContract);
        // Reject direct factory requests too: UI never offers these targets.
        Refuse<SqlWriteDependencyException>(()=>SqlSectionOrderCommand.CreateSubsectionMoveOwnedSchema32(
            nonce,linkedBasis,Guid.NewGuid(),session,Guid.NewGuid(),linkedSub,linkedSub,null,[]));
        Refuse<SqlWriteDependencyException>(()=>SqlSectionOrderCommand.CreateSubsectionMoveOwnedSchema32(
            nonce,linkedBasis,Guid.NewGuid(),session,Guid.NewGuid(),linkedSub,long.MaxValue,null,[]));
        Refuse<InvalidOperationException>(()=>SqlSectionOrderCommand.CreateSubsectionMoveOwnedSchema32(
            nonce,linkedBasis,Guid.NewGuid(),session,Guid.NewGuid(),linkedRoot,linkedTarget,null,[]));
        Check(Capture(linkedContract).Entries.SequenceEqual(linkedBasis.Entries),
            "Invalid reparent factory changed the original hierarchy.");
        SqlSectionOrderCommand Reparent(SqlSectionOrderOriginal basis,Guid owner,params SqlSectionOrderOriginal.Entry[] displayed)=>
            SqlSectionOrderCommand.CreateSubsectionMoveOwnedSchema32(nonce,basis,Guid.NewGuid(),
                owner,Guid.NewGuid(),linkedSub,linkedTarget,null,displayed);
        var reparent=Reparent(linkedBasis,session);
        var staleReparent=Reparent(linkedBasis,peer);
        var agreementFence=new SqlWriteScopePlan([
            new(new(SqlWriteEntity.Agreement,linkedBasis.Identity.AgreementId!.Value,
                SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)]);
        Check(reparent.PrepareScope(reparent.Intent).ConflictsWith(agreementFence) &&
            !reparent.PrepareScope(reparent.Intent).ConflictsWith(foreignNote.PrepareScope(foreignNote.Intent)),
            "Linked reparent lost its agreement fence or blocked independent document.");
        var subLiteral=linkedSub.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var linkedRootLiteral=linkedRoot.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AuditFault(reparent,reparent.Intent,
            $"UPDATE dbo.systems SET parent_id={linkedRootLiteral} WHERE id={subLiteral} AND EXISTS(SELECT 1 FROM inserted WHERE entity=N'system' AND action=N'move' AND entity_id={subLiteral});",
            "Exact section hierarchy readback failed.");
        Check(Capture(linkedContract).Entries.SequenceEqual(linkedBasis.Entries),
            "Faulted reparent changed linked tree.");
        var reparentAck=Applied(reparent);
        var movedLinked=Capture(linkedContract);
        Check(reparent.MatchesReadbackScope(movedLinked),"Own reparent readback lost exact structural scope.");
        Check(!reparentAck.AlreadyRecorded && reparentAck.Receipt!.Changes.Count==linkedBasis.Entries.Count+1 &&
            movedLinked.Identity==linkedBasis.Identity &&
            movedLinked.Entries.Single(e=>e.Id==linkedSub).ParentId==linkedTarget,
            "Linked subsection parent or exact receipt missing.");
        Check(Execute(staleReparent).State==SqlWriteExecutionState.Rejected &&
            Capture(linkedContract).Entries.SequenceEqual(movedLinked.Entries),
            "Stale linked reparent overwrote the new tree.");
        var undoReparent=reparent.CreateInverse(session,reparentAck,Guid.NewGuid());
        var undoReparentAck=Applied(undoReparent);
        var restoredLinked=Capture(linkedContract);
        Check(undoReparent.MatchesReadbackScope(restoredLinked) &&
            !reparent.MatchesReadbackScope(restoredLinked),
            "Peer parent change with the same membership was accepted as the old reparent.");
        Check(restoredLinked.Entries.SequenceEqual(linkedBasis.Entries),
            "Linked reparent inverse lost native parent or order.");
        var redoReparent=undoReparent.CreateInverse(session,undoReparentAck,Guid.NewGuid());
        var redoReparentAck=Applied(redoReparent);
        Check(Capture(linkedContract).Entries.SequenceEqual(movedLinked.Entries),
            "Linked reparent redo lost native parent or order.");
        Applied(redoReparent.CreateInverse(session,redoReparentAck,Guid.NewGuid()));
        Check(Capture(linkedContract).Entries.SequenceEqual(linkedBasis.Entries),
            "Linked reparent cleanup did not restore original tree.");
        long linkedPosition, linkedProcurement;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                INSERT dbo.positions(system_id,name,[order]) VALUES(@sub,@tag,0);
                DECLARE @position bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.procurement(position_id,stage) VALUES(@position,N'plan');
                SELECT @position,CONVERT(bigint,SCOPE_IDENTITY());
                """,conn,tx);
            seed.Parameters.Add("@sub",SqlDbType.BigInt).Value=linkedSub;
            seed.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=linkedTag;
            using(var reader=seed.ExecuteReader())
            {
                Check(reader.Read(),"Missing protected subsection fixture.");
                linkedPosition=SqlInteger.ReadInt64(reader,0);
                linkedProcurement=SqlInteger.ReadInt64(reader,1);
                Check(!reader.Read()&&!reader.NextResult(),"Ambiguous protected subsection fixture.");
            }
            tx.Commit();
        }
        var protectedBasis=Capture(linkedContract);
        var protectedReparent=Reparent(protectedBasis,session,new SqlSectionOrderOriginal.Entry(linkedPosition,null,0,null,false));
        Check(Execute(protectedReparent).State==SqlWriteExecutionState.Rejected &&
            Capture(linkedContract).Entries.SequenceEqual(protectedBasis.Entries),
            "Reparent admitted a subsection with linked procurement.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var remove=new SqlCommand("""
                DELETE dbo.procurement WHERE id=@procurement AND position_id=@position;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing linked procurement cleanup',1;
                DELETE dbo.positions WHERE id=@position AND system_id=@sub;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing linked position cleanup',1;
                """,conn,tx);
            remove.Parameters.Add("@procurement",SqlDbType.BigInt).Value=linkedProcurement;
            remove.Parameters.Add("@position",SqlDbType.BigInt).Value=linkedPosition;
            remove.Parameters.Add("@sub",SqlDbType.BigInt).Value=linkedSub;
            remove.ExecuteNonQuery();
            tx.Commit();
        }
        // Malformed cross-section component links must not silently change
        // financial grouping. Exercise both directions using the same two IDs.
        long localRoot, foreignRoot;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                INSERT dbo.positions(system_id,name,[order]) VALUES(@sub,@tag,0);
                DECLARE @local bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,[order],parent_id) VALUES(@target,@tag,0,@local);
                SELECT @local,CONVERT(bigint,SCOPE_IDENTITY());
                """,conn,tx);
            seed.Parameters.Add("@sub",SqlDbType.BigInt).Value=linkedSub;
            seed.Parameters.Add("@target",SqlDbType.BigInt).Value=linkedTarget;
            seed.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=linkedTag;
            using(var reader=seed.ExecuteReader())
            {
                Check(reader.Read(),"Missing cross-section component fixture.");
                localRoot=SqlInteger.ReadInt64(reader,0);
                foreignRoot=SqlInteger.ReadInt64(reader,1);
                Check(!reader.Read()&&!reader.NextResult(),"Ambiguous cross-section fixture.");
            }
            tx.Commit();
        }
        var crossBasis=Capture(linkedContract);
        var inbound=Reparent(crossBasis,session,new SqlSectionOrderOriginal.Entry(localRoot,null,0,null,false));
        Check(Execute(inbound).State==SqlWriteExecutionState.Rejected &&
            Capture(linkedContract).SameScope(crossBasis),
            "Reparent admitted a component attached from another section.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var reverse=new SqlCommand("""
                UPDATE dbo.positions SET parent_id=NULL WHERE id=@foreign AND parent_id=@local;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing inbound component',1;
                UPDATE dbo.positions SET parent_id=@foreign WHERE id=@local AND parent_id IS NULL;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing outbound component',1;
                """,conn,tx);
            reverse.Parameters.Add("@local",SqlDbType.BigInt).Value=localRoot;
            reverse.Parameters.Add("@foreign",SqlDbType.BigInt).Value=foreignRoot;
            reverse.ExecuteNonQuery();
            tx.Commit();
        }
        var outbound=Reparent(Capture(linkedContract),session,new SqlSectionOrderOriginal.Entry(localRoot,null,0,null,false));
        Check(Execute(outbound).State==SqlWriteExecutionState.Rejected &&
            Capture(linkedContract).SameScope(crossBasis),
            "Reparent admitted a component attached to another section.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var remove=new SqlCommand("""
                DELETE dbo.positions WHERE id=@local AND parent_id=@foreign;
                IF @@ROWCOUNT<>1 THROW 51007,'Outbound component changed after rejection',1;
                DELETE dbo.positions WHERE id=@foreign AND parent_id IS NULL;
                IF @@ROWCOUNT<>1 THROW 51007,'Foreign root changed after rejection',1;
                """,conn,tx);
            remove.Parameters.Add("@local",SqlDbType.BigInt).Value=localRoot;
            remove.Parameters.Add("@foreign",SqlDbType.BigInt).Value=foreignRoot;
            remove.ExecuteNonQuery();
            tx.Commit();
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var remove=new SqlCommand("""
                DELETE dbo.systems WHERE id=@sub AND contract_id=@doc AND name=@tag;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing linked subsection cleanup',1;
                DELETE dbo.systems WHERE id=@target AND contract_id=@doc AND name=@tag;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing linked root cleanup',1;
                """,conn,tx);
            remove.Parameters.Add("@doc",SqlDbType.BigInt).Value=linkedContract;
            remove.Parameters.Add("@sub",SqlDbType.BigInt).Value=linkedSub;
            remove.Parameters.Add("@target",SqlDbType.BigInt).Value=linkedTarget;
            remove.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=linkedTag;
            remove.ExecuteNonQuery();
            tx.Commit();
        }
        Pass("s1_schema32_subsection_reparent_exact_linked_owner_history_and_fault");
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
                SELECT @doc,@tag,1000+n,N'',N'' FROM numbers OPTION(MAXRECURSION 0);
                """,conn,tx);
            seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            seed.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=seedTag;
            seed.Parameters.Add("@count",SqlDbType.Int).Value=count;
            Check(seed.ExecuteNonQuery()==count,"Incomplete maximum section fixture.");
            tx.Commit();
        }
        var maximum=Capture();
        Check(!command.MatchesReadbackScope(maximum),"Superseded section membership admitted readback.");
        Check(maximum.Entries.Count==SqlSectionOrderOriginal.MaxSections,"Missing maximum section tree.");
        var childrenByRoot=maximum.Entries.ToLookup(e=>e.ParentId);
        var largeOrder=childrenByRoot[null].OrderByDescending(e=>e.Order).ThenByDescending(e=>e.Id)
            .SelectMany(root=>new[]{root}.Concat(childrenByRoot[root.Id].OrderBy(e=>e.Order).ThenBy(e=>e.Id)))
            .Select(e=>e.Id).ToArray();
        var large=Make(maximum,largeOrder);
        var largeScope=large.PrepareScope(large.Intent);
        Check(largeScope.Requests.Count==scope.Requests.Count &&
            largeScope.Requests.Count+2<=SqlWriteScopeLocks.MaxRequests &&
            large.Intent.Changes.Count>SqlScopedOrderWrite.InlineLimit &&
            largeScope.ConflictsWith(localNote.PrepareScope(localNote.Intent)) &&
            !largeScope.ConflictsWith(foreignNote.PrepareScope(foreignNote.Intent)),
            "Maximum section plan lost its bounded contract-local fence.");
        var peerRenameBasis=Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,roots[0].Id));
        var peerRename=SqlSectionRenameCommand.CreateOwnedSchema32(nonce,peerRenameBasis,Guid.NewGuid(),peer,"large tree peer name");
        Check(largeScope.ConflictsWith(peerRename.PrepareScope(peerRename.Intent)),
            "Maximum section plan lost the rename fence.");
        Check(SqlWriteReceipt.IsConfirmed(peer,peerRename.Intent,SqlWriteExecutor.Execute(cs,peerRename.Intent,peerRename)),
            "Peer rename on large tree failed.");
        // A conflict beyond the inline parameter budget must reject the
        // entire tree before any order is saved, including earlier rows.
        var late=maximum.Entries.Last();
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var drift=new SqlCommand("UPDATE dbo.systems SET [order]=@order WHERE contract_id=@doc AND id=@id",conn,tx);
            drift.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            drift.Parameters.Add("@id",SqlDbType.BigInt).Value=late.Id;
            drift.Parameters.Add("@order",SqlDbType.Int).Value=late.Order+1;
            Check(drift.ExecuteNonQuery()==1,"Missing late peer order drift.");
            tx.Commit();
        }
        var drifted=Capture();
        Check(Execute(large).State==SqlWriteExecutionState.Rejected &&
            Capture().Entries.SequenceEqual(drifted.Entries),"Large stale order partially overwrote peer.");
        // Restore only the deliberate test drift; a rejected operation ID
        // is not reused for the actual large reorder.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var restore=new SqlCommand("UPDATE dbo.systems SET [order]=@old WHERE contract_id=@doc AND id=@id AND [order]=@drift",conn,tx);
            restore.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            restore.Parameters.Add("@id",SqlDbType.BigInt).Value=late.Id;
            restore.Parameters.Add("@old",SqlDbType.Int).Value=late.Order;
            restore.Parameters.Add("@drift",SqlDbType.Int).Value=late.Order+1;
            Check(restore.ExecuteNonQuery()==1,"Missing late peer drift restoration.");
            tx.Commit();
        }
        large=Make(maximum,largeOrder);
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
        // The existing stage fixture has an unsigned parent, actual copied
        // sections/allocations, a locked stage and a computed remainder. Add
        // one empty sibling so the real parent order operation is nontrivial.
        var stagedParent=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT id FROM dbo.contracts WHERE name=N'S1 stage parent'",conn,tx);
            return checked((int)SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct)));
        },default));
        var stagedTag="S1 section stage "+Guid.NewGuid().ToString("N");
        long childAct;
        long childLine;
        long childPosition;
        long parentPosition;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("INSERT dbo.systems(contract_id,name,[order],heading,source_num) VALUES(@doc,@tag,99,N'',N'')",conn,tx);
            seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=stagedParent;
            seed.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=stagedTag;
            Check(seed.ExecuteNonQuery()==1,"Missing staged parent sibling.");
            // A signed act in the first stage reads its own copied rows.
            // Keep the act present throughout parent rename/order and inverse.
            using var seedAct=new SqlCommand("""
                DECLARE @stage bigint=(SELECT id FROM dbo.contracts WHERE stage_of=@doc AND stage_no=1);
                DECLARE @position bigint,@source bigint;
                SELECT TOP(1) @position=p.id,@source=p.stage_src
                    FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=@stage AND p.stage_src IS NOT NULL AND p.parent_id IS NULL ORDER BY p.id;
                IF @position IS NULL OR @source IS NULL THROW 51007,'Missing stage position for act',1;
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                    VALUES(@stage,N'S1 section child act','20261214','20261201','20261214',1);
                DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                    VALUES(@act,@position,1,17.5,0);
                SELECT @act,CONVERT(bigint,SCOPE_IDENTITY()),@position,@source;
                """,conn,tx);
            seedAct.Parameters.Add("@doc",SqlDbType.BigInt).Value=stagedParent;
            using(var reader=seedAct.ExecuteReader())
            {
                Check(reader.Read(),"Missing child act fixture.");
                childAct=SqlInteger.ReadInt64(reader,0);
                childLine=SqlInteger.ReadInt64(reader,1);
                childPosition=SqlInteger.ReadInt64(reader,2);
                parentPosition=SqlInteger.ReadInt64(reader,3);
            }
            tx.Commit();
        }
        string ChildEvidence()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT (SELECT (SELECT sy.* FROM dbo.systems sy JOIN dbo.contracts s ON s.id=sy.contract_id
                    WHERE s.stage_of=@doc ORDER BY sy.id FOR JSON PATH,INCLUDE_NULL_VALUES) sections,
                    (SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    JOIN dbo.contracts s ON s.id=sy.contract_id WHERE s.stage_of=@doc
                    ORDER BY p.id FOR JSON PATH,INCLUDE_NULL_VALUES) positions,
                    (SELECT s.* FROM dbo.contracts s WHERE s.stage_of=@doc
                    ORDER BY s.id FOR JSON PATH,INCLUDE_NULL_VALUES) contracts,
                    (SELECT a.* FROM dbo.acts a JOIN dbo.contracts s ON s.id=a.contract_id
                    WHERE s.stage_of=@doc ORDER BY a.id FOR JSON PATH,INCLUDE_NULL_VALUES) acts,
                    (SELECT al.*,sy.name AS print_section,sy.[order] AS print_order
                    FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
                    JOIN dbo.contracts s ON s.id=a.contract_id
                    JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE s.stage_of=@doc ORDER BY al.id FOR JSON PATH,INCLUDE_NULL_VALUES) act_lines
                FOR JSON PATH,INCLUDE_NULL_VALUES);
                """,conn,tx);
            cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=stagedParent;
            return (string)cmd.ExecuteScalar()!;
        },default));
        var stageEvidence=ChildEvidence();
        var stagedDisplay=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var document=EstimateReader.LoadSqlAsync(conn,stagedParent,ct,tx,includeDiscount:true,captureNativeSectionOrders:true)
                .GetAwaiter().GetResult();
            var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,stagedParent,ct);
            return (Document:document,Identity:identity,Order:SqlSectionOrderOriginal.FromDisplayed(identity,document));
        },default));
        var stagedBasis=stagedDisplay.Order;
        Check(stagedBasis.Entries.Count==2 && stagedBasis.Entries.All(e=>e.ParentId is null),"Unexpected staged parent tree.");
        var stagedSource=stagedBasis.Entries.OrderBy(e=>e.Order).First();
        var stagedRenameBasis=SqlSectionRenameOriginal.FromDisplayed(stagedDisplay.Identity,stagedDisplay.Document,checked((int)stagedSource.Id));
        var stagedRename=SqlSectionRenameCommand.CreateOwnedSchema32(nonce,stagedRenameBasis,Guid.NewGuid(),session,"S1 parent renamed only");
        var stagedRenameAck=SqlWriteExecutor.Execute(cs,stagedRename.Intent,stagedRename);
        Check(SqlWriteReceipt.IsConfirmed(session,stagedRename.Intent,stagedRenameAck) && ChildEvidence()==stageEvidence,
            "Parent rename changed linked stage data.");
        var stagedOrder=Make(stagedBasis,stagedBasis.Entries.OrderByDescending(e=>e.Order).Select(e=>e.Id));
        var stagedAck=Applied(stagedOrder);
        Check(ChildEvidence()==stageEvidence && Capture(stagedParent).Entries.OrderBy(e=>e.Order).First().Id!=stagedSource.Id,
            "Parent reorder changed linked stage data or did not move.");
        Applied(stagedOrder.CreateInverse(session,stagedAck,Guid.NewGuid()));
        var stagedRenameUndo=stagedRename.CreateInverse(session,stagedRenameAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,stagedRenameUndo.Intent,SqlWriteExecutor.Execute(cs,stagedRenameUndo.Intent,stagedRenameUndo))
            && Capture(stagedParent).Entries.SequenceEqual(stagedBasis.Entries) && ChildEvidence()==stageEvidence,
            "Own parent history changed stage children or lost native order.");
        // A child act that suddenly points to a source position must reject
        // a prepared parent reorder; do not adopt the malformed dependency.
        var staleParent=Make(Capture(stagedParent),stagedBasis.Entries.OrderByDescending(e=>e.Order).Select(e=>e.Id));
        void PointChildActTo(long position)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            // The owned fixture temporarily introduces malformed ownership
            // to verify the transaction's fail-closed read; never production.
            using var cmd=new SqlCommand("UPDATE dbo.act_lines SET position_id=@position WHERE id=@line AND act_id=@act",conn,tx);
            cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=position;
            cmd.Parameters.Add("@line",SqlDbType.BigInt).Value=childLine;
            cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=childAct;
            Check(cmd.ExecuteNonQuery()==1,"Missing child act line fixture.");
            tx.Commit();
        }
        PointChildActTo(parentPosition);
        Refuse<SqlWriteDependencyException>(()=>Capture(stagedParent));
        Check(Execute(staleParent).State==SqlWriteExecutionState.Rejected,
            "Parent reorder accepted cross-owner act reference.");
        PointChildActTo(childPosition);
        Check(Capture(stagedParent).Entries.SequenceEqual(stagedBasis.Entries) &&
            ChildEvidence()==stageEvidence,"Rejected parent reorder changed local or signed child data.");
        // Open a real normal stage, not the automatic remainder. Its copied
        // sections keep exact source IDs, while its own names/order are editable.
        int stageDoc;
        long copied;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                DECLARE @stage bigint=(SELECT id FROM dbo.contracts WHERE stage_of=@doc AND stage_no=2);
                INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                    SELECT @stage,name,[order],heading,source_num,id FROM dbo.systems WHERE contract_id=@doc AND name=@tag;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing linked sibling fixture',1;
                SELECT @stage,CONVERT(bigint,SCOPE_IDENTITY());
                """,conn,tx);
            seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=stagedParent;
            seed.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=stagedTag;
            using(var reader=seed.ExecuteReader())
            {
                Check(reader.Read(),"Missing stage sibling.");
                stageDoc=checked((int)SqlInteger.ReadInt64(reader,0));
                copied=SqlInteger.ReadInt64(reader,1);
            }
            tx.Commit();
        }
        var stageBefore=ChildEvidence();
        var stageDisplay=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var document=EstimateReader.LoadSqlAsync(conn,stageDoc,ct,tx,includeDiscount:true,captureNativeSectionOrders:true)
                .GetAwaiter().GetResult();
            var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,stageDoc,ct);
            return (Document:document,Identity:identity,Order:SqlSectionOrderOriginal.FromDisplayed(identity,document));
        },default));
        Check(stageDisplay.Identity.StageOf==stagedParent && stageDisplay.Order.Entries.Count==2 &&
            stageDisplay.Order.Entries.All(e=>e.StageSource is not null),"Stage source evidence missing.");
        var copyRename=SqlSectionRenameCommand.CreateOwnedSchema32(nonce,
            SqlSectionRenameOriginal.FromDisplayed(stageDisplay.Identity,stageDisplay.Document,checked((int)copied)),
            Guid.NewGuid(),session,"S1 stage-local section");
        var copyAck=SqlWriteExecutor.Execute(cs,copyRename.Intent,copyRename);
        Check(SqlWriteReceipt.IsConfirmed(session,copyRename.Intent,copyAck),"Stage-local rename failed.");
        var copyOrder=Make(stageDisplay.Order,stageDisplay.Order.Entries.OrderByDescending(e=>e.Order).Select(e=>e.Id));
        var orderAck=Applied(copyOrder);
        Check(Capture(stageDoc).Entries.First(e=>e.Id==copied).Order==0 &&
            Capture(stagedParent).Entries.SequenceEqual(stagedBasis.Entries),"Stage-local order changed parent.");
        Applied(copyOrder.CreateInverse(session,orderAck,Guid.NewGuid()));
        var copyUndo=copyRename.CreateInverse(session,copyAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,copyUndo.Intent,SqlWriteExecutor.Execute(cs,copyUndo.Intent,copyUndo)) &&
            ChildEvidence()==stageBefore,"Stage own history changed linked rows.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var drift=new SqlCommand("UPDATE dbo.systems SET stage_sys_src=NULL WHERE id=@id AND contract_id=@stage",conn,tx);
            drift.Parameters.Add("@id",SqlDbType.BigInt).Value=copied;
            drift.Parameters.Add("@stage",SqlDbType.BigInt).Value=stageDoc;
            Check(drift.ExecuteNonQuery()==1,"Missing stage source drift.");
            tx.Commit();
        }
        Check(Execute(Make(stageDisplay.Order,stageDisplay.Order.Entries.OrderByDescending(e=>e.Order).Select(e=>e.Id))).State
            ==SqlWriteExecutionState.Rejected,"Stale stage source silently rebased.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var removeAct=new SqlCommand("DELETE dbo.act_lines WHERE act_id=@act; DELETE dbo.acts WHERE id=@act",conn,tx);
            removeAct.Parameters.Add("@act",SqlDbType.BigInt).Value=childAct;
            Check(removeAct.ExecuteNonQuery()==2,"Missing child act cleanup.");
            using var cleanup=new SqlCommand("DELETE dbo.systems WHERE id=@copy AND contract_id=@stage; DELETE dbo.systems WHERE contract_id=@doc AND name=@tag",conn,tx);
            cleanup.Parameters.Add("@copy",SqlDbType.BigInt).Value=copied;
            cleanup.Parameters.Add("@stage",SqlDbType.BigInt).Value=stageDoc;
            cleanup.Parameters.Add("@doc",SqlDbType.BigInt).Value=stagedParent;
            cleanup.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=stagedTag;
            Check(cleanup.ExecuteNonQuery()==2,"Missing staged sibling cleanup.");
            tx.Commit();
        }
        Pass("s1_schema32_parent_section_rename_order_history_preserve_linked_stage_rows_and_signed_child_act");
        Pass("s1_schema32_stage_section_order_rename_preserve_parent_and_source_identity");
        // Exercise the same native UI originals for a legal main document
        // with a draft KS line, then restore the isolated fixture identity.
        var ordinary=Capture();
        long agreement;
        long draftAct;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                INSERT dbo.agreements(object_id,number) SELECT object_id,number FROM dbo.contracts WHERE id=@doc;
                DECLARE @agreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
                UPDATE dbo.contracts SET kind=N'main',form=N'R4',agreement_id=@agreement WHERE id=@doc;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing legal section fixture',1;
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                    VALUES(@doc,N'S1 section draft','20261214','20261201','20261214',0);
                DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price) VALUES(@act,@row,1,17.5,0);
                SELECT @agreement,@act;
                """,conn,tx);
            seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            seed.Parameters.Add("@row",SqlDbType.BigInt).Value=row;
            using(var reader=seed.ExecuteReader())
            {
                Check(reader.Read(),"Missing legal identity fixture.");
                agreement=SqlInteger.ReadInt64(reader,0);
                draftAct=SqlInteger.ReadInt64(reader,1);
            }
            tx.Commit();
        }
        string ActEvidence()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT (SELECT a.*, (SELECT al.* FROM dbo.act_lines al WHERE al.act_id=a.id
                    ORDER BY al.id FOR JSON PATH,INCLUDE_NULL_VALUES) lines
                    FROM dbo.acts a WHERE a.id=@act FOR JSON PATH,INCLUDE_NULL_VALUES);
                """,conn,tx);
            cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=draftAct;
            return (string)SqlReadCancellation.Scalar(cmd,ct)!;
        },default));
        var actEvidence=ActEvidence();
        var legal=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var document=EstimateReader.LoadSqlAsync(conn,contract,ct,tx,includeDiscount:true,captureNativeSectionOrders:true)
                .GetAwaiter().GetResult();
            var identity=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,contract,ct);
            return (Document:document,Identity:identity,Order:SqlSectionOrderOriginal.FromDisplayed(identity,document));
        },default));
        Check(legal.Identity.AgreementId==agreement && legal.Identity.Kind=="main" && legal.Identity.Form=="R4","Legal special-form identity missing.");
        var legalRename=SqlSectionRenameCommand.CreateOwnedSchema32(nonce,
            SqlSectionRenameOriginal.FromDisplayed(legal.Identity,legal.Document,checked((int)roots[0].Id)),
            Guid.NewGuid(),session,"S1 legal section");
        var legalRenameAck=SqlWriteExecutor.Execute(cs,legalRename.Intent,legalRename);
        Check(SqlWriteReceipt.IsConfirmed(session,legalRename.Intent,legalRenameAck),"Legal rename failed.");
        var legalOrder=Make(legal.Order,reordered);
        var legalAck=Applied(legalOrder);
        Check(Capture().Entries.OrderBy(e=>e.Order).Select(e=>e.Id).SequenceEqual(reordered) &&
            ActEvidence()==actEvidence,"Legal order changed draft act or did not reorder.");
        Applied(legalOrder.CreateInverse(session,legalAck,Guid.NewGuid()));
        var legalUndo=legalRename.CreateInverse(session,legalRenameAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,legalUndo.Intent,SqlWriteExecutor.Execute(cs,legalUndo.Intent,legalUndo))
            && Capture().Entries.SequenceEqual(ordinary.Entries) && ActEvidence()==actEvidence,
            "Legal inverse changed draft act or lost order.");
        var signedStale=Make(Capture(),reordered);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var sign=new SqlCommand("UPDATE dbo.acts SET signed=1 WHERE id=@act",conn,tx);
            sign.Parameters.Add("@act",SqlDbType.BigInt).Value=draftAct;
            Check(sign.ExecuteNonQuery()==1,"Missing signed guard fixture.");
            tx.Commit();
        }
        Refuse<SqlWriteDependencyException>(()=>Capture());
        Check(Execute(signedStale).State==SqlWriteExecutionState.Rejected,"Order accepted after act signature.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var cleanup=new SqlCommand("""
                DELETE dbo.act_lines WHERE act_id=@act;
                DELETE dbo.acts WHERE id=@act;
                UPDATE dbo.contracts SET kind=N'kp',form=@form,agreement_id=NULL WHERE id=@doc;
                DELETE dbo.agreements WHERE id=@agreement;
                """,conn,tx);
            cleanup.Parameters.Add("@act",SqlDbType.BigInt).Value=draftAct;
            cleanup.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            cleanup.Parameters.Add("@form",SqlDbType.NVarChar,32).Value=ordinary.Identity.Form;
            cleanup.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreement;
            cleanup.ExecuteNonQuery();
            tx.Commit();
        }
        Check(Capture().Entries.SequenceEqual(ordinary.Entries),"Legal fixture cleanup changed ordinary order.");
        Pass("s1_schema32_legal_section_rename_order_draft_act_preservation_signed_guard");
        return new(outcomes.ToArray(),redo,Make(Capture(),reordered));
    }
}
