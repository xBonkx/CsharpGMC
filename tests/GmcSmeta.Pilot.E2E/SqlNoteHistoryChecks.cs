using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlNoteHistoryChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("INSERT dbo.gmc_write_adapters VALUES(N'position_notes_history',2,1)", conn))
            register.ExecuteNonQuery();
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        SqlWriteValue Scalar(long id, string field)
        {
            if (field is not ("note" or "purchase_price")) throw new ArgumentException("Probe field.");
            using var query = new SqlCommand("SELECT [" + field + "] FROM dbo.positions WHERE id=@id", conn);
            query.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            var value = query.ExecuteScalar();
            return SqlWriteValue.From(value is DBNull ? null : value);
        }
        void SeedNote(long id, string value)
        {
            var seed = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note_probe",
                [new(new(SqlWriteEntity.Position, id, "note"), Scalar(id, "note"), SqlWriteValue.From(value))], protocolEpoch: epoch);
            if (SqlWriteExecutor.Execute(cs, seed, new SqlWriteAdmissionChecks.NoteProbeAdapter(document)).State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Exact history fixture setup failed.");
        }
        SeedNote(row + 80, "  прежнее\t\r\n");
        SeedNote(row + 81, "");
        var targets = Enumerable.Range(80, 32).Select(i => ((long)document, row + i)).ToArray();
        var originals = SqlNoteWriteBaseline.ReadOriginals(cs, targets);
        var forwardAdapter = new SqlNoteWriteBatchAdapter(originals);
        var forward = forwardAdapter.CreateIntent(Guid.NewGuid(), session,
            originals.ToDictionary(o => o.PositionId, o => "history " + o.PositionId), Guid.NewGuid());
        var applied = SqlWriteExecutor.Execute(cs, forward, forwardAdapter);
        if (applied.State != SqlWriteExecutionState.ConfirmedApplied) throw new Exception("History forward group failed.");
        var undo = SqlNoteWriteHistoryCommand.CreateInverse(session, originals, forward, applied, Guid.NewGuid());
        var foreignPrice = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "purchase_probe",
            [new(new(SqlWriteEntity.Position, originals[0].PositionId, "purchase_price"),
                Scalar(originals[0].PositionId, "purchase_price"), SqlWriteValue.From(417.25d))], protocolEpoch: epoch);
        if (SqlWriteExecutor.Execute(cs, foreignPrice, new SqlWriteAdmissionChecks.NoteProbeAdapter(document, "purchase_probe", "purchase_price")).State != SqlWriteExecutionState.ConfirmedApplied)
            throw new Exception("Foreign independent price setup failed.");
        var undone = SqlWriteExecutor.Execute(cs, undo.Intent, undo);
        if (undone.State != SqlWriteExecutionState.ConfirmedApplied || undone.Receipt?.Changes.Count != 32 ||
            originals.Any(o => !Scalar(o.PositionId, "note").Equals(o.OriginalNote)))
            throw new Exception("Undo did not restore every exact NULL/empty/whitespace original: " + undone.ErrorType);
        if (!Scalar(originals[0].PositionId, "purchase_price").Equals(SqlWriteValue.From(417.25d)))
            throw new Exception("Undo overwrote a foreign independent field.");
        Pass("note_history_atomic32_restores_exact_null_empty_whitespace_and_preserves_foreign_price");
        var afterUndo = undo.AdvanceConfirmed(undone);
        if (afterUndo.Where((o, i) => !o.OriginalNote.Equals(originals[i].OriginalNote)).Any())
            throw new Exception("History original advance differs from acknowledged undo.");
        var duplicate = SqlWriteExecutor.Execute(cs, undo.Intent, undo);
        if (duplicate.State != SqlWriteExecutionState.ConfirmedApplied || !duplicate.AlreadyRecorded)
            throw new Exception("Undo duplicate replayed or lost journal evidence.");
        Pass("note_history_duplicate_confirms_same_receipt_without_second_inverse");

        var redo = SqlNoteWriteHistoryCommand.CreateInverse(session, undo.Originals, undo.Intent, undone, Guid.NewGuid());
        var redone = SqlWriteExecutor.Execute(cs, redo.Intent, redo);
        if (redone.State != SqlWriteExecutionState.ConfirmedApplied ||
            redone.Receipt!.Changes.Where((c, i) => !c.After.Equals(forward.Changes[i].Desired)).Any() ||
            forward.Changes.Any(c => !Scalar(c.Target.Id, "note").Equals(c.Desired)))
            throw new Exception("Exact redo did not reconstruct this client's forward group.");
        Pass("note_history_redo_is_exact_inverse_of_confirmed_undo");
        var staleUndo = SqlNoteWriteHistoryCommand.CreateInverse(session, redo.Originals, redo.Intent, redone, Guid.NewGuid());
        var peerOriginal = SqlNoteWriteBaseline.ReadOriginal(cs, document, originals[0].PositionId);
        var peer = peerOriginal.CreateIntent(Guid.NewGuid(), Guid.NewGuid(), "foreign after redo");
        if (SqlWriteExecutor.Execute(cs, peer, new SqlNoteWriteAdapter(peerOriginal)).State != SqlWriteExecutionState.ConfirmedApplied)
            throw new Exception("Foreign same-cell setup failed.");
        var conflict = SqlWriteExecutor.Execute(cs, staleUndo.Intent, staleUndo);
        if (conflict.State != SqlWriteExecutionState.Rejected || conflict.Conflict is not { Isolated: true } ||
            conflict.Conflict.Current.Value is not "foreign after redo" ||
            !conflict.Conflict.Entered.Equals(originals[0].OriginalNote) ||
            forward.Changes.Skip(1).Any(c => !Scalar(c.Target.Id, "note").Equals(c.Desired)))
            throw new Exception("Undo failed to protect foreign cell or leaked a partial group inverse.");
        Pass("note_history_foreign_same_cell_rejects_complete_inverse_and_keeps_exact_conflict");

        var sign = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note_state_probe",
            [new(new(SqlWriteEntity.Contract, document, "locked"), SqlWriteValue.From(false), SqlWriteValue.From(true))], protocolEpoch: epoch);
        if (SqlWriteExecutor.Execute(cs, sign, new SqlNoteAdapterChecks.StateProbeAdapter()).State != SqlWriteExecutionState.ConfirmedApplied)
            throw new Exception("History signature setup failed.");
        try
        {
            var protectedUndo = SqlWriteExecutor.Execute(cs, staleUndo.Intent, staleUndo);
            if (protectedUndo.State != SqlWriteExecutionState.Rejected || protectedUndo.Conflict is not null ||
                protectedUndo.ErrorType != nameof(SqlWriteDependencyException))
                throw new Exception("Undo bypassed signature or mislabeled dependency as a cell conflict.");
        }
        finally
        {
            var unlock = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note_state_probe",
                [new(new(SqlWriteEntity.Contract, document, "locked"), SqlWriteValue.From(true), SqlWriteValue.From(false))], protocolEpoch: epoch);
            if (SqlWriteExecutor.Execute(cs, unlock, new SqlNoteAdapterChecks.StateProbeAdapter()).State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("History signature restore failed.");
        }
        Pass("note_history_rechecks_protection_before_classifying_existing_cell_conflict");
        return outcomes.ToArray();
    }
}
