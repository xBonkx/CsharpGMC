using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Only these four reviewed native domains may be staged under an outer
// Summary workbook transaction. Each part retains its existing writer;
// the outer operation alone owns the journal, transaction and history.
internal enum SqlSummaryWorkbookPartKind : byte { Identity=1,Supplier=2,Financial=3,Transport=4 }

internal abstract class SqlSummaryWorkbookPart
{
    internal abstract SqlSummaryWorkbookPartKind PartKind { get; }
    internal abstract SqlWriteIntent Intent { get; }
    internal abstract ISqlWriteAdapter NativeAdapter { get; }
    internal abstract string Nonce { get; }
    internal abstract long ContractId { get; }
    // Complete physical position write/related-root envelope. Header-only
    // parts return empty. The outer command will initially require disjoint
    // positions and disjoint domain scopes except proven common membership.
    internal abstract IReadOnlyCollection<long> PositionIds { get; }
    internal abstract SqlWriteScopePlan Scope { get; }
    // Exact versioned byte count of the existing child generated proof;
    // zero for domains with no generated identities.
    internal abstract int ArtifactBytes { get; }

    internal abstract class Prepared { }
    internal sealed record Staged(SqlWriteReceipt Receipt,Action<SqlConnection,SqlTransaction> VerifyTerminal);

    // Every part's original proof and retained native evidence is validated
    // before ANY business DML. priorArtifact is supplied only for inverse
    // after outer has verified its previously recorded generated envelope.
    internal abstract Prepared ValidatePreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact);
    internal abstract Staged ApplyStaged(SqlConnection conn,SqlTransaction tx,Prepared prepared);

    // This state comes only from the exact confirmed outer receipt and its
    // decoded child artifact. No child was independently submitted to SQL.
    internal abstract SqlSummaryWorkbookPart CreateInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation);

    // Publish the exact physical native after-image from a common Snapshot.
    // The child artifact is already verified against the outer journal.
    internal abstract IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadConfirmedReceiptValues(
        SqlConnection conn,SqlTransaction tx,SqlWriteReceipt childReceipt,CancellationToken token);
}
