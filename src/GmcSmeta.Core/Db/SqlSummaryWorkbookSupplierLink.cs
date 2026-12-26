using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// This witness is not a general overlap exception. It describes only the
// initially absent procurement on one ordinary root and its one exact
// catalogue transition. Zero is the reviewed generated-catalog sentinel.
internal sealed record SqlSummaryWorkbookSupplierLink(SqlMaterialSupplierAbsence Before,long? BeforeCatalogId,
    string AfterName,string AfterUnit,long? AfterCatalogId)
{
    internal bool PreserveIdentity {get;init;}
}
internal sealed record SqlSummaryWorkbookCreatedProcurement(long PositionId,long ProcurementId,long SupplierId,
    Guid OperationId,Guid Session,Guid Epoch,string Fingerprint);
internal sealed record SqlSummaryWorkbookTransitionNative(long? CatalogId,SqlSummaryWorkbookCreatedProcurement? OwnProcurement)
{
    internal SqlSummaryWorkbookSupplierDirectoryProof? DirectoryProof {get;init;}
}
internal sealed record SqlSummaryWorkbookLinkedStaged(SqlWriteReceipt Receipt,
    Action<SqlConnection,SqlTransaction,SqlSummaryWorkbookTransitionNative> VerifyTerminal);

internal interface ISqlSummaryWorkbookLinkedIdentityPart
{
    SqlSummaryWorkbookSupplierLink CreateSupplierLink(SqlMaterialSupplierAbsence before,long? catalogId);
    bool MatchesSupplierLink(SqlSummaryWorkbookSupplierLink link,bool removing);
    long? ResolveSupplierCatalog(SqlSummaryWorkbookSupplierLink link,bool removing,SqlWriteReceipt own);
    long? ResolvePriorSupplierCatalog(SqlSummaryWorkbookSupplierLink link,bool removing,byte[] previousArtifact);
    SqlSummaryWorkbookPart.Prepared ValidateLinkedPreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
        SqlSummaryWorkbookSupplierLink link,bool removing,SqlSummaryWorkbookCreatedProcurement? priorOwnProcurement);
    SqlSummaryWorkbookLinkedStaged ApplyLinked(SqlConnection conn,SqlTransaction tx,SqlSummaryWorkbookPart.Prepared prepared,
        SqlSummaryWorkbookSupplierLink link,bool removing);
    IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadLinkedReceiptValues(SqlConnection conn,SqlTransaction tx,
        SqlWriteReceipt childReceipt,SqlSummaryWorkbookSupplierLink link,bool removing,SqlSummaryWorkbookTransitionNative terminal,CancellationToken token);
}

internal interface ISqlSummaryWorkbookLinkedSupplierPart
{
    bool MatchesSupplierLink(SqlSummaryWorkbookSupplierLink link,bool removing,long? resolvedCurrentCatalog);
    SqlSummaryWorkbookCreatedProcurement ResolveCreatedProcurement(SqlWriteReceipt own);
    SqlSummaryWorkbookCreatedProcurement ResolvePriorCreatedProcurement(byte[] priorArtifact);
    SqlSummaryWorkbookPart CreateTransitionInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation,
        SqlSummaryWorkbookSupplierLink link,long? resolvedAfterCatalog);
    SqlSummaryWorkbookPart.Prepared ValidateLinkedPreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
        SqlSummaryWorkbookSupplierLink link,bool removing,SqlSummaryWorkbookTransitionNative preimage);
    SqlSummaryWorkbookLinkedStaged ApplyLinked(SqlConnection conn,SqlTransaction tx,SqlSummaryWorkbookPart.Prepared prepared,
        SqlSummaryWorkbookSupplierLink link,bool removing,SqlSummaryWorkbookTransitionNative current);
    IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadLinkedReceiptValues(SqlConnection conn,SqlTransaction tx,
        SqlWriteReceipt childReceipt,SqlSummaryWorkbookSupplierLink link,bool removing,SqlSummaryWorkbookTransitionNative terminal,CancellationToken token);
}
