using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Existing buy-plan evidence is deliberately distinct from a missing
// procurement. NativeDigest covers the reviewed preserved physical operands.
internal sealed record SqlSummaryWorkbookRetainedProcurement(long PositionId,long ProcurementId,SqlServerSuppliers.Identity? Supplier,
    DateTime? UpdatedAt,string? UpdatedBy,string NativeDigest);
internal sealed record SqlSummaryWorkbookRetainedLink(SqlSummaryWorkbookRetainedProcurement Before,
    SqlMaterialSupplierAbsence IdentityBefore,SqlEstimateIdentityOriginal.Row BeforeIdentity,long? BeforeCatalogId,
    string AfterName,string AfterUnit,long? AfterCatalogId)
{
    internal bool PreserveIdentity {get;init;}
}
internal sealed record SqlSummaryWorkbookRetainedProof(SqlSummaryWorkbookRetainedProcurement Current,
    Guid OperationId,Guid Session,Guid Epoch,string Fingerprint);
internal sealed record SqlSummaryWorkbookRetainedNative(long? CatalogId,SqlSummaryWorkbookRetainedProcurement Current,
    SqlSummaryWorkbookRetainedProof? OwnSupplierProof)
{
    internal SqlSummaryWorkbookSupplierDirectoryProof? DirectoryProof {get;init;}
}
internal sealed record SqlSummaryWorkbookRetainedStaged(SqlWriteReceipt Receipt,
    Action<SqlConnection,SqlTransaction,SqlSummaryWorkbookRetainedNative> VerifyTerminal);

internal interface ISqlSummaryWorkbookRetainedIdentityPart
{
    SqlSummaryWorkbookRetainedLink RetainedLink {get;}
    bool IsReversing {get;}
    bool MatchesRetainedLink(SqlSummaryWorkbookRetainedLink link,bool reversing);
    long? ResolveRetainedCatalog(SqlSummaryWorkbookRetainedLink link,bool reversing,SqlWriteReceipt own);
    long? ResolvePriorRetainedCatalog(SqlSummaryWorkbookRetainedLink link,bool reversing,byte[] previousArtifact);
    SqlSummaryWorkbookPart.Prepared ValidateRetainedPreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
        SqlSummaryWorkbookRetainedLink link,bool reversing,SqlSummaryWorkbookRetainedNative preimage);
    SqlSummaryWorkbookRetainedStaged ApplyRetained(SqlConnection conn,SqlTransaction tx,SqlSummaryWorkbookPart.Prepared prepared,
        SqlSummaryWorkbookRetainedLink link,bool reversing,SqlSummaryWorkbookRetainedNative current);
    IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadRetainedReceiptValues(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt childReceipt,
        SqlSummaryWorkbookRetainedLink link,bool reversing,SqlSummaryWorkbookRetainedNative terminal,CancellationToken token);
}

internal interface ISqlSummaryWorkbookRetainedSupplierPart
{
    bool MatchesRetainedLink(SqlSummaryWorkbookRetainedLink link,bool reversing,long? currentCatalog,SqlSummaryWorkbookRetainedProcurement current);
    SqlSummaryWorkbookRetainedProof ResolveRetainedProcurement(SqlSummaryWorkbookRetainedLink link,SqlWriteReceipt own);
    SqlSummaryWorkbookRetainedProof ResolvePriorRetainedProcurement(SqlSummaryWorkbookRetainedLink link,byte[] priorArtifact);
    SqlSummaryWorkbookPart CreateRetainedTransitionInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation,
        SqlSummaryWorkbookRetainedLink link,long? resolvedAfterCatalog);
    SqlSummaryWorkbookPart.Prepared ValidateRetainedPreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
        SqlSummaryWorkbookRetainedLink link,bool reversing,SqlSummaryWorkbookRetainedNative preimage);
    SqlSummaryWorkbookRetainedStaged ApplyRetained(SqlConnection conn,SqlTransaction tx,SqlSummaryWorkbookPart.Prepared prepared,
        SqlSummaryWorkbookRetainedLink link,bool reversing,SqlSummaryWorkbookRetainedNative current);
    IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadRetainedReceiptValues(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt childReceipt,
        SqlSummaryWorkbookRetainedLink link,bool reversing,SqlSummaryWorkbookRetainedNative terminal,CancellationToken token);
}
