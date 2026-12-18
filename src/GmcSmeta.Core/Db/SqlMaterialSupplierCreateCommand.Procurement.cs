using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlMaterialSupplierCreateCommand
{
    internal bool IsProcurementAssignment => procurementAssignment;
    internal IEnumerable<long> ProcurementPositionIds => rows.Select(r => r.PositionId);

    // The generated supplier envelope is shared with Materials. The Buy pane
    // retains its own existing DML, source rule, eligibility and native proof.
    internal static SqlMaterialSupplierCreateCommand AssignProcurementByName(string nonce,
        SqlProcurementFieldOriginal[] selection, string name, Guid operation, Guid session)
    {
        name = RequireName(name);
        var targets = selection.OrderBy(r => r.PositionId).ToArray();
        if (targets.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions)
            throw new ArgumentException("Требуются исходные строки существующих закупок.");
        var row = targets[0];
        var id = row.Identity;
        var owner = new SqlMaterialSupplierAbsence(row.ContractId, row.PositionId, row.ProtocolEpoch,
            id.SystemId, id.ObjectId, row.NativeParentId, (string)id.Name.Value!, (string)id.Unit.Value!,
            row.DocumentLocked, row.DocumentLockedBy, row.DocumentLockedAt)
            { OrdinaryRootForm = (string)id.Form.Value! };
        return new(nonce, owner, null, name, operation, session, null, false, targets,
            procurementAssignment: true);
    }

    private SqlProcurementFieldCommand ProcurementProbe(Guid operation, Guid session) =>
        SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(FixtureNonce, rows,
            operation, session, null, operation);

    private SqlWriteIntent BuildProcurementIntent(Guid operation, Guid session)
    {
        var probe = ProcurementProbe(operation, session);
        var changes = rows.SelectMany(r => new[]
        {
            new SqlWriteChange(new(SqlWriteEntity.Position, r.PositionId, "procurement_supplier_name"),
                SqlWriteValue.From(delete ? requestedName : r.SupplierName),
                SqlWriteValue.From(delete ? r.SupplierName : requestedName)),
            new SqlWriteChange(new(SqlWriteEntity.Procurement, r.ProcurementId, "source"),
                delete ? RequestedSource(r) : r.Companion!, delete ? r.Companion! : RequestedSource(r))
        });
        var evidence = probe.Intent.Expectations.Where(e =>
            e.Target.Entity != SqlWriteEntity.Procurement || e.Target.Field != "source").ToList();
        if (procurementSupplier is { } known)
            evidence.Add(new(new(SqlWriteEntity.Supplier, known.Id, "name"), SqlWriteValue.From(known.Name)));
        if (previous is { } history)
        {
            evidence.Add(new(new(SqlWriteEntity.Contract, original.ContractId, "supplier_previous_operation"),
                SqlWriteValue.From(history.OperationId.ToString("N"))));
            evidence.Add(new(new(SqlWriteEntity.Contract, original.ContractId, "supplier_previous_fingerprint"),
                SqlWriteValue.From(history.RequestFingerprint)));
        }
        return new(operation, session, FixtureKind, changes, evidence, operation, original.ProtocolEpoch);
    }

    private SqlWriteScopePlan ProcurementScope()
    {
        var probe = ProcurementProbe(Intent.OperationId, Intent.ClientSessionId);
        var scope = probe.PrepareScope(probe.Intent);
        // A newly generated ID becomes known before preparing Undo. Leave
        // room for its two ordinary supplier scopes in that same budget.
        if (procurementSupplier is null && scope.Requests.Count + 2 > SqlWriteScopeLocks.MaxDomainRequests)
            throw new SqlWriteDependencyException("Атомарная группа не оставляет места для точной отмены поставщика.");
        return procurementSupplier is not { } known ? scope : new(scope.Requests.Concat(new[]
        {
            new SqlWriteScopeRequest(new(SqlWriteEntity.Supplier, known.Id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
            SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Supplier, known.Id, "name"), SqlWriteLockMode.Shared)
        }));
    }

    internal SqlProcurementFieldCommand ResolvedProcurementCommand(SqlServerSuppliers.Identity supplier)
    {
        var basisOperation = delete ? previous?.OperationId ?? throw new InvalidDataException("Нет исходной операции.")
            : Intent.OperationId;
        var command = SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(FixtureNonce, rows,
            basisOperation, Intent.ClientSessionId, new(supplier.Id, supplier.Name, original.ProtocolEpoch),
            basisOperation, sourceName: requestedName);
        if (!delete) return command;
        // The supplier identity came from the protected receipt of our own
        // confirmed request, never from a fresh screen or a guessed directory ID.
        // Reconstruct that exact field receipt solely to reuse its inverse core.
        var applied = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        return command.CreateInverse(Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, applied), Intent.OperationId, allowUnchanged: true);
    }

    private SqlWriteReceipt ApplyProcurementAssignment(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        var prior = previous is { } history ? ReadProtectedProof(conn, tx, history, default) : null;
        if (delete && prior is null || prior is not null && prior.Id != rows[0].ProcurementId)
            throw new SqlWriteDependencyException("Нет подтверждённого назначения этой закупки.");
        if (procurementSupplier is { } known && prior?.Supplier != known)
            throw new SqlWriteDependencyException("Защищённый поставщик не соответствует исходной квитанции.");
        // Resolve inside the caller transaction, then run the ordinary exact
        // CAS once. A stale input rolls back the directory INSERT as well.
        var supplier = prior?.Supplier ?? SqlServerSuppliers.ReuseOrCreateScoped(conn, tx, requestedName!);
        var command = ResolvedProcurementCommand(supplier);
        ValidateProcurementFields(conn, tx, command);
        command.Apply(conn, tx, command.Intent);
        var proof = new CreatedProof(rows[0].ProcurementId, default, "", supplier);
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = EncodeProof(intent, proof) };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        command.VerifyTerminalOwnedFields(conn, tx);
        if (ReadProtectedProof(conn, tx, new(intent), default) != proof)
            throw new SqlWriteDependencyException("Изменилось подтверждение поставщика после журнала.");
        return receipt;
    }

    private static void ValidateProcurementFields(SqlConnection conn, SqlTransaction tx, SqlProcurementFieldCommand command)
    {
        try { command.Validate(conn, tx, command.Intent); }
        catch (SqlWriteConflictException)
        {
            // The outer request owns a name before its numeric ID is known.
            // Never attach an inner ID conflict to that different intent: it
            // would make a proven rollback look like an unknown outer COMMIT.
            throw new SqlWriteDependencyException("Исходный поставщик закупки изменён другим сотрудником.");
        }
    }

    internal SqlProcurementFieldOriginal[] AdvanceProcurementConfirmed(Guid session, SqlWriteExecutionResult result)
    {
        if (!procurementAssignment) throw new InvalidOperationException("Требуется назначение поставщика закупки.");
        var receipt = SqlWriteReceipt.RequireConfirmed(session, Intent, result);
        var proof = DecodeProof(receipt.GeneratedIdentity ?? throw new InvalidDataException("Нет ID поставщика."), new(Intent));
        if (proof.Id != rows[0].ProcurementId)
            throw new InvalidDataException("Подтверждена другая закупка.");
        var resolved = ResolvedProcurementCommand(proof.Supplier);
        var fields = new SqlWriteReceipt(resolved.Intent, resolved.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        return resolved.AdvanceConfirmed(session, new(SqlWriteExecutionState.ConfirmedApplied, fields));
    }

    private SqlWriteValue RequestedSource(SqlProcurementFieldOriginal row) =>
        SqlProcurementFieldPolicy.DesiredCompanion(SqlProcurementField.Supplier, row.Companion!,
            SqlWriteValue.From(1L), requestedName);

    internal bool HasProcurementChanges(Guid session, SqlWriteExecutionResult result)
    {
        var before = rows.ToDictionary(row => row.PositionId);
        return AdvanceProcurementConfirmed(session, result).Any(after => !before[after.PositionId].SameEvidence(after));
    }
}
