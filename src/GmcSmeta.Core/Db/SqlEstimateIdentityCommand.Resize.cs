using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using NativeRow = System.Collections.Generic.Dictionary<string,object?>;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    private sealed record ResizeState(long[] Ids,Dictionary<long,int> Orders,Dictionary<long,long> Sections,Dictionary<long,long?> Parents,List<NativeRow>[] Tables,string Digest,List<NativeRow> RetainedRows,string? RetainedDigest);
    private sealed record ResizePlan(long[] Systems,ResizeState Source,CopiedRow[] Input,ResizeState? Restore,long[] Catalog,PositionRemoval? Removal=null);
    private readonly ResizePlan? resize;
    // Retained only by this history step. Never accepted without the matching SQL artifact.
    private ResizeState? resizeResult;
    private static readonly string[] ResizeTables=["positions","procurement","movements","shipment_lines"];

    private SqlEstimateIdentityCommand(SqlEstimateIdentityOriginal owner,ResizePlan plan,Guid operation,Guid session,
        SqlWriteGeneratedIds.RequestIdentity? prior,SqlSectionOrderOriginal? sections,ExcelReplacementTerms? terms=null)
    {
        original=owner; resize=plan; previous=prior; excelReplacementSections=sections; excelReplacementTerms=terms;
        field=plan.Removal is null?"excel_resize":"position_deletion"; selected=plan.Source.Ids; selectedIds=selected.ToHashSet(); summaryParents=[];
        before=after=new Dictionary<long,SqlEstimateIdentityOriginal.Row>();
        IEnumerable<SqlWriteTarget> targets=plan.Removal is {} removal ? removal.Ids.Select(id=>Target(id,field)) :
            [new(SqlWriteEntity.System,plan.Systems[0],field)];
        var desired=plan.Restore?.Digest??(plan.Removal is not null?"absent":Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new {plan.Input,plan.Systems,plan.Source.Ids,plan.Catalog}))));
        var dependencies=owner.Owner.Dependencies().ToList();
        if(terms is not null)dependencies.Add(new(new(SqlWriteEntity.Contract,owner.Owner.ContractId,"excel_replace_terms"),
            SqlWriteValue.From(terms.Digest)));
        if(prior is {} request)
            dependencies.Add(new(new(SqlWriteEntity.System,plan.Systems[0],"resize_history"),SqlWriteValue.From(request.RequestFingerprint)));
        Intent=new(operation,session,Kind,targets.Select(target=>new SqlWriteChange(target,SqlWriteValue.From(plan.Source.Digest),SqlWriteValue.From(desired))),
            dependencies,Guid.NewGuid(),owner.Owner.ProtocolEpoch);
    }

    internal static Task<SqlWritePreparedCommand> PrepareResizeAsync(string connection,SqlEstimateIdentityOriginal owner,
        (long Id,int Order)[] selection,CopiedRow[] input,SqlWriteFeedCursor shown,Guid session,SqlSectionOrderOriginal? sections,
        SqlFinancialGraphOriginal? financial=null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,owner.Nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            var roots=selection.Select(x=>x.Id).ToArray();
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || checkpoint.Cursor.Version!=shown.Version ||
                !checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) || owner.Owner.ProtocolEpoch!=shown.ProtocolEpoch ||
                !SupportsExcelReplacement(owner,roots) || input.Length==roots.Length || input.Length is <1 or >PastedPositions.MaxRows ||
                SqlServerDatabase.ValidateCopiedRows(input) is not null ||
                input.Any(r=>r.GetType()!=typeof(CopiedRow) || r.Children is not null || r.Formulas!="" || r.WorkPrice.HasValue))
                throw new SqlWriteDependencyException("Изменился исходный снимок или не подтверждены строки Excel.");
            var terms=CaptureExcelReplacementTerms(conn,tx,owner,financial,roots,shown,checkpoint.Cursor,ct);
            RequireExcelReplacementOrder(owner,selection.Select(x=>new ExcelReplacement(
                new(x.Id,null,null,null,null,null),x.Order)).ToArray(),sections);
            var systems=roots.Select(id=>owner.Rows[id].System).Distinct().ToArray();
            var ids=roots.Concat(ExcelReplacementChildren(owner,roots.ToHashSet()).Select(x=>x.Id)).ToArray();
            var state=ReadResize(conn,tx,owner,systems,ids,[],ct);
            if(selection.Any(x=>state.Orders[x.Id]!=x.Order)) throw ResizeConflict();
            foreach(var row in state.Tables[0])
                if(!MatchesResizeDisplayed(owner.Rows[Number(row)],row) || terms is not null &&
                    new[]{"price","purchase_price"}.Any(field=>!financial!.Graph.Cells.TryGetValue(Target(Number(row),field),out var value) ||
                        !value.MatchesNative(row[field]))) throw ResizeConflict();
            var catalog=ResizeCatalog(conn,tx,input,ct,false);
            var command=new SqlEstimateIdentityCommand(owner,new(systems,state,input.ToArray(),null,catalog),Guid.NewGuid(),session,null,sections,terms);
            command.RequireExcelReplacementSections(conn,tx,ct);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        },CancellationToken.None);

    private static SqlWriteDependencyException ResizeConflict() =>
        new("Состав, порядок или связи заменяемых позиций изменились. Операция отменена.");

    private SqlEstimateIdentityCommand InvertResize(Guid session,Guid operation)
    {
        var plan=resize!;
        return new(original,new(plan.Systems,resizeResult??throw ResizeConflict(),[],plan.Source,[],plan.Removal),
            operation,session,new(Intent),excelReplacementSections,excelReplacementTerms);
    }

    private static long[] ResizeCatalog(SqlConnection conn,SqlTransaction tx,CopiedRow[] rows,CancellationToken ct,bool pin)
    {
        var keys=rows.Select(SqlCatalogCopiedRow.KeyOf).ToArray();
        var found=ReadExcelReplacementCatalog(conn,tx,keys.Distinct(StringComparer.Ordinal).ToArray(),ct,pin,allowMissing:true);
        return keys.Select(k=>found[k]).ToArray();
    }

    private static long Number(NativeRow row,string key="id") => SqlInteger.RequireInt64(row[key]);
    private static long? OptionalId(NativeRow row,string key) => row[key] is null ? null : Number(row,key);

    internal static bool MatchesResizeDisplayed(SqlEstimateIdentityOriginal.Row shown,NativeRow native) =>
        Number(native)==shown.Id && Number(native,"system_id")==shown.System && OptionalId(native,"parent_id")==shown.Parent &&
        OptionalId(native,"stage_src")==shown.StageSource &&
        (native["out_of_kp"] is null ? (bool?)null : SqlFlag.Require(native["out_of_kp"]))==shown.Outside &&
        shown.Name.MatchesNative(native["name"]) && shown.Unit.MatchesNative(native["unit"]) &&
        shown.Catalog.MatchesNative(native["catalog_item_id"]) && shown.Quantity.MatchesNative(native["qty"]) &&
        shown.Manual.MatchesNative(native["area_manual"]) && shown.Extra.MatchesNative(native["extra_json"]) &&
        shown.Formulas.MatchesNative(native["formulas"]);

    private static ResizeState ReadResize(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityOriginal owner,
        long[] systems,long[] ids,long[] absent,CancellationToken ct,bool sectionDelete=false,long[]? retainedIds=null,int? rootSectionOrder=null)
    {
        if((owner.EstimateCells?SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,owner.Owner.ContractId,ct):
            SqlFinancialGraphOriginal.ReadIdentity(conn,tx,owner.Owner.ContractId))!=owner.Owner) throw ResizeConflict();
        var hold=tx.IsolationLevel==IsolationLevel.ReadCommitted?" WITH(UPDLOCK,HOLDLOCK)":"";
        var budget=new SqlFeedProjectionBudget();
        var remaining=SqlWriteBinaryCodec.MaxItems;
        using var hash=SHA256.Create();
        using var stream=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write);
        using var writer=new BinaryWriter(stream);
        List<NativeRow> Load(string sql)
        {
            using var cmd=new SqlCommand(sql,conn,tx);
            cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=owner.Owner.ContractId;
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=owner.Owner.ObjectId;
            using var cancel=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            if(Enumerable.Range(0,reader.FieldCount).Any(i=>reader.GetFieldType(i)==typeof(byte[]))) throw ResizeConflict();
            var rows=SqlServerUndo.ReadRows(reader,token:ct);
            remaining-=rows.Count;
            if(remaining<0 || reader.NextResult()) throw ResizeConflict();
            writer.Write(rows.Count);
            foreach(var row in rows)
            {
                writer.Write(row.Count);
                foreach(var (key,value) in row)
                {
                    if(value is string text) budget.Charge(text.Length);
                    writer.Write(key);
                    SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(value));
                }
            }
            return rows;
        }
        // Only numeric native IDs are rendered here. Keep each predicate below SQL Server expression limits.
        static string Keys(IEnumerable<long> values)=>string.Join(",",values.Select(x=>x.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var orders=new Dictionary<long,int>();
        var sections=new Dictionary<long,long>();
        var parents=new Dictionary<long,long?>();
        foreach(var group in systems.Chunk(256))
        {
            // Single-section replacement must prove its owner/header just as
            // the already reviewed cross-section route proves each section.
            var headers=Load($"SELECT s.id,s.parent_id,s.[order] FROM dbo.systems s{hold} LEFT JOIN dbo.systems p{hold} ON p.id=s.parent_id AND p.contract_id=@contract AND p.stage_sys_src IS NULL WHERE s.contract_id=@contract AND s.id IN ({Keys(group)}) AND s.stage_sys_src IS NULL AND (s.parent_id IS NULL OR p.id IS NOT NULL) ORDER BY s.id");
            if(headers.Count!=group.Length || rootSectionOrder is int order && (systems.Length!=1 ||
                headers[0]["parent_id"] is not null || SqlInteger.RequireInt32(headers[0]["order"])!=order))throw ResizeConflict();
            foreach(var row in Load($"SELECT p.id,p.system_id,p.[order],p.parent_id FROM dbo.positions p{hold} JOIN dbo.systems s{hold} ON s.id=p.system_id WHERE s.contract_id=@contract AND s.id IN ({Keys(group)}) ORDER BY p.id"))
            {
                orders.Add(Number(row),SqlInteger.RequireInt32(row["order"]));
                sections.Add(Number(row),Number(row,"system_id"));
                parents.Add(Number(row),OptionalId(row,"parent_id"));
            }
        }
        var tables=ResizeTables.Select(_=>new List<NativeRow>()).ToArray();
        var live=ids.ToHashSet();
        var kept=(retainedIds??[]).ToHashSet();
        var members=live.Concat(kept).ToHashSet();
        var all=members.Concat(absent).ToHashSet();
        if(live.Count!=ids.Length || kept.Count!=(retainedIds?.Length??0) || members.Count!=live.Count+kept.Count ||
            all.Count!=members.Count+absent.Length || !members.IsSubsetOf(orders.Keys))throw ResizeConflict();
        RequireResizeFamily(members,sections,parents);
        // Same native row/ledger reads; keep survivors separate from the
        // physical preimage so neither cascade nor inverse can consume them.
        var retained=Enumerable.Range(0,ResizeTables.Length+2).Select(_=>new List<NativeRow>()).ToArray();
        void Capture(int index,List<NativeRow> rows,string idField)
        {
            if(kept.Count==0){tables[index].AddRange(rows);return;}
            foreach(var row in rows)
                if(kept.Contains(Number(row,idField)))retained[index].Add(row);
                else tables[index].Add(row);
        }
        foreach(var group in absent.Chunk(256))
        {
            var keys=Keys(group);
            using var guard=new SqlCommand($"""
                SELECT 1 WHERE EXISTS(SELECT 1 FROM dbo.positions{hold} WHERE id IN ({keys}) OR parent_id IN ({keys}) OR stage_src IN ({keys}))
                OR EXISTS(SELECT 1 FROM dbo.act_lines{hold} WHERE position_id IN ({keys}))
                OR EXISTS(SELECT 1 FROM dbo.procurement{hold} WHERE position_id IN ({keys}))
                OR EXISTS(SELECT 1 FROM dbo.movements{hold} WHERE position_id IN ({keys}))
                OR EXISTS(SELECT 1 FROM dbo.shipment_lines{hold} WHERE position_id IN ({keys}))
                """,conn,tx);
            using var cancel=SqlReadCancellation.Register(guard,ct);
            if(SqlReadCancellation.Scalar(guard,ct)!=null) throw ResizeConflict();
        }
        foreach(var group in members.Order().Chunk(256))
        {
            var keys=Keys(group);
            var rows=Load($"SELECT p.* FROM dbo.positions p{hold} WHERE p.id IN ({keys}) ORDER BY p.id");
            if(rows.Any(r=>!members.Contains(Number(r)) || r["stage_src"]!=null || !sectionDelete &&
                (r["out_of_kp"] is null || SqlFlag.Require(r["out_of_kp"]) || Area.IsSummary(r["extra_json"] as string)) ||
                Number(r,"system_id")!=sections[Number(r)] || OptionalId(r,"parent_id")!=parents[Number(r)]))
                throw ResizeConflict();
            Capture(0,rows,"id");
            if(Load($"SELECT id FROM dbo.positions{hold} WHERE stage_src IN ({keys}) ORDER BY id").Count!=0 ||
               Load($"SELECT id FROM dbo.act_lines{hold} WHERE position_id IN ({keys}) ORDER BY id").Count!=0 ||
               Load($"SELECT id FROM dbo.positions{hold} WHERE parent_id IN ({keys}) ORDER BY id").Any(r=>!members.Contains(Number(r))))
                throw new SqlWriteDependencyException("Позиции связаны с этапом, актом или чужими комплектующими.");
            var priorRetainedProcurement=retained[1].Count;
            for(var i=1;i<tables.Length;i++)
            {
                var links=Load($"SELECT * FROM dbo.{ResizeTables[i]}{hold} WHERE position_id IN ({keys}) ORDER BY id");
                if(links.Any(r=>!members.Contains(Number(r,"position_id")) || i==2 && r["shipment_id"]!=null)) throw ResizeConflict();
                Capture(i,links,"position_id");
            }
            if(Load($"SELECT l.id,h.id AS header_id FROM dbo.shipment_lines l{hold} LEFT JOIN dbo.shipments h{hold} ON h.id=l.shipment_id AND h.fixed=0 AND h.object_id=@object WHERE l.position_id IN ({keys}) ORDER BY l.id").Any(r=>r["header_id"]==null))
                throw ResizeConflict();
            // The deleted ledger is restored by identity. Retain the exact shared
            // directory targets, without changing or restoring directory records.
            var catalog=Load($"SELECT p.id,c.id AS catalog_id,c.[key] FROM dbo.positions p{hold} LEFT JOIN dbo.catalog_items c{hold} ON p.catalog_item_id=c.id WHERE p.id IN ({keys}) AND p.catalog_item_id IS NOT NULL ORDER BY p.id");
            var suppliers=Load($"SELECT q.id,s.id AS supplier_id,s.name FROM dbo.procurement q{hold} LEFT JOIN dbo.suppliers s{hold} ON q.supplier_id=s.id WHERE q.position_id IN ({keys}) AND q.supplier_id IS NOT NULL ORDER BY q.id");
            if(catalog.Any(r=>r["catalog_id"]==null) || suppliers.Any(r=>r["supplier_id"]==null))throw ResizeConflict();
            if(kept.Count!=0)
            {
                retained[4].AddRange(catalog.Where(r=>kept.Contains(Number(r))));
                var retainedProcurement=retained[1].Skip(priorRetainedProcurement).Select(r=>Number(r)).ToHashSet();
                retained[5].AddRange(suppliers.Where(r=>retainedProcurement.Contains(Number(r))));
            }
        }
        // A movement without a shipment on a surviving parent/sibling is not
        // part of Del's cascade or inverse. Capture already kept it separate;
        // its full native row must still match in the retained digest below.
        if(tables[0].Count!=ids.Length || retained[0].Count!=kept.Count ||
            retained[3].Count!=0 ||
            retained[1].Select(row=>Number(row,"position_id")).Distinct().Count()!=retained[1].Count)throw ResizeConflict();
        // Normalize only the position order (already checked independently
        // against the complete section membership before/after compaction).
        // Native values, ledgers and directory IDs/labels must be identical.
        var retainedDigest=kept.Count==0?null:SqlWriteFingerprint.ComputeEvidence(proof=>
        {
            for(var i=0;i<retained.Length;i++)
            {
                proof.Write(retained[i].Count);
                foreach(var row in retained[i].OrderBy(r=>Number(r)))
                {
                    proof.Write(row.Count-(i==0?1:0));
                    foreach(var (key,value) in row)
                        if(i!=0 || key!="order")
                        {
                            SqlWriteBinaryCodec.Text(proof,key);
                            SqlWriteBinaryCodec.Scalar(proof,SqlWriteValue.From(value));
                        }
                }
            }
        });
        writer.Flush();
        stream.FlushFinalBlock();
        return new(ids,orders,sections,parents,tables,Convert.ToHexString(hash.Hash!),retained[0],retainedDigest);
    }

    // Every selected component belongs to an exact acyclic family inside its
    // own section. The addressed incoming query below additionally sees children
    // outside the sections loaded for the order change.
    internal static void RequireResizeFamily(IReadOnlySet<long> ids,IReadOnlyDictionary<long,long> sections,
        IReadOnlyDictionary<long,long?> parents)
    {
        var roots=new Queue<long>();
        var children=ids.ToLookup(id=>parents[id]);
        foreach(var id in ids)
        {
            if(parents[id] is not long parent) roots.Enqueue(id);
            else if(!ids.Contains(parent) || sections[parent]!=sections[id]) throw ResizeConflict();
        }
        var visited=0;
        while(roots.TryDequeue(out var id))
        {
            visited++;
            foreach(var child in children[id]) roots.Enqueue(child);
        }
        if(visited!=ids.Count) throw ResizeConflict();
    }

    internal static (long[] Peers,int Gap) ResizeOrder(IReadOnlyDictionary<long,int> orders,
        IReadOnlyDictionary<long,long> sections,long system,IReadOnlySet<long> removed,long first) =>
        ResizeSectionOrder(orders.Keys.Where(id=>sections[id]==system),orders,removed,first,sections[first]==system);

    private static (long[] Peers,int Gap) ResizeSectionOrder(IEnumerable<long> members,IReadOnlyDictionary<long,int> orders,
        IReadOnlySet<long> removed,long first,bool firstInSection)
    {
        var peers=members.OrderBy(id=>orders[id]).ThenBy(id=>id).ToArray();
        var index=Array.IndexOf(peers,first);
        if(firstInSection && (index<0 || !removed.Contains(first))) throw ResizeConflict();
        return (peers.Where(id=>!removed.Contains(id)).ToArray(),peers.Take(Math.Max(index,0)).Count(id=>!removed.Contains(id)));
    }

    internal static void RequireResizeOrder(IReadOnlyDictionary<long,int> orders,IReadOnlyDictionary<long,long> sections,
        long[] systems,IReadOnlySet<long> removed,long first,long[] made,IReadOnlyDictionary<long,int> actual,
        IReadOnlyDictionary<long,long> membership,
        IReadOnlyDictionary<long,long?>? oldParents=null,IReadOnlyDictionary<long,long?>? actualParents=null)
    {
        if(oldParents is not null && (actualParents is null ||
            oldParents.Any(p=>!removed.Contains(p.Key) && (!actualParents.TryGetValue(p.Key,out var value) || value!=p.Value)) ||
            made.Any(id=>!actualParents.TryGetValue(id,out var parent) || parent.HasValue))) throw ResizeConflict();
        if(actual.Count!=orders.Count-removed.Count+made.Length || made.Any(orders.ContainsKey)) throw ResizeConflict();
        var bySection=orders.Keys.ToLookup(id=>sections[id]);
        foreach(var system in systems)
        {
            var (peers,gap)=ResizeSectionOrder(bySection[system],orders,removed,first,sections[first]==system);
            var expected=peers.ToList();
            if(system==systems[0]) expected.InsertRange(gap,made);
            for(var i=0;i<expected.Count;i++)
                if(!actual.TryGetValue(expected[i],out var index) || index!=i ||
                    !membership.TryGetValue(expected[i],out var section) || section!=system) throw ResizeConflict();
        }
    }

    private SqlWriteReceipt ApplyResize(SqlConnection conn,SqlTransaction tx)
    {
        var plan=resize!;
        var source=plan.Source;
        var contract=original.Owner.ContractId;
        RequireExcelReplacementSections(conn,tx,default);
        RequireExcelReplacementTerms(conn,tx,default,physicalIds:source.Ids);
        if(previous is {} history)
            RequireResizeReceipt(conn,tx,history,source,default,plan.Restore!.Ids);
        else if(ReadResize(conn,tx,original,plan.Systems,source.Ids,[],default,retainedIds:plan.Removal?.RetainedIds,
            rootSectionOrder:plan.Removal?.RootSectionOrder).Digest!=source.Digest)
            throw ResizeConflict();
        using(var slot=new SqlCommand(SqlWriteGeneratedIds.RequireFixtureColumnSql,conn,tx)) slot.ExecuteNonQuery();
        if(previous is null && plan.Removal is {} removal)
            RequirePositionRemovalBoundary(conn,tx,original.Owner,removal,source.Ids.Length==0,default);
        if(plan.Removal is null && plan.Restore==null && !ResizeCatalog(conn,tx,plan.Input,default,true).SequenceEqual(plan.Catalog))
            throw ResizeConflict();
        // The native row/ledger digest above owns the selected forest. It does
        // not cover historical @ID formulas or newly introduced FK tables.
        // Reuse the same global semantic proof as all physical position removal.
        // The inverse also reuses retired IDs. A new @ID reference to a still
        // absent original must not be silently reactivated by our Undo/Redo.
        var affected=plan.Restore is null ? source.Ids : source.Ids.Concat(plan.Restore.Ids).ToArray();
        SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,contract,affected,[],
            allowOwnedAreaOrigins:false,requireSchema:true,default);
        if(plan.Removal is null)
            SqlServerDatabase.DeleteReplaced(conn,tx,contract,source.Ids);
        else if(source.Ids.Length!=0)
            SqlServerDatabase.DeleteScopedPositionFamilies(conn,tx,contract,source.Ids,source.Sections,source.Parents);
        long[] made;
        if(plan.Removal is not null && source.Ids.Length!=0)
            made=[]; // deletion, also on Redo; never manufacture a replacement ID
        else if(plan.Restore is {} restore)
        {
            made=restore.Ids;
            var existingRoots=source.RetainedRows.Where(row=>OptionalId(row,"parent_id") is null)
                .Select(row=>Number(row)).ToHashSet();
            for(var i=0;i<ResizeTables.Length;i++)
                SqlServerUndo.InsertRows(conn,tx,ResizeTables[i],restore.Tables[i],
                    provedLiveRoots:i==0 && existingRoots.Count!=0?existingRoots:null);
            // In a removal inverse the restored rows already carry their native
            // order. Group only the surviving peers actually changed by compaction.
            var changed=restore.Sections.Where(pair=>plan.Removal is null ||
                source.Orders.TryGetValue(pair.Key,out var current) && current!=restore.Orders[pair.Key])
                .ToLookup(pair=>pair.Value,pair=>pair.Key);
            foreach(var system in plan.Systems)
            {
                var peers=changed[system].ToArray();
                if(peers.Length!=0 || plan.Removal is null)
                    SqlServerDatabase.WritePositionOrderIds(conn,tx,system,peers,exact:restore.Orders);
            }
        }
        else
        {
            var at=0;
            foreach(var system in plan.Systems)
            {
                var (peers,gap)=ResizeOrder(source.Orders,source.Sections,system,selectedIds,selected[0]);
                var count=system==plan.Systems[0]?plan.Input.Length:0;
                if(count>0) at=gap;
                SqlServerDatabase.WritePositionOrderIds(conn,tx,system,peers,gap,count);
            }
            var assigned=new long[plan.Input.Length];
            made=SqlServerDatabase.InsertCopiedRootsInScopedTransaction(conn,tx,contract,plan.Systems[0],at,plan.Input,
                assigned,true,SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx)).ToArray();
            if(assigned.Where((id,i)=>id<=0 || plan.Catalog[i]!=0 && plan.Catalog[i]!=id).Any()) throw ResizeConflict();
            SqlRootPositionInsertCommand.VerifyCreatedExcelCatalog(conn,tx,
                assigned.Where((_,i)=>plan.Catalog[i]==0).Distinct().Order().ToArray());
        }
        var result=ReadResize(conn,tx,original,plan.Systems,made,source.Ids,default,retainedIds:plan.Removal?.RetainedIds,
            rootSectionOrder:plan.Removal?.RootSectionOrder);
        if(result.RetainedDigest!=source.RetainedDigest)throw ResizeConflict();
        if(plan.Restore is {} expected)
        {
            if(result.Digest!=expected.Digest) throw ResizeConflict();
        }
        else
        {
            if(made.Length!=plan.Input.Length || result.Tables.Skip(1).Any(t=>t.Count!=0)) throw ResizeConflict();
            RequireResizeOrder(source.Orders,source.Sections,plan.Systems,selectedIds,selected[0],made,result.Orders,result.Sections,
                source.Parents,result.Parents);
        }
        var marker=SqlActLifecycleCommand.CreationMarker(Intent.OperationId);
        SqlServerDatabase.LogPositionChanges(conn,tx,contract,original.Owner.ObjectId,"delete",source.Ids.Select(id=>(id,marker)));
        SqlServerDatabase.LogPositionChanges(conn,tx,contract,original.Owner.ObjectId,"create",made.Select(id=>(id,marker)));
        var payload=ResizeArtifact(result);
        var receipt=new SqlWriteReceipt(Intent,Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=payload};
        SqlWriteReceiptStore.Record(conn,tx,Intent,receipt);
        RequireResizeReceipt(conn,tx,new(Intent),result,default);
        // Triggers on the deletion or receipt must not make a retired ID live
        // again (including a native or semantic incoming reference).
        var restoredRoot=plan.Removal is not null && made.Length!=0;
        SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,contract,restoredRoot?made:source.Ids,[],
            allowOwnedAreaOrigins:false,requireSchema:true,default,verifyRetiredPositions:!restoredRoot);
        resizeResult=result;
        return receipt;
    }

    internal static byte[] EncodeResizeProof(SqlWriteIntent intent,string nonce,long[] ids,string digest) =>
        SqlWriteGeneratedIds.Encode(intent,nonce,ids).Concat(Convert.FromHexString(digest)).ToArray();

    internal static void VerifyResizeProof(byte[] bytes,SqlWriteGeneratedIds.RequestIdentity request,string nonce,
        long[] ids,string digest)
    {
        var length=SqlWriteGeneratedIds.PayloadBytes(ids.Length);
        if(bytes.Length!=length+32 || !SqlWriteGeneratedIds.Decode(bytes[..length],request,nonce,ids.Length).SequenceEqual(ids) ||
            Convert.ToHexString(bytes.AsSpan(length))!=digest) throw ResizeConflict();
    }

    private void RequireResizeReceipt(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity request,
        ResizeState? state,CancellationToken ct,long[]? absent=null)
    {
        if(state==null) throw ResizeConflict();
        if(resize!.Removal is {} removal)
        {
            RequirePositionRemovalArtifact(conn,tx,request,state,removal,ct);
            RequirePositionRemovalBoundary(conn,tx,original.Owner,removal,state.Ids.Length==0,ct);
        }
        else
        {
            var length=SqlWriteGeneratedIds.PayloadBytes(state.Ids.Length);
            var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,request,length+32,ct)??throw ResizeConflict();
            VerifyResizeProof(bytes,request,Nonce,state.Ids,state.Digest);
        }
        RequireExcelReplacementSections(conn,tx,ct);
        RequireExcelReplacementTerms(conn,tx,ct,terminal:true,physicalIds:state.Ids);
        if(ReadResize(conn,tx,original,resize!.Systems,state.Ids,absent??resize.Source.Ids,ct,
            retainedIds:resize.Removal?.RetainedIds,rootSectionOrder:resize.Removal?.RootSectionOrder).Digest!=state.Digest)
            throw ResizeConflict();
    }
}
