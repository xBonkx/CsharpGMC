using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One deliberately atomic paste of independent, narrow existing-cell
/// edits. Uses the existing domain adapters, one executor/journal/Undo step.
/// Does not merge separate FIFO reservations or split a requested atomic group.
/// No supplier creation, grouped financial operation or linked domain support.</summary>
public sealed partial class SqlMixedCellWriteCommand : ISqlWriteAdapter
{
    public const string CommandKind = "mixed_existing_cells";
    public const string HistoryKind = "mixed_existing_cells_history";
    internal const string FixtureKind = "fixture32_mixed_existing_cells";
    internal string? FixtureNonce { get; }
    public const int MaxCells = SqlNoteWriteBatchAdapter.MaxPositions;

    public sealed record NoteEdit(SqlNoteWriteBaseline Original, string Input);
    public sealed record NumericEdit(SqlPurchasePriceOriginal Original, string Input);
    public sealed record ProcurementEdit(SqlProcurementFieldOriginal Original, string Input);

    private sealed record Part(SqlWriteIntent Intent, ISqlWriteAdapter Adapter,
        IReadOnlyList<SqlNoteWriteBaseline>? NoteOriginals = null);

    private readonly Part[] parts;
    private readonly long? orderContractId;
    private readonly SqlWriteScopePlan scope;
    public SqlWriteIntent Intent { get; }
    public string Kind => Intent.Kind;
    internal IReadOnlyList<string> RequiredKinds { get; }

    private SqlMixedCellWriteCommand(IEnumerable<Part> sourceParts, Guid operationId, Guid session,
        Guid epoch, Guid groupId, bool history, string? fixtureNonce = null, long? orderContractId = null,long? summaryContractId=null)
    {
        FixtureNonce = fixtureNonce;
        // Construct each constituent only when the outer intent requests its
        // changes. Its shared byte budget can reject an oversized mixed edit
        // without preparing the remaining constituent payloads or scopes.
        var captured = new List<Part>();
        IEnumerable<SqlWriteChange> PreparedChanges()
        {
            foreach (var part in sourceParts)
            {
                captured.Add(part);
                foreach (var change in part.Intent.Changes)
                    yield return change;
            }
            if (captured.Count < 2)
                throw new ArgumentException("Use the existing single-field group for a homogeneous operation.");
        }
        Intent = new(operationId, session, fixtureNonce is not null ? FixtureKind : history ? HistoryKind : CommandKind,
            PreparedChanges(), captured.SelectMany(p => p.Intent.Expectations), groupId, epoch);
        var parts = captured.ToArray();
        this.parts = parts;
        this.orderContractId = orderContractId;
        var plans = parts.Select(p => p.Adapter.PrepareScope(p.Intent)).ToArray();
        var conflictPlans = plans;
        this.summaryContractId=summaryContractId;
        if(summaryContractId is long summary)
        {
            if(orderContractId is not null || fixtureNonce is null || !SummaryPartsAreIndependent(parts,summary,fixtureNonce))
                throw new SqlWriteDependencyException("Требуются непересекающиеся исходные строки смешанной Сводной.");
            // Like the owned order profile, coalesce only the common membership
            // fence; no field, formula, catalog, or per-row scope is removed.
            var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,summary,SqlWriteScopeRole.Membership);
            conflictPlans=plans.Select(p=>new SqlWriteScopePlan(p.Requests.Where(r=>r.Key!=membership))).ToArray();
        }
        if (orderContractId is long contract)
        {
            // All four reviewed order parts own disjoint SQL fields. Supplier
            // assignment needs the exclusive contract membership fence; the
            // other parts need the same shared fence. Coalesce only that lock
            // for this explicit dialog group, not arbitrary mixed edits.
            if (fixtureNonce is null || parts.Any(p => p.Adapter is not SqlProcurementFieldCommand c ||
                c.ContractId != contract || c.Field is not (SqlProcurementField.OrderRef or
                    SqlProcurementField.Supplier or SqlProcurementField.InvoiceRef or SqlProcurementField.PaidDate)))
                throw new ArgumentException("Exact owned order parts required.");
            var membership = new SqlWriteScopeKey(SqlWriteEntity.Contract, contract, SqlWriteScopeRole.Membership);
            conflictPlans = plans.Select(p => new SqlWriteScopePlan(p.Requests.Where(r => r.Key != membership))).ToArray();
        }
        // Physical formula-map locks and companion-field dependencies count as
        // overlap here. Do not treat them as independent inside one transaction.
        for (var i = 0; i < plans.Length; i++)
            for (var j = 0; j < i; j++)
                if (conflictPlans[i].ConflictsWith(conflictPlans[j]))
                    throw new ArgumentException("Mixed cell groups must have disjoint write/dependency scopes.");
        scope = new(plans.SelectMany(p => p.Requests));
        RequiredKinds = Array.AsReadOnly(parts.Select(p => p.Intent.Kind).Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    /// <summary>Freeze exact originals from the displayed selection before input.
    /// At most 32 logical cells, one contract, one explicit group identity.
    /// Repeated targets or overlapping physical/dependency scopes are rejected.</summary>
    public static SqlMixedCellWriteCommand Create(Guid operationId, Guid session, Guid atomicGroupId,
        IEnumerable<NoteEdit>? notes = null, IEnumerable<NumericEdit>? numbers = null,
        IEnumerable<ProcurementEdit>? procurements = null, DateTime? inputDay = null) =>
        CreateCore(operationId, session, atomicGroupId, notes, numbers, procurements, inputDay, null);

    internal static SqlMixedCellWriteCommand CreateOwnedSchema32(string nonce, Guid operationId, Guid session, Guid atomicGroupId,
        IEnumerable<NoteEdit>? notes = null, IEnumerable<NumericEdit>? numbers = null,
        IEnumerable<ProcurementEdit>? procurements = null, DateTime? inputDay = null)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new InvalidOperationException("Exact owned fixture nonce required.");
        return CreateCore(operationId, session, atomicGroupId, notes, numbers, procurements, inputDay, nonce);
    }

    // Reuse the scalar native field/companion writers and their exact inverse.
    // OrderRef owns stage; Supplier owns source; invoice and payment DATE are
    // independent. One outer intent/receipt, one SQL transaction, no fallback.
    internal static SqlWritePreparedCommand? CreateOwnedOrder(string nonce, Guid operation, Guid session,
        Guid group, IReadOnlyDictionary<SqlProcurementField, SqlProcurementFieldOriginal[]> originals,
        bool setSupplier, SqlSupplierChoice? supplier, string? chosenStage, string? orderRef,
        string? invoice, DateTime? paid, bool clearPaid, string? source, DateTime day)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || operation == Guid.Empty || session == Guid.Empty ||
            group == Guid.Empty || source is not (null or "shop" or "buy") || paid is not null && clearPaid ||
            !setSupplier && supplier is not null)
            throw new ArgumentException("Invalid owned order input.");
        var fields = new[] { SqlProcurementField.OrderRef, SqlProcurementField.Supplier,
            SqlProcurementField.InvoiceRef, SqlProcurementField.PaidDate };
        if (originals.Count != fields.Length || fields.Any(f => !originals.TryGetValue(f, out var r) ||
            r.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions ||
            r.Any(o => o is null || !o.Identity.Schema32Fixture || o.Field != f)))
            throw new ArgumentException("Exact displayed order fields required.");
        var first = originals[SqlProcurementField.OrderRef];
        var contract = first[0].ContractId;
        var epoch = first[0].ProtocolEpoch;
        var ids = first.Select(o => (o.PositionId, o.ProcurementId)).OrderBy(o => o.PositionId).ToArray();
        if (ids.Select(o => o.PositionId).Distinct().Count() != ids.Length ||
            ids.Select(o => o.ProcurementId).Distinct().Count() != ids.Length ||
            fields.Any(f => originals[f].Any(o => o.ContractId != contract || o.ProtocolEpoch != epoch) ||
                !originals[f].Select(o => (o.PositionId, o.ProcurementId)).OrderBy(o => o.PositionId).SequenceEqual(ids)))
            throw new ArgumentException("Order fields do not describe the same displayed selection.");

        var stage = paid is not null && chosenStage is null or "" or "ordered" or "invoice" ? "paid" : chosenStage;
        var parts = new List<Part>(4);
        void Add(SqlProcurementFieldCommand command) => parts.Add(new(command.Intent, command));
        if (stage is not null || orderRef is not null)
            Add(SqlProcurementFieldCommand.CreateOwnedOrderPart(nonce, originals[SqlProcurementField.OrderRef],
                operation, session, group, SqlProcurementField.OrderRef, orderRef, stage, false, null, null));
        if (setSupplier || source is not null || stage is "shop_queued" or "shop_work")
            Add(SqlProcurementFieldCommand.CreateOwnedOrderPart(nonce, originals[SqlProcurementField.Supplier],
                operation, session, group, SqlProcurementField.Supplier, null, stage, setSupplier, supplier, source));
        void AddScalar(SqlProcurementField field, string input)
        {
            var selected = originals[field];
            Add(SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce, selected, operation, session,
                selected.ToDictionary(o => o.PositionId, _ => input), day, group));
        }
        if (invoice is not null) AddScalar(SqlProcurementField.InvoiceRef, invoice);
        if (paid is not null || clearPaid)
            AddScalar(SqlProcurementField.PaidDate, clearPaid ? "" :
                paid!.Value.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture));
        if (parts.Count == 0) return null;
        if (parts.Count == 1) return SqlWriteExecutor.Prepare(parts[0].Intent, parts[0].Adapter);
        var command = new SqlMixedCellWriteCommand(parts.ToArray(), operation, session, epoch, group,
            history: false, fixtureNonce: nonce, orderContractId: contract);
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }

    private static SqlMixedCellWriteCommand CreateCore(Guid operationId, Guid session, Guid atomicGroupId,
        IEnumerable<NoteEdit>? notes, IEnumerable<NumericEdit>? numbers,
        IEnumerable<ProcurementEdit>? procurements, DateTime? inputDay, string? fixtureNonce)
    {
        if (operationId == Guid.Empty || session == Guid.Empty || atomicGroupId == Guid.Empty)
            throw new ArgumentException("Operation, owner and explicit atomic group required.");
        var remaining = MaxCells;
        var noteRows = Take(notes, ref remaining);
        var numericRows = Take(numbers, ref remaining);
        var procurementRows = Take(procurements, ref remaining);
        if (noteRows.Any(e => e?.Original is null || e.Input is null) ||
            numericRows.Any(e => e?.Original is null || e.Input is null) ||
            procurementRows.Any(e => e?.Original is null || e.Input is null))
            throw new ArgumentException("Every edit needs an exact displayed original and input.");
        if (noteRows.Any(e => e.Original.Schema32Fixture != (fixtureNonce is not null)) ||
            numericRows.Any(e => e.Original.Identity.Schema32Fixture != (fixtureNonce is not null)) ||
            procurementRows.Any(e => e.Original.Identity.Schema32Fixture != (fixtureNonce is not null)))
            throw new ArgumentException("Mixed originals belong to a different schema route.");
        if (procurementRows.Any(e => e.Original.Field == SqlProcurementField.Supplier))
            throw new ArgumentException("Use the dedicated captured-supplier group.");
        if (inputDay is null && procurementRows.Any(e => e.Original.Field is SqlProcurementField.DueDate or SqlProcurementField.PaidDate))
            throw new ArgumentException("Capture the input day before preparing relative procurement dates.", nameof(inputDay));
        var identities = noteRows.Select(e => (e.Original.ContractId, e.Original.ProtocolEpoch))
            .Concat(numericRows.Select(e => (e.Original.ContractId, e.Original.ProtocolEpoch)))
            .Concat(procurementRows.Select(e => (e.Original.ContractId, e.Original.ProtocolEpoch)))
            .Distinct().ToArray();
        if (identities.Length != 1)
            throw new ArgumentException("Mixed group requires one exact contract and epoch.");

        IEnumerable<Part> PreparedParts()
        {
            if (noteRows.Length != 0)
            {
                var originals = noteRows.Select(e => e.Original).ToArray();
                var inputs = noteRows.ToDictionary(e => e.Original.PositionId, e => e.Input);
                if (fixtureNonce is not null)
                {
                    var command = SqlSchema32NoteCommand.CreateMixedPart(fixtureNonce, originals,
                        operationId, session, inputs, atomicGroupId);
                    yield return new(command.Intent, command);
                }
                else
                {
                    var adapter = new SqlNoteWriteBatchAdapter(originals);
                    var intent = adapter.CreateIntent(operationId, session, inputs, atomicGroupId);
                    yield return new(intent, adapter, Array.AsReadOnly(originals));
                }
            }
            foreach (var group in numericRows.GroupBy(e => e.Original.Field).OrderBy(g => g.Key))
            {
                var inputs = group.ToDictionary(e => e.Original.PositionId, e => e.Input);
                var command = fixtureNonce is null
                    ? SqlPurchasePriceKeyCommand.CreateGroup(group.Select(e => e.Original), operationId, session, inputs, atomicGroupId)
                    : SqlPurchasePriceKeyCommand.CreateOwnedSchema32Group(fixtureNonce, group.Select(e => e.Original),
                        operationId, session, inputs, atomicGroupId);
                yield return new(command.Intent, command);
            }
            foreach (var group in procurementRows.GroupBy(e => e.Original.Field).OrderBy(g => g.Key))
            {
                var inputs = group.ToDictionary(e => e.Original.PositionId, e => e.Input);
                var command = fixtureNonce is null
                    ? SqlProcurementFieldCommand.CreateGroup(group.Select(e => e.Original), operationId, session, inputs,
                        inputDay.GetValueOrDefault(), atomicGroupId)
                    : SqlProcurementFieldCommand.CreateOwnedSchema32Group(fixtureNonce, group.Select(e => e.Original),
                        operationId, session, inputs, inputDay.GetValueOrDefault(), atomicGroupId);
                yield return new(command.Intent, command);
            }
        }
        return new(PreparedParts(), operationId, session, identities[0].ProtocolEpoch, atomicGroupId, history: false, fixtureNonce: fixtureNonce);
    }

    // Existing displayed note/logical-numeric projections; unlike the raw
    // import route, the owner never recaptures formula maps from SQL.
    internal static SqlMixedCellWriteCommand CreateOwnedLogical(string nonce, Guid operation, Guid session,
        Guid groupId, IReadOnlyList<SqlNoteWriteBaseline> notes, IReadOnlyList<SqlScopedNumericCell> numbers,
        IReadOnlyDictionary<long, string> inputs)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || operation == Guid.Empty || session == Guid.Empty || groupId == Guid.Empty)
            throw new ArgumentException("Exact owned mixed group required.");
        // Use the same cumulative budget as raw mixed import, before
        // allocating originals or asking any constituent to prepare scopes.
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(numbers);
        var remaining = MaxCells;
        var noteRows = Take(notes, ref remaining);
        var numericRows = Take(numbers, ref remaining);
        var rows = noteRows.Concat(numericRows.Select(n => n.Identity)).ToArray();
        if (rows.Length is < 2 or > MaxCells || rows.Any(row => !row.Schema32Fixture) ||
            rows.Select(row => row.PositionId).Distinct().Count() != rows.Length ||
            rows.Select(row => (row.ContractId,row.ProtocolEpoch)).Distinct().Count() != 1 ||
            inputs.Count != rows.Length || rows.Any(row => !inputs.ContainsKey(row.PositionId) || inputs[row.PositionId] is null))
            throw new ArgumentException("Exact bounded displayed mixed originals required.");
        IEnumerable<Part> PreparedParts()
        {
            if (noteRows.Length != 0)
            {
                var command = SqlSchema32NoteCommand.CreateMixedPart(nonce, noteRows, operation, session,
                    noteRows.ToDictionary(row => row.PositionId, row => inputs[row.PositionId]), groupId);
                yield return new(command.Intent, command);
            }
            foreach (var group in numericRows.GroupBy(row => row.Field).OrderBy(g => g.Key))
            {
                var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalMixedPart(nonce, group, operation, session,
                    group.ToDictionary(row => row.PositionId, row => inputs[row.PositionId]), groupId);
                yield return new(command.Intent, command);
            }
        }
        return new(PreparedParts(), operation, session, rows[0].ProtocolEpoch, groupId, history: false, fixtureNonce: nonce);
    }

    internal IEnumerable<(long Id, SqlPositionNumericField? Field, SqlProcurementField? Procurement)> OwnedLogicalKeys()
    {
        if(stagedWorkbook is {} staged)
        {
            foreach(var id in staged.SelectMany(p=>p.PositionIds))yield return (id,null,null);
            yield break;
        }
        foreach (var part in parts)
            if (part.Adapter is SqlPurchasePriceKeyCommand number)
            {
                foreach (var id in number.PositionIds) yield return (id, number.Field, null);
            }
            else if (part.Adapter is SqlSchema32NoteCommand)
            {
                foreach (var change in part.Intent.Changes) yield return (change.Target.Id, null, null);
            }
            else if (part.Adapter is SqlProcurementFieldCommand procurement)
            {
                foreach (var id in procurement.PositionIds) yield return (id, null, procurement.Field);
            }
            else throw new InvalidOperationException("Not a displayed mixed group.");
    }

    internal string DesiredProcurementInput(long positionId, SqlProcurementField field) =>
        parts.Select(part => part.Adapter).OfType<SqlProcurementFieldCommand>()
            .Single(part => part.Field == field && part.PositionIds.Contains(positionId)).DesiredInput(positionId);

    internal (SqlNoteWriteBaseline[] Notes, SqlScopedNumericCell[] Numbers, SqlProcurementFieldOriginal[] Procurements) AdvanceOwnedLogical(
        Guid session, SqlWriteExecutionResult result)
    {
        if (FixtureNonce is null) throw new InvalidOperationException("Owned mixed group required.");
        var byTarget = SqlWriteReceipt.RequireConfirmed(session, Intent, result).Changes.ToDictionary(c => c.Target);
        var notes = new List<SqlNoteWriteBaseline>();
        var numbers = new List<SqlScopedNumericCell>();
        var procurements = new List<SqlProcurementFieldOriginal>();
        foreach (var part in parts)
        {
            var confirmed = ConfirmPart(part, byTarget);
            if (part.Adapter is SqlSchema32NoteCommand note)
                notes.AddRange(note.AdvanceConfirmed(confirmed));
            else if (part.Adapter is SqlPurchasePriceKeyCommand number)
                numbers.AddRange(number.AdvanceOwnedLogicalCells(session, confirmed));
            else if (part.Adapter is SqlProcurementFieldCommand procurement)
                procurements.AddRange(procurement.AdvanceConfirmed(session, confirmed));
            else throw new InvalidOperationException("Not a displayed mixed group.");
        }
        return (notes.ToArray(), numbers.ToArray(), procurements.ToArray());
    }

    private static SqlWriteExecutionResult ConfirmPart(Part part,
        IReadOnlyDictionary<SqlWriteTarget, SqlWriteAppliedChange> byTarget) =>
        new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(part.Intent, part.Intent.Changes.Select(c => byTarget[c.Target])));

    private static T[] Take<T>(IEnumerable<T>? source, ref int remaining)
    {
        var items = source?.Take(remaining + 1).ToArray() ?? [];
        if (items.Length > remaining)
            throw new ArgumentException("Mixed group exceeds the explicit 32-cell budget.");
        remaining -= items.Length;
        return items;
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Only the exact prepared mixed group may be dispatched.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return scope;
    }

    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        // The staged workbook validates all preimages inside its typed
        // transaction path before applying any child DML.
        if(UsesStagedSummaryWorkbook)return;
        try
        {
            foreach (var part in parts) part.Adapter.Validate(connection, transaction, part.Intent);
        }
        catch (SqlWriteConflictException conflict)
        {
            // Other parts may not yet have proved all dependencies. Keep exact
            // conflict evidence but never authorize isolated FIFO continuation.
            throw new SqlWriteConflictException(conflict.Conflict with { Isolated = false });
        }
    }

    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(UsesStagedSummaryWorkbook)throw new InvalidOperationException("Staged Summary workbook requires the shared terminal journal path.");
        var actual = new List<SqlWriteAppliedChange>(intent.Changes.Count);
        try
        {
            foreach (var part in parts)
            {
                var receipt = part.Adapter.Apply(connection, transaction, part.Intent);
                if (receipt.OperationId != part.Intent.OperationId ||
                    receipt.ClientSessionId != part.Intent.ClientSessionId ||
                    receipt.RequestFingerprint != part.Intent.RequestFingerprint)
                    throw new InvalidOperationException("Mixed group sub-receipt identity mismatch.");
                actual.AddRange(receipt.Changes);
            }
        }
        catch (SqlWriteConflictException conflict)
        {
            throw new SqlWriteConflictException(conflict.Conflict with { Isolated = false });
        }
        if (orderContractId is not null)
            SqlProcurementFieldSql.RequireOrderReadback(connection, transaction, intent,
                ((SqlProcurementFieldCommand)parts[0].Adapter).ReadbackKeys());
        // Only the executor records this outer receipt. A failure anywhere
        // rolls back every earlier part and its business audit in the same tx.
        return new(intent, actual);
    }

    // One outer journal record covers all parts. A later part or the
    // journal must not silently change a procurement part's native evidence.
    internal void VerifyTerminalOwnedProcurement(SqlConnection connection, SqlTransaction transaction)
    {
        if (FixtureNonce is null) return;
        foreach (var part in parts)
            if (part.Adapter is SqlProcurementFieldCommand procurement)
                procurement.VerifyTerminalOwnedFields(connection, transaction);
    }

    public SqlMixedCellWriteCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
    {
        if(UsesStagedSummaryWorkbook)return CreateStagedSummaryInverse(ownerSession,result,operationId);
        var step = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result);
        var expected = step.CreateInverse(operationId, FixtureNonce is null ? HistoryKind : FixtureKind);
        var byTarget = result.Receipt!.Changes.ToDictionary(c => c.Target);
        var inverse = new Part[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            // Exact sub-evidence is derived ONLY from the confirmed outer receipt.
            // No child was independently submitted or acknowledged by SQL.
            var confirmation = ConfirmPart(part, byTarget);
            if (part.Adapter is SqlPurchasePriceKeyCommand numeric)
            {
                var command = numeric.CreateInverse(ownerSession, confirmation, operationId, allowUnchanged: true);
                inverse[i] = new(command.Intent, command);
            }
            else if (part.Adapter is SqlProcurementFieldCommand procurement)
            {
                var command = procurement.CreateInverse(ownerSession, confirmation, operationId, allowUnchanged: true);
                inverse[i] = new(command.Intent, command);
            }
            else if (part.Adapter is SqlSchema32NoteCommand note)
            {
                var command = note.CreateInverse(ownerSession, confirmation, operationId, allowUnchanged: true);
                inverse[i] = new(command.Intent, command);
            }
            else
            {
                var command = SqlNoteWriteHistoryCommand.CreateInverse(ownerSession, part.NoteOriginals!,
                    part.Intent, confirmation, operationId, allowUnchanged: true);
                inverse[i] = new(command.Intent, command, command.Originals);
            }
        }
        var group = new SqlMixedCellWriteCommand(inverse, operationId, ownerSession,
            Intent.ProtocolEpoch!.Value, Intent.AtomicGroupId!.Value, history: true, fixtureNonce: FixtureNonce, orderContractId: orderContractId,summaryContractId:summaryContractId);
        if (group.Intent.RequestFingerprint != expected.RequestFingerprint)
            throw new InvalidOperationException("Mixed inverse lost exact targets or dependencies.");
        return group;
    }
}
