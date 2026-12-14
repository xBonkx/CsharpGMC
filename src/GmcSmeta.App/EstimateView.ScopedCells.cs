using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record ScopedCells(
        IReadOnlyDictionary<long, SqlNoteWriteBaseline> Notes,
        IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> Numbers)
    {
        internal bool Matches(SqlWriteAppliedChange change)
        {
            var target = change.Target;
            if (target.Entity != SqlWriteEntity.Position) return false;
            if (target.Field == "note")
                return Notes.TryGetValue(target.Id, out var note) && change.After.Equals(note.OriginalNote);
            var formula = target.Field.StartsWith("formula_", StringComparison.Ordinal);
            return Numbers.TryGetValue((target.Id, formula ? target.Field[8..] : target.Field), out var number) &&
                change.After.Equals(formula ? number.FormulaEvidence : number.Value);
        }
    }

    private ScopedCells? _scopedCells;

    // Exact eligible roots and feed cursor belong to the same displayed Snapshot.
    // Reuse the bounded reader and keep only logical numeric keys, not raw maps.
    private static ScopedCells? ReadScopedCells(SqlConnection conn, SqlTransaction tx, string nonce,
        int contractId, EstimateDocument? document, CancellationToken token)
    {
        if (document is null || document.Locked) return null;
        const SqlPositionFeedFields fields = SqlPositionFeedFields.Note | SqlPositionFeedFields.FormulaNumeric;
        var ids = document.Rows.Where(r => !r.IsSystem && !r.IsSub && !r.OutOfKp && r.Id > 0)
            .Select(r => (long)r.Id).Distinct().Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
        if (ids.Length == 0 || ids.Length > SqlFeedSnapshot.MaxLargeRows ||
            !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, fields, token)) return null;
        var notes = new Dictionary<long, SqlNoteWriteBaseline>();
        var numbers = new Dictionary<(long, string), SqlScopedNumericCell>();
        var budget = new SqlFeedProjectionBudget();
        try
        {
            foreach (var candidates in ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
            {
                var eligible = SqlPlainPositionRead.ReviewSchema32NoteTargets(conn, tx, nonce,
                    candidates.Select(id => ((long)contractId, id)).ToArray(), token).ToArray();
                foreach (var batch in SqlFeedSnapshot.Batches(eligible, fields))
                {
                    var projection = SqlPositionFeedProjection.Read(conn, tx, contractId,
                        batch.Select(id => (id, fields)).ToArray(), token, budget, schema32Fixture: true);
                    foreach (var note in projection.Notes) notes.Add(note.PositionId, note);
                    foreach (var number in SqlScopedNumericCell.FromProjection(projection.Numbers, token))
                        numbers.Add((number.PositionId, SqlPositionNumericPolicy.Column(number.Field)), number);
                }
            }
        }
        catch (SqlWriteDependencyException) { return null; } // no partial publication
        return new(notes, numbers);
    }

    private bool CanEditScopedCell(EditableEstimateRow row, string? field)
    {
        if (_estimate is not { Locked: false } estimate || !ScopedEstimateReady(estimate) ||
            _visibleEstimateMode != "estimate" || _inlineStagesOn || _scopedCells is not { } originals ||
            field is null || row.IsVirtual || row.IsSystem || row.IsSub || row.IsAreaSummary || row.OutOfKp ||
            !_rows.Contains(row) ||
            !EstimateEditorPolicy.CellAllowed(field, row.IsVirtual, row.IsSystem, row.IsSub,
                row.IsGroup, row.IsAreaSummary, estimate.Locked, estimate.SmrMode == "pos",
                estimate.BasisAllowed, _serverConflict, Volatile.Read(ref _pendingWrites))) return false;
        return field == "note" ? originals.Notes.ContainsKey(row.Id) : originals.Numbers.ContainsKey((row.Id, field));
    }

    private bool TrySubmitScopedCell(EditableEstimateRow row, string field, string input)
    {
        if (!CanEditScopedCell(row, field) || _scopedCells is not { } originals || _scopedReadNonce is not { } nonce)
            return false;
        try
        {
            var operation = Guid.NewGuid();
            SqlWritePreparedCommand prepared;
            if (field == "note")
            {
                var command = SqlSchema32NoteCommand.Create(nonce, originals.Notes[row.Id], operation, _scopedSession, input);
                prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            }
            else
            {
                var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce, originals.Numbers[(row.Id, field)],
                    operation, _scopedSession, input);
                prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            }
            _ = SubmitScopedCellAsync(prepared, row.Id, row.Source.Name, field, input);
            return true;
        }
        catch (Exception ex) { SetStatus(ex.Message, true); return false; }
    }

    private async Task SubmitScopedCellAsync(SqlWritePreparedCommand prepared, long id, string name, string field, string input)
    {
        try { await SubmitScopedEstimateAsync(prepared, name, field, input, recoveryPosition: id); }
        catch (Exception ex)
        {
            _cellRecovery.RecordFailure(_cellRecovery.Begin([id], field, input, name), false, ex.Message);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
    }
}
