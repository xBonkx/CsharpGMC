using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The only grouped overlap witnesses are typed absence/retained purchase
// links on an exact root. Each carries its own immutable raw identity and
// native purchase proof; no flattened selection or SQL output ordinal
// becomes an authority to affect an unrelated root.
internal sealed record SqlSummaryWorkbookRootBefore(SqlMaterialSupplierAbsence Identity,long? CatalogId,
    SqlSummaryWorkbookRetainedProcurement? Retained);
internal sealed record SqlSummaryWorkbookRootLink(SqlSummaryWorkbookSupplierLink? Missing,SqlSummaryWorkbookRetainedLink? Retained);
internal sealed record SqlSummaryWorkbookRootNative(long? CatalogId,SqlSummaryWorkbookCreatedProcurement? Created,
    SqlSummaryWorkbookRetainedProcurement? Retained,SqlSummaryWorkbookRetainedProof? RetainedReceipt);
internal sealed record SqlSummaryWorkbookGroupedStaged(SqlWriteReceipt Receipt,
    Action<SqlConnection,SqlTransaction,IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative>> VerifyTerminal);

internal interface ISqlSummaryWorkbookGroupedIdentityPart
{
    IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> CreateRootLinks(IReadOnlyDictionary<long,SqlSummaryWorkbookRootBefore> originals);
    bool MatchesRootLinks(IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing);
    IReadOnlyDictionary<long,long?> ResolveRootCatalogs(IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing,SqlWriteReceipt own);
    IReadOnlyDictionary<long,long?> ResolvePriorRootCatalogs(IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing,byte[] previousArtifact);
    SqlSummaryWorkbookPart.Prepared ValidateGroupedPreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
        IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing,IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> preimages);
    SqlSummaryWorkbookGroupedStaged ApplyGrouped(SqlConnection conn,SqlTransaction tx,SqlSummaryWorkbookPart.Prepared prepared,
        IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing,IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> current);
    IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadGroupedReceiptValues(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt childReceipt,
        IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing,IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> terminal,CancellationToken token);
}

// The only permissible change to an already pinned free-name lookup is the
// identical directory identity produced by an EARLIER owned child in this
// same transaction, with its exact generated receipt. Nothing is re-adopted
// merely because SQL now finds a coincidentally matching name.
internal sealed record SqlSummaryWorkbookSupplierDirectoryProof(string RequestedName,SqlServerSuppliers.Identity Supplier,
    Guid OperationId,Guid Session,Guid Epoch,string Nonce,string Fingerprint,long PositionId);
internal interface ISqlSummaryWorkbookDirectoryPart
{
    string? RequestedDirectoryName {get;}
    SqlSummaryWorkbookSupplierDirectoryProof? ResolveDirectoryProof(SqlWriteReceipt own);
    SqlSummaryWorkbookPart.Staged ApplyStagedWithDirectory(SqlConnection conn,SqlTransaction tx,SqlSummaryWorkbookPart.Prepared prepared,
        SqlSummaryWorkbookSupplierDirectoryProof? earlier);
}
