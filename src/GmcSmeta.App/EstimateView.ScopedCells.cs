using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record ScopedCells(
        IReadOnlyDictionary<long, SqlNoteWriteBaseline> Notes,
        IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> Numbers,
        IReadOnlyDictionary<(long Id, string Field), SqlNoteWriteBaseline> AdditionalText)
    {
        internal bool Matches(SqlWriteAppliedChange change)
        {
            var target = change.Target;
            if (target.Entity != SqlWriteEntity.Position) return false;
            if (target.Field == "note")
                return Notes.TryGetValue(target.Id, out var note) && change.After.Equals(note.OriginalNote);
            if (target.Field is "cost_color" or "basis" or "cost_note")
                return AdditionalText.TryGetValue((target.Id, target.Field), out var text) &&
                    change.After.Equals(text.OriginalNote);
            var formula = target.Field.StartsWith("formula_", StringComparison.Ordinal);
            return Numbers.TryGetValue((target.Id, formula ? target.Field[8..] : target.Field), out var number) &&
                change.After.Equals(formula ? number.FormulaEvidence : number.Value);
        }
    }

    private ScopedCells? _scopedCells;

    // Exact eligible roots and feed cursor belong to the same displayed Snapshot.
    // Reuse the bounded reader and keep only logical numeric keys, not raw maps.
    private static ScopedCells? ReadScopedCells(SqlConnection conn, SqlTransaction tx, string nonce,
        int contractId, EstimateDocument? document, CancellationToken token, bool includeCostNote = false, bool includeSignedPurchase = false)
    {
        if (document is null || document.Locked && !includeSignedPurchase && !includeCostNote) return null;
        return ReadScopedCellsForIds(conn, tx, nonce, contractId,
            document.Rows.Where(r => !r.IsSystem && !r.IsSub && !r.OutOfKp && r.Id > 0).Select(r => (long)r.Id),
            document.Locked ? SqlPositionFeedFields.PurchasePrice : SqlPositionFeedFields.Note | SqlPositionFeedFields.FormulaNumeric, token,
            includeEstimateFields: !document.Locked, includeCostNote: includeCostNote);
    }

    private static ScopedCells? ReadScopedCellsForIds(SqlConnection conn, SqlTransaction tx, string nonce,
        int contractId, IEnumerable<long> candidates, SqlPositionFeedFields fields, CancellationToken token,
        bool includeEstimateFields = false, bool includeCostNote = false, Guid? expectedEpoch = null)
    {
        var ids = candidates.Distinct().Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
        // Internal material notes use the same owned note adapter, without
        // fetching the unrelated customer note in the materials projection.
        var admission = includeCostNote ? fields | SqlPositionFeedFields.Note : fields;
        if (ids.Length == 0 || ids.Length > SqlFeedSnapshot.MaxLargeRows ||
            !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, admission, token)) return null;
        var notes = new Dictionary<long, SqlNoteWriteBaseline>();
        var numbers = new Dictionary<(long, string), SqlScopedNumericCell>();
        var additionalText = new Dictionary<(long, string), SqlNoteWriteBaseline>();
        var budget = new SqlFeedProjectionBudget();
        try
        {
            foreach (var chunk in ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
            {
                var eligible = SqlPlainPositionRead.ReviewSchema32NoteTargets(conn, tx, nonce,
                    chunk.Select(id => ((long)contractId, id)).ToArray(), token,
                    allowSignedPurchase: fields == SqlPositionFeedFields.PurchasePrice && !includeEstimateFields).ToArray();
                foreach (var batch in SqlFeedSnapshot.Batches(eligible, fields))
                {
                    var projection = SqlPositionFeedProjection.Read(conn, tx, contractId,
                        batch.Select(id => (id, fields)).ToArray(), token, budget, schema32Fixture: true,
                        includeEstimateFields: includeEstimateFields, includeCostNote: includeCostNote);
                    var requiredNumbers = batch.Count * System.Numerics.BitOperations.PopCount((uint)(fields & SqlPositionFeedFields.Numeric));
                    if (projection.Numbers.Count < requiredNumbers ||
                        (!includeEstimateFields && projection.Numbers.Count != requiredNumbers) ||
                        (includeCostNote && (projection.AdditionalText.Count(t => t.Field == "cost_note") != batch.Count ||
                            projection.AdditionalText.Count(t => t.Field == "cost_color") != batch.Count)) ||
                        (expectedEpoch is Guid epoch &&
                            (projection.Numbers.Any(n => n.ProtocolEpoch != epoch) ||
                             projection.Notes.Any(n => n.ProtocolEpoch != epoch) ||
                             projection.AdditionalText.Any(n => n.ProtocolEpoch != epoch))))
                        throw new SqlWriteDependencyException("Недоступны точные исходные значения S-01.");
                    foreach (var note in projection.Notes) notes.Add(note.PositionId, note);
                    foreach (var text in projection.AdditionalText) additionalText.Add((text.PositionId, text.Field), text);
                    foreach (var number in SqlScopedNumericCell.FromProjection(projection.Numbers, token))
                        numbers.Add((number.PositionId, SqlPositionNumericPolicy.Column(number.Field)), number);
                }
            }
        }
        catch (SqlWriteDependencyException) { return null; } // no partial publication
        return new(notes, numbers, additionalText);
    }

    private bool CanEditScopedCell(EditableEstimateRow row, string? field)
    {
        if (_estimate is not { Locked: false } estimate || !ScopedEstimateReady(estimate) ||
            _visibleEstimateMode != "estimate" || _inlineStagesOn || _scopedCells is not { } originals ||
            field is null || row.IsSystem || row.IsSub || row.IsAreaSummary || row.OutOfKp ||
            !(row.IsGroup ? EstimateGrid.Items.Contains(row) : !row.IsVirtual && _rows.Contains(row)) ||
            !EstimateEditorPolicy.CellAllowed(field, row.IsVirtual, row.IsSystem, row.IsSub,
                row.IsGroup, row.IsAreaSummary, estimate.Locked, estimate.SmrMode == "pos",
                estimate.BasisAllowed, _serverConflict, Volatile.Read(ref _pendingWrites))) return false;
        if (row.IsGroup)
            return field is ("price" or "purchase_price" or "work_price") &&
                row.GroupMemberIds.Count <= SqlPurchasePriceWriteCommand.MaxPositions &&
                row.GroupMemberIds.All(id => originals.Numbers.ContainsKey((id, field)));
        return field == "note" ? originals.Notes.ContainsKey(row.Id) :
            field == "basis" ? originals.AdditionalText.ContainsKey((row.Id, field)) :
            originals.Numbers.ContainsKey((row.Id, field));
    }

    private bool CanPasteScopedNumber(EditableEstimateRow row, string? field) =>
        !row.IsGroup && field is ("qty" or "price" or "purchase_price" or "work_price") && CanEditScopedCell(row, field);

    private SqlWritePreparedCommand PrepareScopedNumeric(string field, IReadOnlyDictionary<long, string> inputs,
        string? groupKey = null)
    {
        if (_scopedCells is not { } originals || _scopedReadNonce is not { } nonce ||
            inputs.Count is < 1 or > SqlPurchasePriceWriteCommand.MaxPositions)
            throw new SqlWriteDependencyException("Недоступен точный атомарный пакет S-01.");
        var rows = inputs.Keys.Select(id => originals.Numbers[(id, field)]).ToArray();
        var operation = Guid.NewGuid();
        var command = rows.Length == 1 && groupKey is null
            ? SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce, rows[0], operation, _scopedSession, inputs[rows[0].PositionId])
            : SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, rows, operation, _scopedSession,
                inputs, Guid.NewGuid(), groupKey is null ? null : SqlCostGroupOriginal.FromOwnedEstimate(rows, groupKey));
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }

    private bool ScopedPriceLikeReady(PriceLikeBatchPlan.MenuPreview preview, string field) =>
        _scopedCells is { } originals && preview.GroupIds.Count is >= 2 and <= SqlPurchasePriceWriteCommand.MaxPositions &&
        preview.GroupIds.All(id => originals.Numbers.ContainsKey((id, field)));

    private async Task SaveScopedPriceLikeAsync(long sourceId, string field, PriceLikeBatchPlan.Plan expected,
        EstimateDocument snapshot)
    {
        try
        {
            var preview = PriceLikeBatchPlan.Preview(snapshot.PositionsInOrder, sourceId);
            if (!CanStartPriceLike() || !ReferenceEquals(snapshot, _estimate) ||
                !PriceLikeBatchPlan.Matches(expected, preview.ExpectedPlan(field)) ||
                !ScopedPriceLikeReady(preview, field) || _scopedReadNonce is not { } nonce ||
                _scopedCells is not { } originals)
                throw new SqlWriteDependencyException("Состав или цена одинаковых позиций изменились. Откройте меню заново.");
            var rows = preview.GroupIds.Select(id => originals.Numbers[(id, field)]);
            var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalPriceLike(nonce, rows, sourceId,
                preview.GroupKey, expected, Guid.NewGuid(), _scopedSession, Guid.NewGuid());
            await SubmitScopedCellAsync(SqlWriteExecutor.Prepare(command.Intent, command), expected.TargetIds,
                "Перенос цены", field, expected.Price!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private bool TrySubmitScopedCell(EditableEstimateRow row, string field, string input)
    {
        if (!CanEditScopedCell(row, field) || _scopedCells is not { } originals || _scopedReadNonce is not { } nonce)
            return false;
        try
        {
            if (EstimateEditorPolicy.IsMixedPricePlaceholder(row.IsGroup, field, input)) return true;
            var ids = row.IsGroup ? row.GroupMemberIds.ToArray() : new[] { (long)row.Id };
            SqlWritePreparedCommand prepared;
            if (field is "note" or "basis")
            {
                var original = field == "note" ? originals.Notes[row.Id] : originals.AdditionalText[(row.Id, field)];
                var command = SqlSchema32NoteCommand.Create(nonce, original, Guid.NewGuid(), _scopedSession, input);
                prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            }
            else
            {
                prepared = PrepareScopedNumeric(field, ids.ToDictionary(id => id, _ => input),
                    row.IsGroup ? row.GroupKey : null);
            }
            _ = SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input);
            return true;
        }
        catch (Exception ex) { SetStatus(ex.Message, true); return false; }
    }

    private bool ScopedColorReady(EstimateDocument snapshot, IReadOnlyList<long> ids) =>
        !snapshot.Locked && ScopedEstimateReady(snapshot) && _visibleEstimateMode == "estimate" &&
        !_inlineStagesOn && _scopedCells is { } originals &&
        ids.Count is >= 1 and <= SqlNoteWriteBatchAdapter.MaxPositions &&
        ids.All(id => originals.AdditionalText.ContainsKey((id, "cost_color")));

    private async Task SaveScopedColorAsync(EstimateDocument snapshot, IReadOnlyList<long> ids, string color)
    {
        try
        {
            if (!ScopedColorReady(snapshot, ids) || _scopedReadNonce is not { } nonce || _scopedCells is not { } originals)
                throw new SqlWriteDependencyException("Недоступен точный пакет цвета S-01.");
            var rows = ids.Select(id => originals.AdditionalText[(id, "cost_color")]).ToArray();
            var operation = Guid.NewGuid();
            var command = rows.Length == 1
                ? SqlSchema32NoteCommand.Create(nonce, rows[0], operation, _scopedSession, color)
                : SqlSchema32NoteCommand.CreateGroup(nonce, rows, operation, _scopedSession,
                    ids.ToDictionary(id => id, _ => color), Guid.NewGuid());
            await SubmitScopedCellAsync(SqlWriteExecutor.Prepare(command.Intent, command), ids, "Цвет строк", "cost_color", color);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async Task SubmitScopedCellAsync(SqlWritePreparedCommand prepared, IReadOnlyList<long> ids, string name, string field, string input)
    {
        try { await SubmitScopedEstimateAsync(prepared, name, field, input, recoveryPositions: ids); }
        catch (Exception ex)
        {
            _cellRecovery.RecordFailure(_cellRecovery.Begin(ids, field, input, name), false, ex.Message);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
    }
}
