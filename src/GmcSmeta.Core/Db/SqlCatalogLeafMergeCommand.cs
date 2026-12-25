using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// A bounded explicitly reviewed set of ordinary independent leaves in their actual KPs. The old merge only
// redirects source catalog_item_id; existing destination leaves are retained without renaming or repricing.
internal sealed class SqlCatalogLeafMergeCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_catalog_merge_leaf";
    internal sealed record NativeLeaf(SqlSectionIdentity Owner,SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Work,
        string ObjectName,string DocumentName,string SystemName)
    {
        internal long Id=>Row.Id;
        internal bool Eligible(long? catalog,bool allowCompany=false)=>Owner is { ContractId:>0,ObjectId:>0,Kind:"kp",Schema32Fixture:true,Locked:false,
            AgreementId:null,BaseContractId:null,StageOf:null,AnnexNumber:"",Form:"" or "kp" } &&
            // Merge calls this with the existing company-independent native
            // range proof. Delete and standalone text callers remain unchanged.
            (Owner.CompanyId is null || allowCompany && Owner.CompanyId is >0) &&
            Row is { Id:>0,System:>0,Parent:null,StageSource:null,SourceOwner:null,Outside:false } &&
            Row.Catalog.MatchesNative(catalog) && Row.Name.Value is string { Length:>0 } && Row.Unit.Value is string &&
            Row.Manual.Value is null && Row.Extra.Value is (null or "" or "{}") && Row.Formulas.Value is (null or "" or "{}") &&
            Row.Quantity.Value is (null or double) && Row.Price.Value is (null or double) &&
            Row.Purchase.Value is (null or double) && Work.Value is (null or double) && Row.Order.Value is (int or long);
        internal NativeLeaf Redirected(long? catalog)=>this with { Row=Row with { Catalog=SqlWriteValue.From(catalog) } };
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
    // have 998 domain scopes: at least 9 owner/catalog scopes plus 19 per leaf
    // (14 read fields, the changed link, and 4 position identity scopes).
    // This also fits the existing 128-row graph batch and 256-link proof.
    private const int CatalogScopes=4, ScopesPerLeaf=19, ContractScopes=3, ObjectScopes=2;
    internal const int MaxLeaves=(SqlWriteScopeLocks.MaxDomainRequests-CatalogScopes-ContractScopes-ObjectScopes)/ScopesPerLeaf;
    internal static bool Supports(long count)=>count is >=1 and <=MaxLeaves;
    internal static bool SupportsSide(long count)=>count is >=0 and <=MaxLeaves;
    private static bool FitsScopeBudget(int leafCount,int ownerScopeCount)=>
        CatalogScopes+ScopesPerLeaf*leafCount+ownerScopeCount<=SqlWriteScopeLocks.MaxDomainRequests;
    // Cheap physical owner count before any per-document proof. A standalone
    // contract has three shared structural scopes and each object two; the
    // final proof still counts actual canonical scopes, without a new cap on owners.
    internal static bool SupportsPacketOwners(int leafCount,int ownerCount,int objectCount)=>Supports(leafCount) &&
        ownerCount>=1 && ownerCount<=leafCount && objectCount>=1 && objectCount<=ownerCount &&
        FitsScopeBudget(leafCount,ContractScopes*ownerCount+ObjectScopes*objectCount);
    internal sealed record Review(SqlCatalogRenameCommand.Row Target,IReadOnlyList<NativeLeaf> Leaves,SqlWriteFeedCursor Cursor,
        SqlCatalogUnusedMergeCommand.HistoryReview? History=null)
    {
        internal IReadOnlyList<NativeLeaf> RetainedLeaves { get; init; }=[];
        internal string? MergedLinks { get; init; }
    }
    internal static IEnumerable<SqlSectionIdentity> Owners(IReadOnlyList<NativeLeaf> leaves)=>
        leaves.Select(leaf=>leaf.Owner).Distinct();
    internal static IEnumerable<SqlWriteScopeRequest> OwnerScopes(IReadOnlyList<NativeLeaf> leaves)=>
        Owners(leaves).SelectMany(owner=>owner.IdentityScopes(exclusiveContract:false)).Distinct();
    internal static bool EligiblePacket(IReadOnlyList<NativeLeaf> leaves,long? catalog,long count)=>
        EligiblePair(leaves,catalog,count,[],0,0);
    internal static bool EligiblePair(IReadOnlyList<NativeLeaf> moving,long? source,long sourceCount,
        IReadOnlyList<NativeLeaf> retained,long target,long targetCount,bool allowCompany=false)
    {
        bool EligibleRange(IReadOnlyList<NativeLeaf> leaves,long? catalog,long count)=>
            leaves.Count==count && leaves.All(leaf=>leaf.Eligible(catalog,allowCompany)) &&
            leaves.Zip(leaves.Skip(1),(a,b)=>a.Id<b.Id).All(ordered=>ordered);
        if(!SupportsSide(sourceCount) || !SupportsSide(targetCount) || !Supports(sourceCount+targetCount) ||
            !EligibleRange(moving,source,sourceCount) || !EligibleRange(retained,target,targetCount)) return false;
        // The entire reviewed union shares one scope budget and consistent
        // physical owner/section witness, including unchanged target leaves.
        var leaves=moving.Concat(retained).ToArray();
        var byOwner=leaves.GroupBy(leaf=>leaf.Owner.ContractId).ToArray();
        return leaves.Select(leaf=>leaf.Id).Distinct().Count()==leaves.Length &&
            byOwner.All(group=>group.Select(leaf=>(leaf.Owner,leaf.DocumentName)).Distinct().Count()==1) &&
            leaves.GroupBy(leaf=>leaf.Owner.ObjectId).All(group=>group.Select(leaf=>leaf.ObjectName).Distinct().Count()==1) &&
            leaves.GroupBy(leaf=>leaf.Row.System).All(group=>group.Select(leaf=>(leaf.Owner.ContractId,leaf.SystemName)).Distinct().Count()==1) &&
            FitsScopeBudget(leaves.Length,OwnerScopes(leaves).Count());
    }
    internal SqlCatalogRenameCommand.Basis Original { get; }
    internal Review Confirmed { get; }
    internal string FixtureNonce=>Original.Nonce;
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;

    internal SqlCatalogLeafMergeCommand(SqlCatalogRenameCommand.Basis source,Review approved,string key,Guid operation,Guid session)
    {
        if(!SupportsSide(source.Item.Uses) || approved.Leaves.Count!=source.Item.Uses) throw Changed();
        var leaves=Array.AsReadOnly(approved.Leaves.ToArray());
        var retained=Array.AsReadOnly(approved.RetainedLeaves.ToArray());
        var all=leaves.Concat(retained).ToArray();
        if(!source.LeafMergeReady || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(source.Nonce) ||
            !approved.Cursor.IsCompletedContinuationOf(source.Cursor) ||
            !SqlCatalogRenameCommand.Reversible(source.Item) || !SqlCatalogRenameCommand.Reversible(approved.Target) ||
            (retained.Count>0 && approved.MergedLinks is null) ||
            (approved.MergedLinks is not null && approved.MergedLinks.Length!=64) ||
            (approved.History is null ? retained.Count==0 && !approved.Target.UnusedWithoutHistory :
                !source.LeafHistoryMergeReady || !approved.History.HasExactBounds ||
                (approved.MergedLinks is not null && approved.MergedLinks!=approved.History.MergedLinks)) ||
            source.Item.Id==approved.Target.Id ||
            approved.Target.Key!=key || source.Item.Key==key ||
            !EligiblePair(leaves,source.Item.Id,source.Item.Uses,retained,approved.Target.Id,approved.Target.Uses,allowCompany:true) ||
            Owners(all).Any(owner=>owner.ProtocolEpoch!=source.Cursor.ProtocolEpoch)) throw Changed();
        Original=source; Confirmed=approved with { Leaves=leaves,RetainedLeaves=retained };
        var a=source.Item;
        var b=approved.Target;
        var history=approved.History;
        var changes=new List<SqlWriteChange> {
            new(new(SqlWriteEntity.CatalogItem,a.Id,"merge_leaf"),
                SqlWriteValue.From(history?.DigestSource(a)??SqlActSignatureCommand.Digest(a)),SqlWriteValue.From(null))
        };
        changes.AddRange(leaves.Select(leaf=>new SqlWriteChange(new(SqlWriteEntity.Position,leaf.Id,"catalog_item_id"),
            SqlWriteValue.From(a.Id),SqlWriteValue.From(b.Id))));
        if(history is { SourceCount:>0 })
            changes.Add(new(new(SqlWriteEntity.CatalogItem,b.Id,"merged_history"),SqlWriteValue.From(history.TargetDigest),
                SqlWriteValue.From(history.MergedDigest)));
        Intent=new(operation,session,Kind,changes,[
            new(new(SqlWriteEntity.CatalogItem,b.Id,"merge_destination"),
                SqlWriteValue.From(history?.DigestTarget(b)??SqlActSignatureCommand.Digest(b))),
            .. Owners(all).SelectMany(owner=>owner.Dependencies()),
            .. all.SelectMany(leaf=>leaf.Witnesses()),
            .. retained.Select(leaf=>new SqlWriteExpectation(new(SqlWriteEntity.Position,leaf.Id,"catalog_item_id"),leaf.Row.Catalog))
        ],protocolEpoch:source.Cursor.ProtocolEpoch);
    }
    private static SqlWriteDependencyException Changed()=>new("Позиция, владелец, история или реквизиты каталога изменились. Объединение отменено.");
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)=>
        SqlCatalogUnusedMergeCommand.ReviewedShape(conn,tx) && ReviewedActRange(conn,tx);

    internal static string LeafSql(string index,bool pin,int detachedCount=0)
    {
        var detached=detachedCount>0;
        var seek=detached?(pin?"WITH(UPDLOCK,HOLDLOCK,FORCESEEK)":"WITH(FORCESEEK)"):
            SqlCatalogFillWorkRanges.Seek(index,"catalog_item_id",pin);
        var predicate=detached
            ?"p.catalog_item_id IS NULL AND p.id IN (SELECT id FROM (VALUES "+SqlCatalogFillWorkRanges.Values(detachedCount)+") wanted(id))"
            :"p.catalog_item_id=@catalog";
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
            WHERE {predicate} ORDER BY p.id;
            """;
    }
    private static (IReadOnlyList<NativeLeaf> Moving,IReadOnlyList<NativeLeaf> Retained) ReadLeaves(
        SqlConnection conn,SqlTransaction tx,long? catalog,long count,string index,bool pin,CancellationToken token,bool allowCompany,
        long retainedCatalog=0,long retainedCount=0,IReadOnlyList<long>? detachedIds=null)
    {
        if(!SupportsSide(count) || !SupportsSide(retainedCount) || !Supports(count+retainedCount) ||
            (detachedIds is null ? catalog is null : catalog is not null || retainedCount!=0 ||
                detachedIds.Count!=count || detachedIds.Any(id=>id<=0) || detachedIds.Distinct().Count()!=count)) throw Changed();
        var rows=new List<(SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Work,long? Catalog,long Owner,long ObjectId,
            string ObjectName,string DocumentName,string SystemName)>();
        var budget=new SqlFeedProjectionBudget();
        // The card pair already witnessed both full indexed native ranges.
        // No row/graph query is needed for an actually empty side.
        if(count>0) ReadRange(catalog,count);
        if(retainedCount>0) ReadRange(retainedCatalog,retainedCount);

        void ReadRange(long? id,long expected)
        {
            var start=rows.Count;
            using var cmd=new SqlCommand(LeafSql(index,pin,detachedIds?.Count??0),conn,tx);
            if(detachedIds is null) cmd.Parameters.Add("@catalog",SqlDbType.BigInt).Value=id!.Value;
            else SqlCatalogFillWorkRanges.BindKeys(cmd,detachedIds);
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var r=SqlReadCancellation.ExecuteReader(cmd,token);
            SqlWriteValue Value(int i)=>SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i));
            string Label(int i) { budget.Charge(r,i); return r.IsDBNull(i)?"":r.GetString(i); }
            while(r.Read())
            {
                if(rows.Count-start==expected) throw Changed();
                token.ThrowIfCancellationRequested();
                var row=SqlEstimateIdentityOriginal.ReadRow(r,budget) with { Price=Value(13),Purchase=Value(14),Order=Value(15) };
                rows.Add((row,Value(16),id,SqlInteger.ReadInt64(r,17),SqlInteger.ReadInt64(r,18),Label(19),Label(20),Label(21)));
            }
            if(rows.Count-start!=expected || r.NextResult()) throw Changed();
        }

        var byOwner=rows.GroupBy(row=>row.Owner).OrderBy(group=>group.Key).ToArray();
        if(!SupportsPacketOwners(rows.Count,byOwner.Length,rows.Select(row=>row.ObjectId).Distinct().Count()) ||
            byOwner.Any(group=>group.Select(row=>row.ObjectId).Distinct().Count()!=1)) throw Changed();
        var leaves=new List<NativeLeaf>(rows.Count);
        foreach(var group in byOwner)
        {
            // Reuse the exact unsigned structural owner route: it rejects
            // even an empty act on a KP and retains all structural guards.
            var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,group.Key,token);
            foreach(var row in group)
            {
                var leaf=new NativeLeaf(owner,row.Row,row.Work,row.ObjectName,row.DocumentName,row.SystemName);
                if(row.ObjectId!=owner.ObjectId || !leaf.Eligible(row.Catalog,allowCompany)) throw Changed();
                leaves.Add(leaf);
            }
            // One existing native batch guard per independently proven owner
            // over both ranges, never a query per position.
            SqlFinancialGraphCommand.RequireIndependentCatalogLeaves(conn,tx,owner,group.Select(row=>row.Row.Id).ToArray(),token,allowCompany);
        }
        var ordered=leaves.OrderBy(leaf=>leaf.Id).ToArray();
        var moving=ordered.Where(leaf=>leaf.Row.Catalog.MatchesNative(catalog)).ToArray();
        var retained=ordered.Where(leaf=>leaf.Row.Catalog.MatchesNative(retainedCatalog)).ToArray();
        if(!EligiblePair(moving,catalog,count,retained,retainedCatalog,retainedCount,allowCompany)) throw Changed();
        RequireNoActs(conn,tx,byOwner.Select(group=>group.Key).ToArray(),pin,token);
        return (moving,retained);
    }
    // Deletion uses exactly the same owner/leaf decoder, graph guards and
    // absence proof. The terminal read addresses the original physical IDs,
    // never scans the unrelated NULL catalog range.
    internal static IReadOnlyList<NativeLeaf> ReadDeleteLeaves(SqlConnection conn,SqlTransaction tx,
        long catalog,long count,string index,bool pin,CancellationToken token,IReadOnlyList<long>? detachedIds=null)
        => count==0 ? [] : ReadLeaves(conn,tx,detachedIds is null?catalog:null,count,index,pin,token,
            allowCompany:false,detachedIds:detachedIds).Moving;

    private static readonly string ActRangeSql=SqlCatalogFillWorkRanges.BuildLeadingRangeProof([("acts","contract_id")]);
    internal static bool ReviewedActRange(SqlConnection conn,SqlTransaction tx)=>
        SqlCatalogFillWorkRanges.IndexNames(conn,tx,ActRangeSql,default).ContainsKey(1);
    private static void RequireNoActs(SqlConnection conn,SqlTransaction tx,IReadOnlyList<long> owners,bool pin,CancellationToken token)
    {
        var indexes=SqlCatalogFillWorkRanges.IndexNames(conn,tx,ActRangeSql,token);
        if(!indexes.TryGetValue(1,out var index)) throw Changed();
        var seek=SqlCatalogFillWorkRanges.Seek(index,"contract_id",pin);
        using var check=new SqlCommand("SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.acts "+seek+
            " WHERE contract_id IN (SELECT id FROM (VALUES "+SqlCatalogFillWorkRanges.Values(owners.Count)+
            ") wanted(id))) THEN 1 ELSE 0 END;",conn,tx);
        SqlCatalogFillWorkRanges.BindKeys(check,owners);
        if(!Equals(check.ExecuteScalar(),0)) throw Changed();
    }

    // Both existing adapter capabilities must be live. The executor already
    // admitted the leaf kind and owns the shared protocol barrier; hold the
    // exact history row until this same transaction finishes.
    internal const string HistoryAdmissionSql="SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WITH(HOLDLOCK) "+
        "WHERE protocol_version=2 AND enabled=1 AND kind=@kind AND DATALENGTH(kind)=DATALENGTH(@kind) "+
        "AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)) THEN 1 ELSE 0 END;";
    private static void RequireHistoryAdmission(SqlConnection conn,SqlTransaction tx)
    {
        using var check=new SqlCommand(HistoryAdmissionSql,conn,tx);
        check.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlCatalogUnusedMergeCommand.HistoryKind;
        if(!Equals(check.ExecuteScalar(),1)) throw Changed();
    }

    private static (SqlCatalogRenameCommand.NativeCard Source,SqlCatalogRenameCommand.NativeCard Target) ReadPair(
        SqlConnection conn,SqlTransaction tx,long source,long destination,IReadOnlyDictionary<int,string> ranges,
        bool pin,CancellationToken token)
    {
        var a=SqlCatalogRenameCommand.ReadNative(conn,tx,source,pin,token,ranges)??throw Changed();
        var b=SqlCatalogRenameCommand.ReadNative(conn,tx,destination,pin,token,ranges,
            SqlCatalogRenameCommand.MaxHistoryRows-a.History.Count)??throw Changed();
        if(!SupportsSide(a.Item.Uses+b.Item.Uses)) throw Changed();
        return (a,b);
    }

    internal static (SqlCatalogUnusedMergeCommand.HistoryReview? History,string MergedLinks) ReviewLinks(
        SqlCatalogRenameCommand.NativeCard source,SqlCatalogRenameCommand.NativeCard target)
    {
        if(source.Item.Uses!=source.Positions.Count || target.Item.Uses!=target.Positions.Count ||
            !Supports(source.Item.Uses+target.Item.Uses)) throw Changed();
        var positions=source.Positions.Concat(target.Positions).ToArray();
        if(positions.Any(row=>row.Length!=9)) throw Changed();
        var ordered=positions.OrderBy(row=>SqlInteger.RequireInt64(row[0])).ToArray();
        var ids=ordered.Select(row=>SqlInteger.RequireInt64(row[0])).ToArray();
        if(ids.Any(id=>id<=0) || ids.Distinct().Count()!=ids.Length) throw Changed();
        var history=source.History.Count==0 && target.History.Count==0?null:
            SqlCatalogUnusedMergeCommand.ReviewHistory(new(source.History,target.History),ordered);
        return (history,history?.MergedLinks??SqlCatalogRenameCommand.DigestLinks(ordered,[]));
    }

    // Missing card alone does not prove that the two native source ranges
    // were cleared (including a late trigger after the provisional journal).
    internal static void RequireSourceRemoved(SqlConnection conn,SqlTransaction tx,long source,
        IReadOnlyDictionary<int,string> ranges,bool pin)
    {
        var history=SqlCatalogFillWorkRanges.Seek(ranges[2],"item_id",pin);
        var positions=SqlCatalogFillWorkRanges.Seek(ranges[1],"catalog_item_id",pin);
        using var check=new SqlCommand("SELECT CASE WHEN "+
            "EXISTS(SELECT 1 FROM dbo.price_history "+history+" WHERE item_id=@source) OR "+
            "EXISTS(SELECT 1 FROM dbo.positions "+positions+" WHERE catalog_item_id=@source) OR "+
            "EXISTS(SELECT 1 FROM dbo.catalog_items WITH(FORCESEEK) WHERE id=@source)"+
            " THEN 1 ELSE 0 END;",conn,tx);
        check.Parameters.Add("@source",SqlDbType.BigInt).Value=source;
        if(!Equals(check.ExecuteScalar(),0)) throw Changed();
    }
    // One addressed preview chooses the existing typed command by actual
    // native use, without a second snapshot/lookup for the empty pair.
    internal static Task<(Review? Leaf,SqlCatalogUnusedMergeCommand.Review? Unused)> PreviewAsync(
        string connection,SqlCatalogRenameCommand.Basis source,string key)=>
        SqlFeedSnapshot.RunOwnedSchema32Async<(Review?,SqlCatalogUnusedMergeCommand.Review?)>(connection,source.Nonce,(conn,tx,ct)=>
        {
            if(!source.LeafMergeReady || !SupportsSide(source.Item.Uses)) throw Changed();
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,source.Cursor);
            if(!cursor.IsCompletedContinuationOf(source.Cursor)) throw Changed();
            var target=SqlCatalogUnusedMergeCommand.TargetId(conn,tx,key,SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx,pin:false));
            if(target is null || target==source.Item.Id) return (null,null);
            var ranges=SqlCatalogUnusedMergeCommand.Ranges(conn,tx,ct);
            var pair=ReadPair(conn,tx,source.Item.Id,target.Value,ranges,false,ct);
            var b=pair.Target.Item;
            if(pair.Source.Item!=source.Item || !SqlCatalogRenameCommand.Reversible(b) || b.Key!=key) throw Changed();
            if(source.Item.Uses==0 && b.Uses==0)
            {
                if(source.HistoryMergeReady && !SqlCatalogUnusedMergeCommand.ReviewedHistoryShape(conn,tx)) throw Changed();
                var native=new SqlCatalogUnusedMergeCommand.NativeHistory(pair.Source.History,pair.Target.History);
                var unused=new SqlCatalogUnusedMergeCommand.Pair(pair.Source.Item,b,native.Source.Count==0&&native.Target.Count==0,native);
                return (null,SqlCatalogUnusedMergeCommand.ReviewPair(source,unused,cursor,key));
            }
            var links=ReviewLinks(pair.Source,pair.Target);
            if(links.History is not null && (!source.LeafHistoryMergeReady ||
                !SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(SqlCatalogUnusedMergeCommand.HistoryKind) ||
                !SqlCatalogUnusedMergeCommand.ReviewedHistoryShape(conn,tx))) throw Changed();
            var leaves=ReadLeaves(conn,tx,source.Item.Id,source.Item.Uses,ranges[1],false,ct,allowCompany:true,b.Id,b.Uses);
            if(Owners(leaves.Moving.Concat(leaves.Retained).ToArray()).Any(owner=>owner.ProtocolEpoch!=cursor.ProtocolEpoch)) throw Changed();
            return (new Review(b,leaves.Moving,cursor,links.History) {
                RetainedLeaves=leaves.Retained,MergedLinks=links.MergedLinks },null);
        },default);

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(!ReferenceEquals(intent,Intent)) throw new InvalidOperationException("Требуется исходное объединение позиции.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new(OwnerScopes(Confirmed.Leaves.Concat(Confirmed.RetainedLeaves).ToArray())
            .Concat(Confirmed.Leaves.SelectMany(leaf=>PositionScopes(leaf,true)))
            .Concat(Confirmed.RetainedLeaves.SelectMany(leaf=>PositionScopes(leaf,false)))
            .Concat(new[]{Original.Item.Id,Confirmed.Target.Id}.SelectMany(id=>new[]{
                new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)})));
    }
    internal static IEnumerable<SqlWriteScopeRequest> PositionScopes(NativeLeaf leaf,bool moving) =>
        leaf.Witnesses().Where(e=>e.Target.Entity==SqlWriteEntity.Position)
            .Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared))
            .Append(SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Position,leaf.Id,"catalog_item_id"),moving?SqlWriteLockMode.Exclusive:SqlWriteLockMode.Shared))
            .Concat(new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership}
                .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Position,leaf.Id,role),
                    moving && (role is SqlWriteScopeRole.Identity or SqlWriteScopeRole.Membership)?SqlWriteLockMode.Exclusive:SqlWriteLockMode.Shared)));
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Объединение требует терминальной квитанции.");
    internal SqlCatalogRenameCommand.Row ExpectedTarget=>Confirmed.Target with {
        Uses=Original.Item.Uses+Confirmed.Target.Uses,Links=Confirmed.MergedLinks??Confirmed.History?.MergedLinks??Original.Item.Links };
    internal bool MatchesBefore(SqlCatalogRenameCommand.Row? source,SqlCatalogRenameCommand.Row? target,IReadOnlyList<NativeLeaf> leaves,
        SqlCatalogUnusedMergeCommand.HistoryReview? history=null,IReadOnlyList<NativeLeaf>? retained=null,string? mergedLinks=null)=>
        source==Original.Item && target==Confirmed.Target && history==Confirmed.History && leaves.SequenceEqual(Confirmed.Leaves) &&
        (retained??[]).SequenceEqual(Confirmed.RetainedLeaves) && (Confirmed.MergedLinks is null || mergedLinks==Confirmed.MergedLinks);
    internal bool MatchesAfter(SqlCatalogRenameCommand.Row? target,IReadOnlyList<NativeLeaf> leaves,
        IReadOnlyList<object?[]>? history=null)=>
        target==ExpectedTarget && leaves.SequenceEqual(Confirmed.Leaves.Select(leaf=>leaf.Redirected(Confirmed.Target.Id))
            .Concat(Confirmed.RetainedLeaves).OrderBy(leaf=>leaf.Id)) &&
        (Confirmed.History is { } reviewed ? history is not null && reviewed.MatchesMerged(history) : history is null || history.Count==0);
    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var a=Original.Item; var b=Confirmed.Target;
        var history=Confirmed.History is not null;
        if(history) RequireHistoryAdmission(conn,tx);
        var ranges=SqlCatalogUnusedMergeCommand.Ranges(conn,tx,default,history);
        var keySeek=SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx);
        if(SqlCatalogUnusedMergeCommand.TargetId(conn,tx,b.Key,keySeek)!=b.Id) throw Changed();
        var pair=ReadPair(conn,tx,a.Id,b.Id,ranges,true,default);
        var leaves=ReadLeaves(conn,tx,a.Id,a.Uses,ranges[1],true,default,allowCompany:true,b.Id,b.Uses);
        var links=ReviewLinks(pair.Source,pair.Target);
        if(!MatchesBefore(pair.Source.Item,pair.Target.Item,leaves.Moving,links.History,leaves.Retained,links.MergedLinks)) throw Changed();
        if(a.Uses>0)
            SqlServerCatalog.RedirectCatalogPositions(conn,tx,a.Id,b.Id,a.Uses,leaves.Moving.Select(leaf=>leaf.Id).ToArray(),ranges[1]);
        if(history)
            SqlServerCatalog.RedirectCatalogHistory(conn,tx,a.Id,b.Id,pair.Source.History.Select(SqlCatalogUnusedMergeCommand.HistoryId).ToArray(),ranges[2]);
        SqlServerCatalog.MergeRoot(conn,tx,a.Id,a.Name,b.Name);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(!ReadAndMatchAfter(conn,tx,ranges,true,default)) throw Changed();
        return receipt;
    }
    private bool ReadAndMatchAfter(SqlConnection conn,SqlTransaction tx,IReadOnlyDictionary<int,string> ranges,
        bool pin,CancellationToken token)
    {
        var a=Original.Item; var b=Confirmed.Target;
        RequireSourceRemoved(conn,tx,a.Id,ranges,pin);
        var target=SqlCatalogRenameCommand.ReadNative(conn,tx,b.Id,pin,token,ranges);
        return target is not null && MatchesAfter(target.Item,ReadLeaves(conn,tx,b.Id,a.Uses+b.Uses,ranges[1],pin,token,allowCompany:true).Moving,target.History);
    }
    internal Task<(bool Matches,SqlWriteFeedCursor Cursor)> ReadbackAsync(string cs,SqlWriteFeedCursor floor)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            try
            {
                var ranges=SqlCatalogUnusedMergeCommand.Ranges(conn,tx,ct,Confirmed.History is not null);
                return (ReadAndMatchAfter(conn,tx,ranges,false,ct),cursor);
            }
            catch(SqlWriteDependencyException) { return (false,cursor); }
        },default);
}

// Same reviewed ordinary-root graph/owner eligibility used by the standalone
// workbook writer. No new absence SQL or weakening of its locked checks.
internal sealed partial class SqlFinancialGraphCommand
{
    internal static void RequireIndependentCatalogLeaves(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        IReadOnlyList<long> positions,CancellationToken token,bool allowCompany=false)
    {
        if(owner.CompanyId is not null && !allowCompany)
            throw new SqlWriteDependencyException("Недоступна самостоятельная позиция КП с организацией.");
        // The company workbook already pins the same exact independent
        // leaf, owner/company and empty stage/legal/act/procurement ranges.
        RequireIndependentExchangeRows(conn,tx,owner,positions,standalone:owner.CompanyId is null,token:token,
            snapshot:tx.IsolationLevel==IsolationLevel.Snapshot);
    }
}
