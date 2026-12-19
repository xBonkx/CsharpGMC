using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>One opt-in, fresh nonce-owned LocalDB fixture. No runtime or restored DB.</summary>
internal static class SqlKpCopyUndoFixtureChecks
{
    internal const string ProfileId = "s01-kp-copy-undo-v1";

    private const string Cascade = "contract_id bigint NOT NULL REFERENCES dbo.contracts(id) ON DELETE CASCADE,";
    private const string NoAction = "contract_id bigint NOT NULL REFERENCES dbo.contracts(id) ON DELETE NO ACTION,";

    internal static string BaseDdl()
    {
        var baseline = PilotSchema.Ddl;
        var start = baseline.IndexOf("CREATE TABLE dbo.attachments (", StringComparison.Ordinal);
        var end = start < 0 ? -1 : baseline.IndexOf(");", start, StringComparison.Ordinal);
        var fk = baseline.IndexOf(Cascade, StringComparison.Ordinal);
        if (start < 0 || end < 0 || fk < start || fk >= end ||
            fk != baseline.LastIndexOf(Cascade, StringComparison.Ordinal))
            throw new InvalidOperationException("The exact synthetic attachments FK changed.");
        // Only this fixture creates the attachment edge with NO ACTION.
        // Never drop or rewrite a constraint on an existing database.
        return baseline[..fk] + NoAction + baseline[(fk + Cascade.Length)..];
    }

    private const string Indexes = """
        CREATE INDEX IX_s1_copy_owner ON dbo.contracts(object_id,id);
        CREATE INDEX IX_s1_copy_base ON dbo.contracts(base_contract_id,id);
        CREATE INDEX IX_s1_copy_stage ON dbo.contracts(stage_of,id);
        CREATE INDEX IX_s1_copy_sys_owner ON dbo.systems(contract_id,id);
        CREATE INDEX IX_s1_copy_sys_parent ON dbo.systems(parent_id,id);
        CREATE INDEX IX_s1_copy_sys_stage ON dbo.systems(stage_sys_src,id);
        CREATE INDEX IX_s1_copy_pos_parent ON dbo.positions(parent_id,id);
        CREATE INDEX IX_s1_copy_pos_stage ON dbo.positions(stage_src,id);
        CREATE INDEX IX_s1_copy_acts ON dbo.acts(contract_id,id);
        CREATE INDEX IX_s1_copy_act_lines ON dbo.act_lines(position_id,id);
        CREATE INDEX IX_s1_copy_ship_lines ON dbo.shipment_lines(position_id,id);
        CREATE INDEX IX_s1_copy_smr ON dbo.smr_costs(contract_id,id);
        CREATE INDEX IX_s1_copy_specs ON dbo.spec_revisions(contract_id,id);
        CREATE INDEX IX_s1_copy_prices ON dbo.price_history(contract_id,id);
        """;

    internal static int CheckFixtureDdl()
    {
        var selected = BaseDdl();
        Check(selected.Replace(NoAction, Cascade, StringComparison.Ordinal) == PilotSchema.Ddl,
            "The opted-in fixture changed more than the exact attachment edge.");
        var shape = SqlSchema32ReviewChecks.SyntheticShapeDdl + "\n" + Indexes;
        var ddl = selected + "\n" + shape;
        var inlineLead = new Dictionary<(string Table, string Column), string> {
            [("agreement_migration_links", "document_id")] = "CREATE TABLE dbo.agreement_migration_links(document_id bigint NOT NULL PRIMARY KEY,",
            [("procurement", "position_id")] = "position_id bigint NOT NULL UNIQUE REFERENCES dbo.positions(id),"
        };
        bool HasLead(string table, string column) => ddl.Contains($"ON dbo.{table}({column},", StringComparison.Ordinal) ||
            inlineLead.TryGetValue((table, column), out var declaration) && ddl.Contains(declaration, StringComparison.Ordinal);
        foreach (var edge in SqlKpCopyUndoSql.Incoming)
            Check(HasLead(edge.Table, edge.Column), "Missing fixture leading key: " + edge.Table + "." + edge.Column);
        Check(HasLead("contracts","object_id") && HasLead("systems","contract_id") && HasLead("positions","system_id"),
            "Missing physical copy owner key in synthetic definitions.");
        Check(ddl.Contains("vat_rate float NOT NULL", StringComparison.Ordinal) &&
            ddl.Contains("stage_of bigint NULL", StringComparison.Ordinal) &&
            ddl.Contains("annex_number nvarchar", StringComparison.Ordinal) &&
            SqlWriteGeneratedIds.FixtureColumnDdl.Contains("generated_identity varbinary(max)", StringComparison.OrdinalIgnoreCase),
            "Copy requires a standalone document, native VAT and an exact generated-identity receipt.");
        Check(SqlKpCopyUndoSql.SchemaSql().Contains("fk.delete_referential_action<>0", StringComparison.Ordinal) &&
            SqlKpCopyUndoSql.RemovalSql.Contains("OPENJSON(@positionsJson)", StringComparison.Ordinal) &&
            !SqlWriteProtocolAdmission.RuntimeInstallKinds.Contains(SqlKpCopyCommand.FixtureKind) &&
            !SqlWriteProtocolAdmission.Fixture32Kinds.Contains(SqlKpCopyCommand.FixtureKind),
            "Fixture must not widen default/runtime admission, claim SQL 2012 support, or weaken cascading-FK refusal.");
        Console.WriteLine($"PASS {ProfileId}: synthetic shape/leading-key definition check. No SQL opened.");
        return 0;
    }

    internal static int CheckLiveRegistry()
    {
        if (!SqlWriteProtocolAdmission.IsFixture32Kind(SqlKpCopyCommand.FixtureKind) ||
            SqlWriteProtocolAdmission.RuntimeInstallKinds.Contains(SqlKpCopyCommand.FixtureKind) ||
            SqlWriteProtocolAdmission.Fixture32Kinds.Contains(SqlKpCopyCommand.FixtureKind))
        {
            Console.Error.WriteLine($"REFUSED {ProfileId}: exact optional copy adapter not registered safely. No SQL opened.");
            return 2;
        }
        using var manifest = new SqlCommand();
        var sql = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(manifest);
        if (!manifest.Parameters.Contains("@manifestKpCopyKind") ||
            !Equals(manifest.Parameters["@manifestKpCopyKind"].Value, SqlKpCopyCommand.FixtureKind) ||
            !sql.Contains("DATALENGTH(@manifestKpCopyKind)", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"REFUSED {ProfileId}: exact optional manifest extension missing. No SQL opened.");
            return 2;
        }
        Console.WriteLine($"PASS {ProfileId}: exact optional adapter registered; defaults remain disabled. No SQL opened.");
        return 0;
    }

    internal static void Run(string cs, string nonce, SqlConnection seed, Action<string> stage, List<string> passed)
    {
        if (SqlRuntimeAdmission.Active || !OperatingSystem.IsWindows())
            throw new InvalidOperationException("Windows fresh owned LocalDB only; not runtime.");
        stage("confirm_nonce_provenance");
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using (var bind = seed.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(seed, bind, nonce);
            bind.Rollback();
        }

        stage("seed_source_and_enable_tracking");
        // Registering the peer attachment below writes its metadata only.
        // No file is created or opened at this synthetic UNC location.
        var objectId = SqlServerWorkspace.CreateObject(cs,
            new ObjectProperties("Synthetic R42.03 owner", Folder: @"\\s1-fixture.invalid\never-open"),
            SqlServerDatabase.Revision(seed));
        const double companyVat = 20.25d;
        long companyId;
        using (var company = new SqlCommand(
            "INSERT dbo.companies(name,vat_rate) OUTPUT inserted.id VALUES(N'Synthetic R42.03 company',@vat);", seed))
        {
            company.Parameters.Add("@vat", SqlDbType.Float).Value = companyVat;
            companyId = SqlInteger.RequireInt64(company.ExecuteScalar());
        }
        var source = SqlServerWorkspace.CreateEmptyContract(cs, objectId,
            new("kp", "R42.03", "19.12.2026", "Synthetic source", companyId, null), SqlServerDatabase.Revision(seed));

        using (var master = new SqlConnection(new SqlConnectionStringBuilder(cs)
            { InitialCatalog = "master", Pooling = false }.ConnectionString))
        {
            master.Open();
            using var options = new SqlCommand("ALTER DATABASE [" + seed.Database +
                "] SET ALLOW_SNAPSHOT_ISOLATION ON; ALTER DATABASE [" + seed.Database +
                "] SET CHANGE_TRACKING = ON (CHANGE_RETENTION=2 DAYS,AUTO_CLEANUP=ON);", master);
            options.ExecuteNonQuery();
        }

        stage("seed_schema32_and_journal");
        long peerSourceRow;
        using (var setup = seed.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(seed, setup, nonce);
            using (var shape = new SqlCommand(SqlSchema32ReviewChecks.SyntheticShapeDdl + "\n" + Indexes, seed, setup))
                shape.ExecuteNonQuery();
            using (var graph = new SqlCommand("""
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@source,N'Synthetic root',1,N'Root ',N'1');
                DECLARE @root bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,parent_id,name,[order],heading,source_num)
                    VALUES(@source,@root,N'Synthetic child',2,N'Child ',N'1.1');
                DECLARE @child bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,[order])
                    VALUES(@root,N'Synthetic position',2,27.25,1);
                DECLARE @parent bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,parent_id,name,qty,price,[order])
                    VALUES(@root,@parent,N'Synthetic component',3,4.125,2);
                INSERT dbo.positions(system_id,name,qty,price,[order],note)
                    VALUES(@child,N'Synthetic peer row',2,17.50,1,N'Native note ');
                SELECT CONVERT(bigint,SCOPE_IDENTITY());
                """, seed, setup))
            {
                graph.Parameters.Add("@source", SqlDbType.BigInt).Value = source;
                peerSourceRow = SqlInteger.RequireInt64(graph.ExecuteScalar());
            }
            using (var journal = new SqlCommand(SqlWriteProtocolSchema.JournalDdl + "\n" +
                SqlWriteGeneratedIds.FixtureColumnDdl + "\nALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING;",
                seed, setup))
                journal.ExecuteNonQuery();
            setup.Commit();
        }
        stage("install_disabled_guards_and_protocol");
        var epoch = SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32Fixture(cs, nonce);
        RegisterDisabledCopy(cs, nonce);
        var owner = Guid.NewGuid();
        var peer = Guid.NewGuid();
        void Pass(string name) { passed.Add(name); Console.WriteLine("PASS " + name); }
        T Await<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
        T Snapshot<T>(Func<SqlConnection, SqlTransaction, CancellationToken, T> action) =>
            Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, action, default));
        SqlWriteFeedCursor Cursor() => Snapshot((c,t,ct) => SqlFeedSnapshot.CaptureSchema32ReadCursor(c,t,ct));
        stage("snapshot_source");
        var original = Snapshot((c,t,ct) => SqlKpCopySourceSnapshot.CaptureWithinSnapshot(c,t,nonce,objectId,source,
            SqlFeedSnapshot.CaptureSchema32ReadCursor(c,t,ct),ct));
        Check(original.Cursor.ProtocolEpoch == epoch && peerSourceRow > 0, "Fixture epoch or source row missing.");
        var revision = SqlServerDatabase.Revision(seed);
        stage("enable_synthetic_cases");
        SetScenarioKinds(cs, nonce, true);
        try
        {
            stage("copy_and_own_inverse");
            var clean = Copy("Owned inverse");
            var undo = Undo(clean);
            // Do not hand the immediate ACK to the client. A fresh transport must
            // read the already committed receipt; not a physical network fault.
            _ = Execute(undo.Intent, undo);
            var recovered = Recover(undo.Intent);
            Confirm(undo.Intent, recovered);
            Check(recovered.AlreadyRecorded, "Undo reconciliation did not find the existing receipt.");
            var repeated = Recover(undo.Intent);
            Confirm(undo.Intent, repeated);
            Check(repeated.AlreadyRecorded && Counts(clean.Map) == (0,0,0) &&
                JournalRows(undo.Intent) == 1 && UndoAudit(clean.Map.TargetId) == 1, "Undo receipt or terminal graph was not exact.");
            Pass("r4203_own_copy_and_undo_exact_tree_reconciled_without_replaying_delete");

            stage("fence_never_submitted_copy");
            var beforeMissing = DocumentCount();
            var missing = StageCopy("Never submitted");
            var fence = Recover(missing.Intent);
            var refence = Recover(missing.Intent);
            Check(fence.State == SqlWriteExecutionState.ConfirmedFenced &&
                SqlWriteReceipt.IsConfirmedNonApplication(owner, missing.Intent, refence, journalOnly: true) &&
                JournalRows(missing.Intent) == 1 && DocumentCount() == beforeMissing,
                "F5 did not settle the never-submitted copy without inserting a document.");
            Pass("r4203_missing_receipt_fenced_without_copy");

            stage("refuse_peer_price");
            var priced = Copy("Peer price");
            var position = priced.Map.Positions.Single(x => x.Source == peerSourceRow).Target;
            var price = SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs, nonce,
                [(priced.Map.TargetId, position)], SqlPositionNumericField.SalePrice).Single();
            var peerPrice = SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce, price, Guid.NewGuid(), peer, "41");
            Confirm(peerPrice.Intent, Execute(peerPrice.Intent, peerPrice));
            var reject = Undo(priced);
            var stale = Execute(reject.Intent, reject);
            Check(stale.State == SqlWriteExecutionState.Rejected && stale.ErrorType == nameof(SqlWriteDependencyException) &&
                Counts(priced.Map) == (1,2,3) && UndoAudit(priced.Map.TargetId) == 0 &&
                JournalRows(reject.Intent) == 0 && Equals(
                    SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,
                        [(priced.Map.TargetId,position)],SqlPositionNumericField.SalePrice).Single().Price.Value,41d),
                "The peer price was overwritten, or Undo failed for the wrong reason.");
            Pass("r4203_own_undo_refuses_peer_price_at_same_physical_id");

            stage("refuse_peer_attachment");
            var filed = Copy("Peer attachment");
            var before = Await(SqlServerAttachments.CaptureOwnedSchema32Async(cs, nonce, filed.Map.TargetId));
            var folder = SqlServerAttachments.StorageFolder(cs, filed.Map.TargetId, before.Folder);
            var file = SqlAttachmentRegisterCommand.CreateOwnedSchema32(cs,nonce,before,
                [new("fixture.pdf",Path.Combine(folder,"fixture.pdf"),12)],false,Guid.NewGuid(),peer);
            Confirm(file.Intent, Execute(file.Intent,file));
            var protectedUndo = Undo(filed);
            var dependent = Execute(protectedUndo.Intent,protectedUndo);
            Check(dependent.State == SqlWriteExecutionState.Rejected && dependent.SqlErrorNumber == 51007 &&
                Counts(filed.Map) == (1,2,3) && UndoAudit(filed.Map.TargetId) == 0 && JournalRows(protectedUndo.Intent) == 0 &&
                Await(SqlServerAttachments.CaptureOwnedSchema32Async(cs,nonce,filed.Map.TargetId)).Entries.Count == 1,
                "Undo did not refuse the real peer attachment or changed the owned graph.");
            Pass("r4203_own_undo_refuses_new_attachment_even_without_cascade");

            stage("prove_unchanged_source");
            Check(Snapshot((c,t,ct) => SqlKpCopySourceSnapshot.CaptureWithinSnapshot(c,t,nonce,objectId,source,
                SqlFeedSnapshot.CaptureSchema32ReadCursor(c,t,ct),ct).NativeDigest) == original.NativeDigest &&
                SqlServerDatabase.Revision(seed) == revision, "Source or legacy revision changed.");
            Pass("r4203_source_native_graph_and_legacy_revision_unchanged");
            stage("restore_disabled_synthetic_cases");
        }
        catch (Exception scenario)
        {
            // Preserve the actual failing case when cleanup also fails. This
            // isolated DB is retained; the runner must never treat it as PASS.
            try { SetScenarioKinds(cs, nonce, false); }
            catch (Exception cleanup) { throw new AggregateException(scenario, cleanup); }
            throw;
        }
        SetScenarioKinds(cs, nonce, false);

        SqlKpCopyCommand StageCopy(string label)
        {
            var basis = Await(SqlKpCopyCommand.CaptureAsync(cs,nonce,objectId,source,Cursor()));
            Check(basis.SourceCompanyId == companyId && basis.SourceDocument is
                { Kind: "kp", IsStage: false, StageRest: false, BaseContractId: null,
                    LegalIdentity: { AgreementId: null, AnnexNumber: "" } },
                "The synthetic source is not an ordinary, company-bearing standalone KP.");
            return new(nonce,basis,new("kp",label,"19.12.2026",label,null,null),Guid.NewGuid(),owner);
        }

        (SqlKpCopyCommand Command, SqlWriteExecutionResult Ack, SqlKpCopyReceiptMap Map) Copy(string label)
        {
            var command = StageCopy(label);
            _ = Execute(command.Intent,command);
            var ack = Recover(command.Intent);
            Confirm(command.Intent,ack);
            Check(ack.AlreadyRecorded,"Copy lost-ACK reconciliation did not find the existing receipt.");
            var map = Snapshot((c,t,ct) => SqlKpCopyReceiptMap.Decode(SqlKpCopyReceiptMap.ReadStored(c,t,command.Intent,ct),
                command.Intent,nonce,source));
            Check(map.DestinationDigest is not null && map.Sections.Count == 2 && map.Positions.Count == 3 &&
                Counts(map) == (1,2,3), "Copy receipt did not prove the full generated target.");
            var published = Await(command.ReadConfirmedAsync(cs,owner,ack));
            Check(published.Id == map.TargetId && !published.Superseded && published.Navigation is { } navigation &&
                navigation.Object.Id == objectId &&
                navigation.Documents.SingleOrDefault(d => d.Id == map.TargetId)?.CompanyId == companyId &&
                JournalRows(command.Intent) == 1,
                "The same journal-only copy must publish its exact member and inherited organization.");
            using (var vat = new SqlCommand("SELECT vat_rate FROM dbo.contracts WHERE id=@target AND object_id=@owner;",seed))
            {
                vat.Parameters.Add("@target",SqlDbType.BigInt).Value=map.TargetId;
                vat.Parameters.Add("@owner",SqlDbType.BigInt).Value=objectId;
                Check(SqlServerWorkspace.MatchesScopedCopyVat(vat.ExecuteScalar(),companyVat), "Native VAT changed.");
            }
            return (command,ack,map);
        }
        SqlKpCopyCommand Undo((SqlKpCopyCommand Command,SqlWriteExecutionResult Ack,SqlKpCopyReceiptMap Map) copy) =>
            Await(copy.Command.PrepareOwnUndoAsync(cs,owner,copy.Ack,Guid.NewGuid(),Cursor(),copy.Map.TargetId));
        SqlWriteExecutionResult Execute(SqlWriteIntent intent,ISqlWriteAdapter adapter) =>
            SqlWriteExecutor.Execute(cs,intent,adapter);
        SqlWriteExecutionResult Recover(SqlWriteIntent intent) => SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,intent);
        long UndoAudit(long target) => Snapshot((c,t,ct) =>
        {
            using var cmd = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'contract' AND action=N'undo_kp_copy' AND entity_id=@id;",c,t);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=target;
            return SqlInteger.RequireInt64(cmd.ExecuteScalar());
        });
        int DocumentCount() => Snapshot((c,t,ct) =>
            Workspace.ReadObjectDocumentMetadata(c, checked((int)objectId), t, ct).Count);
        long JournalRows(SqlWriteIntent intent) => Snapshot((c,t,ct) =>
        {
            using var cmd = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation;",c,t);
            cmd.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=intent.OperationId;
            return SqlInteger.RequireInt64(cmd.ExecuteScalar());
        });
        (long,long,long) Counts(SqlKpCopyReceiptMap map) => Snapshot((c,t,ct) =>
        {
            using var cmd = new SqlCommand("""
                SELECT (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id=@target AND object_id=@owner),
                   (SELECT COUNT_BIG(*) FROM dbo.systems s JOIN OPENJSON(@systems) WITH(id bigint '$') n ON n.id=s.id),
                   (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN OPENJSON(@positions) WITH(id bigint '$') n ON n.id=p.id);
                """,c,t);
            cmd.Parameters.Add("@target",SqlDbType.BigInt).Value=map.TargetId;
            cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=objectId;
            cmd.Parameters.Add("@systems",SqlDbType.NVarChar,-1).Value=System.Text.Json.JsonSerializer.Serialize(map.Sections.Select(x=>x.Target));
            cmd.Parameters.Add("@positions",SqlDbType.NVarChar,-1).Value=System.Text.Json.JsonSerializer.Serialize(map.Positions.Select(x=>x.Target));
            using var result=cmd.ExecuteReader();
            Check(result.Read(),"Missing exact undo graph counts.");
            var counts=(result.GetInt64(0),result.GetInt64(1),result.GetInt64(2));
            Check(!result.Read()&&!result.NextResult(),"Ambiguous undo graph counts.");
            return counts;
        });
    }

    private static void RegisterDisabledCopy(string cs,string nonce)
    {
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
        using var verify = new SqlCommand { Connection=conn,Transaction=tx };
        verify.CommandText="SELECT CASE WHEN "+SqlWriteProtocolAdmission.BindAdapterManifest(verify,
            SqlWriteProtocolAdmission.Fixture32Kinds.ToArray(),requireDisabled:true)+
            " AND NOT EXISTS(SELECT 1 FROM dbo.gmc_write_operations) THEN 1 ELSE 0 END;";
        Check(Equals(verify.ExecuteScalar(),1),"Fresh exact disabled owned fixture manifest required.");
        using var add = new SqlCommand("INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,0);",conn,tx);
        add.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlKpCopyCommand.FixtureKind;
        Check(add.ExecuteNonQuery()==1,"Cannot register disabled owned test kind.");
        tx.Commit();
    }

    private static void SetScenarioKinds(string cs,string nonce,bool enabled)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
        using var change = new SqlCommand("""
            UPDATE dbo.gmc_write_adapters SET enabled=@enabled
                WHERE protocol_version=2 AND kind IN(@copy,@price,@attachment) AND enabled<>@enabled;
            """,conn,tx);
        change.Parameters.Add("@enabled",SqlDbType.Bit).Value=enabled;
        change.Parameters.Add("@copy",SqlDbType.NVarChar,64).Value=SqlKpCopyCommand.FixtureKind;
        change.Parameters.Add("@price",SqlDbType.NVarChar,64).Value=SqlPurchasePriceKeyCommand.FixtureKind;
        change.Parameters.Add("@attachment",SqlDbType.NVarChar,64).Value=SqlAttachmentRegisterCommand.FixtureKind;
        Check(change.ExecuteNonQuery()==3,"Missing exact synthetic scenario kinds.");
        tx.Commit();
    }

    private static void Confirm(SqlWriteIntent intent,SqlWriteExecutionResult result) =>
        Check(SqlWriteReceipt.IsConfirmed(intent.ClientSessionId,intent,result),
            "Synthetic scoped command not confirmed: "+result.State+"/"+result.ErrorType+"/"+result.SqlErrorNumber);

    private static void Check(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
