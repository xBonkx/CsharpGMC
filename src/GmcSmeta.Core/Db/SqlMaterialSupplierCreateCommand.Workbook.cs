using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlMaterialSupplierCreateCommand
{
    // A free name may denote an existing supplier by native collation. Pin
    // either its exact ID/spelling or its absence before all workbook effects.
    // Undo/Redo always uses the historic physical identity, never the name.
    private Func<SqlServerSuppliers.Identity> PrepareSupplierChoice(SqlConnection conn, SqlTransaction tx,
        bool workbook, SqlServerSuppliers.Identity? known)
    {
        if (known is {} exact) return () => exact;
        if (!workbook) return () => SqlServerSuppliers.ReuseOrCreateScoped(conn, tx, requestedName!);
        var found = SqlServerSuppliers.FindScoped(conn, tx, requestedName!);
        if (found is {} existing) CheckFirstSpelling(existing);
        return () => SqlServerSuppliers.ReuseOrCreateScoped(conn, tx, requestedName!, matchOriginal: true, expected: found);
    }

    private bool UsesBatchProof => IsSummaryMixed || createTargets.Length > 1;

    // Apply is one-shot. A locked preimage must not be replayed or moved
    // between commands/connections, even inside another writer transaction.
    private sealed class SupplierPrepared(SqlMaterialSupplierCreateCommand owner,
        SqlConnection connection, SqlTransaction transaction, Func<SqlSummaryWorkbookPart.Staged> run)
        : SqlSummaryWorkbookPart.Prepared
    {
        private Func<SqlSummaryWorkbookPart.Staged>? pending = run;

        internal SqlSummaryWorkbookPart.Staged Take(SqlMaterialSupplierCreateCommand command, SqlConnection conn, SqlTransaction tx)
        {
            if (!ReferenceEquals(owner, command) || !ReferenceEquals(connection, conn) ||
                !ReferenceEquals(transaction, tx) || !ReferenceEquals(tx.Connection, conn))
                throw new SqlWriteDependencyException("Supplier preparation belongs to another transaction.");
            var effect = Interlocked.Exchange(ref pending, null) ??
                throw new SqlWriteDependencyException("Supplier preparation was already consumed.");
            return effect();
        }
    }

    private static SqlSummaryWorkbookPart.Staged SupplierTerminal(SqlConnection connection, SqlTransaction transaction,
        SqlWriteReceipt receipt, Action verify) => new(receipt, (conn, tx) =>
    {
        if (!ReferenceEquals(connection, conn) || !ReferenceEquals(transaction, tx) || !ReferenceEquals(tx.Connection, conn))
            throw new SqlWriteDependencyException("Supplier terminal check belongs to another transaction.");
        verify();
    });

    internal SqlSummaryWorkbookPart AsWorkbookPart()
    {
        if ((!IsOwnedSummaryCreation && !IsOwnedSummaryReassignment) || original.Locked ||
            original.OrdinaryRootForm is not ("" or "kp") || original.ParentId is not null ||
            rows.Any(r => r.MaterialCompanyId is not null || r.LegalOwner is not null || r.LegalBase is not null ||
                r.NativeParentId is not null || r.LegalOutOfKp == true))
            throw new SqlWriteDependencyException("Only a witnessed ordinary Summary supplier assignment can be staged.");
        return new WorkbookSupplier(this);
    }

    // Same native envelope as standalone, including position-ordered generated
    // procurement IDs, touches and generated/reused supplier identity. It binds
    // the inner intent/owner; the enclosing operation authenticates its storage.
    internal CreatedProof[] DecodeWorkbookArtifact(byte[] payload, SqlWriteGeneratedIds.RequestIdentity history)
    {
        var proofs = UsesBatchProof ? DecodeBatchProof(payload, history) : [DecodeProof(payload, history)];
        if (proofs.Any(p => p.Supplier.Id <= 0 || p.Supplier != proofs[0].Supplier) ||
            (IsOwnedSummaryReassignment ? proofs.Length != 1 || proofs[0].Id != rows[0].ProcurementId ||
                proofs[0].UpdatedAt != default || proofs[0].UpdatedBy.Length != 0
                : proofs.Select(p => p.Id).Intersect(rows.Select(row => row.ProcurementId)).Any()))
            throw new InvalidDataException("Generated supplier proof does not match the selected procurements.");
        return proofs;
    }

    private sealed class WorkbookSupplier(SqlMaterialSupplierCreateCommand command) : SqlSummaryWorkbookPart
    {
        internal override SqlSummaryWorkbookPartKind PartKind => SqlSummaryWorkbookPartKind.Supplier;
        internal override ISqlWriteAdapter NativeAdapter => command;
        internal override SqlWriteIntent Intent => command.Intent;
        internal override string Nonce => command.FixtureNonce;
        internal override long ContractId => command.original.ContractId;
        internal override IReadOnlyCollection<long> PositionIds { get; } = Array.AsReadOnly(
            command.rows.Select(r => r.PositionId).Concat(command.createTargets.Select(r => r.PositionId))
                .Append(command.original.PositionId).Distinct().Order().ToArray());
        internal override SqlWriteScopePlan Scope => command.PrepareScope(Intent);
        internal override int ArtifactBytes => command.UsesBatchProof ? command.BatchProofBytes : command.ProofBytes;

        internal override Prepared ValidatePreimage(SqlConnection conn, SqlTransaction tx, byte[]? priorArtifact) =>
            command.PrepareSupplier(conn, tx, Intent, workbook: true, priorArtifact: priorArtifact);

        internal override Staged ApplyStaged(SqlConnection conn, SqlTransaction tx, Prepared prepared) =>
            prepared is SupplierPrepared exact ? exact.Take(command, conn, tx) :
                throw new SqlWriteDependencyException("Supplier preparation is missing.");

        internal override SqlSummaryWorkbookPart CreateInverse(Guid session, SqlWriteExecutionResult confirmedPart, Guid operation)
        {
            var receipt = SqlWriteReceipt.RequireConfirmed(session, Intent, confirmedPart);
            command.DecodeWorkbookArtifact(RequireReceipt(receipt), new(Intent));
            return command.CreateInverse(session, confirmedPart, operation).AsWorkbookPart();
        }

        internal override IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadConfirmedReceiptValues(
            SqlConnection conn, SqlTransaction tx, SqlWriteReceipt childReceipt, CancellationToken token)
        {
            var payload = RequireReceipt(childReceipt);
            return command.ReadReceiptValues(conn, tx, ContractId, token, null, childReceipt, out _, out _, payload);
        }

        private byte[] RequireReceipt(SqlWriteReceipt receipt)
        {
            if (receipt.OperationId != Intent.OperationId || receipt.ClientSessionId != Intent.ClientSessionId ||
                receipt.RequestFingerprint != Intent.RequestFingerprint || receipt.GeneratedIdentity is not {} bytes ||
                bytes.Length != ArtifactBytes ||
                !receipt.Changes.SequenceEqual(Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))))
                throw new InvalidDataException("Exact confirmed workbook supplier receipt is required.");
            return bytes;
        }
    }
}
