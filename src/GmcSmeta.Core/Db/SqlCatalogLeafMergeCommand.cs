using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// One explicitly reviewed ordinary independent KP leaf. The old merge only
// redirects catalog_item_id; it never renames or reprices an estimate row.
internal sealed class SqlCatalogLeafMergeCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_catalog_merge_leaf";
    internal sealed record NativeLeaf(SqlSectionIdentity Owner,SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Work,
        string ObjectName,string DocumentName,string SystemName)
    {
        internal long Id=>Row.Id;
        internal bool Eligible(long catalog)=>Owner is { Kind:"kp",Schema32Fixture:true,Locked:false,CompanyId:null,
            AgreementId:null,BaseContractId:null,StageOf:null,AnnexNumber:"",Form:"" or "kp" } &&
            Row is { Id:>0,System:>0,Parent:null,StageSource:null,SourceOwner:null,Outside:false } &&
            Row.Catalog.MatchesNative(catalog) && Row.Name.Value is string { Length:>0 } && Row.Unit.Value is string &&
            Row.Manual.Value is null && Row.Extra.Value is (null or "" or "{}") && Row.Formulas.Value is (null or "" or "{}") &&
            Row.Quantity.Value is (null or double) && Row.Price.Value is (null or double) &&
            Row.Purchase.Value is (null or double) && Work.Value is (null or double) && Row.Order.Value is (int or long);
        internal NativeLeaf Redirected(long catalog)=>this with { Row=Row with { Catalog=SqlWriteValue.From(catalog) } };
        internal IEnumerable<SqlWriteExpectation> Witnesses()
        {
            foreach(var field in new (string Name,SqlWriteValue Value)[]{
                ("system_id",SqlWriteValue.From(Row.System)),("parent_id",SqlWriteValue.From(Row.Parent)),
                ("stage_src",SqlWriteValue.From(Row.StageSource)),("out_of_kp",SqlWriteValue.From(Row.Outside)),
                ("name",Row.Name),("unit",Row.Unit),("qty",Row.Quantity),("area_manual",Row.Manual),
                ("extra_json",Row.Extra),("formulas",Row.Formulas),("price",Row.Price),
                ("purchase_price",Row.Purchase),("work_price",Work),("order",Row.Order)})
                yield return new(new(SqlWriteEntity.Position,Id,field.Name),field.Value);
            yield return new(new(SqlWriteEntity.Object,Owner.ObjectId,"name"),SqlWriteValue.From(ObjectName));
            yield return new(new(SqlWriteEntity.Contract,Owner.ContractId,"name"),SqlWriteValue.From(DocumentName));
            yield return new(new(SqlWriteEntity.System,Row.System,"name"),SqlWriteValue.From(SystemName));
        }
    }
    internal sealed record Review(SqlCatalogRenameCommand.Row Target,NativeLeaf Leaf,SqlWriteFeedCursor Cursor);
    internal SqlCatalogRenameCommand.Basis Original { get; }
    internal Review Confirmed { get; }
    internal string FixtureNonce=>Original.Nonce;
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;

    internal SqlCatalogLeafMergeCommand(SqlCatalogRenameCommand.Basis source,Review approved,string key,Guid operation,Guid session)
    {
        if(!source.LeafMergeReady || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(source.Nonce) ||
            !approved.Cursor.IsCompletedContinuationOf(source.Cursor) ||
            !SqlCatalogRenameCommand.Reversible(source.Item) || !SqlCatalogRenameCommand.Reversible(approved.Target) ||
            source.Item.Uses!=1 || !approved.Target.UnusedWithoutHistory || source.Item.Id==approved.Target.Id ||
            approved.Target.Key!=key || source.Item.Key==key || approved.Leaf.Owner.ProtocolEpoch!=source.Cursor.ProtocolEpoch ||
            !approved.Leaf.Eligible(source.Item.Id)) throw Changed();
        Original=source; Confirmed=approved;
        var a=source.Item;
        var b=approved.Target;
        Intent=new(operation,session,Kind,[
            new(new(SqlWriteEntity.CatalogItem,a.Id,"merge_leaf"),SqlWriteValue.From(SqlActSignatureCommand.Digest(a)),SqlWriteValue.From(null)),
            new(new(SqlWriteEntity.Position,approved.Leaf.Id,"catalog_item_id"),SqlWriteValue.From(a.Id),SqlWriteValue.From(b.Id))
        ],[
            new(new(SqlWriteEntity.CatalogItem,b.Id,"merge_destination"),SqlWriteValue.From(SqlActSignatureCommand.Digest(b))),
            .. approved.Leaf.Owner.Dependencies(),
            .. approved.Leaf.Witnesses()
        ],protocolEpoch:source.Cursor.ProtocolEpoch);
    }
    private static SqlWriteDependencyException Changed()=>new("Позиция, владелец, история или реквизиты каталога изменились. Объединение отменено.");
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)=>
        SqlCatalogUnusedMergeCommand.ReviewedShape(conn,tx) && ReviewedActRange(conn,tx);

    internal static string LeafSql(string index,bool pin)
    {
        var seek=SqlCatalogFillWorkRanges.Seek(index,"catalog_item_id",pin);
        var hold=pin?" WITH(HOLDLOCK)":"";
        return $"""
            SELECT TOP(2) p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,
                p.name,p.unit,p.catalog_item_id,p.qty,p.area_manual,p.extra_json,p.formulas,CAST(NULL AS bigint),
                p.price,p.purchase_price,p.[order],p.work_price,
                sy.contract_id,c.object_id,o.name,c.name,sy.name
            FROM dbo.positions p {seek}
            JOIN dbo.systems sy{hold} ON sy.id=p.system_id
            JOIN dbo.contracts c{hold} ON c.id=sy.contract_id
            JOIN dbo.objects o{hold} ON o.id=c.object_id
            WHERE p.catalog_item_id=@catalog ORDER BY p.id;
            """;
    }
    private static NativeLeaf ReadLeaf(SqlConnection conn,SqlTransaction tx,long catalog,string index,bool pin,CancellationToken token)
    {
        SqlEstimateIdentityOriginal.Row row;
        SqlWriteValue work;
        long ownerId,objectId;
        string objectName,documentName,systemName;
        using(var cmd=new SqlCommand(LeafSql(index,pin),conn,tx))
        {
            cmd.Parameters.Add("@catalog",SqlDbType.BigInt).Value=catalog;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var r=SqlReadCancellation.ExecuteReader(cmd,token);
            if(!r.Read()) throw Changed();
            var budget=new SqlFeedProjectionBudget();
            SqlWriteValue Value(int i)=>SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i));
            string Label(int i) { budget.Charge(r,i); return r.IsDBNull(i)?"":r.GetString(i); }
            row=SqlEstimateIdentityOriginal.ReadRow(r,budget) with { Price=Value(13),Purchase=Value(14),Order=Value(15) };
            work=Value(16);
            ownerId=SqlInteger.ReadInt64(r,17); objectId=SqlInteger.ReadInt64(r,18);
            objectName=Label(19); documentName=Label(20); systemName=Label(21);
            if(r.Read() || r.NextResult()) throw Changed();
        }
        SqlSectionIdentity owner;
        // The shared unsigned structural owner route rejects even an empty
        // act on a KP; the broader estimate-cell reader is not sufficient.
        using(var identity=new SqlCommand(SqlSectionOrderOriginal.OwnedIdentitySql,conn,tx))
        {
            identity.Parameters.Add("@id",SqlDbType.BigInt).Value=ownerId;
            using var cancel=SqlReadCancellation.Register(identity,token);
            using var r=SqlReadCancellation.ExecuteReader(identity,token);
            owner=SqlSectionIdentity.ReadOwned(r,ownerId,token);
            if(r.NextResult()) throw Changed();
        }
        var leaf=new NativeLeaf(owner,row,work,objectName,documentName,systemName);
        if(owner.ObjectId!=objectId || !leaf.Eligible(catalog)) throw Changed();
        // SAME established native owner/leaf absence predicate as ordinary
        // standalone workbook writes (not a separate weaker catalog rule).
        SqlFinancialGraphCommand.RequireIndependentCatalogLeaf(conn,tx,owner,row.Id,token);
        RequireNoActs(conn,tx,owner.ContractId,pin,token);
        return leaf;
    }
    private static readonly string ActRangeSql=SqlCatalogFillWorkRanges.BuildLeadingRangeProof([("acts","contract_id")]);
    internal static bool ReviewedActRange(SqlConnection conn,SqlTransaction tx)=>
        SqlCatalogFillWorkRanges.IndexNames(conn,tx,ActRangeSql,default).ContainsKey(1);
    private static void RequireNoActs(SqlConnection conn,SqlTransaction tx,long owner,bool pin,CancellationToken token)
    {
        var indexes=SqlCatalogFillWorkRanges.IndexNames(conn,tx,ActRangeSql,token);
        if(!indexes.TryGetValue(1,out var index)) throw Changed();
        var seek=SqlCatalogFillWorkRanges.Seek(index,"contract_id",pin);
        using var check=new SqlCommand("SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.acts "+seek+
            " WHERE contract_id=@owner) THEN 1 ELSE 0 END;",conn,tx);
        check.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner;
        if(!Equals(check.ExecuteScalar(),0)) throw Changed();
    }

    private static void RequireNoHistory(SqlConnection conn,SqlTransaction tx,long source,long destination,
        string index,bool pin,bool sourceRemoved=false)
    {
        var history=SqlCatalogFillWorkRanges.Seek(index,"item_id",pin);
        // Both actual history ranges (including otherwise invisible legacy
        // cache) must remain empty, independently of position usage counts.
        using var check=new SqlCommand("SELECT CASE WHEN "+
            "EXISTS(SELECT 1 FROM dbo.price_history "+history+" WHERE item_id=@source) OR "+
            "EXISTS(SELECT 1 FROM dbo.price_history "+history+" WHERE item_id=@target)"+
            (sourceRemoved?" OR EXISTS(SELECT 1 FROM dbo.catalog_items WITH(FORCESEEK) WHERE id=@source)":"")+
            " THEN 1 ELSE 0 END;",conn,tx);
        check.Parameters.Add("@source",SqlDbType.BigInt).Value=source;
        check.Parameters.Add("@target",SqlDbType.BigInt).Value=destination;
        if(!Equals(check.ExecuteScalar(),0)) throw Changed();
    }
    private static void RequireSourcePositionsAbsent(SqlConnection conn,SqlTransaction tx,long source,string index,bool pin)
    {
        var seek=SqlCatalogFillWorkRanges.Seek(index,"catalog_item_id",pin);
        using var cmd=new SqlCommand("SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.positions "+seek+
            " WHERE catalog_item_id=@source) THEN 1 ELSE 0 END;",conn,tx);
        cmd.Parameters.Add("@source",SqlDbType.BigInt).Value=source;
        if(!Equals(cmd.ExecuteScalar(),0)) throw Changed();
    }
    internal static Task<Review?> PreviewAsync(string connection,SqlCatalogRenameCommand.Basis source,string key)=>
        SqlFeedSnapshot.RunOwnedSchema32Async<Review?>(connection,source.Nonce,(conn,tx,ct)=>
        {
            if(!source.LeafMergeReady || source.Item.Uses!=1) throw Changed();
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,source.Cursor);
            if(!cursor.IsCompletedContinuationOf(source.Cursor)) throw Changed();
            var target=SqlCatalogUnusedMergeCommand.TargetId(conn,tx,key,SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx,pin:false));
            if(target is null || target==source.Item.Id) return null;
            var ranges=SqlCatalogUnusedMergeCommand.Ranges(conn,tx,ct);
            if(SqlCatalogRenameCommand.Read(conn,tx,source.Item.Id,false,ct,ranges)!=source.Item ||
                SqlCatalogRenameCommand.Read(conn,tx,target.Value,false,ct,ranges) is not { UnusedWithoutHistory:true } b ||
                !SqlCatalogRenameCommand.Reversible(b) || b.Key!=key) throw Changed();
            RequireNoHistory(conn,tx,source.Item.Id,b.Id,ranges[2],false);
            var leaf=ReadLeaf(conn,tx,source.Item.Id,ranges[1],false,ct);
            if(leaf.Owner.ProtocolEpoch!=cursor.ProtocolEpoch) throw Changed();
            return new(b,leaf,cursor);
        },default);

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(!ReferenceEquals(intent,Intent)) throw new InvalidOperationException("Требуется исходное объединение позиции.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var leaf=Confirmed.Leaf;
        var change=new SqlWriteTarget(SqlWriteEntity.Position,leaf.Id,"catalog_item_id");
        return new(leaf.Owner.IdentityScopes(exclusiveContract:false)
            .Concat(leaf.Witnesses().Where(e=>e.Target.Entity==SqlWriteEntity.Position)
                .Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Append(SqlPlainPositionRead.FieldScope(change,SqlWriteLockMode.Exclusive))
            .Concat(new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership}
                .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Position,leaf.Id,role),
                    role is SqlWriteScopeRole.Identity or SqlWriteScopeRole.Membership?SqlWriteLockMode.Exclusive:SqlWriteLockMode.Shared)))
            .Concat(new[]{Original.Item.Id,Confirmed.Target.Id}.SelectMany(id=>new[]{
                new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)})));
    }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Объединение требует терминальной квитанции.");
    internal SqlCatalogRenameCommand.Row ExpectedTarget=>Confirmed.Target with { Uses=1,Links=Original.Item.Links };
    internal bool MatchesBefore(SqlCatalogRenameCommand.Row? source,SqlCatalogRenameCommand.Row? target,NativeLeaf leaf)=>
        source==Original.Item && target==Confirmed.Target && leaf==Confirmed.Leaf;
    internal bool MatchesAfter(SqlCatalogRenameCommand.Row? target,NativeLeaf leaf)=>
        target==ExpectedTarget && leaf==Confirmed.Leaf.Redirected(Confirmed.Target.Id);
    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var a=Original.Item; var b=Confirmed.Target;
        var ranges=SqlCatalogUnusedMergeCommand.Ranges(conn,tx,default);
        var keySeek=SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx);
        if(SqlCatalogUnusedMergeCommand.TargetId(conn,tx,b.Key,keySeek)!=b.Id) throw Changed();
        var source=SqlCatalogRenameCommand.Read(conn,tx,a.Id,true,default,ranges);
        var target=SqlCatalogRenameCommand.Read(conn,tx,b.Id,true,default,ranges);
        RequireNoHistory(conn,tx,a.Id,b.Id,ranges[2],true);
        var leaf=ReadLeaf(conn,tx,a.Id,ranges[1],true,default);
        if(!MatchesBefore(source,target,leaf)) throw Changed();
        SqlServerCatalog.RedirectCatalogPositions(conn,tx,a.Id,b.Id,1,leaf.Id,ranges[1]);
        SqlServerCatalog.MergeRoot(conn,tx,a.Id,a.Name,b.Name);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        RequireNoHistory(conn,tx,a.Id,b.Id,ranges[2],true,sourceRemoved:true);
        RequireSourcePositionsAbsent(conn,tx,a.Id,ranges[1],true);
        if(!MatchesAfter(SqlCatalogRenameCommand.Read(conn,tx,b.Id,true,default,ranges),
            ReadLeaf(conn,tx,b.Id,ranges[1],true,default))) throw Changed();
        return receipt;
    }
    internal Task<(bool Matches,SqlWriteFeedCursor Cursor)> ReadbackAsync(string cs,SqlWriteFeedCursor floor)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            try
            {
                var a=Original.Item; var b=Confirmed.Target;
                var ranges=SqlCatalogUnusedMergeCommand.Ranges(conn,tx,ct);
                RequireNoHistory(conn,tx,a.Id,b.Id,ranges[2],false,sourceRemoved:true);
                RequireSourcePositionsAbsent(conn,tx,a.Id,ranges[1],false);
                return (MatchesAfter(SqlCatalogRenameCommand.Read(conn,tx,b.Id,false,ct,ranges),
                    ReadLeaf(conn,tx,b.Id,ranges[1],false,ct)),cursor);
            }
            catch(SqlWriteDependencyException) { return (false,cursor); }
        },default);
}

// Same reviewed ordinary-root graph/owner eligibility used by the standalone
// workbook writer. No new absence SQL or weakening of its locked checks.
internal sealed partial class SqlFinancialGraphCommand
{
    internal static void RequireIndependentCatalogLeaf(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        long position,CancellationToken token)=>
        RequireIndependentExchangeRows(conn,tx,owner,[position],standalone:true,token:token,
            snapshot:tx.IsolationLevel==IsolationLevel.Snapshot);
}
