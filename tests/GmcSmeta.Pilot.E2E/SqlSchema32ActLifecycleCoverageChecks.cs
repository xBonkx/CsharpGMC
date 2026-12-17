using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

// Reuses retained synthetic documents. Every seed, write and trigger belongs
// to one admitted rollback-only transaction; this is not a live acceptance run.
internal static class SqlSchema32ActLifecycleCoverageChecks
{
    internal static void Verify(string cs,string nonce,Guid session,long main,long annex,long peerAct)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        foreach(var form in new[]{"","qa_s01_lifecycle","r4"})
        foreach(var fault in new[]{"none","stale-peer","journal-peer"})
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var doc=form=="" ? main : annex;
            var initial=SqlActLifecycleCommand.ReadCreation(conn,tx,doc);
            var objectId=initial.Scope.Documents.Single(d=>d.Id==doc).ObjectId;
            if(form.Length>0)
            {
                using var seed=new SqlCommand("IF NOT EXISTS(SELECT 1 FROM dbo.tags WHERE [key]=@form) "+
                    "INSERT dbo.tags([key],name,rules,note) VALUES(@form,@form,N'{\"round_rows\":true}',N''); "+
                    "UPDATE dbo.contracts SET form=@form WHERE id=@doc; "+
                    "IF @form=N'r4' UPDATE dbo.objects SET name=N'r4' WHERE id=@object",conn,tx);
                seed.Parameters.Add("@form",SqlDbType.NVarChar,32).Value=form;
                seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;
                seed.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
                seed.ExecuteNonQuery();
            }
            Meta(SqlServerKsInitialCosts.Key(initial.AgreementId),"{\"Year\":2026,\"StartNet\":123,\"YearNet\":100}");
            Meta(SqlServerKsContractScope.OpeningKey(objectId,initial.Scope.AgreementNumber),
                "{\"through\":\"2025-12-31\",\"gross_cents\":12300}");
            Meta(SqlServerKsExplicitGroups.OptionalDeductionsKey(initial.AgreementId),"[]");
            var basis=SqlActLifecycleCommand.ReadCreation(conn,tx,doc);
            var date=DateTime.Today;
            var create=SqlActLifecycleCommand.CreateOwnedSchema32(nonce,basis,new(date,date,date),Guid.NewGuid(),session);
            Enter(create,create.Intent);
            var created=create.ApplyAndRecordCreation(conn,tx,create.Intent);
            var id=create.ReadReceiptCreatedId(conn,tx,default,created.GeneratedIdentity);
            var scope=SqlServerKsContractScope.Read(conn,doc,32,transaction:tx,requireOverview:true);
            Check(scope.OptionalDeductionsActIds.Contains(id)==(form=="r4"),"R4 creation did not preserve the legacy optional ledger.");
            if(form=="qa_s01_lifecycle")
            {
                using var adjust=new SqlCommand("UPDATE dbo.acts SET gross_adjustment_cents=137 WHERE id=@id",conn,tx);
                adjust.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
                adjust.ExecuteNonQuery();
            }
            var info=SqlServerActs.ActsOfVersion(conn,doc,tx,32).Single(a=>a.Id==id);
            var native=SqlActPropertiesCommand.ReadNative(conn,tx,doc,id,displayedAct:info,displayedForm:form);
            scope=SqlServerKsContractScope.Read(conn,doc,32,transaction:tx,requireOverview:true);
            var propsBasis=new SqlActPropertiesCommand.Original(native,scope,"") {
                LegalNativeGraph=SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,scope,id) };
            var h=native.Identity;
            var edit=new SqlServerActs.ActDraftEdit(h.ActNumber,h.Date,h.From,h.To,0,0,0,false,
                "S01",native.DsDate,native.DsExtra);
            var props=SqlActPropertiesCommand.CreateOwnedSchema32(nonce,propsBasis,edit,Guid.NewGuid(),session);
            Enter(props,props.Intent);
            var saved=props.ApplyAndRecord(conn,tx,props.Intent);
            var undo=props.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,saved),Guid.NewGuid());
            Enter(undo,undo.Intent);
            _=undo.ApplyAndRecord(conn,tx,undo.Intent);
            Check(SqlActPropertiesCommand.ReadNative(conn,tx,doc,id,displayedAct:info,displayedForm:form)==native,
                "Own requisites inverse changed the financial or native baseline.");
            foreach(var signed in new[]{true,false})
            {
                var reviewed=SqlActSignatureCommand.Read(conn,tx,doc,id,captureDeletion:false,captureSignatureLinkedFinancial:true);
                var signature=SqlActSignatureCommand.CreateOwnedSchema32(nonce,reviewed,Guid.NewGuid(),session,signed);
                Enter(signature,signature.Intent);
                _=signature.ApplyAndRecord(conn,tx,signature.Intent);
            }
            var reviewedDelete=SqlActSignatureCommand.Read(conn,tx,doc,id,includeAudit:false,
                captureDeletion:false,captureSignatureLinkedFinancial:true,forDeletion:true);
            reviewedDelete=SqlActLifecycleCommand.CaptureDeletionEvidence(conn,tx,reviewedDelete);
            var remove=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,reviewedDelete,Guid.NewGuid(),session);
            Enter(remove,remove.Intent);
            if(fault=="stale-peer") PeerChange();
            if(fault=="journal-peer")
            {
                using var trigger=new SqlCommand($"""
                    CREATE TRIGGER dbo.s01_lifecycle_native_peer ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{remove.Intent.OperationId:D}')
                            UPDATE dbo.acts SET ds_extra=COALESCE(ds_extra,N'')+N' ' WHERE id={peerAct};
                    END
                    """,conn,tx);
                trigger.ExecuteNonQuery();
            }
            var refused=false;
            try { _=remove.ApplyAndRecordDeletion(conn,tx,remove.Intent); }
            catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException)
            { refused=true; }
            Check(refused==(fault!="none"),"Deletion either missed native peer drift or refused a supported full lifecycle.");
            if(!refused)
            {
                var after=SqlServerKsContractScope.Read(conn,doc,32,transaction:tx,requireOverview:true);
                Check(after.Acts.All(a=>a.Id!=id) && !after.OptionalDeductionsActIds.Contains(id),
                    "Deletion left the target or its optional membership.");
                Check(SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,after)==basis.LegalNativeGraph,
                    "Full lifecycle changed native peers, owner operands or tag rules.");
            }
            tx.Rollback();

            void Enter(ISqlWriteAdapter adapter,SqlWriteIntent intent)
            {
                var prepared=SqlWriteExecutor.Prepare(intent,adapter);
                Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Lifecycle matrix requires the exact installed adapter admission.");
                adapter.Validate(conn,tx,intent);
            }
            void PeerChange()
            {
                using var change=new SqlCommand("UPDATE dbo.acts SET ds_extra=COALESCE(ds_extra,N'')+N' ' WHERE id=@id",conn,tx);
                change.Parameters.Add("@id",SqlDbType.BigInt).Value=peerAct;
                Check(change.ExecuteNonQuery()==1,"Missing synthetic peer.");
            }
            void Meta(string key,string value)
            {
                using var write=new SqlCommand("UPDATE dbo.meta SET [value]=@value WHERE [key]=@key; "+
                    "IF @@ROWCOUNT=0 INSERT dbo.meta([key],[value]) VALUES(@key,@value)",conn,tx);
                write.Parameters.Add("@key",SqlDbType.NVarChar,512).Value=key;
                write.Parameters.Add("@value",SqlDbType.NVarChar,-1).Value=value;
                write.ExecuteNonQuery();
            }
        }
    }

    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }
}
