using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// A bounded explicitly reviewed set of ordinary independent leaves in one KP. The old merge only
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
    // Keep every existing exact field/identity fence. Ordinary commands
    // have 998 domain scopes: 9 shared owner/catalog scopes plus 19 per leaf
    // (14 read fields, the changed link, and 4 position identity scopes).
    // This also fits the existing 128-row graph batch and 256-link proof.
    internal const int MaxLeaves=(SqlWriteScopeLocks.MaxDomainRequests-9)/19;
    internal static bool Supports(long count)=>count is >=1 and <=MaxLeaves;
    internal sealed record Review(SqlCatalogRenameCommand.Row Target,IReadOnlyList<NativeLeaf> Leaves,SqlWriteFeedCursor Cursor);
    internal static bool EligiblePacket(IReadOnlyList<NativeLeaf> leaves,long catalog,long count)
    {
        if(!Supports(count) || leaves.Count!=count) return false;
        var first=leaves[0];
        return leaves.All(leaf=>leaf.Eligible(catalog) && leaf.Owner==first.Owner &&
            leaf.ObjectName==first.ObjectName && leaf.DocumentName==first.DocumentName) &&
            leaves.Zip(leaves.Skip(1), (a,b)=>a.Id<b.Id).All(ordered=>ordered) &&
            leaves.GroupBy(leaf=>leaf.Row.System).All(group=>group.Select(leaf=>leaf.SystemName).Distinct().Count()==1);
    }
    internal SqlCatalogRenameCommand.Basis Original { get; }
    internal Review Confirmed { get; }
    internal string FixtureNonce=>Original.Nonce;
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;

    internal SqlCatalogLeafMergeCommand(SqlCatalogRenameCommand.Basis source,Review approved,string key,Guid operation,Guid session)
    {
        if(!Supports(source.Item.Uses) || approved.Leaves.Count!=source.Item.Uses) throw Changed();
        var leaves=Array.AsReadOnly(approved.Leaves.ToArray());
        if(!source.LeafMergeReady || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(source.Nonce) ||
            !approved.Cursor.IsCompletedContinuationOf(source.Cursor) ||
            !SqlCatalogRenameCommand.Reversible(source.Item) || !SqlCatalogRenameCommand.Reversible(approved.Target) ||
            !approved.Target.UnusedWithoutHistory || source.Item.Id==approved.Target.Id ||
            approved.Target.Key!=key || source.Item.Key==key || !EligiblePacket(leaves,source.Item.Id,source.Item.Uses) ||
            leaves[0].Owner.ProtocolEpoch!=source.Cursor.ProtocolEpoch) throw Changed();
        Original=source; Confirmed=approved with { Leaves=leaves };
        var a=source.Item;
        var b=approved.Target;
        Intent=new(operation,session,Kind,[
            new(new(SqlWriteEntity.CatalogItem,a.Id,"merge_leaf"),SqlWriteValue.From(SqlActSignatureCommand.Digest(a)),SqlWriteValue.From(null)),
            .. leaves.Select(leaf=>new SqlWriteChange(new(SqlWriteEntity.Position,leaf.Id,"catalog_item_id"),
                SqlWriteValue.From(a.Id),SqlWriteValue.From(b.Id)))
        ],[
            new(new(SqlWriteEntity.CatalogItem,b.Id,"merge_destination"),SqlWriteValue.From(SqlActSignatureCommand.Digest(b))),
            .. leaves[0].Owner.Dependencies(),
            .. leaves.SelectMany(leaf=>leaf.Witnesses())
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
            SELECT TOP({MaxLeaves+1}) p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,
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
    private static IReadOnlyList<NativeLeaf> ReadLeaves(SqlConnection conn,SqlTransaction tx,long catalog,long count,
        string index,bool pin,CancellationToken token)
    {
        if(!Supports(count)) throw Changed();
        var rows=new List<(SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Work,long Owner,long ObjectId,
            string ObjectName,string DocumentName,string SystemName)>();
        using(var cmd=new SqlCommand(LeafSql(index,pin),conn,tx))
        {
            cmd.Parameters.Add("@catalog",SqlDbType.BigInt).Value=catalog;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var r=SqlReadCancellation.ExecuteReader(cmd,token);
            var budget=new SqlFeedProjectionBudget();
            SqlWriteValue Value(int i)=>SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i));
            string Label(int i) { budget.Charge(r,i); return r.IsDBNull(i)?"":r.GetString(i); }
            while(r.Read())
            {
                if(rows.Count==count) throw Changed();
                token.ThrowIfCancellationRequested();
                var row=SqlEstimateIdentityOriginal.ReadRow(r,budget) with { Price=Value(13),Purchase=Value(14),Order=Value(15) };
                rows.Add((row,Value(16),SqlInteger.ReadInt64(r,17),SqlInteger.ReadInt64(r,18),Label(19),Label(20),Label(21)));
            }
            if(rows.Count!=count || r.NextResult()) throw Changed();
        }
        var ownerId=rows[0].Owner;
        if(rows.Any(row=>row.Owner!=ownerId)) throw Changed();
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
        var leaves=rows.Select(row=>new NativeLeaf(owner,row.Row,row.Work,row.ObjectName,row.DocumentName,row.SystemName)).ToArray();
        if(rows.Any(row=>row.ObjectId!=owner.ObjectId) || !EligiblePacket(leaves,catalog,count)) throw Changed();
        // Same established native owner/leaf absence predicate as ordinary
        // standalone workbook writes, once for the exact bounded packet.
        SqlFinancialGraphCommand.RequireIndependentCatalogLeaves(conn,tx,owner,leaves.Select(leaf=>leaf.Id).ToArray(),token);
        RequireNoActs(conn,tx,owner.ContractId,pin,token);
        return leaves;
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
            if(!source.LeafMergeReady || !Supports(source.Item.Uses)) throw Changed();
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,source.Cursor);
            if(!cursor.IsCompletedContinuationOf(source.Cursor)) throw Changed();
            var target=SqlCatalogUnusedMergeCommand.TargetId(conn,tx,key,SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx,pin:false));
            if(target is null || target==source.Item.Id) return null;
            var ranges=SqlCatalogUnusedMergeCommand.Ranges(conn,tx,ct);
            if(SqlCatalogRenameCommand.Read(conn,tx,source.Item.Id,false,ct,ranges)!=source.Item ||
                SqlCatalogRenameCommand.Read(conn,tx,target.Value,false,ct,ranges) is not { UnusedWithoutHistory:true } b ||
                !SqlCatalogRenameCommand.Reversible(b) || b.Key!=key) throw Changed();
            RequireNoHistory(conn,tx,source.Item.Id,b.Id,ranges[2],false);
            var leaves=ReadLeaves(conn,tx,source.Item.Id,source.Item.Uses,ranges[1],false,ct);
            if(leaves[0].Owner.ProtocolEpoch!=cursor.ProtocolEpoch) throw Changed();
            return new(b,leaves,cursor);
        },default);

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(!ReferenceEquals(intent,Intent)) throw new InvalidOperationException("Требуется исходное объединение позиции.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new(Confirmed.Leaves[0].Owner.IdentityScopes(exclusiveContract:false)
            .Concat(Confirmed.Leaves.SelectMany(PositionScopes))
            .Concat(new[]{Original.Item.Id,Confirmed.Target.Id}.SelectMany(id=>new[]{
                new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)})));
    }
    private static IEnumerable<SqlWriteScopeRequest> PositionScopes(NativeLeaf leaf) =>
        leaf.Witnesses().Where(e=>e.Target.Entity==SqlWriteEntity.Position)
            .Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared))
            .Append(SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Position,leaf.Id,"catalog_item_id"),SqlWriteLockMode.Exclusive))
            .Concat(new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership}
                .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Position,leaf.Id,role),
                    role is SqlWriteScopeRole.Identity or SqlWriteScopeRole.Membership?SqlWriteLockMode.Exclusive:SqlWriteLockMode.Shared)));
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Объединение требует терминальной квитанции.");
    internal SqlCatalogRenameCommand.Row ExpectedTarget=>Confirmed.Target with { Uses=Original.Item.Uses,Links=Original.Item.Links };
    internal bool MatchesBefore(SqlCatalogRenameCommand.Row? source,SqlCatalogRenameCommand.Row? target,IReadOnlyList<NativeLeaf> leaves)=>
        source==Original.Item && target==Confirmed.Target && leaves.SequenceEqual(Confirmed.Leaves);
    internal bool MatchesAfter(SqlCatalogRenameCommand.Row? target,IReadOnlyList<NativeLeaf> leaves)=>
        target==ExpectedTarget && leaves.SequenceEqual(Confirmed.Leaves.Select(leaf=>leaf.Redirected(Confirmed.Target.Id)));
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
        var leaves=ReadLeaves(conn,tx,a.Id,a.Uses,ranges[1],true,default);
        if(!MatchesBefore(source,target,leaves)) throw Changed();
        SqlServerCatalog.RedirectCatalogPositions(conn,tx,a.Id,b.Id,a.Uses,leaves.Select(leaf=>leaf.Id).ToArray(),ranges[1]);
        SqlServerCatalog.MergeRoot(conn,tx,a.Id,a.Name,b.Name);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        RequireNoHistory(conn,tx,a.Id,b.Id,ranges[2],true,sourceRemoved:true);
        RequireSourcePositionsAbsent(conn,tx,a.Id,ranges[1],true);
        if(!MatchesAfter(SqlCatalogRenameCommand.Read(conn,tx,b.Id,true,default,ranges),
            ReadLeaves(conn,tx,b.Id,a.Uses,ranges[1],true,default))) throw Changed();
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
                    ReadLeaves(conn,tx,b.Id,a.Uses,ranges[1],false,ct)),cursor);
            }
            catch(SqlWriteDependencyException) { return (false,cursor); }
        },default);
}

// Same reviewed ordinary-root graph/owner eligibility used by the standalone
// workbook writer. No new absence SQL or weakening of its locked checks.
internal sealed partial class SqlFinancialGraphCommand
{
    internal static void RequireIndependentCatalogLeaves(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        IReadOnlyList<long> positions,CancellationToken token)=>
        RequireIndependentExchangeRows(conn,tx,owner,positions,standalone:true,token:token,
            snapshot:tx.IsolationLevel==IsolationLevel.Snapshot);
}
