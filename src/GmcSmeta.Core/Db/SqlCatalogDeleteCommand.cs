using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The distinct legacy Delete: detach reviewed leaves, remove the chosen card
// and its price history. Never merge into a fabricated destination or change
// prices/formulas. Irreversible, as in the actual old catalog dialog.
internal sealed class SqlCatalogDeleteCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_catalog_delete";
    internal sealed record Review(IReadOnlyList<SqlCatalogLeafMergeCommand.NativeLeaf> Leaves,SqlWriteFeedCursor Cursor,
        IReadOnlyList<long> HistoryIds,string HistoryDigest);
    internal SqlCatalogRenameCommand.Basis Original { get; }
    internal Review Confirmed { get; }
    internal string FixtureNonce=>Original.Nonce;
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;

    internal SqlCatalogDeleteCommand(SqlCatalogRenameCommand.Basis source,Review approved,Guid operation,Guid session)
    {
        var leaves=Array.AsReadOnly(approved.Leaves.ToArray());
        var history=Array.AsReadOnly(approved.HistoryIds.ToArray());
        if(!source.DeleteReady || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(source.Nonce) ||
            !approved.Cursor.IsCompletedContinuationOf(source.Cursor) ||
            !SqlCatalogRenameCommand.Reversible(source.Item) || leaves.Count!=source.Item.Uses ||
            leaves.Count!=0 && !SqlCatalogLeafMergeCommand.EligiblePacket(leaves,source.Item.Id,source.Item.Uses) ||
            SqlCatalogLeafMergeCommand.Owners(leaves).Any(owner=>owner.ProtocolEpoch!=source.Cursor.ProtocolEpoch) ||
            history.Count>SqlCatalogRenameCommand.MaxHistoryRows || history.Any(id=>id<=0) ||
            !history.Zip(history.Skip(1),(a,b)=>a<b).All(ordered=>ordered) || approved.HistoryDigest.Length!=64)
            throw Changed();
        Original=source; Confirmed=approved with {Leaves=leaves,HistoryIds=history};
        var a=source.Item;
        var digest=SqlActSignatureCommand.Digest(new { Item=a,Confirmed.HistoryDigest,Confirmed.HistoryIds });
        Intent=new(operation,session,Kind,[
            new(new(SqlWriteEntity.CatalogItem,a.Id,"catalog_delete"),SqlWriteValue.From(digest),SqlWriteValue.From(null)),
            .. leaves.Select(leaf=>new SqlWriteChange(new(SqlWriteEntity.Position,leaf.Id,"catalog_item_id"),
                SqlWriteValue.From(a.Id),SqlWriteValue.From(null)))
        ],[
            .. SqlCatalogLeafMergeCommand.Owners(leaves).SelectMany(owner=>owner.Dependencies()),
            .. leaves.SelectMany(leaf=>leaf.Witnesses())
        ],protocolEpoch:source.Cursor.ProtocolEpoch);
    }

    private static SqlWriteDependencyException Changed()=>new("Состав, история цен или владелец номенклатуры изменились. Удаление отменено.");
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)=>
        SqlCatalogUnusedMergeCommand.ReviewedHistoryMode(conn,tx);
    internal static bool ReviewedSelection(SqlConnection conn,SqlTransaction tx,SqlCatalogRenameCommand.Row item,bool actRangeProven=false)=>
        SqlCatalogLeafMergeCommand.SupportsSide(item.Uses) &&
        (item.Uses==0 || actRangeProven || SqlCatalogLeafMergeCommand.ReviewedActRange(conn,tx));

    internal static Task<Review> PreviewAsync(string connection,SqlCatalogRenameCommand.Basis source)=>
        SqlFeedSnapshot.RunOwnedSchema32Async<Review>(connection,source.Nonce,(conn,tx,ct)=>
        {
            if(!source.DeleteReady) throw Changed();
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,source.Cursor);
            if(!cursor.IsCompletedContinuationOf(source.Cursor) ||
                !SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(FixtureKind)) throw Changed();
            var ranges=SqlCatalogUnusedMergeCommand.Ranges(conn,tx,ct,history:true);
            var card=SqlCatalogRenameCommand.ReadNative(conn,tx,source.Item.Id,false,ct,ranges);
            if(card?.Item!=source.Item) throw Changed();
            var leaves=SqlCatalogLeafMergeCommand.ReadDeleteLeaves(conn,tx,source.Item.Id,source.Item.Uses,ranges[1],false,ct);
            if(SqlCatalogLeafMergeCommand.Owners(leaves).Any(owner=>owner.ProtocolEpoch!=cursor.ProtocolEpoch)) throw Changed();
            return new(leaves,cursor,card!.History.Select(SqlCatalogUnusedMergeCommand.HistoryId).ToArray(),
                SqlCatalogUnusedMergeCommand.ExactHistoryDigest(card.History));
        },default);

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(!ReferenceEquals(intent,Intent))throw new InvalidOperationException("Требуется исходная команда удаления номенклатуры.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new(SqlCatalogLeafMergeCommand.OwnerScopes(Confirmed.Leaves)
            .Concat(Confirmed.Leaves.SelectMany(leaf=>SqlCatalogLeafMergeCommand.PositionScopes(leaf,true)))
            .Concat(new[]{SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership}.Select(role=>
                new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,Original.Item.Id,role),SqlWriteLockMode.Exclusive))));
    }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Удаление требует терминальной квитанции.");

    internal bool MatchesBefore(SqlCatalogRenameCommand.Row? card,IReadOnlyList<SqlCatalogLeafMergeCommand.NativeLeaf> leaves,
        IReadOnlyList<object?[]> history)=>card==Original.Item && leaves.SequenceEqual(Confirmed.Leaves) &&
        history.Select(SqlCatalogUnusedMergeCommand.HistoryId).SequenceEqual(Confirmed.HistoryIds) &&
        SqlCatalogUnusedMergeCommand.ExactHistoryDigest(history)==Confirmed.HistoryDigest;

    internal bool MatchesDetached(IReadOnlyList<SqlCatalogLeafMergeCommand.NativeLeaf> leaves)=>
        leaves.SequenceEqual(Confirmed.Leaves.Select(leaf=>leaf.Redirected(null)));

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var a=Original.Item;
        var ranges=SqlCatalogUnusedMergeCommand.Ranges(conn,tx,default,history:true);
        var card=SqlCatalogRenameCommand.ReadNative(conn,tx,a.Id,true,default,ranges);
        var leaves=SqlCatalogLeafMergeCommand.ReadDeleteLeaves(conn,tx,a.Id,a.Uses,ranges[1],true,default);
        if(card is null || !MatchesBefore(card.Item,leaves,card.History)) throw Changed();
        if(leaves.Count>0)
            SqlServerCatalog.RedirectCatalogPositions(conn,tx,a.Id,null,a.Uses,leaves.Select(leaf=>leaf.Id).ToArray(),ranges[1]);
        // Some actual schema32 installations lack the legacy history FK. Remove
        // precisely the reviewed IDs before the same root DELETE; never leave
        // orphan price history or delete another card's rows by ID alone.
        foreach(var ids in SqlServerCatalog.CatalogHistoryRedirectBatches(Confirmed.HistoryIds))
        {
            using var delete=new SqlCommand("DELETE dbo.price_history WHERE item_id=@id AND id IN (SELECT id FROM (VALUES "+
                SqlCatalogFillWorkRanges.Values(ids.Length)+") wanted(id))",conn,tx);
            delete.Parameters.Add("@id",SqlDbType.BigInt).Value=a.Id;
            SqlCatalogFillWorkRanges.BindKeys(delete,ids);
            if(SqlDmlCount.Execute(delete)!=ids.Length)throw Changed();
        }
        SqlServerCatalog.RemoveCatalogRoot(conn,tx,a.Id,a.Name);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(!ReadAndMatchAfter(conn,tx,ranges,true,default))throw Changed();
        return receipt;
    }

    private bool ReadAndMatchAfter(SqlConnection conn,SqlTransaction tx,IReadOnlyDictionary<int,string> ranges,
        bool pin,CancellationToken token)
    {
        var a=Original.Item;
        SqlCatalogLeafMergeCommand.RequireSourceRemoved(conn,tx,a.Id,ranges,pin);
        // Verify even a trigger that relocates a reviewed history record to
        // another catalog; missing source-range rows alone are insufficient.
        foreach(var ids in SqlServerCatalog.CatalogHistoryRedirectBatches(Confirmed.HistoryIds))
        {
            using var check=new SqlCommand("SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.price_history "+
                (pin?"WITH(UPDLOCK,HOLDLOCK,FORCESEEK)":"WITH(FORCESEEK)")+
                " WHERE id IN (SELECT id FROM (VALUES "+SqlCatalogFillWorkRanges.Values(ids.Length)+
                ") wanted(id))) THEN 1 ELSE 0 END;",conn,tx);
            SqlCatalogFillWorkRanges.BindKeys(check,ids);
            using var cancel=SqlReadCancellation.Register(check,token);
            if(!Equals(check.ExecuteScalar(),0))return false;
        }
        return MatchesDetached(SqlCatalogLeafMergeCommand.ReadDeleteLeaves(conn,tx,a.Id,a.Uses,ranges[1],pin,token,
            Confirmed.Leaves.Select(leaf=>leaf.Id).ToArray()));
    }

    internal Task<(bool Matches,SqlWriteFeedCursor Cursor)> ReadbackAsync(string cs,SqlWriteFeedCursor floor)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            try { return (ReadAndMatchAfter(conn,tx,SqlCatalogUnusedMergeCommand.Ranges(conn,tx,ct,history:true),false,ct),cursor); }
            catch(SqlWriteDependencyException) { return (false,cursor); }
        },default);
}
