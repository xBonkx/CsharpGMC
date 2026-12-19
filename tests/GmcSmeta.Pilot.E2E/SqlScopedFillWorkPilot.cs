using System.Data;
using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Opt-in only: seed in the new nonce-owned LocalDB before protocol installation,
/// then exercise the same Snapshot/original/prepare/execute/reconciliation as the scoped button.</summary>
internal static class SqlScopedFillWorkPilot
{
    internal const string Profile = "scoped-fill-work-rates-v1";
    internal const string Flag = "--s01-fill-work-rates";

    internal static void Seed(SqlConnection conn, SqlTransaction tx, string nonce)
    {
        if (SqlRuntimeAdmission.Active || tx.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("The fill-work profile can only seed a fresh owned LocalDB fixture.");
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        using var seed = new SqlCommand("""
            IF OBJECT_ID(N'dbo.gmc_write_protocol',N'U') IS NOT NULL
                THROW 51007,'The fill-work profile must be selected before protocol installation',1;
            DECLARE @main bigint=(SELECT id FROM dbo.contracts WHERE number=N'S01-DIAG-3' AND stage_of IS NULL AND kind=N'kp');
            DECLARE @external bigint=(SELECT id FROM dbo.contracts WHERE number=N'S01-DIAG-2' AND stage_of IS NULL);
            DECLARE @section bigint=(SELECT id FROM dbo.systems WHERE contract_id=@main);
            DECLARE @outside bigint=(SELECT id FROM dbo.systems WHERE contract_id=@external);
            IF @section IS NULL OR @outside IS NULL OR @section=@outside
                THROW 51007,'Missing exact fill-work documents',1;

            CREATE INDEX IX_s1_fill_work_systems ON dbo.systems(contract_id,id);
            CREATE INDEX IX_s1_fill_work_positions ON dbo.positions(system_id,id);
            CREATE INDEX IX_s1_fill_work_catalog ON dbo.positions(catalog_item_id,id);
            CREATE INDEX IX_s1_fill_work_act_lines ON dbo.act_lines(position_id,id);

            INSERT dbo.catalog_items([key],name,unit) VALUES(N's01-fill-local',N'Fill local','ea');
            DECLARE @local bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.catalog_items([key],name,unit) VALUES(N's01-fill-catalog',N'Fill catalog','ea');
            DECLARE @catalog bigint=CONVERT(bigint,SCOPE_IDENTITY());
            DECLARE @formulas nvarchar(max)=N' { "work_price":"2*3", "qty":"3+4" } ';

            -- The first displayed local donor has the later native ID.
            INSERT dbo.positions(system_id,[order],catalog_item_id,name,unit,work_price,formulas)
                VALUES(@section,104,@local,N'Fill local','ea',NULL,@formulas),
                      (@section,103,@local,N'Fill local','ea',28.5,N'{}'),
                      (@section,102,NULL,N'Fill local','ea',41.125,N'{}'),
                      (@section,105,@catalog,N'Fill external','ea',0,@formulas),
                      (@section,106,@catalog,N'Fill unmatched','ea',NULL,N'{}'),
                      (@section,107,NULL,N'Fill / no donor','ea',NULL,N'{}');
            -- A child and an out-of-KP row with a donor must not be written.
            DECLARE @parent bigint=(SELECT id FROM dbo.positions WHERE system_id=@section AND [order]=104);
            INSERT dbo.positions(system_id,[order],catalog_item_id,name,unit,work_price,formulas,parent_id,out_of_kp)
                VALUES(@section,108,@catalog,N'Fill child','ea',NULL,N'{}',@parent,0),
                      (@section,109,@catalog,N'Fill outside','ea',NULL,N'{}',NULL,1);

            INSERT dbo.positions(system_id,[order],catalog_item_id,name,unit,work_price)
                VALUES(@outside,101,@local,N'Fill external same catalog','ea',990.25),
                      (@outside,102,@catalog,N'Fill older positive','ea',700),
                      (@outside,103,@catalog,N'Fill newest positive','ea',63.375),
                      (@outside,104,@catalog,N'Fill newer zero','ea',0),
                      (@outside,105,@catalog,N'Fill newer negative','ea',-100);

            -- The separate ordinary document proves rejection as a package,
            -- without giving the successful fixture any signed or linked effects.
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,annex_number)
                SELECT object_id,N'kp',N'Fill link fixture',N'',N'S01-FILL-LINK',N'',22,0,0,
                       N'',N'',42,SYSUTCDATETIME(),N'pos',0,N'',N'',0,N'',N'',0,N'',0,N'',N''
                       FROM dbo.contracts WHERE id=@main;
            DECLARE @linked bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                VALUES(@linked,N'Fill link system',0,N'',N'');
            DECLARE @linkedSystem bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,[order],catalog_item_id,name,unit,work_price,formulas)
                VALUES(@linkedSystem,1,@catalog,N'Fill unlinked target','ea',NULL,@formulas),
                      (@linkedSystem,2,@catalog,N'Fill linked target','ea',NULL,@formulas);
            DECLARE @linkedTarget bigint=(SELECT id FROM dbo.positions WHERE system_id=@linkedSystem AND [order]=2);
            INSERT dbo.acts(contract_id,number,[date],signed) VALUES(@linked,N'Fill link','20261219',0);
            DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.act_lines(act_id,position_id,qty,work_price) VALUES(@act,@linkedTarget,1,18.75);
            """, conn, tx);
        seed.ExecuteNonQuery();
    }

    internal static string[] Run(string cs, string nonce, SqlConnection seed)
    {
        if (SqlRuntimeAdmission.Active)
            throw new InvalidOperationException("Never run the fill-work profile against normal S-01 SQL.");
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using (var tx = seed.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(seed, tx, nonce);
            using var indexProfile = new SqlCommand("""
                SELECT COUNT(*) FROM sys.indexes WHERE name IN
                    (N'IX_s1_fill_work_systems',N'IX_s1_fill_work_positions',N'IX_s1_fill_work_catalog',N'IX_s1_fill_work_act_lines');
                """, seed, tx);
            Check(Equals(indexProfile.ExecuteScalar(), 4), "Dedicated nonce-owned fill-work profile is missing.");
            tx.Commit();
        }
        var outcomes = new List<string>();
        var session = Guid.NewGuid();
        var peer = Guid.NewGuid();
        long Owner(string number)
        {
            using var command = new SqlCommand("SELECT id FROM dbo.contracts WHERE number=@number AND stage_of IS NULL;", seed);
            command.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = number;
            return SqlInteger.RequireInt64(command.ExecuteScalar());
        }
        long Row(long owner, int order)
        {
            using var command = new SqlCommand("""
                SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@owner AND p.[order]=@order;
                """, seed);
            command.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner;
            command.Parameters.Add("@order", SqlDbType.Int).Value = order;
            return SqlInteger.RequireInt64(command.ExecuteScalar());
        }
        var owner = Owner("S01-DIAG-3");
        var donorOwner = Owner("S01-DIAG-2");
        var local = Row(owner, 104);
        var zero = Row(owner, 105);
        var secondCatalog = Row(owner, 106);
        var donor = Row(donorOwner, 103);
        var linkedOwner = Owner("S01-FILL-LINK");
        SqlFinancialGraphOriginal Capture(long document) =>
            Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, _) =>
                SqlFinancialGraphOriginal.Capture(conn, tx, document, nonce), default));
        SqlFinancialGraphCommand? Prepare(long document, Guid actor) =>
            Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, token) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, token);
                Check(checkpoint.EnabledKinds.Contains(SqlFinancialGraphCommand.FixtureKind), "Missing owned numeric manifest.");
                var graph = SqlFinancialGraphOriginal.Capture(conn, tx, document, nonce);
                Check(graph.Identity.ProtocolEpoch == checkpoint.Cursor.ProtocolEpoch, "Scope epoch changed inside Snapshot.");
                var source = SqlCatalogFillWorkSource.Read(conn, tx, document);
                return SqlFinancialGraphCommand.CreateFillWork(graph, source, Guid.NewGuid(), actor);
            }, default));
        SqlWriteExecutionResult Execute(SqlFinancialGraphCommand command) =>
            SqlWriteExecutor.ExecutePrepared(cs, SqlWriteExecutor.Prepare(command.Intent, command));
        SqlWriteExecutionResult Applied(SqlFinancialGraphCommand command)
        {
            var result = Execute(command);
            Check(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId, command.Intent, result),
                "Fill-work writer was rejected: " + result.State + "/" + result.ErrorType + "/" +
                result.SqlErrorNumber?.ToString(CultureInfo.InvariantCulture));
            Check(command.MatchesReadback(Capture(command.Original.Identity.ContractId)), "No exact financial readback.");
            return result;
        }
        long AuditCount()
        {
            using var q = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@owner AND entity_id IN (@local,@zero,@catalog);", seed);
            q.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner;
            q.Parameters.Add("@local", SqlDbType.BigInt).Value = local;
            q.Parameters.Add("@zero", SqlDbType.BigInt).Value = zero;
            q.Parameters.Add("@catalog", SqlDbType.BigInt).Value = secondCatalog;
            return SqlInteger.RequireInt64(q.ExecuteScalar());
        }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        SqlWriteValue Field(SqlFinancialGraphOriginal graph, long id, string field) =>
            graph.Graph.Cells[new(SqlWriteEntity.Position, id, field)];
        void Price(SqlFinancialGraphOriginal graph, long id, double? value) =>
            Check(Field(graph, id, "work_price").Equals(SqlWriteValue.From(value)), "Native price mismatch: " + id);

        var before = Capture(owner);
        Price(before, local, null);
        Price(before, zero, 0d);
        var fill = Prepare(owner, session) ?? throw new InvalidOperationException("Valid profile did not offer fill.");
        Check(fill.PositionIds.Order().SequenceEqual(new[] { local, zero, secondCatalog }.Order()), "Fill selected the wrong package.");
        var applied = Applied(fill);
        var after = Capture(owner);
        Price(after, local, 41.125);
        Price(after, zero, 63.375);
        Price(after, secondCatalog, 63.375);
        Price(after, Row(owner, 103), 28.5);
        foreach (var excluded in new[] { Row(owner, 107), Row(owner, 108), Row(owner, 109) })
            Price(after, excluded, null);
        Check(Field(after, local, "formulas").Equals(SqlWriteValue.From("""{"qty":"3+4"}""")), "Work formula was not removed exactly.");
        Pass("s1_fill_work_keeps_display_donor_precedence_native_empty_values_and_latest_positive");

        var audit = AuditCount();
        var replay = Applied(fill);
        var reconciled = SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, fill.Intent);
        Check(replay.AlreadyRecorded && SqlWriteReceipt.IsConfirmed(session, fill.Intent, reconciled) &&
            AuditCount() == audit, "Repeat/reconcile re-executed the bulk business write.");
        Reject<InvalidOperationException>(() => _ = fill.CreateInverse(peer, applied, Guid.NewGuid()), "Another session obtained Undo");
        var undo = fill.CreateInverse(session, reconciled, Guid.NewGuid());
        var undone = Applied(undo);
        var restored = Capture(owner);
        Check(SqlLinkedFinancialGraph.Same(before.Graph, restored.Graph), "Undo did not restore the full native graph.");
        Price(restored, local, null);
        Price(restored, zero, 0d);
        var redo = undo.CreateInverse(session, undone, Guid.NewGuid());
        var redone = Applied(redo);
        Check(SqlLinkedFinancialGraph.Same(after.Graph, Capture(owner).Graph), "Redo did not reproduce the confirmed prices.");
        Applied(redo.CreateInverse(session, redone, Guid.NewGuid()));
        Pass("s1_fill_work_receipt_replay_reconcile_own_undo_and_redo_preserve_raw_formula_and_null_zero");

        // A newly linked act line after the displayed Snapshot cannot be overwritten.
        // Inject it within a real prepared owned transaction and never commit the fault.
        var lateLink = Prepare(owner, session) ?? throw new InvalidOperationException("Missing fill before synthetic link race.");
        var beforeLateLinkAudit = AuditCount();
        using (var connection = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
        using (var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(connection, transaction, nonce);
                var ready = SqlWriteExecutor.Prepare(lateLink.Intent, lateLink);
                var evidence = SqlWritePreparation.Read(connection, transaction, ready.ExecutionScope, ready.Intent,
                    admitMissing: true, schema32FixtureNonce: nonce);
                Check(evidence.State == SqlWriteJournalState.NotRecorded, "Unexpected receipt in synthetic link race.");
                using var fault = new SqlCommand("""
                    INSERT dbo.act_lines(act_id,position_id,qty,work_price)
                        SELECT id,@position,1,18.75 FROM dbo.acts WHERE contract_id=@fixture AND number=N'Fill link';
                    """, connection, transaction);
                fault.Parameters.Add("@position", SqlDbType.BigInt).Value = local;
                fault.Parameters.Add("@fixture", SqlDbType.BigInt).Value = linkedOwner;
                Check(fault.ExecuteNonQuery() == 1, "The synthetic late act link was not inserted.");
                Reject<SqlWriteDependencyException>(() => _ = lateLink.ApplyAndRecord(connection, transaction, lateLink.Intent),
                    "A newly linked act line was not rejected by the transactional writer.");
            }
            finally { transaction.Rollback(); }
        }
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, lateLink.Intent).State == SqlWriteExecutionState.ConfirmedFenced &&
            AuditCount() == beforeLateLinkAudit && SqlLinkedFinancialGraph.Same(before.Graph, Capture(owner).Graph),
            "Synthetic link race left a price, audit or receipt behind.");
        Pass("s1_fill_work_new_act_link_after_snapshot_refuses_before_writing");

        var stale = Prepare(owner, session) ?? throw new InvalidOperationException("Missing fill before donor drift.");
        var changedDonor = SqlFinancialGraphCommand.CreateInline(Capture(donorOwner), donor, "work_price", "81", Guid.NewGuid(), peer);
        Applied(changedDonor);
        Check(SqlLinkedFinancialGraph.Same(before.Graph, Capture(owner).Graph), "Peer changed the destination instead of the donor.");
        var beforeStaleAudit = AuditCount();
        var rejected = Execute(stale);
        Check(rejected.State == SqlWriteExecutionState.Rejected && rejected.ErrorType == nameof(SqlWriteDependencyException) &&
            AuditCount() == beforeStaleAudit && SqlLinkedFinancialGraph.Same(before.Graph, Capture(owner).Graph),
            "Stale catalog donor affected the destination or was rejected for an unexpected reason.");
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, stale.Intent).State == SqlWriteExecutionState.ConfirmedFenced,
            "Stale intent was not fenced by reconciliation.");
        var refreshed = Prepare(owner, session) ?? throw new InvalidOperationException("Refreshed donor did not yield a fill.");
        Applied(refreshed);
        Price(Capture(owner), zero, 81d);
        Pass("s1_fill_work_stale_external_source_rejects_all_then_fresh_snapshot_uses_peer_price");

        var linkedBefore = Capture(linkedOwner);
        Reject<SqlWriteDependencyException>(() => _ = Prepare(linkedOwner, session), "Package with linked act must be rejected");
        Check(SqlLinkedFinancialGraph.Same(linkedBefore.Graph, Capture(linkedOwner).Graph), "Linked refusal altered the package.");
        Pass("s1_fill_work_any_target_linked_to_an_act_refuses_the_whole_package");
        return outcomes.ToArray();
    }

    private static T Await<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException(message);
    }
}
