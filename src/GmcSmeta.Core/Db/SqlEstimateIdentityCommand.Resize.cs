using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using NativeRow = System.Collections.Generic.Dictionary<string,object?>;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    private sealed record ResizeState(long[] Ids,Dictionary<long,int> Orders,Dictionary<long,long> Sections,List<NativeRow>[] Tables,string Digest);
    private sealed record ResizePlan(long[] Systems,ResizeState Source,CopiedRow[] Input,ResizeState? Restore,long[] Catalog);
    private readonly ResizePlan? resize;
    // Retained only by this history step. Never accepted without the matching SQL artifact.
    private ResizeState? resizeResult;
    private static readonly string[] ResizeTables=["positions","procurement","movements","shipment_lines"];

    private SqlEstimateIdentityCommand(SqlEstimateIdentityOriginal owner,ResizePlan plan,Guid operation,Guid session,
        SqlWriteGeneratedIds.RequestIdentity? prior,SqlSectionOrderOriginal? sections)
    {
        original=owner; resize=plan; previous=prior; excelReplacementSections=sections;
        field="excel_resize"; selected=plan.Source.Ids; selectedIds=selected.ToHashSet(); summaryParents=[];
        before=after=new Dictionary<long,SqlEstimateIdentityOriginal.Row>();
        var target=new SqlWriteTarget(SqlWriteEntity.System,plan.Systems[0],field);
        var desired=plan.Restore?.Digest??Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new {plan.Input,plan.Systems,plan.Source.Ids,plan.Catalog})));
        var dependencies=owner.Owner.Dependencies().ToList();
        if(prior is {} request)
            dependencies.Add(new(new(SqlWriteEntity.System,plan.Systems[0],"resize_history"),SqlWriteValue.From(request.RequestFingerprint)));
        Intent=new(operation,session,Kind,[new(target,SqlWriteValue.From(plan.Source.Digest),SqlWriteValue.From(desired))],
            dependencies,Guid.NewGuid(),owner.Owner.ProtocolEpoch);
    }

    internal static Task<SqlWritePreparedCommand> PrepareResizeAsync(string connection,SqlEstimateIdentityOriginal owner,
        (long Id,int Order)[] selection,CopiedRow[] input,SqlWriteFeedCursor shown,Guid session,SqlSectionOrderOriginal? sections) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,owner.Nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            var roots=selection.Select(x=>x.Id).ToArray();
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || checkpoint.Cursor.Version!=shown.Version ||
                !checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) || owner.Owner.ProtocolEpoch!=shown.ProtocolEpoch ||
                !SupportsExcelReplacement(owner,roots) || input.Length==roots.Length || input.Length is <1 or >PastedPositions.MaxRows ||
                input.Any(r=>string.IsNullOrWhiteSpace(r.Name) || r.Name.Length>2000 || r.Unit.Length>32 ||
                    Catalog.Key(r.Name,r.Unit).Length>600 || r.Qty<0 || r.Price<0 || r.PurchasePrice<0 || r.Children!=null))
                throw new SqlWriteDependencyException("Изменился исходный снимок или не подтверждены строки Excel.");
            RequireExcelReplacementOrder(owner,selection.Select(x=>new ExcelReplacement(
                new(x.Id,null,null,null,null,null),x.Order)).ToArray(),sections);
            var systems=roots.Select(id=>owner.Rows[id].System).Distinct().ToArray();
            var ids=roots.Concat(ExcelReplacementChildren(owner,roots.ToHashSet()).Select(x=>x.Id)).ToArray();
            var state=ReadResize(conn,tx,owner,systems,ids,[],ct);
            if(selection.Any(x=>state.Orders[x.Id]!=x.Order)) throw ResizeConflict();
            var catalog=ResizeCatalog(conn,tx,input,ct,false);
            var command=new SqlEstimateIdentityCommand(owner,new(systems,state,input.ToArray(),null,catalog),Guid.NewGuid(),session,null,sections);
            command.RequireExcelReplacementSections(conn,tx,ct);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        },CancellationToken.None);

    private static SqlWriteDependencyException ResizeConflict() =>
        new("Состав, порядок или связи заменяемых позиций изменились. Операция отменена.");

    private SqlEstimateIdentityCommand InvertResize(Guid session,Guid operation)
    {
        var plan=resize!;
        return new(original,new(plan.Systems,resizeResult??throw ResizeConflict(),[],plan.Source,[]),
            operation,session,new(Intent),excelReplacementSections);
    }

    private static long[] ResizeCatalog(SqlConnection conn,SqlTransaction tx,CopiedRow[] rows,CancellationToken ct,bool pin)
    {
        var keys=rows.Select(SqlCatalogCopiedRow.KeyOf).ToArray();
        var found=ReadExcelReplacementCatalog(conn,tx,keys.Distinct(StringComparer.Ordinal).ToArray(),ct,pin,allowMissing:true);
        return keys.Select(k=>found[k]).ToArray();
    }

    private static long Number(NativeRow row,string key="id") => SqlInteger.RequireInt64(row[key]);

    private static ResizeState ReadResize(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityOriginal owner,
        long[] systems,long[] ids,long[] absent,CancellationToken ct)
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
        foreach(var group in systems.Chunk(256))
            foreach(var row in Load($"SELECT p.id,p.system_id,p.[order],p.parent_id FROM dbo.positions p{hold} JOIN dbo.systems s{hold} ON s.id=p.system_id WHERE s.contract_id=@contract AND s.id IN ({Keys(group)}) ORDER BY p.id"))
            {
                orders.Add(Number(row),SqlInteger.RequireInt32(row["order"]));
                sections.Add(Number(row),Number(row,"system_id"));
            }
        var tables=ResizeTables.Select(_=>new List<NativeRow>()).ToArray();
        var live=ids.ToHashSet();
        var all=live.Concat(absent).ToHashSet();
        if(live.Count!=ids.Length || all.Count!=ids.Length+absent.Length || !live.IsSubsetOf(orders.Keys)) throw ResizeConflict();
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
        foreach(var group in live.Order().Chunk(256))
        {
            var keys=Keys(group);
            var rows=Load($"SELECT p.* FROM dbo.positions p{hold} WHERE p.id IN ({keys}) ORDER BY p.id");
            if(rows.Any(r=>!live.Contains(Number(r)) || r["stage_src"]!=null || Convert.ToBoolean(r["out_of_kp"]) ||
                r["parent_id"]!=null && !live.Contains(Number(r,"parent_id")))) throw ResizeConflict();
            tables[0].AddRange(rows);
            if(Load($"SELECT id FROM dbo.positions{hold} WHERE stage_src IN ({keys}) ORDER BY id").Count!=0 ||
               Load($"SELECT id FROM dbo.act_lines{hold} WHERE position_id IN ({keys}) ORDER BY id").Count!=0 ||
               Load($"SELECT id FROM dbo.positions{hold} WHERE parent_id IN ({keys}) ORDER BY id").Any(r=>!live.Contains(Number(r))))
                throw new SqlWriteDependencyException("Позиции связаны с этапом, актом или чужими комплектующими.");
            for(var i=1;i<tables.Length;i++)
            {
                var links=Load($"SELECT * FROM dbo.{ResizeTables[i]}{hold} WHERE position_id IN ({keys}) ORDER BY id");
                if(links.Any(r=>!live.Contains(Number(r,"position_id")) || i==2 && r["shipment_id"]!=null)) throw ResizeConflict();
                tables[i].AddRange(links);
            }
            if(Load($"SELECT l.id,h.id AS header_id FROM dbo.shipment_lines l{hold} LEFT JOIN dbo.shipments h{hold} ON h.id=l.shipment_id AND h.fixed=0 AND h.object_id=@object WHERE l.position_id IN ({keys}) ORDER BY l.id").Any(r=>r["header_id"]==null))
                throw ResizeConflict();
            Load($"SELECT c.id,c.[key] FROM dbo.catalog_items c{hold} JOIN dbo.positions p{hold} ON p.catalog_item_id=c.id WHERE p.id IN ({keys}) ORDER BY p.id");
        }
        if(tables[0].Count!=ids.Length) throw ResizeConflict();
        writer.Flush();
        stream.FlushFinalBlock();
        return new(ids,orders,sections,tables,Convert.ToHexString(hash.Hash!));
    }

    internal static (long[] Peers,int Gap) ResizeOrder(IReadOnlyDictionary<long,int> orders,
        IReadOnlyDictionary<long,long> sections,long system,IReadOnlySet<long> removed,long first)
    {
        var peers=orders.Keys.Where(id=>sections[id]==system).OrderBy(id=>orders[id]).ThenBy(id=>id).ToArray();
        var index=Array.IndexOf(peers,first);
        if(sections[first]==system && (index<0 || !removed.Contains(first))) throw ResizeConflict();
        return (peers.Where(id=>!removed.Contains(id)).ToArray(),peers.Take(Math.Max(index,0)).Count(id=>!removed.Contains(id)));
    }

    internal static void RequireResizeOrder(IReadOnlyDictionary<long,int> orders,IReadOnlyDictionary<long,long> sections,
        long[] systems,IReadOnlySet<long> removed,long first,long[] made,IReadOnlyDictionary<long,int> actual,
        IReadOnlyDictionary<long,long> membership)
    {
        if(actual.Count!=orders.Count-removed.Count+made.Length || made.Any(orders.ContainsKey)) throw ResizeConflict();
        foreach(var system in systems)
        {
            var (peers,gap)=ResizeOrder(orders,sections,system,removed,first);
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
        if(previous is {} history)
            RequireResizeReceipt(conn,tx,history,source,default,plan.Restore!.Ids);
        else if(ReadResize(conn,tx,original,plan.Systems,source.Ids,[],default).Digest!=source.Digest)
            throw ResizeConflict();
        using(var slot=new SqlCommand(SqlWriteGeneratedIds.RequireFixtureColumnSql,conn,tx)) slot.ExecuteNonQuery();
        if(plan.Restore==null && !ResizeCatalog(conn,tx,plan.Input,default,true).SequenceEqual(plan.Catalog))
            throw ResizeConflict();
        SqlServerDatabase.DeleteReplaced(conn,tx,contract,source.Ids);
        long[] made;
        if(plan.Restore is {} restore)
        {
            made=restore.Ids;
            for(var i=0;i<ResizeTables.Length;i++)
                SqlServerUndo.InsertRows(conn,tx,ResizeTables[i],restore.Tables[i]);
            foreach(var system in plan.Systems)
                SqlServerDatabase.WritePositionOrderIds(conn,tx,system,
                    restore.Sections.Where(pair=>pair.Value==system).Select(pair=>pair.Key).ToArray(),exact:restore.Orders);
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
        var result=ReadResize(conn,tx,original,plan.Systems,made,source.Ids,default);
        if(plan.Restore is {} expected)
        {
            if(result.Digest!=expected.Digest) throw ResizeConflict();
        }
        else
        {
            if(made.Length!=plan.Input.Length || result.Tables.Skip(1).Any(t=>t.Count!=0)) throw ResizeConflict();
            RequireResizeOrder(source.Orders,source.Sections,plan.Systems,selectedIds,selected[0],made,result.Orders,result.Sections);
        }
        var marker=SqlActLifecycleCommand.CreationMarker(Intent.OperationId);
        SqlServerDatabase.LogPositionChanges(conn,tx,contract,original.Owner.ObjectId,"delete",source.Ids.Select(id=>(id,marker)));
        SqlServerDatabase.LogPositionChanges(conn,tx,contract,original.Owner.ObjectId,"create",made.Select(id=>(id,marker)));
        var payload=EncodeResizeProof(Intent,Nonce,made,result.Digest);
        var receipt=new SqlWriteReceipt(Intent,Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=payload};
        SqlWriteReceiptStore.Record(conn,tx,Intent,receipt);
        RequireResizeReceipt(conn,tx,new(Intent),result,default);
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
        var length=SqlWriteGeneratedIds.PayloadBytes(state.Ids.Length);
        var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,request,length+32,ct)??throw ResizeConflict();
        VerifyResizeProof(bytes,request,Nonce,state.Ids,state.Digest);
        RequireExcelReplacementSections(conn,tx,ct);
        if(ReadResize(conn,tx,original,resize!.Systems,state.Ids,absent??resize.Source.Ids,ct).Digest!=state.Digest)
            throw ResizeConflict();
    }
}
