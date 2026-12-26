using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Real note domain adapter on a guarded synthetic fixture; state mutators below are test-only.</summary>
internal static class SqlNoteAdapterChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row, Action<string?>? setPhase = null)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("INSERT dbo.gmc_write_adapters VALUES(N'position_note',2,1),(N'note_state_probe',2,1)", conn))
            register.ExecuteNonQuery();
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        SqlNoteWriteBaseline Read() => SqlNoteWriteBaseline.ReadOriginal(cs, document, row);
        object? Scalar(string table, string column, long id)
        {
            if ((table, column) is not (("positions", "note") or ("positions", "name") or ("positions", "purchase_price")))
                throw new ArgumentException("Probe column.");
            using var query = new SqlCommand("SELECT [" + column + "] FROM dbo.[" + table + "] WHERE id=@id", conn);
            query.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            var value = query.ExecuteScalar();
            return value is DBNull ? null : value;
        }
        SqlWriteExecutionResult Save(SqlNoteWriteBaseline original, string input, Guid? actor = null)
        {
            var intent = original.CreateIntent(Guid.NewGuid(), actor ?? session, input);
            return SqlWriteExecutor.Execute(cs, intent, new SqlNoteWriteAdapter(original));
        }
        void Mutate(SqlWriteEntity entity, long id, string field, object? before, object? after)
        {
            var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note_state_probe",
                [new(new(entity, id, field), SqlWriteValue.From(before), SqlWriteValue.From(after))], protocolEpoch: epoch);
            var result = SqlWriteExecutor.Execute(cs, intent, new StateProbeAdapter());
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new InvalidOperationException("Synthetic state mutation failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
        }
        setPhase?.Invoke("real_note/original");
        var original = Read();
        setPhase?.Invoke(null);
        var originalText = original.OriginalNote;
        var firstIntent = original.CreateIntent(Guid.NewGuid(), session, "  core note  ");
        setPhase?.Invoke("real_note/write");
        var first = SqlWriteExecutor.Execute(cs, firstIntent, new SqlNoteWriteAdapter(original));
        setPhase?.Invoke(null);
        if (first.State != SqlWriteExecutionState.ConfirmedApplied || first.Receipt!.Changes[0].After.Value is not "core note" ||
            !original.OriginalNote.Equals(originalText)) throw new InvalidOperationException("Real note write/trim/original freeze failed.");
        var advanced = original.AdvanceConfirmed(firstIntent, first);
        if (advanced.OriginalNote.Value is not "core note" || original.OriginalNote.Value as string == "core note")
            throw new InvalidOperationException("Own receipt advancement changed original input.");
        Pass("real_note_adapter_uses_frozen_original_and_actual_receipt");

        var oldPrice = Scalar("positions", "purchase_price", row);
        Mutate(SqlWriteEntity.Position, row, "purchase_price", oldPrice, 999.5d);
        var independent = Save(advanced, "after independent price");
        if (independent.State != SqlWriteExecutionState.ConfirmedApplied || !Equals(Scalar("positions", "purchase_price", row), 999.5d))
            throw new InvalidOperationException("Real note adapter rejected or overwrote an independent price.");
        Pass("real_note_keeps_independent_foreign_price_without_full_snapshot_refresh");
        var stale = Read();
        var foreign = Save(stale, "foreign note", Guid.NewGuid());
        if (foreign.State != SqlWriteExecutionState.ConfirmedApplied) throw new InvalidOperationException("Foreign note setup failed.");
        var conflictIntent = stale.CreateIntent(Guid.NewGuid(), session, "my note");
        var conflict = SqlWriteExecutor.Execute(cs, conflictIntent, new SqlNoteWriteAdapter(stale));
        if (conflict.State != SqlWriteExecutionState.Rejected || conflict.Conflict is not { Isolated: true } evidence ||
            evidence.Expected.Value is not "after independent price" || evidence.Current.Value is not "foreign note" ||
            evidence.Entered.Value is not "my note" || !Equals(Scalar("positions", "note", row), "foreign note"))
            throw new InvalidOperationException("Real note conflict did not preserve original/current/entered.");
        Pass("real_note_conflict_returns_original_current_entered_without_overwrite");
        if (SqlWriteReceipt.IsConfirmed(session, conflictIntent, conflict))
            throw new InvalidOperationException("Rejected result was treated as confirmed receipt evidence.");
        try
        {
            stale.AdvanceConfirmed(conflictIntent, conflict);
            throw new InvalidOperationException("Rejected write advanced the displayed original.");
        }
        catch (InvalidOperationException ex) when (ex.Message == "The exact confirmed own SQL receipt is required.") { }
        if (!Equals(stale.OriginalNote.Value, "after independent price") ||
            !Equals(Scalar("positions", "note", row), "foreign note"))
            throw new InvalidOperationException("Rejected original advancement changed the frozen or native note.");
        Pass("real_note_rejected_result_cannot_advance_original");

        var identityOriginal = Read();
        Mutate(SqlWriteEntity.Position, row, "name", Scalar("positions", "name", row), "renamed identity");
        var identityReject = Save(identityOriginal, "stale identity note");
        if (identityReject.State != SqlWriteExecutionState.Rejected || identityReject.Conflict is not null ||
            !Equals(Scalar("positions", "note", row), "foreign note"))
            throw new InvalidOperationException("Identity change was treated as independent field conflict.");
        Pass("real_note_rejects_changed_identity_without_claiming_isolated_conflict");

        var lockOriginal = Read();
        Mutate(SqlWriteEntity.Contract, document, "locked", false, true);
        if (Save(lockOriginal, "signed overwrite").State != SqlWriteExecutionState.Rejected)
            throw new InvalidOperationException("Signed document accepted stale note.");
        Mutate(SqlWriteEntity.Contract, document, "locked", true, false);
        Pass("real_note_rechecks_signature_in_mutation_transaction");
        var archiveOriginal = Read();
        Mutate(SqlWriteEntity.Object, archiveOriginal.ObjectId, "archived", false, true);
        if (Save(archiveOriginal, "archived object overwrite").State != SqlWriteExecutionState.Rejected)
            throw new InvalidOperationException("Archived object accepted stale note.");
        Mutate(SqlWriteEntity.Object, archiveOriginal.ObjectId, "archived", true, false);
        Pass("real_note_rechecks_object_archive_in_mutation_transaction");
        var kpOriginal = Read();
        Mutate(SqlWriteEntity.Contract, document, "kp_archived", false, true);
        if (Save(kpOriginal, "archived kp overwrite").State != SqlWriteExecutionState.Rejected)
            throw new InvalidOperationException("Archived KP accepted stale note.");
        Mutate(SqlWriteEntity.Contract, document, "kp_archived", true, false);
        Pass("real_note_rechecks_kp_archive_without_global_meta_range_lock");

        var noopOriginal = Read();
        long CountLog()
        {
            using var query = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' AND entity_id=@id", conn);
            query.Parameters.Add("@id", SqlDbType.BigInt).Value = row;
            return (long)query.ExecuteScalar()!;
        }
        var logs = CountLog();
        var noopIntent = noopOriginal.CreateIntent(Guid.NewGuid(), session, "foreign note");
        var noop = SqlWriteExecutor.Execute(cs, noopIntent, new SqlNoteWriteAdapter(noopOriginal));
        if (noop.State != SqlWriteExecutionState.ConfirmedApplied || CountLog() != logs ||
            !ReferenceEquals(noopOriginal, noopOriginal.AdvanceConfirmed(noopIntent, noop)))
            throw new InvalidOperationException("No-op created a data log or replaced an unchanged note original.");
        Pass("real_note_noop_confirms_without_false_change_log_or_original_copy");
        var dependencyOriginal = Read();
        Mutate(SqlWriteEntity.Position, row, "has_children", false, true);
        var dependencyReject = Save(dependencyOriginal, "linked scope overwrite");
        if (dependencyReject.State != SqlWriteExecutionState.Rejected || dependencyReject.Conflict is not null)
            throw new InvalidOperationException("New dependency was treated as an isolated note conflict.");
        Mutate(SqlWriteEntity.Position, row, "has_children", true, false);
        Pass("real_note_rejects_new_linked_or_structural_dependency");

        var heldOriginal = Read();
        var peerOriginal = SqlNoteWriteBaseline.ReadOriginal(cs, document, row + 1);
        var heldIntent = heldOriginal.CreateIntent(Guid.NewGuid(), session, "held real note");
        var peerIntent = peerOriginal.CreateIntent(Guid.NewGuid(), Guid.NewGuid(), "peer real note");
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var held = Task.Run(() => SqlWriteExecutor.Execute(cs, heldIntent,
                new SqlWriteAdmissionChecks.HeldProbeAdapter(new SqlNoteWriteAdapter(heldOriginal), entered, release)));
            Task<SqlWriteExecutionResult>? peer = null;
            try
            {
                if (!entered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Real note did not acquire its guarded scope.");
                peer = Task.Run(() => SqlWriteExecutor.Execute(cs, peerIntent, new SqlNoteWriteAdapter(peerOriginal)));
                if (!peer.Wait(TimeSpan.FromSeconds(5)) || peer.Result.State != SqlWriteExecutionState.ConfirmedApplied)
                    throw new InvalidOperationException("Real note guard serialized an independent row.");
            }
            finally
            {
                release.Set();
                if (!held.Wait(TimeSpan.FromSeconds(10)) || peer is not null && !peer.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Real note overlap did not terminate.");
            }
            if (held.Result.State != SqlWriteExecutionState.ConfirmedApplied ||
                !Equals(Scalar("positions", "note", row), "held real note") || !Equals(Scalar("positions", "note", row + 1), "peer real note"))
                throw new InvalidOperationException("Real independent notes lost a value.");
        }
        Pass("real_note_independent_row_commits_before_peer_releases_full_guard_scope");
        return outcomes.ToArray();
    }

    internal sealed class StateProbeAdapter : ISqlWriteAdapter
    {
        public string Kind => "note_state_probe";
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            var target = intent.Changes.Single().Target;
            var role = target.Field switch { "name" => SqlWriteScopeRole.Identity, "purchase_price" => SqlWriteScopeRole.Field,
                "has_children" => SqlWriteScopeRole.Membership, _ => SqlWriteScopeRole.State };
            return new([new(new(target.Entity, target.Id, role, role == SqlWriteScopeRole.Field ? target.Field : null), SqlWriteLockMode.Exclusive)]);
        }
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) { }
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
        {
            var change = intent.Changes.Single();
            if (change.Target.Field == "kp_archived") return Archive(connection, transaction, intent, change);
            if (change.Target.Field == "has_children") return Children(connection, transaction, intent, change);
            var (table, field, type, sqlType) = (change.Target.Entity, change.Target.Field) switch
            {
                (SqlWriteEntity.Position, "name") => ("positions", "name", SqlDbType.NVarChar, "nvarchar(max)"),
                (SqlWriteEntity.Position, "purchase_price") => ("positions", "purchase_price", SqlDbType.Float, "float"),
                (SqlWriteEntity.Contract, "locked") => ("contracts", "locked", SqlDbType.Bit, "bit"),
                (SqlWriteEntity.Object, "archived") => ("objects", "archived", SqlDbType.Bit, "bit"),
                _ => throw new ArgumentException("Synthetic state field.")
            };
            using var command = new SqlCommand("DECLARE @actual TABLE(b " + sqlType + ",a " + sqlType + "); " +
                "UPDATE dbo.[" + table + "] SET [" + field + "]=@after OUTPUT deleted.[" + field + "],inserted.[" + field + "] INTO @actual " +
                "WHERE id=@id AND ([" + field + "]=@before OR ([" + field + "] IS NULL AND @before IS NULL)); SELECT b,a FROM @actual", connection, transaction);
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = change.Target.Id;
            command.Parameters.Add("@before", type, type == SqlDbType.NVarChar ? -1 : 0).Value = change.Expected.Value ?? DBNull.Value;
            command.Parameters.Add("@after", type, type == SqlDbType.NVarChar ? -1 : 0).Value = change.Desired.Value ?? DBNull.Value;
            using var reader = command.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("State probe expected mismatch.");
            return new(intent, [new(change.Target, SqlWriteValue.From(reader.IsDBNull(0) ? null : reader.GetValue(0)),
                SqlWriteValue.From(reader.IsDBNull(1) ? null : reader.GetValue(1)))]);
        }
        private static SqlWriteReceipt Children(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, SqlWriteChange change)
        {
            using var command = new SqlCommand("DECLARE @old bit=CASE WHEN EXISTS(SELECT 1 FROM dbo.positions WHERE parent_id=@id) THEN 1 ELSE 0 END; " +
                "IF @old<>@before THROW 51020,'Children probe original mismatch',1; " +
                "IF @after=1 INSERT dbo.positions(system_id,parent_id,name,qty,price,[order]) " +
                "SELECT system_id,id,N'Synthetic child',1,1,9999 FROM dbo.positions WHERE id=@id; " +
                "ELSE DELETE dbo.positions WHERE parent_id=@id AND name=N'Synthetic child'; " +
                "SELECT @old,CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.positions WHERE parent_id=@id) THEN 1 ELSE 0 END AS bit)", conn, tx);
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = change.Target.Id;
            command.Parameters.Add("@before", SqlDbType.Bit).Value = change.Expected.Value!;
            command.Parameters.Add("@after", SqlDbType.Bit).Value = change.Desired.Value!;
            using var reader = command.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("Children receipt missing.");
            return new(intent, [new(change.Target, SqlWriteValue.From(reader.GetBoolean(0)), SqlWriteValue.From(reader.GetBoolean(1)))]);
        }
        private static SqlWriteReceipt Archive(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, SqlWriteChange change)
        {
            using var command = new SqlCommand("DECLARE @key nvarchar(64)=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@id),@old bit; " +
                "SET @old=CASE WHEN EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=@key AND [value] IS NOT NULL) THEN 1 ELSE 0 END; " +
                "IF @old<>@before THROW 51020,'Archive probe original mismatch',1; " +
                "IF @after=1 INSERT dbo.meta([key],[value]) VALUES(@key,N'1'); ELSE DELETE dbo.meta WHERE [key]=@key; " +
                "SELECT @old,CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=@key AND [value] IS NOT NULL) THEN 1 ELSE 0 END AS bit)", conn, tx);
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = change.Target.Id;
            command.Parameters.Add("@before", SqlDbType.Bit).Value = change.Expected.Value!;
            command.Parameters.Add("@after", SqlDbType.Bit).Value = change.Desired.Value!;
            using var reader = command.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("Archive receipt missing.");
            return new(intent, [new(change.Target, SqlWriteValue.From(reader.GetBoolean(0)), SqlWriteValue.From(reader.GetBoolean(1)))]);
        }
    }
}
