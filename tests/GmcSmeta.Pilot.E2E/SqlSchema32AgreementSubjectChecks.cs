using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32AgreementSubjectChecks
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("GMC_S01_AGREEMENT_SUBJECT_FIXTURE") == "1";

    internal sealed record Fixture(int ObjectId, int OtherObjectId, int SignedObjectId);
    internal static Fixture Seed(SqlConnection conn, SqlTransaction tx, string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        using var seed = new SqlCommand("""
            ALTER TABLE dbo.agreements ALTER COLUMN subject nvarchar(2000) NOT NULL;
            IF @signerFixture=1 BEGIN
                -- Reviewed optional shapes on fresh synthetic fixtures ONLY; standard widths stay read-only.
                ALTER TABLE dbo.agreements ALTER COLUMN customer_address nvarchar(2000) NOT NULL;
                ALTER TABLE dbo.agreements ALTER COLUMN cust_post nvarchar(255) NOT NULL;
                IF COL_LENGTH(N'dbo.agreements',N'customer_address')<>4000 OR COL_LENGTH(N'dbo.agreements',N'cust_post')<>510
                    THROW 51007,'Unexpected optional legal/signer fixture widths',1;
            END;
            CREATE INDEX IX_s1_subject_agreement_owner ON dbo.agreements(object_id,archived,id);
            CREATE INDEX IX_s1_subject_member ON dbo.contracts(agreement_id,id);
            CREATE INDEX IX_s1_subject_object_docs ON dbo.contracts(object_id,kind,id);
            CREATE INDEX IX_s1_subject_base ON dbo.contracts(base_contract_id,id);
            CREATE INDEX IX_s1_subject_stage ON dbo.contracts(stage_of,id);
            CREATE INDEX IX_s1_subject_acts ON dbo.acts(contract_id,signed,id);
            CREATE INDEX IX_s1_subject_migration ON dbo.agreement_migration_links(agreement_id,document_id);

            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                archived,form,works_start)
                VALUES(N'S1 legal subject',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
            DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.agreements(object_id,number,subject)
                VALUES(@obj,N'S1-SUBJECT',N'Исходный предмет ');
            DECLARE @agreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                VALUES(@obj,N'main',N'S1 subject main',N'',N'S1-SUBJECT',N'14.12.2026',22,0,0,N'',N'',0,
                SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'');
            -- An ordinary, nonmember KP on the edited object is unrelated.
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                VALUES(@obj,N'kp',N'Независимое КП',N'',N'КП-1',N'14.12.2026',22,0,0,N'',N'',1,
                SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'',N'',0,N'',0,N'',NULL,N'');
            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                archived,form,works_start)
                VALUES(N'S1 other subject object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
            DECLARE @other bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.agreements(object_id,number,subject) VALUES(@other,N'S1-SUBJECT-OTHER',N'Другой предмет');
            DECLARE @otherAgreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                VALUES(@other,N'main',N'S1 other subject main',N'',N'S1-SUBJECT',N'14.12.2026',22,0,0,N'',N'',0,
                SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@otherAgreement,N'');
            DECLARE @signed bigint=0;
            IF @signerFixture=1 BEGIN
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,form,works_start)
                    SELECT N'S1 signed card',customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,form,works_start
                    FROM dbo.objects WHERE id=@other;
                SET @signed=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.agreements(object_id,number,subject) VALUES(@signed,N'S1-SIGNED',N'Подписан');
                DECLARE @signedLegal bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                    SELECT @signed,kind,N'S1 signed main',ks_site_part,N'S1-SIGNED',[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,@signedLegal,annex_number FROM dbo.contracts WHERE agreement_id=@otherAgreement;
                DECLARE @signedDoc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                    VALUES(@signedDoc,N'1','20261214','20261201','20261214',1);
            END;
            SELECT CONVERT(int,@obj),CONVERT(int,@other),CONVERT(int,@signed);
            """, conn, tx);
        seed.Parameters.Add("@signerFixture",SqlDbType.Bit).Value=Enabled;
        using var rows=seed.ExecuteReader();
        if (!rows.Read()) throw new InvalidOperationException("Missing ordinary agreement fixture.");
        return new(rows.GetInt32(0),rows.GetInt32(1),rows.GetInt32(2));
    }

    internal static string Run(string cs, string nonce, SqlConnection conn, Fixture fixture)
    {
        void Require(bool good, string message)
        {
            if (!good) throw new InvalidOperationException(message);
        }
        void Configure(string sql,string kind=SqlOwnedAgreementSubjectCommand.FixtureKind)
        {
            using var tx = conn.BeginTransaction();
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            SqlWriteScopeLocks.Acquire(conn, tx, new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]));
            using var cmd = new SqlCommand(sql, conn, tx);
            cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = kind;
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("Missing exact fixture subject kind.");
            tx.Commit();
        }
        SqlServerWorkspace.AgreementCardSnapshot Card(int? objectId = null) =>
            SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(cs, nonce, objectId ?? fixture.ObjectId)
                .GetAwaiter().GetResult();

        Configure("INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,0);");
        try
        {
            var disabled = Card();
            Require(disabled.Documents.Count == 1 && disabled.Documents[0].Document.Kind == "main" &&
                disabled.OwnedSubjectBasis is null, "Disabled kind leaked editing capability.");
            Configure("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind;");
            var basis = Card().OwnedSubjectBasis ?? throw new InvalidOperationException("Ordinary main must be admitted.");
            Require(basis.Subject == "Исходный предмет " &&
                Card(fixture.OtherObjectId).OwnedSubjectBasis?.Subject == "Другой предмет",
                "Ordinary KP or another object's main with same number blocked native capture.");

            // A subject grant alone never opens the customer address. Exercise the
            // optional capability on this already owned, explicitly seeded fixture only.
            const string addressKind=SqlOwnedAgreementSubjectCommand.AddressKind;
            Require(Card().OwnedAddressBasis is null,"Subject grant exposed address.");
            Configure("INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,0);",addressKind);
            try
            {
                Require(Card().OwnedAddressBasis is null,"Disabled address admitted.");
                Configure("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind;",addressKind);
                var a=Card().OwnedAddressBasis ?? throw new InvalidOperationException("Missing standalone address.");
                var other=Card(fixture.OtherObjectId).SelectedLegal;
                var client=Guid.NewGuid();
                var editAddress=new SqlOwnedAgreementSubjectCommand(nonce,a,"г. Тест, 12 ",Guid.NewGuid(),client);
                var saved=SqlWriteExecutor.Execute(cs,editAddress.Intent,editAddress);
                var after=Card();
                var otherAfter=Card(fixture.OtherObjectId).SelectedLegal;
                Require(SqlWriteReceipt.IsConfirmed(client,editAddress.Intent,saved) &&
                    after.SelectedLegal?.CustomerAddress=="г. Тест, 12 " && after.SelectedLegal.Subject==basis.Subject &&
                    after.OwnedAddressBasis?.RowVersion!=a.RowVersion && other is not null && otherAfter?.Id==other.Id &&
                    otherAfter.ObjectId==other.ObjectId && otherAfter.CustomerAddress==other.CustomerAddress && otherAfter.Subject==other.Subject,
                    "Address save did not preserve the exact owner and collateral.");
                var losing=new SqlOwnedAgreementSubjectCommand(nonce,a,"Устаревший адрес",Guid.NewGuid(),Guid.NewGuid());
                Require(SqlWriteExecutor.Execute(cs,losing.Intent,losing).State==SqlWriteExecutionState.Rejected,
                    "Stale address overwrote a confirmed peer.");
                var settled=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,editAddress.Intent);
                var undo=editAddress.UndoAddress(client,settled,after.OwnedAddressBasis);
                Require(SqlWriteReceipt.IsConfirmed(client,undo.Intent,SqlWriteExecutor.Execute(cs,undo.Intent,undo)) &&
                    Card().SelectedLegal?.CustomerAddress==a.Subject && !editAddress.CanUndoAddress(client,saved,Card().OwnedAddressBasis),
                    "Exact address inverse or ABA rejection failed.");

                const string signerKind=SqlKsCustomerSignerCommand.FixtureKind;
                Require(Card().OwnedSigner is null,"Address alone exposed customer signer.");
                Configure("INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,0);",signerKind);
                try
                {
                    Require(Card().OwnedSigner is null,"Disabled signer kind exposed a card field.");
                    Configure("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind;",signerKind);
                    var signed=Card(fixture.SignedObjectId);
                    Require(signed.SelectedLegal?.Number=="S1-SIGNED" && signed.OwnedSigner is null && signed.OwnedAddressBasis is null,
                        "Signed native act did not block the card signer.");
                    foreach(var (field,wanted) in new[]{(SqlKsCustomerSignerCommand.Field.Organization,"ООО Тест "),
                        (SqlKsCustomerSignerCommand.Field.Position," Директор  "),(SqlKsCustomerSignerCommand.Field.Name," Иванов И. " )})
                    {
                        var previous=Card();
                        var native=previous.OwnedSigner??throw new InvalidOperationException("Missing reviewed signer.");
                        var guard=previous.OwnedAddressBasis!;
                        var original=previous.SelectedLegal!;
                        var expectedPrint=field switch {
                            SqlKsCustomerSignerCommand.Field.Name=>original.Print with {CustomerName=wanted},
                            SqlKsCustomerSignerCommand.Field.Position=>original.Print with {CustomerPosition=wanted},
                            _=>original.Print with {CustomerOrganization=wanted}};
                        var editSigner=SqlKsCustomerSignerCommand.CreateCardSigner(nonce,native,guard,field,wanted,Guid.NewGuid(),client);
                        var peer=SqlKsCustomerSignerCommand.CreateCardSigner(nonce,native,guard,field,"Чужая",Guid.NewGuid(),Guid.NewGuid());
                        var ack=SqlWriteExecutor.Execute(cs,editSigner.Intent,editSigner);
                        var readback=Card();
                        Require(editSigner.MatchesCardReadback(client,ack,readback.OwnedSigner,readback.OwnedAddressBasis) &&
                            readback.SelectedLegal==(original with {Print=expectedPrint}) && Card(fixture.OtherObjectId).SelectedLegal==other,
                            "Signer edit did not preserve the exact other fields and unrelated card.");
                        Require(SqlWriteExecutor.Execute(cs,peer.Intent,peer).State==SqlWriteExecutionState.Rejected,
                            "Stale signer write admitted.");
                        var restore=editSigner.CreateInverse(client,ack,Guid.NewGuid());
                        var restored=SqlWriteExecutor.Execute(cs,restore.Intent,restore);
                        var final=Card();
                        Require(restore.MatchesCardReadback(client,restored,final.OwnedSigner,final.OwnedAddressBasis) &&
                            final.SelectedLegal==original && !editSigner.MatchesCardReadback(client,ack,final.OwnedSigner,final.OwnedAddressBasis),
                            "Wrong signer Undo or former receipt accepted after inverse.");
                    }
                    var last=Card();
                    var revokedEdit=SqlKsCustomerSignerCommand.CreateCardSigner(nonce,last.OwnedSigner!,last.OwnedAddressBasis!,
                        SqlKsCustomerSignerCommand.Field.Position,"Запрещено",Guid.NewGuid(),client);
                    Configure("UPDATE dbo.gmc_write_adapters SET enabled=0 WHERE kind=@kind;",addressKind);
                    Require(Card().OwnedSigner is null &&
                        SqlWriteExecutor.Execute(cs,revokedEdit.Intent,revokedEdit).State==SqlWriteExecutionState.Rejected,
                        "Disabling card protection did not stop the admitted signer before DML.");
                }
                finally { Configure("DELETE dbo.gmc_write_adapters WHERE kind=@kind;",signerKind); }
            }
            finally { Configure("DELETE dbo.gmc_write_adapters WHERE kind=@kind;",addressKind); }

            var session = Guid.NewGuid();
            var value = new string('Я', 1996) + "\r\nя ";
            var edit = new SqlOwnedAgreementSubjectCommand(nonce,basis,value,Guid.NewGuid(),session);
            var stale = new SqlOwnedAgreementSubjectCommand(nonce,basis,"Чужой черновик",Guid.NewGuid(),Guid.NewGuid());
            Require(SqlWriteReceipt.IsConfirmed(session,edit.Intent,SqlWriteExecutor.Execute(cs,edit.Intent,edit)),
                "Ordinary one-main subject save not confirmed.");
            var fresh = Card();
            Require(fresh.OwnedSubjectBasis?.Subject == value && fresh.SelectedLegal?.Number == "S1-SUBJECT" &&
                Card(fixture.OtherObjectId).OwnedSubjectBasis?.Subject == "Другой предмет",
                "Changed unrelated requisites or truncated the native subject.");
            Require(SqlWriteExecutor.Execute(cs,stale.Intent,stale).State == SqlWriteExecutionState.Rejected,
                "Stale subject overwrote the peer value.");
            var fault = new SqlOwnedAgreementSubjectCommand(nonce,fresh.OwnedSubjectBasis!,"Целевой предмет",Guid.NewGuid(),session);
            foreach (var (table, collateral) in new[]
            {
                ("agreements","UPDATE dbo.agreements SET subject=N'Сломано после журнала' WHERE number=N'S1-SUBJECT';"),
                ("objects","UPDATE dbo.objects SET site_full=N'Сломан объект' WHERE name=N'S1 legal subject';"),
                ("contracts","UPDATE dbo.contracts SET ks_site_part=N'Сломан основной договор' WHERE name=N'S1 subject main';"),
                ("meta","INSERT dbo.meta([key],[value]) SELECT N'ks3_initial_net:v1:'+CONVERT(nvarchar(32),id),N'{}' FROM dbo.agreements WHERE number=N'S1-SUBJECT';"),
                ("meta","INSERT dbo.meta([key],[value]) SELECT N'ks3_opening:'+CONVERT(nvarchar(32),id)+N':S1-SUBJECT',N'{}' FROM dbo.objects WHERE name=N'S1 legal subject';")
            })
            using (var faultConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using (var faultTx = faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(faultConn,faultTx,nonce);
                var prepared = SqlWriteExecutor.Prepare(fault.Intent,fault);
                Require(SqlWritePreparation.Read(faultConn,faultTx,prepared.ExecutionScope,
                    fault.Intent,admitMissing:true,schema32FixtureNonce:nonce).State == SqlWriteJournalState.NotRecorded,
                    "Expected fresh terminal fault operation.");
                // The normal business guard rejects all DML after the
                // journal. Disable only this fault target's exact reviewed
                // guard AFTER admission and within this rollback-only test,
                // to fault-test the writer postcondition independently.
                using (var disarm = new SqlCommand("""
                    DECLARE @id int=OBJECT_ID(N'dbo.'+@table,N'U');
                    IF @id IS NULL THROW 51007,'Missing subject fault target',1;
                    DECLARE @ddl nvarchar(max)=N'DISABLE TRIGGER dbo.'+
                      QUOTENAME(N'gmc_v2_guard_'+CONVERT(nvarchar(16),@id))+N' ON dbo.'+QUOTENAME(@table);
                    EXEC sys.sp_executesql @ddl;
                    """,faultConn,faultTx))
                {
                    disarm.Parameters.Add("@table",SqlDbType.NVarChar,128).Value=table;
                    disarm.ExecuteNonQuery();
                }
                using var trigger = new SqlCommand($"""
                    CREATE TRIGGER dbo.s01_subject_terminal_fault ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        {collateral}
                    END;
                    """,faultConn,faultTx);
                trigger.ExecuteNonQuery();
                try
                {
                    _=fault.ApplyAndRecord(faultConn,faultTx,fault.Intent);
                    throw new InvalidOperationException("Applied without exact post-journal native proof.");
                }
                catch (DBConcurrencyException ex) when (ex.Message == "Запись предмета или состав договора не подтверждены.")
                {
                    Require(SqlWriteReceiptStore.Lookup(faultConn,faultTx,fault.Intent).State == SqlWriteJournalState.Recorded,
                        "Failed before the provisional journal rather than at terminal proof.");
                }
                finally { faultTx.Rollback(); }
            }
            Require(SqlWriteReceipt.IsConfirmed(session,edit.Intent,SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,edit.Intent)) &&
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,stale.Intent).State == SqlWriteExecutionState.ConfirmedFenced &&
                Card().OwnedSubjectBasis?.Subject == value, "Receipt recovery changed the native stored result.");
        }
        finally { Configure("DELETE dbo.gmc_write_adapters WHERE kind=@kind;"); }
        return "s01_agreement_subject_optional_default_disabled_exact_cas_and_receipt";
    }
}
