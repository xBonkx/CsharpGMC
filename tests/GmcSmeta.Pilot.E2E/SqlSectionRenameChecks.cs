using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSectionRenameChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        long otherDocument, otherRow, system;
        using (var find = new SqlCommand("""
            SELECT TOP(1) c.id,p.id,sy.id FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id
            JOIN dbo.positions p ON p.system_id=sy.id
            WHERE c.id<>@document AND c.kind=N'kp' AND p.parent_id IS NULL
            ORDER BY c.id,p.id;
            """, conn))
        {
            find.Parameters.Add("@document", SqlDbType.BigInt).Value = document;
            using var reader = find.ExecuteReader();
            if (!reader.Read()) throw new Exception("Missing second owned rename fixture.");
            otherDocument = SqlInteger.ReadInt64(reader, 0);
            otherRow = SqlInteger.ReadInt64(reader, 1);
            system = SqlInteger.ReadInt64(reader, 2);
        }
        using (var admit = new SqlCommand("""
            INSERT dbo.gmc_write_adapters VALUES (N'section_rename',2,1),(N'section_rename_history',2,1);
            """, conn)) admit.ExecuteNonQuery();
        var results = new List<string>();
        var peer = Guid.NewGuid();
        void Pass(string name) { results.Add(name); Console.WriteLine("PASS " + name); }
        SqlSectionRenameOriginal Read() => SqlSectionRenameOriginal.CaptureAsync(cs, otherDocument, system).GetAwaiter().GetResult();
        SqlSectionRenameCommand Create(SqlSectionRenameOriginal basis, string name, Guid? actor = null) =>
            SqlSectionRenameCommand.Create(basis, Guid.NewGuid(), actor ?? session, name);
        SqlWriteExecutionResult Execute(SqlSectionRenameCommand command) => SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Rename failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        var original = Read();
        if (original.ProtocolEpoch != epoch) throw new Exception("Rename epoch mismatch.");
        var desired = original.Name == "S1 rename" ? "S1 renamed" : "S1 rename";
        var command = Create(original, desired);
        var same = SqlNoteWriteBaseline.ReadOriginal(cs, otherDocument, otherRow);
        var foreign = SqlNoteWriteBaseline.ReadOriginal(cs, document, row);
        var sameAdapter = new SqlNoteWriteAdapter(same);
        var foreignAdapter = new SqlNoteWriteAdapter(foreign);
        var sameIntent = same.CreateIntent(Guid.NewGuid(), peer, "rename peer note");
        if (!command.PrepareScope(command.Intent).ConflictsWith(sameAdapter.PrepareScope(sameIntent)) ||
            command.PrepareScope(command.Intent).ConflictsWith(foreignAdapter.PrepareScope(
                foreign.CreateIntent(Guid.NewGuid(), peer, "other rename scope"))))
            throw new Exception("Rename has wrong structural scope.");
        Applied(SqlWriteExecutor.Execute(cs, sameIntent, sameAdapter));
        var bootstrap = SqlPositionFeedBootstrap.CaptureAsync(cs, otherDocument, [otherRow], SqlPositionFeedFields.Note).GetAwaiter().GetResult();
        var gate = new SqlNoteFeedPublicationGate(bootstrap.View, bootstrap.Cursor);
        var revision = SqlServerDatabase.Revision(conn);
        var ack = Applied(Execute(command));
        if (Read().Name != desired || ack.Receipt!.Changes.Count != 1 ||
            SqlServerDatabase.Revision(conn) != revision || !Applied(Execute(command)).AlreadyRecorded ||
            !SqlNoteWriteBaseline.ReadOriginal(cs, otherDocument, otherRow).OriginalNote.Equals(SqlWriteValue.From("rename peer note")))
            throw new Exception("Rename lost independent note, receipt or revision.");
        var ticket = gate.TryBegin() ?? throw new Exception("Missing rename feed ticket.");
        var refresh = SqlNoteFeedReadback.ReadAsync(cs, ticket, CancellationToken.None).GetAwaiter().GetResult();
        if (refresh.State != SqlNoteFeedRefreshState.RequiresResync || !gate.Reject(refresh) ||
            !ReferenceEquals(gate.Cursor, bootstrap.Cursor))
            throw new Exception("Structural name notification must require resync.");
        gate.Close();
        Pass("section_rename_exact_receipt_without_meta_rev_preserves_independent_note_and_invalidates_projection");
        var repeat = Create(Read(), desired);
        var repeatAck = Applied(Execute(repeat));
        if (repeatAck.Receipt!.Changes.Any(c => !c.Before.Equals(c.After)))
            throw new Exception("Rename no-op mutated a value.");
        var noUndo = false;
        try { _ = repeat.CreateInverse(session, repeatAck, Guid.NewGuid()); }
        catch (InvalidOperationException) { noUndo = true; }
        if (!noUndo) throw new Exception("No-op rename created Undo.");
        var inverse = command.CreateInverse(session, ack, Guid.NewGuid());
        var undone = Applied(Execute(inverse));
        if (Read().Name != original.Name) throw new Exception("Rename Undo lost exact original.");
        var redo = inverse.CreateInverse(session, undone, Guid.NewGuid());
        var redone = Applied(Execute(redo));
        if (Read().Name != desired) throw new Exception("Rename Redo failed.");
        Applied(Execute(redo.CreateInverse(session, redone, Guid.NewGuid())));
        Pass("section_rename_noop_and_own_undo_redo");
        var stale = Create(Read(), "S1 stale");
        var winner = Create(Read(), "S1 peer winner", peer);
        var winnerAck = Applied(Execute(winner));
        var rejected = Execute(stale);
        if (rejected.State != SqlWriteExecutionState.Rejected || rejected.Conflict is not { Isolated: false } ||
            Read().Name != "S1 peer winner" || SqlWriteExecutor.Reconcile(cs, stale.Intent).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Rename stale original overwrote peer or was not fenced.");
        Applied(Execute(winner.CreateInverse(peer, winnerAck, Guid.NewGuid())));
        if (Execute(stale).State != SqlWriteExecutionState.ConfirmedFenced || Read().Name != original.Name)
            throw new Exception("Fenced rename replayed.");
        Pass("section_rename_same_name_conflict_fences_stale_input");
        var signed = Create(Read(), desired);
        void Sign(bool before, bool after)
        {
            var intent = new SqlWriteIntent(Guid.NewGuid(), peer, "note_state_probe",
                [new(new(SqlWriteEntity.Contract, otherDocument, "locked"), SqlWriteValue.From(before), SqlWriteValue.From(after))],
                protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new SqlNoteAdapterChecks.StateProbeAdapter()));
        }
        Sign(false, true);
        try
        {
            if (Execute(signed).State != SqlWriteExecutionState.Rejected)
                throw new Exception("Signed rename accepted.");
        }
        finally { Sign(true, false); }
        if (Read().Name != original.Name) throw new Exception("Signed rename changed name.");
        Pass("section_rename_rechecks_sign_state_in_transaction");
        return results.ToArray();
    }
}
