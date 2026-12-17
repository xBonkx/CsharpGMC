using System.Data;
using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32LinkedChargeRollbackChecks
{
    internal static void Verify(string cs,string nonce,long annex,long act,Guid session)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        if(annex<=0 || act<=0) throw new ArgumentOutOfRangeException(nameof(act));
        var target=act.ToString(CultureInfo.InvariantCulture);
        var name="gmc_fixture_linked_charge_rollback_"+Guid.NewGuid().ToString("N");
        SqlActChargeOriginal Basis()=>SqlActChargeOriginal
            .CaptureOwnedSchema32Async(cs,nonce,annex,act,SqlActChargeField.Pnr).GetAwaiter().GetResult();
        long Audits()=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@id AND entity=N'act' AND entity_id=@act",conn,tx);
            count.Parameters.Add("@id",SqlDbType.BigInt).Value=annex;
            count.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
            return Convert.ToInt64(SqlReadCancellation.Scalar(count,ct),CultureInfo.InvariantCulture);
        },default).GetAwaiter().GetResult();
        var original=Basis();
        if(original.Identity.BaseContractId is null || original.Value.Equals(SqlWriteValue.From(271.25d)))
            throw new InvalidOperationException("Expected a writable originally linked annex, not a main document.");
        var audit=Audits();
        SqlWriteValue Collateral()=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var read=new SqlCommand("SELECT transport_amount FROM dbo.acts WHERE id=@act AND contract_id=@doc",conn,tx);
            read.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
            read.Parameters.Add("@doc",SqlDbType.BigInt).Value=annex;
            using var rows=SqlReadCancellation.ExecuteReader(read,ct);
            if(!rows.Read()) throw new InvalidOperationException("Linked transport row missing.");
            var value=SqlWriteValue.From(rows.IsDBNull(0) ? null : rows.GetDouble(0));
            if(rows.Read()) throw new InvalidOperationException("Linked transport row ambiguous.");
            return value;
        },default).GetAwaiter().GetResult();
        var originalTransport=Collateral();
        foreach(var (update,onJournal,noOp) in new []
        {
            ("pnr_amount=271.5",false,false),
            ("transport_amount=COALESCE(transport_amount,0)+1",false,false),
            ("pnr_amount=271.5",true,false),
            ("transport_amount=COALESCE(transport_amount,0)+1",true,false),
            ("pnr_amount=COALESCE(pnr_amount,0)+1",true,true)
        })
        {
            var amount=noOp ? Convert.ToDecimal(original.Value.Value,CultureInfo.InvariantCulture) : 271.25m;
            var write=SqlActChargeCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,amount);
            if(!write.RequiresTerminalGraph || noOp && !SqlActChargeOriginal.Prepare(amount).Equals(original.Value))
                throw new InvalidOperationException("Linked fixture needs the terminal path and exact no-op amount.");
            var prepared=SqlWriteExecutor.Prepare(write.Intent,write);
            var refused=false;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            {
                using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
                var journal=SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                if(journal.State!=SqlWriteJournalState.NotRecorded)
                    throw new InvalidOperationException("Linked rollback probe needs a new exact operation.");
                // Install only after complete guard/admission was proven on the
                // clean schema; the fixture DDL and all DML are rolled back.
                using var poison=new SqlCommand(onJournal ? $"""
                    CREATE TRIGGER dbo.[{name}] ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{write.Intent.OperationId:D}')
                            UPDATE dbo.acts SET {update} WHERE id={target};
                    END
                    """ : $"""
                    CREATE TRIGGER dbo.[{name}] ON dbo.acts AFTER UPDATE AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF TRIGGER_NESTLEVEL()>1 OR NOT UPDATE(pnr_amount) RETURN;
                        IF EXISTS(SELECT 1 FROM inserted WHERE id={target} AND pnr_amount=271.25)
                            UPDATE dbo.acts SET {update} WHERE id={target};
                    END
                    """,conn,fault);
                poison.ExecuteNonQuery();
                try { _=write.ApplyAndRecord(conn,fault,write.Intent); }
                catch(InvalidDataException ex) when(ex.Message==
                    (update.StartsWith("pnr_amount=",StringComparison.Ordinal)
                        ? "Изменились привязка или фактические суммы КС приложения."
                        : "При сохранении КС приложения изменилась соседняя сумма."))
                { refused=true; }
                finally { fault.Rollback(); }
            }
            var after=Basis();
            if(!refused || after.Identity!=original.Identity || !after.Value.Equals(original.Value) ||
                !Collateral().Equals(originalTransport) || Audits()!=audit ||
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,write.Intent).State!=SqlWriteExecutionState.ConfirmedFenced)
                throw new InvalidOperationException("Corrupted native linked charge was not atomically rejected: "+update);
        }
        var good=SqlActChargeCommand.CreateOwnedSchema32(nonce,Basis(),Guid.NewGuid(),session,271.25m);
        var acknowledged=SqlWriteExecutor.Execute(cs,good.Intent,good);
        if(!SqlWriteReceipt.IsConfirmed(session,good.Intent,acknowledged) ||
            !Basis().Value.Equals(SqlWriteValue.From(271.25d)))
            throw new InvalidOperationException("Valid linked charge control did not persist.");
        var undo=good.CreateInverse(session,acknowledged,Guid.NewGuid());
        var inverse=SqlWriteExecutor.Execute(cs,undo.Intent,undo);
        var restored=Basis();
        if(!SqlWriteReceipt.IsConfirmed(session,undo.Intent,inverse) ||
            restored.Identity!=original.Identity || !restored.Value.Equals(original.Value))
            throw new InvalidOperationException("Valid linked charge inverse did not restore the original.");

        VerifyLinkedInitialNet(cs,nonce,annex,act,session,original.Identity.AgreementId,name);
        VerifySpecialFinancialCharges(cs,nonce,annex,act,session,original.Identity.AgreementId);

        // Use the existing linked act with actual historical lines. Change
        // its form only inside a rollback-only owned fixture transaction;
        // never modify the shared caller's ordinary scenario permanently.
        var afterInverseAudits=Audits();
        foreach(var faultColumn in new[] { "", "qty=qty+0.0000001", "work_price=COALESCE(work_price,0)+0.0000001",
            "qty_formula=N'=1+0'" })
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            var tag="qa_"+Guid.NewGuid().ToString("N")[..24];
            using(var setup=new SqlCommand("""
                INSERT dbo.tags([key],name,rules) VALUES(@tag,N'QA special form',N'{"vat_top":true,"round_rows":true}');
                UPDATE dbo.contracts SET form=@tag WHERE id=@doc;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing special-form fixture owner',1;
                SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE act_id=@act;
                """,conn,tx))
            {
                setup.Parameters.Add("@tag",SqlDbType.NVarChar,32).Value=tag;
                setup.Parameters.Add("@doc",SqlDbType.BigInt).Value=annex;
                setup.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
                var count=SqlInteger.RequireInt32(setup.ExecuteScalar());
                if(count<=0) throw new InvalidOperationException("Special-form historical line fixture is empty.");
                var beforeLines=SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,count);
                var basis=SqlActChargeOriginal.Read(conn,tx,annex,act,SqlActChargeField.Pnr,
                    allowExtras:true,allowSpecialForms:true);
                if(basis.Identity.SpecialForm?.Key!=tag)
                    throw new InvalidOperationException("Special-form exact tag not admitted.");
                var write=SqlActChargeCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),session,271.25m);
                var prepared=SqlWriteExecutor.Prepare(write.Intent,write);
                var journal=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                if(journal.State!=SqlWriteJournalState.NotRecorded)
                    throw new InvalidOperationException("Special-form fault needs a fresh operation.");
                // Audit happens after the native charge UPDATE. A change to
                // historical quantity/formula/price can otherwise leave all
                // selected and neighboring charge amounts exactly correct.
                if(faultColumn.Length!=0)
                {
                    using var poison=new SqlCommand($"""
                        CREATE TRIGGER dbo.[{name}] ON dbo.change_log AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            IF EXISTS(SELECT 1 FROM inserted WHERE entity=N'act' AND entity_id={target})
                                UPDATE dbo.act_lines SET {faultColumn} WHERE act_id={target};
                        END
                        """,conn,tx);
                    poison.ExecuteNonQuery();
                }
                var refused=false;
                try
                {
                    _=write.Apply(conn,tx,write.Intent);
                    if(faultColumn.Length==0 &&
                        (SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,count)!=beforeLines ||
                         !SqlActChargeOriginal.Read(conn,tx,annex,act,SqlActChargeField.Pnr,
                             allowExtras:true,allowSpecialForms:true).Value.Equals(SqlWriteValue.From(271.25d))))
                        throw new InvalidOperationException("Special-form valid control changed historical lines or lost its charge.");
                }
                catch(SqlWriteDependencyException ex) when
                    (ex.Message=="При начислении особой формы изменились исторические строки КС.")
                { refused=true; }
                if(refused!=(faultColumn.Length!=0))
                    throw new InvalidOperationException("Special-form historical line protection failed: "+faultColumn);
            }
            tx.Rollback();
        }
        var final=Basis();
        if(!final.Identity.SameNative(original.Identity) || !final.Value.Equals(original.Value) ||
            !Collateral().Equals(originalTransport) || Audits()!=afterInverseAudits)
            throw new InvalidOperationException("Rollback-only special-form probes changed the ordinary linked fixture.");
    }

    private static void VerifySpecialFinancialCharges(string cs,string nonce,long annex,long act,Guid session,long agreement)
    {
        foreach(var (mode,field) in new[]{("sum",SqlActChargeField.Smr),("percent",SqlActChargeField.Smr),
            ("systems",SqlActChargeField.Smr),("pos",SqlActChargeField.Pnr),("pos",SqlActChargeField.Transport)})
        foreach(var fault in new[]{"","peer-after-snapshot","metadata-after-journal","own-line-after-journal","peer-after-noop"})
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            var tag="qa_"+Guid.NewGuid().ToString("N")[..20];
            using(var setup=new SqlCommand("""
                INSERT dbo.tags([key],name,rules) VALUES(@tag,N'QA linked special charge',N'{"vat_top":true}');
                UPDATE dbo.contracts SET form=@tag,smr_mode=@mode WHERE id=@doc;
                UPDATE dbo.acts SET smr_by_system=1,smr_amount=10.25,transport_amount=5.5,pnr_amount=1.25 WHERE id=@act AND contract_id=@doc;
                DELETE dbo.meta WHERE [key] IN (@initial,@deductions);
                INSERT dbo.meta([key],[value]) VALUES(@initial,N'{"Year":2026,"StartNet":1200.15,"YearNet":1.02}'),(@deductions,@withholding);
                """,conn,tx))
            {
                setup.Parameters.Add("@tag",SqlDbType.NVarChar,32).Value=tag;
                setup.Parameters.Add("@mode",SqlDbType.NVarChar,32).Value=mode;
                setup.Parameters.Add("@doc",SqlDbType.BigInt).Value=annex;
                setup.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
                setup.Parameters.Add("@initial",SqlDbType.NVarChar,512).Value=SqlServerKsInitialCosts.Key(agreement);
                setup.Parameters.Add("@deductions",SqlDbType.NVarChar,512).Value=SqlServerKsExplicitGroups.OptionalDeductionsKey(agreement);
                setup.Parameters.Add("@withholding",SqlDbType.NVarChar,-1).Value="["+act.ToString(CultureInfo.InvariantCulture)+"]";
                setup.ExecuteNonQuery();
            }
            SqlActChargeOriginal Read()=>SqlActChargeOriginal.ReadEditable(conn,tx,annex,act,[field]).Single();
            var basis=Read();
            if(!basis.SpecialFinancialCharge || basis.DisplayedOpeningGraph is null)
                throw new InvalidOperationException("Missing special financial graph.");
            var noOp=fault=="peer-after-noop";
            var amount=Convert.ToDecimal(basis.Value.Value,CultureInfo.InvariantCulture)+(noOp?0m:1.25m);
            var write=SqlActChargeCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),session,amount);
            void Prepare(SqlActChargeCommand command)
            {
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                SqlWriteScopeLocks.Acquire(conn,tx,prepared.ExecutionScope);
                if(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State!=SqlWriteJournalState.NotRecorded)
                    throw new InvalidOperationException("Expected a fresh special financial operation.");
            }
            Prepare(write);
            var peerSql=$"UPDATE a SET pnr_amount=COALESCE(pnr_amount,0)+0.0000001 FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id WHERE c.agreement_id={agreement} AND c.kind=N'main';";
            if(fault=="peer-after-snapshot")
            {
                using var stale=new SqlCommand(peerSql,conn,tx);
                if(stale.ExecuteNonQuery()==0) throw new InvalidOperationException("Missing main peer control.");
            }
            else if(fault.Length!=0)
            {
                var sql=fault switch
                {
                    "metadata-after-journal"=>$"UPDATE dbo.meta SET [value]=[value]+N' ' WHERE [key]=N'{SqlServerKsExplicitGroups.OptionalDeductionsKey(agreement)}';",
                    "own-line-after-journal"=>$"UPDATE dbo.act_lines SET work_price=COALESCE(work_price,0)+0.0000001 WHERE act_id={act};",
                    _=>peerSql
                };
                using var poison=new SqlCommand($"""
                    CREATE TRIGGER dbo.[qa_special_{Guid.NewGuid():N}] ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{write.Intent.OperationId:D}') BEGIN {sql} END;
                    END
                    """,conn,tx);
                poison.ExecuteNonQuery();
            }
            try
            {
                var ack=write.ApplyAndRecord(conn,tx,write.Intent);
                if(fault.Length!=0) throw new InvalidOperationException("Special charge missed "+fault);
                if(!Read().Value.Equals(SqlActChargeOriginal.Prepare(amount)))
                    throw new InvalidOperationException("Special financial charge did not store its native value.");
                // This models the confirmed in-transaction postimage only;
                // the entire fixture is rolled back, not a COMMIT acceptance.
                var undo=write.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,ack),Guid.NewGuid());
                Prepare(undo);
                var undone=undo.ApplyAndRecord(conn,tx,undo.Intent);
                if(!Read().Value.Equals(basis.Value)) throw new InvalidOperationException("Special financial inverse lost its value.");
                var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,undone),Guid.NewGuid());
                Prepare(redo);
                _=redo.ApplyAndRecord(conn,tx,redo.Intent);
                if(!Read().Value.Equals(SqlActChargeOriginal.Prepare(amount))) throw new InvalidOperationException("Special financial redo lost its value.");
            }
            catch(Exception ex) when(fault.Length!=0 && ex is SqlWriteDependencyException or InvalidDataException)
            { /* Expected exact stale/collateral refusal before COMMIT. */ }
            finally { tx.Rollback(); }
        }
    }

    private static void VerifyLinkedInitialNet(string cs,string nonce,long annex,long act,Guid session,
        long agreement,string name)
    {
        const string initial="  {\"Year\":2026,\"StartNet\":101.24,\"YearNet\":1.02}  ";
        var key=SqlServerKsInitialCosts.Key(agreement);
        foreach(var fault in new[] { "", "own-lines", "own-rows-exact", "owner-vat", "peer-native-pnr", "initial-net" })
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            // The seeded agreement includes a signed historical act. First
            // prove that it blocks this narrow path, then use an unsigned
            // variant in the same rollback-only owned transaction.
            SqlServerKsExplicitGroups.WriteMeta(conn,tx,key,initial);
            SqlActChargeOriginal[] Read()=>SqlActChargeOriginal.ReadEditable(conn,tx,annex,act,
                [SqlActChargeField.Pnr,SqlActChargeField.Transport]);
            var signedRefused=false;
            try { _=Read(); } catch(SqlWriteDependencyException) { signedRefused=true; }
            if(!signedRefused) throw new InvalidOperationException("Signed peer did not fence the linked initial-net edit.");
            using(var unlock=new SqlCommand("""
                UPDATE dbo.acts SET signed=0 WHERE signed=1 AND contract_id IN
                    (SELECT id FROM dbo.contracts WHERE agreement_id=@agreement AND kind IN (N'main',N'dop'));
                """,conn,tx))
            {
                unlock.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreement;
                unlock.ExecuteNonQuery();
            }
            var basis=Read().Single();
            if(basis.Field!=SqlActChargeField.Pnr || basis.Identity.LinkedInitialNet!=initial)
                throw new InvalidOperationException("Initial-net editor admitted another charge or normalized the raw operand.");
            var write=SqlActChargeCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),session,271.25m);
            void Prepare(SqlActChargeCommand command)
            {
                var ready=SqlWriteExecutor.Prepare(command.Intent,command);
                if(SqlWritePreparation.Read(conn,tx,ready.ExecutionScope,ready.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State!=SqlWriteJournalState.NotRecorded)
                    throw new InvalidOperationException("Expected a fresh linked initial-net operation.");
            }
            Prepare(write);
            if(fault.Length!=0)
            {
                var sql=fault switch
                {
                    "own-lines"=>$"UPDATE dbo.act_lines SET work_price=COALESCE(work_price,0)+0.0000001 WHERE act_id={act};",
                    "own-rows-exact"=>$"UPDATE dbo.acts SET rows_exact=CASE WHEN rows_exact=1 THEN 0 ELSE 1 END WHERE id={act};",
                    "owner-vat"=>$"UPDATE dbo.contracts SET vat_rate=vat_rate+0.0000001 WHERE id={annex};",
                    "peer-native-pnr"=>$"UPDATE a SET pnr_amount=pnr_amount+0.0000001 FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id WHERE c.agreement_id={agreement} AND c.kind=N'main';",
                    _=>$"UPDATE dbo.meta SET [value]=[value]+N' ' WHERE [key]=N'{key}';"
                };
                using var poison=new SqlCommand($"""
                    CREATE TRIGGER dbo.[{name}] ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{write.Intent.OperationId:D}')
                        BEGIN
                            {sql}
                        END;
                    END
                    """,conn,tx);
                poison.ExecuteNonQuery();
            }
            try
            {
                var ack=write.ApplyAndRecord(conn,tx,write.Intent);
                if(fault.Length!=0) throw new InvalidOperationException("Initial-net charge missed "+fault);
                if(!Read().Single().Value.Equals(SqlWriteValue.From(271.25d)))
                    throw new InvalidOperationException("Initial-net charge did not store only native PNR.");
                // Trusted provider execution is exercised by the existing linked
                // fixture above; this local receipt is the verified in-transaction
                // postimage used to build the inverse without committing test data.
                var undo=write.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,ack),Guid.NewGuid());
                Prepare(undo);
                _=undo.ApplyAndRecord(conn,tx,undo.Intent);
                var restored=Read().Single();
                if(!restored.Value.Equals(basis.Value) || restored.Identity.LinkedInitialNet!=initial)
                    throw new InvalidOperationException("Initial-net inverse lost original PNR or financial metadata.");
            }
            catch(Exception ex) when(fault.Length!=0 && ex is SqlWriteDependencyException or InvalidDataException)
            { /* Fault changed only state outside the selected charge; terminal proof rejects it. */ }
            finally { tx.Rollback(); }
        }
    }
}
