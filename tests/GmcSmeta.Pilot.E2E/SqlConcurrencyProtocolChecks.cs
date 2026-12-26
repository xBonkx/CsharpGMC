using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>
/// Isolated SQL primitive experiments only, not a production writer or permission/dependency adapter.
/// Runs exclusively after the retained runner has created its own synthetic fixture.
/// </summary>
internal static class SqlConcurrencyProtocolChecks
{
    internal static string[] Run(string cs, string nonce, int document, long row, long otherRow, Action<string?>? setPhase = null)
    {
        var builder = new SqlConnectionStringBuilder(cs);
        if (!builder.DataSource.StartsWith("(localdb)\\GmcSqlConcur_", StringComparison.OrdinalIgnoreCase) ||
            !builder.InitialCatalog.StartsWith("GmcSmetaPilot_SqlConcur_", StringComparison.Ordinal) || !builder.IntegratedSecurity)
            throw new InvalidOperationException("Owned protocol fixture required.");
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var provenance = new SqlCommand("SELECT token FROM dbo.__pilot_provenance WHERE database_name=DB_NAME()", conn))
            if (!Equals(provenance.ExecuteScalar(), nonce)) throw new InvalidOperationException("Fixture nonce mismatch.");
        var results = new List<string>();
        void Pass(string name) { results.Add(name); Console.WriteLine("PASS " + name); }
        SqlWriteClientAdmission.RequireLegacyWorkspace(conn);
        Pass("s1_legacy_workspace_accepts_clean_fixture_before_protocol_install");
        CheckLegacyMetadataVisibility(conn, protocolPresent: false);
        Pass("s1_legacy_workspace_requires_visible_metadata_before_accepting_clean_fixture");

        using var second = new SqlConnection(cs);
        second.Open();
        // The fixture is still clean. Existing legacy writers keep the shared
        // protocol barrier for their entire transaction, not just admission.
        var protocolExclusive = new SqlWriteScopePlan([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]);
        using (var legacy = conn.BeginTransaction(IsolationLevel.Serializable))
        {
            if (string.IsNullOrWhiteSpace(SqlServerDatabase.LockRevision(conn, legacy)))
                throw new InvalidOperationException("Clean fixture did not admit its legacy writer.");
            ExpectBlocked(second, protocolExclusive);
            legacy.Rollback();
        }
        // Technical writers keep their own revisions. Two independent
        // admissions coexist, and do not hold the legacy global row lock.
        using (var technical = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn, technical);
            using (var legacy = second.BeginTransaction(IsolationLevel.Serializable))
            {
                if (string.IsNullOrWhiteSpace(SqlServerDatabase.LockRevision(second, legacy)))
                    throw new InvalidOperationException("Technical admission interfered with a legacy revision writer.");
                legacy.Rollback();
            }
            ExpectBlocked(second, protocolExclusive);
            technical.Rollback();
        }
        using (var installing = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, installing, protocolExclusive, 0);
            using var legacy = second.BeginTransaction(IsolationLevel.Serializable);
            try
            {
                _ = SqlServerDatabase.LockRevision(second, legacy);
                throw new InvalidOperationException("Legacy writer bypassed exclusive protocol installation.");
            }
            catch (SqlException ex) when (ex.Number == 51005) { }
            finally { legacy.Rollback(); }
            using (var technical = second.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                try
                {
                    SqlWriteClientAdmission.RequireLegacyWriteAdmission(second, technical);
                    throw new InvalidOperationException("Technical writer bypassed exclusive protocol installation.");
                }
                catch (SqlException ex) when (ex.Number == 51005) { }
                finally { technical.Rollback(); }
            }
            installing.Rollback();
        }
        // Even incomplete installation must reject the old writer. Use
        // transactional test-only DDL and leave the clean fixture unchanged.
        using (var partial = conn.BeginTransaction(IsolationLevel.Serializable))
        {
            using (var ddl = new SqlCommand("CREATE TABLE dbo.gmc_write_protocol(id int NOT NULL)", conn, partial))
                ddl.ExecuteNonQuery();
            var refused = false;
            try { _ = SqlServerDatabase.LockRevision(conn, partial); }
            catch (InvalidOperationException) { refused = true; }
            if (!refused) throw new InvalidOperationException("Legacy writer accepted partial protocol installation.");
            refused = false;
            try { SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn, partial); }
            catch (InvalidOperationException) { refused = true; }
            if (!refused) throw new InvalidOperationException("Technical writer accepted partial protocol installation.");
            partial.Rollback();
        }
        using (var cleanAgain = conn.BeginTransaction(IsolationLevel.Serializable))
        {
            if (string.IsNullOrWhiteSpace(SqlServerDatabase.LockRevision(conn, cleanAgain)))
                throw new InvalidOperationException("Legacy admission did not recover after rollback.");
            SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn, cleanAgain);
            cleanAgain.Rollback();
        }
        Pass("legacy_writer_protocol_barrier_and_partial_install_refusal");
        using (var validationTx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteScopeLocks.Acquire(second, validationTx, CellPlan(document, row, "note"), 0);
                throw new InvalidOperationException("Mismatched transaction connection accepted.");
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("Scope locks require", StringComparison.Ordinal)) { }
            try
            {
                var oversized = new SqlWriteScopePlan(Enumerable.Range(1, SqlWriteScopeLocks.MaxRequests + 1).Select(i =>
                    new SqlWriteScopeRequest(Field(i, "note"), SqlWriteLockMode.Exclusive)));
                SqlWriteScopeLocks.Acquire(conn, validationTx, oversized, 0);
                throw new InvalidOperationException("Oversized SQL scope plan accepted.");
            }
            catch (SqlWriteDependencyException) { }
            validationTx.Rollback();
            Pass("invalid_connection_and_parameter_budget_rejected");
        }
        foreach (var target in new[] { (Row: otherRow, Field: "note", Name: "different_rows_shared_parent"),
                     (Row: row, Field: "purchase_price", Name: "same_row_independent_fields_shared_parent") })
        {
            using var firstTx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
            using var secondTx = second.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteScopeLocks.Acquire(conn, firstTx, CellPlan(document, row, "note"), 0);
            SqlWriteScopeLocks.Acquire(second, secondTx, CellPlan(document, target.Row, target.Field), 0);
            firstTx.Rollback();
            secondTx.Rollback();
            Pass(target.Name);
        }
        using (var firstTx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, firstTx, CellPlan(document, row, "note"), 0);
            ExpectBlocked(second, new([new(Field(row, "note"), SqlWriteLockMode.Exclusive)]));
            ExpectBlocked(second, new([new(Structure(document), SqlWriteLockMode.Exclusive)]));
            firstTx.Rollback();
            Pass("same_field_and_structural_overlap_excluded");
        }
        // The ended transaction must not leave a session-owned lock in a pooled connection.
        using (var releasedTx = second.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(second, releasedTx, new([new(Structure(document), SqlWriteLockMode.Exclusive)]), 0);
            releasedTx.Rollback();
            Pass("transaction_owned_locks_released");
        }

        // Failure at the second lock must not be mistaken for an implicit rollback.
        using (var held = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        using (var partial = second.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, held, new([new(Field(row, "note"), SqlWriteLockMode.Exclusive)]), 0);
            try
            {
                SqlWriteScopeLocks.Acquire(second, partial, CellPlan(document, row, "note"), 0);
                throw new InvalidOperationException("Partial lock acquisition unexpectedly succeeded.");
            }
            catch (SqlWriteScopeLockException ex) when (ex.ReturnCode == -1 && ex.FailedIndex == 1) { }

            using var observer = new SqlConnection(cs);
            observer.Open();
            var parentPlan = new SqlWriteScopePlan([new(Structure(document), SqlWriteLockMode.Exclusive)]);
            ExpectBlocked(observer, parentPlan);
            partial.Rollback();
            using var afterRollback = observer.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteScopeLocks.Acquire(observer, afterRollback, parentPlan, 0);
            afterRollback.Rollback();
            held.Rollback();
            Pass("partial_scope_acquisition_rollback_releases_prefix");
        }

        // Exact compact transport uses the same keys and modes as the inline
        // path, including a failed late ordinal and rollback of its prefix.
        var compact = new SqlWriteScopePlan(Enumerable.Range(1, SqlWriteScopeLocks.CompactTransportThreshold + 1)
            .Select(i => new SqlWriteScopeRequest(Field(row + i, "scope_probe"),
                i % 2 == 0 ? SqlWriteLockMode.Shared : SqlWriteLockMode.Exclusive)));
        using (var held = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        using (var partial = second.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, held, new([compact.Requests[^1] with {Mode=SqlWriteLockMode.Exclusive}]), 0);
            try
            {
                SqlWriteScopeLocks.Acquire(second, partial, compact, 0);
                throw new InvalidOperationException("Compact transport accepted a blocked last scope.");
            }
            catch (SqlWriteScopeLockException ex) when (ex.ReturnCode == -1 &&
                ex.FailedIndex == compact.Requests.Count-1) { }
            using var observer = new SqlConnection(cs);
            observer.Open();
            var first = new SqlWriteScopePlan([compact.Requests[0] with {Mode=SqlWriteLockMode.Exclusive}]);
            ExpectBlocked(observer,first);
            partial.Rollback();
            using (var released=observer.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteScopeLocks.Acquire(observer,released,first,0);
                released.Rollback();
            }
            held.Rollback();
        }
        using (var acquired=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn,acquired,compact,0);
            foreach(var request in compact.Requests)
            {
                using var inspect=new SqlCommand("SELECT APPLOCK_MODE(N'public',@r,N'Transaction')",conn,acquired);
                inspect.Parameters.Add("@r",SqlDbType.NVarChar,255).Value=request.Key.Resource;
                if(!Equals(inspect.ExecuteScalar(),request.Mode.ToString()))
                    throw new InvalidOperationException("Compact transport changed the canonical lock mode.");
            }
            acquired.Rollback();
        }
        using (var released=second.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(second,released,compact,0);
            released.Rollback();
        }
        Pass("compact_scope_exact_modes_last_conflict_and_transaction_release");

        // Test-only receipt table. No existing product table is rebuilt or migrated.
        using (var ddl = new SqlCommand("CREATE TABLE dbo.__sql_concur_probe_receipts(" +
                   "operation_id uniqueidentifier NOT NULL PRIMARY KEY,document_id int NOT NULL," +
                   "position_id bigint NOT NULL,before_value nvarchar(max) NOT NULL,after_value nvarchar(max) NOT NULL)", conn))
            ddl.ExecuteNonQuery();
        using (var master = new SqlConnection(new SqlConnectionStringBuilder(cs) { InitialCatalog = "master" }.ConnectionString))
        {
            master.Open();
            using var options = new SqlCommand($"ALTER DATABASE [{builder.InitialCatalog}] SET ALLOW_SNAPSHOT_ISOLATION ON; " +
                $"ALTER DATABASE [{builder.InitialCatalog}] SET CHANGE_TRACKING = ON (CHANGE_RETENTION = 2 DAYS, AUTO_CLEANUP = ON)", master);
            options.ExecuteNonQuery();
        }
        using (var track = new SqlCommand("ALTER TABLE dbo.__sql_concur_probe_receipts ENABLE CHANGE_TRACKING", conn))
            track.ExecuteNonQuery();

        using (var readTx = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            try
            {
                SqlWriteScopeLocks.Acquire(conn, readTx, CellPlan(document, row, "note"), 0);
                throw new InvalidOperationException("Snapshot accepted by write scope acquisition.");
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("Scope locks require READ COMMITTED", StringComparison.Ordinal)) { }
            readTx.Rollback();
        }
        Pass("snapshot_write_scope_rejected");

        var firstOperation = Guid.NewGuid();
        var secondOperation = Guid.NewGuid();
        var initial = ReadChanges(conn, 0).Version;
        using (var slow = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        using (var fast = second.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            InsertReceipt(conn, slow, firstOperation, document, row, "slow before", "slow after");
            InsertReceipt(second, fast, secondOperation, document, otherRow, "fast before", "fast after");
            fast.Commit();
            // Third independent connection: first transaction remains open and invisible.
            using var observer = new SqlConnection(cs);
            observer.Open();
            var beforeSlowCommit = ReadChanges(observer, initial);
            if (!beforeSlowCommit.Operations.Contains(secondOperation) || beforeSlowCommit.Operations.Contains(firstOperation))
                throw new InvalidOperationException("Uncommitted receipt became visible or fast receipt missing.");
            slow.Commit();
            var afterSlowCommit = ReadChanges(observer, beforeSlowCommit.Version);
            if (!afterSlowCommit.Operations.Contains(firstOperation))
                throw new InvalidOperationException("Late committed operation skipped by notification cursor.");
            Pass("late_commit_notification_not_lost");
            if (ReadChanges(observer, afterSlowCommit.Version).Operations.Length != 0)
                throw new InvalidOperationException("Unchanged feed did not advance stably.");
            Pass("unchanged_notification_cursor_stable");
        }
        var rolledBack = Guid.NewGuid();
        var beforeRollback = ReadChanges(conn, initial).Version;
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            InsertReceipt(conn, tx, rolledBack, document, row, "rollback before", "rollback after");
            tx.Rollback();
        }
        if (ReadChanges(conn, beforeRollback).Operations.Contains(rolledBack))
            throw new InvalidOperationException("Rolled back notification exposed.");
        Pass("rollback_notification_absent");

        // Exact cell CAS + actual before/after in one transaction. Other field changes must survive.
        var operation = Guid.NewGuid();
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, tx, CellPlan(document, row, "note"), 0);
            using var update = new SqlCommand("UPDATE dbo.positions SET note=@after " +
                "OUTPUT @operation,@document,inserted.id,ISNULL(deleted.note,N''),ISNULL(inserted.note,N'') " +
                "INTO dbo.__sql_concur_probe_receipts(operation_id,document_id,position_id,before_value,after_value) " +
                "WHERE id=@row AND ISNULL(note,N'') COLLATE Latin1_General_100_BIN2=@before COLLATE Latin1_General_100_BIN2 " +
                "AND DATALENGTH(ISNULL(note,N''))=DATALENGTH(@before)", conn, tx);
            update.Parameters.Add("@row", SqlDbType.BigInt).Value = row;
            update.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operation;
            update.Parameters.Add("@document", SqlDbType.Int).Value = document;
            update.Parameters.Add("@before", SqlDbType.NVarChar, -1).Value = "";
            update.Parameters.Add("@after", SqlDbType.NVarChar, -1).Value = "probe note";
            if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("Cell CAS update failed.");
            tx.Commit();
        }
        using (var receipt = new SqlCommand("SELECT before_value,after_value FROM dbo.__sql_concur_probe_receipts WHERE operation_id=@id", conn))
        {
            receipt.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = operation;
            using var reader = receipt.ExecuteReader();
            if (!reader.Read() || reader.GetString(0) != "" || reader.GetString(1) != "probe note")
                throw new InvalidOperationException("Atomic before/after receipt mismatch.");
        }
        Pass("actual_before_after_receipt_committed");
        // SQL string equality ignores trailing spaces even under BIN2: byte length is required.
        using (var wrongExpected = new SqlCommand("UPDATE dbo.positions SET note=N'wrong' WHERE id=@id " +
                   "AND note COLLATE Latin1_General_100_BIN2=@before COLLATE Latin1_General_100_BIN2 " +
                   "AND DATALENGTH(note)=DATALENGTH(@before)", conn))
        {
            wrongExpected.Parameters.Add("@id", SqlDbType.BigInt).Value = row;
            wrongExpected.Parameters.Add("@before", SqlDbType.NVarChar, -1).Value = "probe note ";
            if (wrongExpected.ExecuteNonQuery() != 0) throw new InvalidOperationException("Trailing-space CAS mismatch accepted.");
        }
        Pass("exact_text_cas_rejects_trailing_space_mismatch");
        foreach (var invalidVersion in new[] { -1L, long.MaxValue })
        {
            try
            {
                ReadChanges(conn, invalidVersion);
                throw new InvalidOperationException("Invalid notification cursor accepted.");
            }
            catch (SqlException ex) when (ex.Number == 51001) { }
        }
        Pass("expired_or_future_cursor_requires_resync");
        if (!ReadChanges(conn, initial).Operations.ToHashSet().SetEquals(ReadChanges(conn, initial).Operations))
            throw new InvalidOperationException("Repeat poll did not expose the same operation identities.");
        Pass("repeat_poll_keeps_operation_identity");
        results.AddRange(SqlWriteJournalChecks.Run(cs, Guid.ParseExact(nonce, "N"), document, otherRow));
        CheckLegacyMetadataVisibility(conn, protocolPresent: true);
        Pass("s1_legacy_workspace_refuses_hidden_and_visible_partial_protocol");
        results.AddRange(SqlWriteAdmissionChecks.Run(cs, Guid.ParseExact(nonce, "N"), document, otherRow, setPhase));
        return results.ToArray();
    }

    // Owned synthetic fixture only: no login, no permanent grants, no changes
    // to the actual operator's permissions. Exercise the same startup guard.
    private static void CheckLegacyMetadataVisibility(SqlConnection conn, bool protocolPresent)
    {
        void Execute(string sql)
        {
            using var command = new SqlCommand(sql, conn);
            command.ExecuteNonQuery();
        }
        void CheckAsProbe(int expected)
        {
            Execute("EXECUTE AS USER = 's1_metadata_probe';");
            try
            {
                using var query = new SqlCommand(SqlWriteClientAdmission.ProtocolFootprintSql, conn);
                if (!Equals(query.ExecuteScalar(), expected))
                    throw new InvalidOperationException("Unexpected legacy footprint evidence under limited metadata permissions.");
                var accepted = false;
                try { SqlWriteClientAdmission.RequireLegacyWorkspace(conn); accepted = true; }
                catch (InvalidOperationException) { }
                if (accepted != (expected == 0))
                    throw new InvalidOperationException("Legacy admission did not fail closed on unknown or present footprint.");
                // The independent writer must obey the same proof, even if
                // its business table grants would otherwise allow a write.
                using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
                accepted = false;
                try { SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn, tx); accepted = true; }
                catch (InvalidOperationException) { }
                if (accepted != (expected == 0))
                    throw new InvalidOperationException("Technical writer admission accepted hidden or present footprint.");
                tx.Rollback();
            }
            finally { Execute("REVERT;"); }
        }
        Execute("CREATE USER [s1_metadata_probe] WITHOUT LOGIN;");
        try
        {
            CheckAsProbe(-1);
            Execute("GRANT VIEW DEFINITION TO [s1_metadata_probe];");
            CheckAsProbe(protocolPresent ? 1 : 0);
            // The trusted full-access deployment contract (826fc49cd) proves
            // legacy absence using visibility of the two mandatory core tables,
            // not a role or database-wide permission screen. An unrelated DENY
            // does not change that metadata witness; a visible footprint still wins.
            Execute("DENY VIEW DEFINITION ON OBJECT::dbo.positions TO [s1_metadata_probe];");
            CheckAsProbe(protocolPresent ? 1 : 0);
            Execute("REVOKE VIEW DEFINITION ON OBJECT::dbo.positions FROM [s1_metadata_probe];");
            CheckAsProbe(protocolPresent ? 1 : 0);
            // Database-wide VIEW DEFINITION is insufficient if either mandatory
            // witness is hidden. Test each separately and restore the grant case.
            foreach (var mandatory in new[] { "meta", "contracts" })
            {
                Execute($"DENY VIEW DEFINITION ON OBJECT::dbo.[{mandatory}] TO [s1_metadata_probe];");
                CheckAsProbe(protocolPresent ? 1 : -1);
                Execute($"REVOKE VIEW DEFINITION ON OBJECT::dbo.[{mandatory}] FROM [s1_metadata_probe];");
                CheckAsProbe(protocolPresent ? 1 : 0);
            }
        }
        finally { Execute("DROP USER [s1_metadata_probe];"); }
    }

    private static SqlWriteScopeKey Structure(int document) => new(SqlWriteEntity.Contract, document, SqlWriteScopeRole.Structure);
    private static SqlWriteScopeKey Field(long row, string field) => new(SqlWriteEntity.Position, row, SqlWriteScopeRole.Field, field);
    private static SqlWriteScopePlan CellPlan(int document, long row, string field) => new([
        new(Structure(document), SqlWriteLockMode.Shared), new(Field(row, field), SqlWriteLockMode.Exclusive)]);

    private static void ExpectBlocked(SqlConnection conn, SqlWriteScopePlan plan)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            SqlWriteScopeLocks.Acquire(conn, tx, plan, 0);
            throw new InvalidOperationException("Conflicting scope unexpectedly admitted.");
        }
        catch (SqlWriteScopeLockException ex) when (ex.ReturnCode == -1) { }
        finally { tx.Rollback(); }
    }

    private static void InsertReceipt(SqlConnection conn, SqlTransaction tx, Guid operation, int document,
        long row, string before, string after)
    {
        using var cmd = new SqlCommand("INSERT dbo.__sql_concur_probe_receipts VALUES(@operation,@document,@row,@before,@after)", conn, tx);
        cmd.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operation;
        cmd.Parameters.Add("@document", SqlDbType.Int).Value = document;
        cmd.Parameters.Add("@row", SqlDbType.BigInt).Value = row;
        cmd.Parameters.Add("@before", SqlDbType.NVarChar, -1).Value = before;
        cmd.Parameters.Add("@after", SqlDbType.NVarChar, -1).Value = after;
        cmd.ExecuteNonQuery();
    }

    private static (long Version, Guid[] Operations) ReadChanges(SqlConnection conn, long version)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd = new SqlCommand("DECLARE @min bigint=CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID(N'dbo.__sql_concur_probe_receipts')), " +
            "@next bigint=CHANGE_TRACKING_CURRENT_VERSION(); " +
            "IF @min IS NULL OR @next IS NULL OR @last<@min OR @last>@next THROW 51001,'Full resync required',1; " +
            "SELECT @next; " +
            "SELECT operation_id FROM CHANGETABLE(CHANGES dbo.__sql_concur_probe_receipts,@last) changes", conn, tx);
        cmd.Parameters.Add("@last", SqlDbType.BigInt).Value = version;
        long next;
        var operations = new List<Guid>();
        using (var reader = cmd.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidOperationException("Notification version missing.");
            next = reader.GetInt64(0);
            if (!reader.NextResult()) throw new InvalidOperationException("Notification changes missing.");
            while (reader.Read()) operations.Add(reader.GetGuid(0));
        }
        tx.Commit();
        return (next, operations.ToArray());
    }
}
