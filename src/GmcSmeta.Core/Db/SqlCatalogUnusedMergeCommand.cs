using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The real legacy duplicate-key merge, bounded to two cards whose native
// positions AND historical price rows are absent. No reconstruction/Undo.
internal sealed class SqlCatalogUnusedMergeCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_catalog_merge_unused";
    internal sealed record Review(SqlCatalogRenameCommand.Row Target,SqlWriteFeedCursor Cursor);
    internal sealed record Pair(SqlCatalogRenameCommand.Row? Source,SqlCatalogRenameCommand.Row? Target,bool EmptyLinks);
    internal SqlCatalogRenameCommand.Basis Original { get; }
    internal Review Confirmed { get; }
    internal string FixtureNonce=>Original.Nonce;
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;

    internal SqlCatalogUnusedMergeCommand(SqlCatalogRenameCommand.Basis source,Review confirmed,string destinationKey,
        Guid operation,Guid session)
    {
        var a=source.Item;
        var b=confirmed.Target;
        if(!source.MergeReady || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(source.Nonce) ||
            !confirmed.Cursor.IsCompletedContinuationOf(source.Cursor) ||
            !SqlCatalogRenameCommand.Reversible(a) || !SqlCatalogRenameCommand.Reversible(b) ||
            !a.UnusedWithoutHistory || !b.UnusedWithoutHistory || a.Id==b.Id ||
            b.Key!=destinationKey || a.Key==b.Key)
            throw Changed();
        Original=source;
        Confirmed=confirmed;
        Intent=new(operation,session,Kind,[new(new(SqlWriteEntity.CatalogItem,a.Id,"merge_unused"),
            SqlWriteValue.From(SqlActSignatureCommand.Digest(a)),SqlWriteValue.From(null))],
            [new(new(SqlWriteEntity.CatalogItem,b.Id,"merge_destination"),SqlWriteValue.From(SqlActSignatureCommand.Digest(b)))],
            protocolEpoch:source.Cursor.ProtocolEpoch);
    }
    private static SqlWriteDependencyException Changed()=>new("Состав, история цен или реквизиты элементов изменились. Объединение отменено.");

    // A destructive merge may not discard an unreviewed additional master
    // column or cascade through an unknown native inbound relationship.
    internal const string MasterShapeSql="""
        SELECT CASE WHEN (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.catalog_items',N'U'))=4
            AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys f
              WHERE f.referenced_object_id=OBJECT_ID(N'dbo.catalog_items',N'U')
                AND NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns k
                    JOIN sys.columns p ON p.object_id=k.parent_object_id AND p.column_id=k.parent_column_id
                    JOIN sys.columns c ON c.object_id=k.referenced_object_id AND c.column_id=k.referenced_column_id
                    WHERE k.constraint_object_id=f.object_id AND c.name=N'id'
                      AND ((f.parent_object_id=OBJECT_ID(N'dbo.positions',N'U') AND p.name=N'catalog_item_id')
                        OR (f.parent_object_id=OBJECT_ID(N'dbo.price_history',N'U') AND p.name=N'item_id'))
                      AND NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns other WHERE other.constraint_object_id=f.object_id
                         AND other.constraint_column_id<>k.constraint_column_id)))
        THEN 1 ELSE 0 END;
        """;
    internal static bool ReviewedMasterShape(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=new SqlCommand(MasterShapeSql,conn,tx);
        return Equals(cmd.ExecuteScalar(),1);
    }
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)=>
        SqlCatalogRenameCommand.ReviewedShape(conn,tx) && ReviewedMasterShape(conn,tx);

    private static long? TargetId(SqlConnection conn,SqlTransaction tx,string key,string hint)
    {
        using var cmd=new SqlCommand("SELECT id FROM dbo.catalog_items "+hint+" WHERE [key]=@key;",conn,tx);
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,600).Value=key;
        using var r=cmd.ExecuteReader();
        if(!r.Read()) return null;
        var id=SqlInteger.ReadInt64(r,0);
        if(id<=0 || r.Read() || r.NextResult()) throw Changed();
        return id;
    }
    private static Dictionary<int,string> Ranges(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        if(!ReviewedMasterShape(conn,tx)) throw Changed();
        var indexes=SqlCatalogFillWorkRanges.IndexNames(conn,tx,SqlCatalogRenameCommand.RangeIndexesSql,token);
        if(indexes.Count!=2 || !indexes.ContainsKey(1) || !indexes.ContainsKey(2)) throw Changed();
        return indexes;
    }
    internal static string PairSql(string positionsIndex,string historyIndex,bool pin)
    {
        var root=pin?"WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)":"WITH(FORCESEEK)";
        var p=SqlCatalogFillWorkRanges.Seek(positionsIndex,"catalog_item_id",pin);
        var h=SqlCatalogFillWorkRanges.Seek(historyIndex,"item_id",pin);
        return $"""
            SELECT id,[key],CASE WHEN DATALENGTH(name)<=4000 THEN name END,unit
                FROM dbo.catalog_items {root} WHERE id IN(@source,@target) ORDER BY id;
            SELECT CASE WHEN
                EXISTS(SELECT 1 FROM dbo.positions {p} WHERE catalog_item_id=@source) OR
                EXISTS(SELECT 1 FROM dbo.positions {p} WHERE catalog_item_id=@target) OR
                EXISTS(SELECT 1 FROM dbo.price_history {h} WHERE item_id=@source) OR
                EXISTS(SELECT 1 FROM dbo.price_history {h} WHERE item_id=@target)
                THEN 0 ELSE 1 END;
            """;
    }
    private static Pair ReadPair(SqlConnection conn,SqlTransaction tx,long source,long target,
        IReadOnlyDictionary<int,string> indexes,bool pin,CancellationToken token)
    {
        using var cmd=new SqlCommand(PairSql(indexes[1],indexes[2],pin),conn,tx);
        cmd.Parameters.Add("@source",SqlDbType.BigInt).Value=source;
        cmd.Parameters.Add("@target",SqlDbType.BigInt).Value=target;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        SqlCatalogRenameCommand.Row? a=null,b=null;
        while(r.Read())
        {
            if(r.IsDBNull(1)||r.IsDBNull(2)||r.IsDBNull(3)) throw Changed();
            var id=SqlInteger.ReadInt64(r,0);
            var row=new SqlCatalogRenameCommand.Row(id,r.GetString(1),r.GetString(2),r.GetString(3),0,
                SqlCatalogRenameCommand.EmptyLinksDigest);
            if(id==source && a is null) a=row;
            else if(id==target && b is null) b=row;
            else throw Changed();
        }
        if(!r.NextResult() || !r.Read() || r.IsDBNull(0)) throw Changed();
        var empty=SqlInteger.ReadInt64(r,0)==1;
        if(r.Read() || r.NextResult()) throw Changed();
        return new(a,b,empty);
    }

    internal static Task<Review?> PreviewAsync(string connection,SqlCatalogRenameCommand.Basis source,string destinationKey)=>
        SqlFeedSnapshot.RunOwnedSchema32Async<Review?>(connection,source.Nonce,(conn,tx,ct)=>
        {
            if(!source.MergeReady || !source.Item.UnusedWithoutHistory) throw Changed();
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,source.Cursor);
            if(!cursor.IsCompletedContinuationOf(source.Cursor)) throw Changed();
            var target=TargetId(conn,tx,destinationKey,SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx,pin:false));
            if(target is null || target==source.Item.Id) return null;
            var pair=ReadPair(conn,tx,source.Item.Id,target.Value,Ranges(conn,tx,ct),false,ct);
            if(!pair.EmptyLinks || pair.Source!=source.Item || pair.Target is not { } found ||
                !SqlCatalogRenameCommand.Reversible(found) || found.Key!=destinationKey) throw Changed();
            return new(found,cursor);
        },default);

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(!ReferenceEquals(intent,Intent)) throw new InvalidOperationException("Требуется исходное объединение.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new(new[]{Original.Item.Id,Confirmed.Target.Id}.SelectMany(id=>new[]{
            new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
            new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)}));
    }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Объединение требует терминальной квитанции.");
    internal bool MatchesBefore(Pair pair)=>pair.EmptyLinks && pair.Source==Original.Item && pair.Target==Confirmed.Target;
    internal bool MatchesAfter(Pair pair)=>pair.EmptyLinks && pair.Source is null && pair.Target==Confirmed.Target;
    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var a=Original.Item;
        var b=Confirmed.Target;
        var ranges=Ranges(conn,tx,default);
        var keySeek=SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx);
        if(TargetId(conn,tx,b.Key,keySeek)!=b.Id || !MatchesBefore(ReadPair(conn,tx,a.Id,b.Id,ranges,true,default)))
            throw Changed();
        // Both actual inbound ranges for both cards are locked empty. No
        // position or price-history redirect is necessary/allowed.
        SqlServerCatalog.MergeRoot(conn,tx,a.Id,a.Name,b.Name);
        var change=intent.Changes.Single();
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]);
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(!MatchesAfter(ReadPair(conn,tx,a.Id,b.Id,ranges,true,default))) throw Changed();
        return receipt;
    }
    internal Task<(bool Matches,SqlWriteFeedCursor Cursor)> ReadbackAsync(string cs,SqlWriteFeedCursor floor)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            return (MatchesAfter(ReadPair(conn,tx,Original.Item.Id,Confirmed.Target.Id,Ranges(conn,tx,ct),false,ct)),cursor);
        },default);
}
