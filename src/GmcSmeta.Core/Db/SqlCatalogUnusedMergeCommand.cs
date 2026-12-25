using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The real legacy duplicate-key merge, bounded to cards without positions.
// History-only mode redirects the exact native price rows, never their values
// or contract links. No reconstruction/Undo of a deleted physical card.
internal sealed class SqlCatalogUnusedMergeCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_catalog_merge_unused";
    internal const string HistoryKind="fixture32_catalog_merge_history";
    internal sealed record HistoryReview(int SourceCount,int TargetCount,string SourceDigest,string TargetDigest,
        string MergedDigest,string MergedLinks)
    {
        internal bool HasExactBounds=>SourceCount>=0 && TargetCount>=0 &&
            (long)SourceCount+TargetCount is >=1 and <=SqlCatalogRenameCommand.MaxHistoryRows &&
            new[]{SourceDigest,TargetDigest,MergedDigest,MergedLinks}.All(d=>d.Length==64);
        internal string DigestSource(SqlCatalogRenameCommand.Row item)=>
            SqlActSignatureCommand.Digest(new { Item=item,SourceDigest,SourceCount });
        internal string DigestTarget(SqlCatalogRenameCommand.Row item)=>
            SqlActSignatureCommand.Digest(new { Item=item,TargetDigest,TargetCount });
        internal bool MatchesMerged(IReadOnlyList<object?[]> rows)=>
            rows.Count==SourceCount+TargetCount && ExactHistoryDigest(rows)==MergedDigest;
    }
    internal sealed record Review(SqlCatalogRenameCommand.Row Target,SqlWriteFeedCursor Cursor,HistoryReview? History=null);
    internal sealed record NativeHistory(IReadOnlyList<object?[]> Source,IReadOnlyList<object?[]> Target);
    internal sealed record Pair(SqlCatalogRenameCommand.Row? Source,SqlCatalogRenameCommand.Row? Target,bool EmptyLinks,
        NativeHistory? History=null);
    internal SqlCatalogRenameCommand.Basis Original { get; }
    internal Review Confirmed { get; }
    internal string FixtureNonce=>Original.Nonce;
    internal SqlWriteIntent Intent { get; }
    public string Kind=>Confirmed.History is null?FixtureKind:HistoryKind;

    internal SqlCatalogUnusedMergeCommand(SqlCatalogRenameCommand.Basis source,Review confirmed,string destinationKey,
        Guid operation,Guid session)
    {
        var a=source.Item;
        var b=confirmed.Target;
        var history=confirmed.History;
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(source.Nonce) ||
            !confirmed.Cursor.IsCompletedContinuationOf(source.Cursor) ||
            !SqlCatalogRenameCommand.Reversible(a) || !SqlCatalogRenameCommand.Reversible(b) ||
            a.Uses!=0 || b.Uses!=0 || a.Id==b.Id || b.Key!=destinationKey || a.Key==b.Key ||
            (history is null
                ? !source.MergeReady || !a.UnusedWithoutHistory || !b.UnusedWithoutHistory
                : !source.HistoryMergeReady || !history.HasExactBounds))
            throw Changed();
        Original=source;
        Confirmed=confirmed;
        string SourceDigest()=>history?.DigestSource(a)??SqlActSignatureCommand.Digest(a);
        string TargetDigest()=>history?.DigestTarget(b)??SqlActSignatureCommand.Digest(b);
        var changes=new List<SqlWriteChange> {
            new(new(SqlWriteEntity.CatalogItem,a.Id,"merge_unused"),SqlWriteValue.From(SourceDigest()),SqlWriteValue.From(null))
        };
        // One exact target digest change only if actual source history moves.
        if(history is { SourceCount:>0 })
            changes.Add(new(new(SqlWriteEntity.CatalogItem,b.Id,"merged_history"),SqlWriteValue.From(history.TargetDigest),
                SqlWriteValue.From(history.MergedDigest)));
        Intent=new(operation,session,Kind,changes,
            [new(new(SqlWriteEntity.CatalogItem,b.Id,"merge_destination"),SqlWriteValue.From(TargetDigest()))],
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
    // item_id is the only changed history field. Refuse extra unreviewed
    // columns, hidden inbound relationships or unexpected native date scale.
    internal const string HistoryShapeSql="""
        SELECT CASE WHEN (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.price_history',N'U'))=7
            AND EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.price_history',N'U')
                AND name=N'created_at' AND scale=7)
            AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.price_history',N'U'))
        THEN 1 ELSE 0 END;
        """;
    internal static bool ReviewedHistoryShape(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=new SqlCommand(HistoryShapeSql,conn,tx);
        return Equals(cmd.ExecuteScalar(),1);
    }
    internal static bool ReviewedHistoryMode(SqlConnection conn,SqlTransaction tx)=>
        ReviewedShape(conn,tx)&&ReviewedHistoryShape(conn,tx);

    internal static long? TargetId(SqlConnection conn,SqlTransaction tx,string key,string hint)
    {
        using var cmd=new SqlCommand("SELECT id FROM dbo.catalog_items "+hint+" WHERE [key]=@key;",conn,tx);
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,600).Value=key;
        using var r=cmd.ExecuteReader();
        if(!r.Read()) return null;
        var id=SqlInteger.ReadInt64(r,0);
        if(id<=0 || r.Read() || r.NextResult()) throw Changed();
        return id;
    }
    internal static Dictionary<int,string> Ranges(SqlConnection conn,SqlTransaction tx,CancellationToken token,bool history=false)
    {
        if(!ReviewedMasterShape(conn,tx) || history&&!ReviewedHistoryShape(conn,tx)) throw Changed();
        var indexes=SqlCatalogFillWorkRanges.IndexNames(conn,tx,SqlCatalogRenameCommand.RangeIndexesSql,token);
        if(indexes.Count!=2 || !indexes.ContainsKey(1) || !indexes.ContainsKey(2)) throw Changed();
        return indexes;
    }
    internal static string PairSql(string positionsIndex,string historyIndex,bool pin,bool history=false)
    {
        var root=pin?"WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)":"WITH(FORCESEEK)";
        var p=SqlCatalogFillWorkRanges.Seek(positionsIndex,"catalog_item_id",pin);
        var h=SqlCatalogFillWorkRanges.Seek(historyIndex,"item_id",pin);
        var sql=$"""
            SELECT id,[key],CASE WHEN DATALENGTH(name)<=4000 THEN name END,unit
                FROM dbo.catalog_items {root} WHERE id IN(@source,@target) ORDER BY id;
            SELECT CASE WHEN
                EXISTS(SELECT 1 FROM dbo.positions {p} WHERE catalog_item_id=@source) OR
                EXISTS(SELECT 1 FROM dbo.positions {p} WHERE catalog_item_id=@target)
            """;
        if(!history) return sql+$"""
             OR EXISTS(SELECT 1 FROM dbo.price_history {h} WHERE item_id=@source) OR
                EXISTS(SELECT 1 FROM dbo.price_history {h} WHERE item_id=@target)
                THEN 0 ELSE 1 END;
            """;
        return sql+$"""
             THEN 0 ELSE 1 END;
            SELECT TOP({SqlCatalogRenameCommand.MaxHistoryRows+1}) {SqlCatalogRenameCommand.HistoryColumns} FROM dbo.price_history {h} WHERE item_id=@source ORDER BY id;
            SELECT TOP({SqlCatalogRenameCommand.MaxHistoryRows+1}) {SqlCatalogRenameCommand.HistoryColumns} FROM dbo.price_history {h} WHERE item_id=@target ORDER BY id;
            """;
    }
    private static Pair ReadPair(SqlConnection conn,SqlTransaction tx,long source,long target,
        IReadOnlyDictionary<int,string> indexes,bool pin,CancellationToken token,bool history=false)
    {
        using var cmd=new SqlCommand(PairSql(indexes[1],indexes[2],pin,history),conn,tx);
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
        if(r.Read()) throw Changed();
        if(!history)
        {
            if(r.NextResult()) throw Changed();
            return new(a,b,empty);
        }
        if(!empty || !r.NextResult()) throw Changed(); // actual positions must be absent
        var ah=SqlCatalogRenameCommand.Rows(r,token,SqlCatalogRenameCommand.MaxHistoryRows);
        if(ah is null || !r.NextResult()) throw Changed();
        // The second range can consume only the remainder of the one total
        // history budget, not another full independent allocation.
        var bh=SqlCatalogRenameCommand.Rows(r,token,SqlCatalogRenameCommand.MaxHistoryRows-ah.Count);
        if(bh is null || r.NextResult()) throw Changed();
        if(a is not null) a=a with { Links=SqlCatalogRenameCommand.DigestLinks([],ah) };
        if(b is not null) b=b with { Links=SqlCatalogRenameCommand.DigestLinks([],bh) };
        return new(a,b,ah.Count==0&&bh.Count==0,new(ah,bh));
    }

    // Existing rename digest binds the shown card. For actual history DML add
    // exact native typed values (FLOAT binary bits, nullable cells, raw UTF-16
    // date, native datetime2, physical row/contract IDs) and their union.
    internal static string ExactHistoryDigest(IReadOnlyList<object?[]> rows)=>
        SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(rows.Count);
            foreach(var row in rows)
            {
                if(row.Length!=6) throw Changed();
                foreach(var value in row)
                {
                    if(value is byte[] bytes)
                    {
                        if(bytes.Length!=8) throw Changed();
                        writer.Write(true);
                        writer.Write(bytes);
                    }
                    else
                    {
                        writer.Write(false);
                        SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(value));
                    }
                }
            }
        });
    internal static long HistoryId(object?[] row)=>SqlInteger.RequireInt64(row[0]);
    internal static HistoryReview ReviewHistory(NativeHistory history,IReadOnlyList<object?[]>? mergedPositions=null)
    {
        if((long)history.Source.Count+history.Target.Count is <1 or >SqlCatalogRenameCommand.MaxHistoryRows) throw Changed();
        var rows=history.Source.Concat(history.Target).ToArray();
        if(rows.Any(row=>row.Length!=6)) throw Changed();
        var combined=rows.OrderBy(HistoryId).ToArray();
        if(combined.Any(row=>HistoryId(row)<=0) || combined.Select(HistoryId).Distinct().Count()!=combined.Length)
            throw Changed();
        return new(history.Source.Count,history.Target.Count,ExactHistoryDigest(history.Source),ExactHistoryDigest(history.Target),
            ExactHistoryDigest(combined),SqlCatalogRenameCommand.DigestLinks(mergedPositions??[],combined));
    }

    internal static Task<Review?> PreviewAsync(string connection,SqlCatalogRenameCommand.Basis source,string destinationKey)=>
        SqlFeedSnapshot.RunOwnedSchema32Async<Review?>(connection,source.Nonce,(conn,tx,ct)=>
        {
            if(source.Item.Uses!=0 || !(source.MergeReady||source.HistoryMergeReady)) throw Changed();
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,source.Cursor);
            if(!cursor.IsCompletedContinuationOf(source.Cursor)) throw Changed();
            var target=TargetId(conn,tx,destinationKey,SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx,pin:false));
            if(target is null || target==source.Item.Id) return null;
            var history=source.HistoryMergeReady;
            var pair=ReadPair(conn,tx,source.Item.Id,target.Value,Ranges(conn,tx,ct,history),false,ct,history);
            return ReviewPair(source,pair,cursor,destinationKey);
        },default);

    // Both an unused-only capability and the shared native leaf preview
    // choose exactly this pre-existing empty/history command and review.
    internal static Review ReviewPair(SqlCatalogRenameCommand.Basis source,Pair pair,SqlWriteFeedCursor cursor,string destinationKey)
    {
        if(source.Item.Uses!=0 || !cursor.IsCompletedContinuationOf(source.Cursor) ||
            pair.Source!=source.Item || pair.Target is not { Uses:0 } found ||
            !SqlCatalogRenameCommand.Reversible(found) || found.Key!=destinationKey) throw Changed();
        if(pair.EmptyLinks && source.MergeReady) return new(found,cursor);
        if(!source.HistoryMergeReady || pair.History is not { } rows || pair.EmptyLinks) throw Changed();
        return new(found,cursor,ReviewHistory(rows));
    }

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
    internal bool MatchesBefore(Pair pair)=>pair.Source==Original.Item && pair.Target==Confirmed.Target &&
        (Confirmed.History is { } history?pair.History is { } rows && ReviewHistory(rows)==history:pair.EmptyLinks);
    internal bool MatchesAfter(Pair pair)=>pair.Source is null &&
        (Confirmed.History is { } history
            ? pair.History is { } rows && rows.Source.Count==0 &&
                pair.Target==(Confirmed.Target with { Links=history.MergedLinks }) &&
                history.MatchesMerged(rows.Target)
            : pair.EmptyLinks && pair.Target==Confirmed.Target);
    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var a=Original.Item;
        var b=Confirmed.Target;
        var history=Confirmed.History is not null;
        var ranges=Ranges(conn,tx,default,history);
        var keySeek=SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx);
        if(TargetId(conn,tx,b.Key,keySeek)!=b.Id) throw Changed();
        var pair=ReadPair(conn,tx,a.Id,b.Id,ranges,true,default,history);
        if(!MatchesBefore(pair)) throw Changed();
        // Both position ranges are locked empty. Move only native reviewed
        // source history IDs (if any), preserving contract/value/date bits.
        if(history)
            SqlServerCatalog.RedirectCatalogHistory(conn,tx,a.Id,b.Id,pair.History!.Source.Select(HistoryId).ToArray(),ranges[2]);
        SqlServerCatalog.MergeRoot(conn,tx,a.Id,a.Name,b.Name);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(!MatchesAfter(ReadPair(conn,tx,a.Id,b.Id,ranges,true,default,history))) throw Changed();
        return receipt;
    }
    internal Task<(bool Matches,SqlWriteFeedCursor Cursor)> ReadbackAsync(string cs,SqlWriteFeedCursor floor)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            var history=Confirmed.History is not null;
            return (MatchesAfter(ReadPair(conn,tx,Original.Item.Id,Confirmed.Target.Id,Ranges(conn,tx,ct,history),false,ct,history)),cursor);
        },default);
}
