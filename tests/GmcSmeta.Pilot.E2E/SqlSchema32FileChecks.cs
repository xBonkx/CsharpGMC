using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>Owned synthetic file evidence. Legal PDFs are real local copies;
/// technical attachment registration is metadata-only (no UNC access).
/// The runner retains the synthetic database and evidence directory.</summary>
internal static class SqlSchema32FileChecks
{
    internal sealed record Fixture(long ObjectId,long TechnicalObjectId,long FirstContract,long SecondContract,long ArchivedContract,long ArchiveControlContract,string Root)
    {
        internal long Agreement { get; private set; }
        internal long OtherAgreement { get; private set; }

        internal void SeedAgreements(SqlConnection conn,SqlTransaction tx)
        {
            using var cmd=new SqlCommand("""
                SET NOCOUNT ON;
                INSERT dbo.agreements(object_id,number) OUTPUT INSERTED.id
                    VALUES(@object,N'S1 file agreement');
                INSERT dbo.agreements(object_id,number) OUTPUT INSERTED.id
                    VALUES(@object,N'S1 file peer');
                """,conn,tx);
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=ObjectId;
            using var reader=cmd.ExecuteReader();
            Check(reader.Read(),"Missing file agreement.");
            Agreement=SqlInteger.ReadInt64(reader,0);
            Check(!reader.Read() && reader.NextResult() && reader.Read(),"Missing peer file agreement.");
            OtherAgreement=SqlInteger.ReadInt64(reader,0);
            Check(!reader.Read() && !reader.NextResult(),"Unexpected file fixture rows.");
        }
    }

    internal sealed record Result(string[] Outcomes,SqlAgreementPdfRegisterCommand Confirmed,SqlAgreementPdfRegisterCommand Delayed);

    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }

    internal static Fixture SeedBeforeSchema32(string cs,string nonce,SqlConnection conn)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            tx.Rollback();
        }
        var root=Path.Combine(Path.GetTempPath(),"GmcSmetaS1Pdf_"+nonce);
        if(Directory.Exists(root)) throw new InvalidOperationException("Synthetic PDF evidence already exists.");
        Directory.CreateDirectory(root);
        Console.WriteLine("Synthetic PDF evidence: "+root);
        string Rev()=>SqlServerDatabase.Revision(conn);
        var obj=SqlServerWorkspace.CreateObject(cs,new ObjectProperties("Synthetic legal PDF",Folder:root),Rev());
        var technical=SqlServerWorkspace.CreateObject(cs,new ObjectProperties("Synthetic attachment metadata",
            Folder:@"\\s1-fixture.invalid\never-open"),Rev());
        long Doc(string name)=>SqlServerWorkspace.CreateEmptyContract(cs,technical,
            new("kp",name,"13.12.2026",name,null,null),Rev());
        var first=Doc("S1 file A");
        var second=Doc("S1 file B");
        var archived=Doc("S1 attachment archive");
        var archiveControl=Doc("S1 attachment active control");
        // Seed the same metadata for the archived and active comparison owners
        // before installing the scoped schema. The synthetic UNC is never opened.
        var objectFolder=SqlServerWorkspace.ReadObject(conn,technical).Folder;
        foreach (var contract in new[] { archived, archiveControl })
        {
            var folder=SqlServerAttachments.StorageFolder(cs,contract,objectFolder);
            SqlServerAttachments.Register(cs,contract,
                [new("archive.pdf",Path.Combine(folder,"archive.pdf"),12)],true,Rev());
        }
        Check(SqlServerWorkspace.SetKpArchived(cs,archived,true,Rev()),"Archived attachment fixture was not archived.");
        return new(obj,technical,first,second,archived,archiveControl,root);
    }

    // A read-only native proof, shared by the default suite and the dedicated
    // opt-in profile. The commands below are constructed, never dispatched.
    internal static string RunArchivedReadOnly(string cs,string nonce,Fixture fixture,bool requireEmptyJournal=false)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var owner=Guid.NewGuid();
        T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlServerAttachments.ScopedSnapshot Attach(long contract)=>
            Await(SqlServerAttachments.CaptureOwnedSchema32Async(cs,nonce,contract));
        long JournalCount()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
            var count=SqlInteger.RequireInt64(cmd.ExecuteScalar()??throw new InvalidOperationException("Missing native journal count."));
            tx.Commit();
            return count;
        }
        var before=JournalCount();
        var archive=Attach(fixture.ArchivedContract);
        var active=Attach(fixture.ArchiveControlContract);
        var archivedEntry=archive.Entries.Single();
        var activeEntry=active.Entries.Single();
        Check((!requireEmptyJournal || before==0) && !active.Archived && archive.Archived &&
            archive.ObjectId==fixture.TechnicalObjectId && archive.ObjectId==active.ObjectId &&
            archive.ContractId!=active.ContractId && archivedEntry.Id!=activeEntry.Id &&
            archivedEntry.Name==activeEntry.Name && archivedEntry.Size==activeEntry.Size &&
            archivedEntry.Role==activeEntry.Role && archivedEntry.IsPrimary==activeEntry.IsPrimary &&
            archivedEntry.Role=="signed_contract" && archivedEntry.IsPrimary,
            "Archived КП owner must stay readable but not editable even in an active object.");
        var chosen=Await(SqlServerAttachments.CaptureOpenSelectionOwnedSchema32Async(cs,nonce,
            archive.ContractId,archive,archivedEntry.Id,true));
        Check(chosen.Archived && chosen.Entries.SequenceEqual(archive.Entries),
            "Signed-file selection lost the archived owner or the exact attachment.");
        SqlAttachmentRegisterCommand Register(SqlServerAttachments.ScopedSnapshot original)
        {
            var folder=SqlServerAttachments.StorageFolder(cs,original.ContractId,original.Folder);
            return SqlAttachmentRegisterCommand.CreateOwnedSchema32(cs,nonce,original,
                [new("probe.pdf",Path.Combine(folder,"probe.pdf"),12)],true,Guid.NewGuid(),owner);
        }
        SqlAttachmentMetadataCommand Delete(SqlServerAttachments.ScopedSnapshot original,long id) =>
            SqlAttachmentMetadataCommand.CreateDelete(cs,nonce,original,[id],Guid.NewGuid(),owner);
        SqlAttachmentMetadataCommand Unmark(SqlServerAttachments.ScopedSnapshot original,long id) =>
            SqlAttachmentMetadataCommand.CreateRole(cs,nonce,original,id,false,false,Guid.NewGuid(),owner);
        // Same disabled-by-default executor manifest as the ordinary file
        // suite before its opt-in. Creation must nevertheless work for the
        // active owner and fail on the archived owner, before any dispatch.
        Check(Register(active).Intent.Changes.Count>0 && Delete(active,activeEntry.Id).Intent.Changes.Count>0 &&
            Unmark(active,activeEntry.Id).Intent.Changes.Count>0,"Active comparison owner cannot construct equivalent commands.");
        void RejectArchived(Action create)
        {
            var rejected=false;
            try { create(); }
            catch(SqlWriteDependencyException) { rejected=true; }
            Check(rejected,"Archived attachment admitted a modifying command.");
        }
        RejectArchived(()=>Register(archive));
        RejectArchived(()=>Delete(archive,archivedEntry.Id));
        RejectArchived(()=>Unmark(archive,archivedEntry.Id));
        var archivedAfter=Attach(archive.ContractId);
        var activeAfter=Attach(active.ContractId);
        var after=JournalCount();
        Check(archivedAfter.Archived && !activeAfter.Archived &&
            archivedAfter.Entries.SequenceEqual(archive.Entries) && activeAfter.Entries.SequenceEqual(active.Entries) &&
            after==before,"Archive comparison changed its lists or journal.");
        Console.WriteLine($"ARCHIVED_ATTACHMENT_READONLY archived_owner={archive.ContractId} active_owner={active.ContractId} " +
            $"active_commands=3 archived_refusals=3 exact_selected_file={archivedEntry.Id} journal={before}->{after} native_dispatches=0");
        const string result="s1_schema32_attachment_archived_kp_readable_exact_pdf_selection_mutations_refused";
        Console.WriteLine("PASS "+result);
        return result;
    }

    internal static Result Run(string cs,string nonce,Guid session,Guid peer,Fixture fixture)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var outcomes=new List<string>();
        void Pass(string name){outcomes.Add(name);Console.WriteLine("PASS "+name);}
        T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlServerAttachments.ScopedSnapshot Attach(long contract)=>
            Await(SqlServerAttachments.CaptureOwnedSchema32Async(cs,nonce,contract));
        SqlServerAgreementFiles.ScopedHistory History(long agreement)=>
            Await(SqlServerAgreementFiles.CaptureOwnedHistoryAsync(cs,nonce,fixture.ObjectId,agreement));
        SqlServerWorkspace.AgreementCardSnapshot Card(long agreement)=>
            Await(SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(cs,nonce,checked((int)fixture.ObjectId),agreement));
        SqlWriteExecutionResult Execute(SqlWriteIntent intent,ISqlWriteAdapter adapter)=>SqlWriteExecutor.Execute(cs,intent,adapter);
        SqlWriteExecutionResult Applied(SqlWriteIntent intent,ISqlWriteAdapter adapter)
        {
            var result=Execute(intent,adapter);
            Check(SqlWriteReceipt.IsConfirmed(intent.ClientSessionId,intent,result),
                "File write failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }

        SqlAttachmentRegisterCommand Register(SqlServerAttachments.ScopedSnapshot original,Guid owner,params string[] names)
        {
            var folder=SqlServerAttachments.StorageFolder(cs,original.ContractId,original.Folder);
            var files=names.Select(name=>new SqlServerAttachments.NewFile(name,Path.Combine(folder,name),12L)).ToArray();
            return SqlAttachmentRegisterCommand.CreateOwnedSchema32(cs,nonce,original,files,true,Guid.NewGuid(),owner);
        }
        var first=Attach(fixture.FirstContract);
        var second=Attach(fixture.SecondContract);
        outcomes.Add(RunArchivedReadOnly(cs,nonce,fixture));
        Check(!first.Archived && !second.Archived && first.Entries.Count==0 && second.Entries.Count==0 && first.ObjectId==fixture.TechnicalObjectId,
            "Unexpected attachment fixture.");
        var disabled=Register(first,session,"a.pdf");
        Check(Execute(disabled.Intent,disabled).State==SqlWriteExecutionState.Rejected,
            "Disabled attachment kind executed.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("""
                UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE protocol_version=2 AND enabled=0
                AND kind IN (@register,@metadata,@pdf);
                """,conn,tx);
            enable.Parameters.Add("@register",SqlDbType.NVarChar,64).Value=SqlAttachmentRegisterCommand.FixtureKind;
            enable.Parameters.Add("@metadata",SqlDbType.NVarChar,64).Value=SqlAttachmentMetadataCommand.FixtureKind;
            enable.Parameters.Add("@pdf",SqlDbType.NVarChar,64).Value=SqlAgreementPdfRegisterCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==3,"Missing file fixture admissions.");
            tx.Commit();
        }
        var tagDraft=new SqlServerWorkspaceNavigation.TagEntry(0,"","S1 tag proof "+nonce,"{}","test",0,0);
        SqlTagUpdateCommand NewTag() => SqlTagUpdateCommand.CreateNew(nonce,
            Await(SqlTagUpdateCommand.CaptureOwnedSchema32Async(cs,nonce)).Cursor,tagDraft,Guid.NewGuid(),session);
        void SetTagAdmission(bool enabled)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("""
                UPDATE dbo.gmc_write_adapters SET enabled=@enabled
                WHERE protocol_version=2 AND kind=@tag AND enabled<>@enabled;
                """,conn,tx);
            enable.Parameters.Add("@enabled",SqlDbType.Bit).Value=enabled;
            enable.Parameters.Add("@tag",SqlDbType.NVarChar,64).Value=SqlTagUpdateCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Unexpected tag fixture admission.");
            tx.Commit();
        }
        var disabledTag=NewTag();
        Check(Execute(disabledTag.Intent,disabledTag).State==SqlWriteExecutionState.Rejected,
            "Disabled tag fixture adapter executed.");
        var noIdentitySlot=Register(first,session,"without-slot.pdf");
        Check(Execute(noIdentitySlot.Intent,noIdentitySlot).State==SqlWriteExecutionState.Rejected &&
              Attach(fixture.FirstContract).Entries.Count==0,
            "An old fixture without generated identity support accepted new registration.");
        SetTagAdmission(true);
        try
        {
            var unsupported=NewTag();
            var rejected=Execute(unsupported.Intent,unsupported);
            Check(rejected.State==SqlWriteExecutionState.Rejected && rejected.SqlErrorNumber==51006 &&
                !Await(SqlTagUpdateCommand.CaptureOwnedSchema32Async(cs,nonce)).Rows.Any(r=>r.Name==tagDraft.Name),
                "Tag create on an old fixture must reject without inserting a tag.");
        }
        finally { SetTagAdmission(false); }
        using (var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using (var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var identity=new SqlCommand(SqlWriteGeneratedIds.FixtureColumnDdl,conn,tx);
            identity.ExecuteNonQuery();
            tx.Commit();
        }
        SetTagAdmission(true);
        try
        {
            var tag=NewTag();
            var ack=Applied(tag.Intent,tag);
            var direct=Await(tag.CaptureReadbackAsync(cs,ack));
            var proof=ack.Receipt?.GeneratedIdentity ??
                throw new InvalidOperationException("Missing direct tag creation proof.");
            var native=SqlTagCreationIdentity.Decode(proof,tag.Intent,nonce) ??
                throw new InvalidOperationException("Invalid direct tag creation proof.");
            var recoveredTag=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,tag.Intent);
            var readback=Await(tag.CaptureReadbackAsync(cs,recoveredTag));
            Check(recoveredTag.Receipt is { GeneratedIdentity:null } &&
                tag.AssessReadback(direct,ack)==(true,(long?)native.Id) &&
                tag.AssessReadback(readback,recoveredTag)==(true,(long?)native.Id) &&
                readback.Rows.Single(r=>r.Id==native.Id).Key==native.Key,
                "Tag journal-only reconciliation did not recover its exact native ID and key.");
            Pass("s1_schema32_tag_create_generated_identity_requires_opt_in_and_recovers_exact_key");

            var created = readback.Rows.Single(r => r.Id == native.Id);
            const string note = "ordinary tag update ";
            var update = SqlTagUpdateCommand.Create(nonce,readback.Cursor,created,created with { Note=note },
                Guid.NewGuid(),session);
            Applied(update.Intent,update);
            var updated = SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,update.Intent);
            var updatedSnapshot = Await(update.CaptureReadbackAsync(cs,updated));
            var current = updatedSnapshot.Rows.Single(r => r.Id == native.Id);
            Check(update.AssessReadback(updatedSnapshot,updated)==(true,(long?)native.Id) && current.Note==note,
                "Tag update did not persist the exact note on its original ID.");

            var unchanged = SqlTagUpdateCommand.Create(nonce,updatedSnapshot.Cursor,current,current,Guid.NewGuid(),session);
            var unchangedAck = Applied(unchanged.Intent,unchanged);
            var unchangedSnapshot = Await(unchanged.CaptureReadbackAsync(cs,unchangedAck));
            Check(unchanged.AssessReadback(unchangedSnapshot,unchangedAck)==(true,(long?)native.Id),
                "No-op tag write did not retain the exact tag on its original ID.");

            var beforeDelete = Await(SqlTagUpdateCommand.CaptureDeleteOwnedSchema32Async(cs,nonce,
                unchangedSnapshot.Cursor,unchangedSnapshot.Rows.Single(r=>r.Id==native.Id)));
            var tagDelete = SqlTagUpdateCommand.CreateDelete(nonce,beforeDelete,Guid.NewGuid(),session);
            Applied(tagDelete.Intent,tagDelete);
            var deleted = SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,tagDelete.Intent);
            var deletedSnapshot = Await(tagDelete.CaptureReadbackAsync(cs,deleted));
            Check(tagDelete.AssessReadback(deletedSnapshot,deleted)==(true,null) &&
                !deletedSnapshot.Rows.Any(r=>r.Id==native.Id || r.Key==native.Key),
                "Tag delete did not establish exact absence of the created row and key.");
            Pass("s1_schema32_tag_update_noop_delete_verify_exact_native_lifecycle");
        }
        finally { SetTagAdmission(false); }
        var register=Register(first,session,"a.pdf","b.pdf");
        var foreign=Register(second,peer,"a.pdf","b.pdf");
        Check(!register.PrepareScope(register.Intent).ConflictsWith(foreign.PrepareScope(foreign.Intent)),
            "Independent attachment logical scopes overlap.");
        var attachmentAck=Applied(register.Intent,register);
        Applied(foreign.Intent,foreign);
        SqlServerAttachments.ScopedSnapshot RegistrationReadback(SqlWriteExecutionResult result) =>
            Await(SqlServerAttachments.CaptureOwnedSchema32Async(cs, nonce, fixture.FirstContract,
                registration: (register, result)));
        var before=RegistrationReadback(attachmentAck);
        Check(register.MatchesReadback(before,attachmentAck),"Registered metadata not visible in readback.");
        var recoveredRegistration=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,register.Intent);
        Check(register.MatchesReadback(RegistrationReadback(recoveredRegistration),recoveredRegistration),
            "Journal-only reconciliation cannot prove the generated IDs.");
        var sameMetadataForeign=before with { Entries=before.Entries.Select(row => row with { Id = row.Id + 1_000_000 }).ToArray() };
        Check(!register.MatchesReadback(sameMetadataForeign,recoveredRegistration),
            "Foreign IDs at identical paths and metadata confirmed the registration.");
        Check(before.Entries.Count==2 && before.Entries.Single(x=>x.Name=="a.pdf").IsPrimary &&
            !before.Entries.Single(x=>x.Name=="b.pdf").IsPrimary,"Incorrect registered PDF primary.");
        // Real SQL independence gate: keep the first registration's actual
        // DML and range locks uncommitted; a different document's metadata
        // update must finish while those locks are still held. Record terminal
        // evidence inside the held transaction and roll back unconditionally.
        var held=Register(before,session,"held.pdf");
        var peerBefore=Attach(fixture.SecondContract);
        var peerRow=peerBefore.Entries.Single(x=>x.Name=="b.pdf");
        var peerEdit=SqlAttachmentMetadataCommand.CreateRole(cs,nonce,peerBefore,peerRow.Id,
            false,false,Guid.NewGuid(),peer);
        Task<SqlWriteExecutionResult> peerTask;
        bool completedWhileHeld;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var prepared=SqlWriteExecutor.Prepare(held.Intent,held);
                var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,held.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                Check(prior.State==SqlWriteJournalState.NotRecorded,"Unexpected held file evidence.");
                held.Validate(conn,tx,held.Intent);
                var provisional=held.Apply(conn,tx,held.Intent);
                SqlWriteReceiptStore.Record(conn,tx,held.Intent,provisional);
                peerTask=Task.Run(()=>Execute(peerEdit.Intent,peerEdit));
                completedWhileHeld=Task.WhenAny(peerTask,Task.Delay(TimeSpan.FromSeconds(20)))
                    .GetAwaiter().GetResult()==peerTask;
            }
            finally
            {
                tx.Rollback();
                SqlWriteProtocolAdmission.Clear(conn);
            }
        }
        // Drain even on a timeout; no detached test SQL worker.
        var peerResult=Await(peerTask);
        Check(completedWhileHeld && SqlWriteReceipt.IsConfirmed(peer,peerEdit.Intent,peerResult),
            "Independent attachment write blocked by held registration: "+peerResult.ErrorType+"/"+peerResult.SqlErrorNumber);
        Check(Attach(fixture.FirstContract).Entries.SequenceEqual(before.Entries) &&
            Attach(fixture.SecondContract).Entries.Single(x=>x.Id==peerRow.Id).Role=="",
            "Held registration rollback or independent metadata write lost exact state.");
        var rolledBack=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,held.Intent);
        Check(rolledBack.State==SqlWriteExecutionState.ConfirmedFenced && rolledBack.Receipt is null,
            "Rolled-back generated identity was mistaken for committed evidence.");
        Pass("s1_schema32_attachment_physical_independent_write_while_registration_uncommitted");
        var duplicate=Register(before,peer,"a.pdf");
        Check(Execute(duplicate.Intent,duplicate).State==SqlWriteExecutionState.Rejected &&
            Attach(fixture.FirstContract).Entries.SequenceEqual(before.Entries),"Duplicate path changed rows.");
        var a=before.Entries.Single(x=>x.Name=="a.pdf");
        var b=before.Entries.Single(x=>x.Name=="b.pdf");
        var stale=SqlAttachmentMetadataCommand.CreateRole(cs,nonce,before,a.Id,false,false,Guid.NewGuid(),session);
        var promote=SqlAttachmentMetadataCommand.CreateRole(cs,nonce,before,b.Id,true,true,Guid.NewGuid(),peer);
        var unmarkFault=SqlAttachmentMetadataCommand.CreateRole(cs,nonce,before,a.Id,false,false,Guid.NewGuid(),session);
        foreach (var (faultedRole, assignment) in new[] { (promote, "is_primary=1"), (unmarkFault, "role=N' '") })
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            var refused=false;
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var prepared=SqlWriteExecutor.Prepare(faultedRole.Intent,faultedRole);
                var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,faultedRole.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                Check(prior.State==SqlWriteJournalState.NotRecorded,"Attachment role fault requires a fresh intent.");
                faultedRole.Validate(conn,tx,faultedRole.Intent);
                var provisional=faultedRole.Apply(conn,tx,faultedRole.Intent);
                // The normal guard already admitted the business DML. Disarm
                // only the fault target in this rollback-only transaction;
                // otherwise the guard (51005) masks the terminal comparison.
                using var disarm=new SqlCommand("""
                    DECLARE @id int=OBJECT_ID(N'dbo.attachments',N'U');
                    IF @id IS NULL THROW 51007,'Missing attachment fault target',1;
                    DECLARE @ddl nvarchar(max)=N'DISABLE TRIGGER dbo.'+
                      QUOTENAME(N'gmc_v2_guard_'+CONVERT(nvarchar(16),@id))+N' ON dbo.attachments';
                    EXEC sys.sp_executesql @ddl;
                    """,conn,tx);
                disarm.ExecuteNonQuery();
                // Re-enable the previous primary after promotion, or replace
                // the cleared role with a single native space.
                using var trigger=new SqlCommand(FormattableString.Invariant($"""
                    CREATE TRIGGER dbo.pilot_r5604_attachment_role_fault ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        UPDATE dbo.attachments SET {assignment} WHERE id={a.Id}
                            AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{faultedRole.Intent.OperationId:D}');
                    END;
                    """),conn,tx);
                trigger.ExecuteNonQuery();
                SqlWriteReceiptStore.Record(conn,tx,faultedRole.Intent,provisional);
                try { faultedRole.RequireActiveOwnerAfterWrite(conn,tx); }
                catch (InvalidDataException ex) when (ex.Message=="SQL не подтвердил точные изменения вложений.")
                {
                    refused=SqlWriteReceiptStore.Lookup(conn,tx,faultedRole.Intent).State==SqlWriteJournalState.Recorded;
                }
            }
            finally
            {
                tx.Rollback();
                SqlWriteProtocolAdmission.Clear(conn);
            }
            Check(refused && Attach(fixture.FirstContract).Entries.SequenceEqual(before.Entries),
                "Attachment role terminal fault accepted or rollback changed attachments.");
        }
        var promotionAck=Applied(promote.Intent,promote);
        Check(!promotionAck.AlreadyRecorded,"Faulted attachment role left a durable receipt.");
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,unmarkFault.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
            "Faulted attachment unmark left a durable receipt.");
        Pass("s1_schema32_attachment_role_post_journal_primary_and_native_unmark_drift_rejects");
        Check(!register.MatchesReadback(RegistrationReadback(attachmentAck),attachmentAck),
            "Later primary change was mistaken for original registration state.");
        Check(Execute(stale.Intent,stale).State==SqlWriteExecutionState.Rejected,"Stale attachment unmark accepted.");
        var promoted=Attach(fixture.FirstContract);
        Check(promote.MatchesReadback(promoted,promotionAck),"Promotion readback not exact.");
        Check(promoted.Entries.Single(x=>x.IsPrimary).Id==b.Id,"Primary PDF not promoted.");
        var peerBeforeDelete=Attach(fixture.SecondContract);
        foreach (var destination in new[] { fixture.FirstContract, fixture.SecondContract })
        {
            var fault=SqlAttachmentMetadataCommand.CreateDelete(cs,nonce,promoted,[b.Id],Guid.NewGuid(),session);
            using (var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using (var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                try
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                    var prepared=SqlWriteExecutor.Prepare(fault.Intent,fault);
                    var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,fault.Intent,
                        admitMissing:true,schema32FixtureNonce:nonce);
                    Check(prior.State==SqlWriteJournalState.NotRecorded,"Delete fault requires a fresh intent.");
                    fault.Validate(conn,tx,fault.Intent);
                    var provisional=fault.Apply(conn,tx,fault.Intent);
                    // Fault only after the actual metadata delete, in a rollback-only owned fixture.
                    // Temporarily disarm the attachment guard so it does not mask terminal detection.
                    using var disarm=new SqlCommand("""
                        DECLARE @id int=OBJECT_ID(N'dbo.attachments',N'U');
                        IF @id IS NULL THROW 51007,'Missing attachment fault target',1;
                        DECLARE @ddl nvarchar(max)=N'DISABLE TRIGGER dbo.'+
                          QUOTENAME(N'gmc_v2_guard_'+CONVERT(nvarchar(16),@id))+N' ON dbo.attachments';
                        EXEC sys.sp_executesql @ddl;
                        """,conn,tx);
                    disarm.ExecuteNonQuery();
                    using var trigger=new SqlCommand(FormattableString.Invariant($"""
                        CREATE TRIGGER dbo.pilot_r5604_attachment_delete_fault ON dbo.gmc_write_operations AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            IF NOT EXISTS(SELECT 1 FROM inserted WHERE operation_id='{fault.Intent.OperationId:D}') RETURN;
                            SET IDENTITY_INSERT dbo.attachments ON;
                            BEGIN TRY
                                INSERT dbo.attachments(id,contract_id,name) VALUES({b.Id},{destination},N'Delete fault');
                            END TRY
                            BEGIN CATCH
                                SET IDENTITY_INSERT dbo.attachments OFF;
                                THROW;
                            END CATCH;
                            SET IDENTITY_INSERT dbo.attachments OFF;
                        END;
                        """),conn,tx);
                    trigger.ExecuteNonQuery();
                    SqlWriteReceiptStore.Record(conn,tx,fault.Intent,provisional);
                    Check(SqlWriteReceiptStore.Lookup(conn,tx,fault.Intent).State==SqlWriteJournalState.Recorded,
                        "Delete fault did not reach the post-journal boundary.");
                    var rejected=false;
                    try { fault.RequireActiveOwnerAfterWrite(conn,tx); }
                    catch (InvalidDataException ex) when (destination==fixture.FirstContract &&
                        ex.Message=="SQL не подтвердил точные изменения вложений.") { rejected=true; }
                    catch (SqlWriteDependencyException ex) when (destination==fixture.SecondContract &&
                        ex.Message=="Вложение перемещено в другой документ.") { rejected=true; }
                    Check(rejected,"A reintroduced or relocated deleted ID passed terminal proof.");
                }
                finally
                {
                    tx.Rollback();
                    SqlWriteProtocolAdmission.Clear(conn);
                }
            }
            Check(Attach(fixture.FirstContract).Entries.SequenceEqual(promoted.Entries) &&
                Attach(fixture.SecondContract).Entries.SequenceEqual(peerBeforeDelete.Entries),
                "Attachment delete fault rollback changed either list.");
            Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,fault.Intent).State==
                SqlWriteExecutionState.ConfirmedFenced,"Faulted attachment delete left a durable receipt.");
        }
        Pass("s1_schema32_attachment_delete_rejects_recreated_or_relocated_id_after_journal");
        var delete=SqlAttachmentMetadataCommand.CreateDelete(cs,nonce,promoted,[b.Id],Guid.NewGuid(),session);
        var deletionAck=Applied(delete.Intent,delete);
        SqlServerAttachments.ScopedSnapshot DeletionReadback(SqlWriteExecutionResult result) =>
            Await(SqlServerAttachments.CaptureOwnedSchema32Async(cs, nonce, fixture.FirstContract,
                deletion: (delete, result)));
        var recoveredDelete = SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, delete.Intent);
        Check(delete.MatchesReadback(DeletionReadback(deletionAck),deletionAck) &&
            delete.MatchesReadback(DeletionReadback(recoveredDelete),recoveredDelete) &&
            !delete.MatchesReadback(Attach(fixture.FirstContract),deletionAck) &&
            !promote.MatchesReadback(Attach(fixture.FirstContract),promotionAck),
            "Metadata delete, recovered ID absence or superseded promotion readback incorrect.");
        Check(Attach(fixture.FirstContract).Entries.Single().Id==a.Id &&
            !Attach(fixture.FirstContract).Entries.Single().IsPrimary &&
            Attach(fixture.SecondContract).Entries.Single(x=>x.Name=="a.pdf").IsPrimary &&
            Attach(fixture.SecondContract).Entries.Single(x=>x.Name=="b.pdf").Role=="",
            "Delete changed another PDF or document.");
        Check(SqlWriteReceipt.IsConfirmed(session,register.Intent,
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,register.Intent)),"Attachment journal receipt lost.");
        Pass("s1_schema32_attachment_registration_primary_exact_conflict_and_metadata_only_delete");

        // Publish real tiny synthetic PDFs; no user or network files.
        string Input(string name,string content)
        {
            var path=Path.Combine(fixture.Root,name);
            using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            stream.Write(System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n"+content+"\n%%EOF\n"));
            return path;
        }
        var input=Input("source-a.pdf","synthetic A");
        var original=History(fixture.Agreement);
        SqlAgreementPdfRegisterCommand? saved=null;
        SqlWriteExecutionResult? receipt=null;
        SqlServerAgreementFiles.PublishOwnedSchema32(cs,nonce,original.Original,input,Guid.NewGuid(),session,command=>
        {
            saved=command;
            if(OperatingSystem.IsWindows())
            {
                var guarded=false;
                try { using var other=File.OpenRead(command.Published.Path); }
                catch(IOException) { guarded=true; }
                Check(guarded,"PDF publication released the copied file before SQL registration.");
            }
            return receipt=Applied(command.Intent,command);
        });
        Check(saved is not null && receipt is not null,"PDF publication did not submit.");
        var confirmed=saved!;
        var selected=confirmed.RequireReadback(Card(fixture.Agreement),receipt!);
        Check(File.Exists(selected.Path) && selected.Path!=input,"Published PDF copy missing.");
        var displayed=History(fixture.Agreement);
        var inputB=Input("source-b.pdf","synthetic B");
        SqlServerAgreementFiles.PublishOwnedSchema32(cs,nonce,displayed.Original,inputB,Guid.NewGuid(),peer,
            command=>Applied(command.Intent,command));
        Check(Await(SqlServerAgreementFiles.VerifySelectedOwnedSchema32Async(cs,nonce,displayed,selected))==selected.Path,
            "Older immutable PDF version invalidated by new version.");
        string? rejectedPath=null;
        try
        {
            SqlServerAgreementFiles.PublishOwnedSchema32(cs,nonce,History(fixture.Agreement).Original,input,
                Guid.NewGuid(),peer,command=>
                {
                    rejectedPath=command.Published.Path;
                    return Execute(command.Intent,command);
                });
            throw new Exception("Duplicate PDF content accepted.");
        }
        catch(InvalidOperationException ex) when(ex is not SqlServerAgreementFiles.RegistrationUnconfirmedException)
        {
            Check(rejectedPath is not null && !File.Exists(rejectedPath),"Rejected PDF copy was not cleaned.");
        }
        Check(History(fixture.Agreement).Files.Count==2 && File.Exists(selected.Path),"Duplicate changed PDF history.");
        // A terminal reconciliation fence does not authorize file deletion.
        // No real writer is dispatched for this synthetic result.
        string? fencedPath=null;
        try
        {
            SqlServerAgreementFiles.PublishOwnedSchema32(cs,nonce,History(fixture.Agreement).Original,input,
                Guid.NewGuid(),peer,command=>
                {
                    fencedPath=command.Published.Path;
                    return new(SqlWriteExecutionState.ConfirmedFenced);
                });
            throw new Exception("Fenced PDF was reported as registered.");
        }
        catch(SqlServerAgreementFiles.RegistrationFencedException)
        {
            Check(fencedPath is not null && File.Exists(fencedPath),"Fenced PDF copy deleted.");
        }
        Check(History(fixture.Agreement).Files.Count==2,"Fenced PDF changed history.");

        // Even a contradictory negative result must keep the actual file.
        // No real writer is dispatched for these synthetic outcomes.
        foreach (var invalid in new SqlWriteExecutionResult?[]
        {
            null,
            new(SqlWriteExecutionState.Rejected, receipt!.Receipt),
            new(SqlWriteExecutionState.Rejected, alreadyRecorded:true),
            new(SqlWriteExecutionState.ConfirmedFenced,errorType:"SyntheticContradiction")
        })
        {
            string? retainedPath=null;
            try
            {
                SqlServerAgreementFiles.PublishOwnedSchema32(cs,nonce,History(fixture.Agreement).Original,input,
                    Guid.NewGuid(),peer,command=>
                    {
                        retainedPath=command.Published.Path;
                        return invalid!;
                    });
                throw new Exception("Contradictory PDF outcome accepted.");
            }
            catch(SqlServerAgreementFiles.RegistrationUnconfirmedException)
            {
                Check(retainedPath is not null && File.Exists(retainedPath),"Contradictory outcome deleted PDF copy.");
            }
        }
        Check(History(fixture.Agreement).Files.Count==2,"Synthetic outcome changed PDF history.");
        // Simulate lost ACK at the caller boundary, after a real committed transaction.
        SqlAgreementPdfRegisterCommand? lost=null;
        var peerHistory=History(fixture.OtherAgreement);
        try
        {
            SqlServerAgreementFiles.PublishOwnedSchema32(cs,nonce,peerHistory.Original,input,Guid.NewGuid(),peer,command=>
            {
                lost=command;
                Applied(command.Intent,command);
                return new(SqlWriteExecutionState.Unconfirmed,errorType:"SyntheticLostAck");
            });
            throw new Exception("Lost ACK was reported as confirmed.");
        }
        catch(SqlServerAgreementFiles.RegistrationUnconfirmedException)
        {
            Check(lost is not null && File.Exists(lost.Published.Path),"Uncertain PDF copy deleted.");
        }
        var lostCommand=lost??throw new InvalidOperationException("Lost ACK command missing.");
        var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,lostCommand.Intent);
        lostCommand.RequireReadback(Card(fixture.OtherAgreement),recovered);
        Check(History(fixture.OtherAgreement).Files.Count==1,"Recovery duplicated PDF metadata.");
        var beforeTerminal = History(fixture.Agreement);
        var faulted = SqlAgreementPdfRegisterCommand.Create(cs, nonce, beforeTerminal.Original,
            new("r5623-journal-proof.pdf", Path.Combine(
                SqlServerAgreementFiles.OwnedSignedFolder(cs, nonce, beforeTerminal.Original),
                "r5623-journal-proof.pdf"), new string('A', 64)), Guid.NewGuid(), session);
        var faultPlan = SqlWriteExecutor.Prepare(faulted.Intent, faulted).ExecutionScope;
        using (var faultConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
        using (var tx = faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(faultConn, tx, nonce);
            var prior = SqlWritePreparation.Read(faultConn, tx, faultPlan, faulted.Intent,
                admitMissing: true, schema32FixtureNonce: nonce);
            Check(prior.State == SqlWriteJournalState.NotRecorded, "PDF fault requires a fresh intent.");
            // Install only after fixture admission; DDL and faulted data always roll back.
            using var trigger = new SqlCommand("""
                CREATE TRIGGER dbo.pilot_r5623_pdf_journal_fault ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.agreement_files SET original_name=original_name+N' '
                    WHERE original_name=N'r5623-journal-proof.pdf';
                END;
                """, faultConn, tx);
            trigger.ExecuteNonQuery();
            var refused = false;
            try
            {
                faulted.Validate(faultConn, tx, faulted.Intent);
                _ = faulted.ApplyAndRecord(faultConn, tx, faulted.Intent);
            }
            catch (SqlWriteDependencyException ex) when (ex.Message == "Не подтверждены сохранённые данные подписанного PDF.")
            {
                refused = true;
            }
            finally
            {
                tx.Rollback();
                SqlWriteProtocolAdmission.Clear(faultConn);
            }
            Check(refused, "PDF receipt accepted a trailing-space metadata change during journal INSERT.");
        }
        Check(History(fixture.Agreement).Files.SequenceEqual(beforeTerminal.Files) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, faulted.Intent).State == SqlWriteExecutionState.ConfirmedFenced,
            "PDF terminal fault changed legal history or left a confirmation.");
        Pass("s1_schema32_agreement_pdf_post_journal_native_drift_rejects_and_rolls_back");
        var delayedOriginal=History(fixture.OtherAgreement).Original;
        var delayed=SqlAgreementPdfRegisterCommand.Create(cs,nonce,delayedOriginal,
            new("delayed.pdf",Path.Combine(SqlServerAgreementFiles.OwnedSignedFolder(cs,nonce,delayedOriginal),"delayed.pdf"),
                new string('C',64)),Guid.NewGuid(),session);
        Pass("s1_schema32_agreement_pdf_real_copy_hash_duplicate_lost_ack_and_exact_readback");
        return new(outcomes.ToArray(),confirmed,delayed);
    }
}
