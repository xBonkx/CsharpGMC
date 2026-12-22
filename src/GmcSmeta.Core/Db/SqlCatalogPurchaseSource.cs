using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The legacy fill chooses the newest POSITION with retail > 0, not the newest
// nonblank purchase or a price_history row. Keep the entire bounded SKU range:
// a newly inserted/retagged row, an earlier donor or a changed retail qualifies.
internal sealed class SqlCatalogPurchaseSource
{
    internal sealed record Row(long Id,long System,long? Sku,double? Purchase,bool Included,bool Plain);
    internal sealed record Candidate(long Sku,long Id,long System,double? Retail,double? Purchase);
    internal readonly long Owner;
    private readonly Row[] rows;
    private readonly Candidate[] history;
    internal SqlCatalogPurchaseSource(long owner,IEnumerable<Row> members,IEnumerable<Candidate> candidates)
    {
        Owner=owner; rows=members.OrderBy(r=>r.Id).ToArray();
        history=candidates.OrderBy(r=>r.Sku).ThenBy(r=>r.Id).ToArray();
        if (owner<=0 || rows.Length>SqlCatalogFillWorkSource.MaxRows || rows.Select(r=>r.Id).Distinct().Count()!=rows.Length ||
            rows.Any(r=>r.Id<=0 || r.System<=0 || r.Sku is <=0) || history.Length>SqlCatalogFillWorkRanges.MaxHistoryTotal ||
            history.Select(r=>r.Id).Distinct().Count()!=history.Length || history.Any(r=>r.Id<=0 || r.System<=0 || r.Sku<=0) ||
            history.GroupBy(r=>r.Sku).Any(g=>g.Count()>SqlCatalogFillWorkRanges.MaxHistoryPerKey))
            throw new SqlWriteDependencyException("Для закупа нужен полный ограниченный состав строк и истории справочника.");
    }

    internal Dictionary<long,double> Choices()
    {
        var latest=history.Where(r=>r.Retail is >0d).GroupBy(r=>r.Sku).ToDictionary(g=>g.Key,g=>g.Last());
        var result=new Dictionary<long,double>();
        foreach (var row in rows)
        {
            if (!row.Included || row.Purchase.HasValue || row.Sku is not long sku || !latest.TryGetValue(sku,out var donor) ||
                donor.Purchase is not double purchase || purchase==0d) continue;
            if (!row.Plain || !double.IsFinite(purchase) || purchase<0d || result.Count>=SqlCatalogFillWorkSource.MaxTargets)
                throw new SqlWriteDependencyException("Не все пустые цены можно заполнить безопасно; ничего не изменено.");
            // Legacy converts the native float to decimal and back before writing.
            result.Add(row.Id,(double)Convert.ToDecimal(purchase));
        }
        return result;
    }

    internal string Evidence(IReadOnlySet<long> own) => SqlWriteFingerprint.ComputeEvidence(w=>
    {
        void Value(object? v)=>SqlWriteBinaryCodec.Scalar(w,SqlWriteValue.From(v));
        w.Write(Owner); w.Write(rows.Length);
        foreach (var r in rows) { w.Write(r.Id); w.Write(r.System); Value(r.Sku); Value(own.Contains(r.Id)?null:r.Purchase); w.Write(r.Included); w.Write(r.Plain); }
        w.Write(history.Length);
        foreach (var r in history) { w.Write(r.Sku); w.Write(r.Id); w.Write(r.System); Value(r.Retail); Value(own.Contains(r.Id)?null:r.Purchase); }
    });

    internal static readonly string IndexSql=SqlCatalogFillWorkRanges.IndexProofSql
        .Replace("(5,N'dbo.procurement',N'position_id')","(5,N'dbo.procurement',N'position_id'),(6,N'dbo.positions',N'parent_id'),"+
            "(7,N'dbo.positions',N'stage_src'),(8,N'dbo.shipment_lines',N'position_id'),(9,N'dbo.movements',N'position_id'),"+
            "(10,N'dbo.contracts',N'id'),(11,N'dbo.objects',N'id'),(12,N'dbo.positions',N'id')",StringComparison.Ordinal)
        .Replace("ORDER BY i.index_id","AND (wanted.slot<10 OR (i.type=1 AND i.is_unique=1 AND c.is_nullable=0 AND NOT EXISTS("+
            "SELECT 1 FROM sys.index_columns more WHERE more.object_id=i.object_id AND more.index_id=i.index_id AND more.key_ordinal>1))) ORDER BY i.index_id",StringComparison.Ordinal)
        .Replace("AND i.has_filter=0","AND i.allow_row_locks=1 AND EXISTS(SELECT 1 FROM sys.tables st WHERE st.object_id=i.object_id AND st.is_memory_optimized=0) AND i.has_filter=0",StringComparison.Ordinal);

    internal static bool CanSeek(SqlConnection c,SqlTransaction tx,CancellationToken token) =>
        SqlCatalogFillWorkRanges.IndexNames(c,tx,IndexSql,token).Count==12;

    internal static string HistorySql(string index,int count,bool hold) => $"""
        SELECT TOP(@take) wanted.id,h.id,h.system_id,h.price,h.purchase_price
        FROM (VALUES {SqlCatalogFillWorkRanges.Values(count)}) AS wanted(id)
        CROSS APPLY(SELECT TOP(@each) p.id,p.system_id,p.price,p.purchase_price FROM dbo.positions AS p
            {SqlCatalogFillWorkRanges.Seek(index,"catalog_item_id",hold)} WHERE p.catalog_item_id=wanted.id) AS h;
        """;

    internal static SqlCatalogPurchaseSource Read(SqlConnection c,SqlTransaction tx,long owner,IReadOnlySet<long>? own,CancellationToken token)
    {
        var hold=own is not null;
        if (tx.IsolationLevel!=(hold?IsolationLevel.ReadCommitted:IsolationLevel.Snapshot) ||
            own is { Count: <1 or >SqlCatalogFillWorkSource.MaxTargets })
            throw new SqlWriteDependencyException("Нет полного снимка закупа или списка подтверждённых пустых цен.");
        var indexes=SqlCatalogFillWorkRanges.IndexNames(c,tx,IndexSql,token);
        if (indexes.Count!=12) throw new SqlWriteDependencyException("Нет подходящих ведущих индексов строк справочника и связей закупа.");
        string Seek(int n,string key)=>SqlCatalogFillWorkRanges.Seek(indexes[n],key,hold);
        if (own is not null)
        {
            // A covered secondary index may not lock the actual formulas/locked
            // data row. Require the exact clustered ID access before graph CAS.
            var targetIds=own.Order().ToArray();
            using var lockRows=new SqlCommand($"""
                SELECT c.id FROM dbo.contracts c {Seek(10,"id")}
                INNER LOOP JOIN dbo.objects o {Seek(11,"id")} ON o.id=c.object_id
                WHERE c.id=@owner AND ISNULL(c.locked,0)=0 AND o.archived=0;
                SELECT p.id FROM (VALUES {SqlCatalogFillWorkRanges.Values(targetIds.Length)}) AS t(id)
                INNER LOOP JOIN dbo.positions p {Seek(12,"id")} ON p.id=t.id;
                """,c,tx);
            lockRows.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner;
            SqlCatalogFillWorkRanges.BindKeys(lockRows,targetIds);
            using var cancel=SqlReadCancellation.Register(lockRows,token); using var locked=SqlReadCancellation.ExecuteReader(lockRows,token);
            if (!locked.Read() || locked.GetInt64(0)!=owner || locked.Read() || !locked.NextResult())
                throw new SqlWriteDependencyException("Владелец, архив или подпись изменились.");
            var ids=new HashSet<long>(); while (locked.Read()) ids.Add(locked.GetInt64(0));
            if (!ids.SetEquals(own)) throw new SqlWriteDependencyException("Изменился состав адресных пустых цен.");
        }
        const string emptyObject="{}";
        var members=new List<Row>();
        using (var q=new SqlCommand($"""
            DECLARE @systems TABLE(id bigint PRIMARY KEY);
            INSERT @systems SELECT TOP(@take) id FROM dbo.systems {Seek(1,"contract_id")} WHERE contract_id=@owner;
            IF @@ROWCOUNT>=@take THROW 51064,N'Слишком много разделов для безопасного заполнения закупа.',1;
            SELECT TOP(@take) p.id,p.system_id,p.catalog_item_id,p.purchase_price,CONVERT(bit,CASE WHEN ISNULL(p.out_of_kp,0)=0 THEN 1 ELSE 0 END),
                CONVERT(bit,CASE WHEN p.parent_id IS NULL AND p.stage_src IS NULL AND
                (p.extra_json IS NULL OR DATALENGTH(p.extra_json)=0 OR (DATALENGTH(p.extra_json)=4 AND p.extra_json=N'{emptyObject}')) THEN 1 ELSE 0 END)
            FROM @systems s INNER LOOP JOIN dbo.positions p {Seek(2,"system_id")} ON p.system_id=s.id;
            """,c,tx))
        {
            q.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner;
            q.Parameters.Add("@take",SqlDbType.Int).Value=SqlCatalogFillWorkSource.MaxRows+1;
            using var cancel=SqlReadCancellation.Register(q,token); using var r=SqlReadCancellation.ExecuteReader(q,token);
            while (r.Read()) members.Add(new(r.GetInt64(0),r.GetInt64(1),r.IsDBNull(2)?null:r.GetInt64(2),
                r.IsDBNull(3)?null:r.GetDouble(3),r.GetBoolean(4),r.GetBoolean(5)));
        }
        var keys=members.Where(r=>r.Included && (r.Purchase is null || own?.Contains(r.Id)==true) && r.Sku.HasValue)
            .Select(r=>r.Sku!.Value).Distinct().Order().ToArray();
        if (members.Count>SqlCatalogFillWorkSource.MaxRows || keys.Length>SqlCatalogFillWorkRanges.MaxCatalogKeys)
            throw new SqlWriteDependencyException("Состав пустых цен слишком велик для адресного заполнения.");
        var candidates=new List<Candidate>();
        if (keys.Length>0)
        {
            using var q=new SqlCommand(HistorySql(indexes[3],keys.Length,hold),c,tx);
            SqlCatalogFillWorkRanges.BindKeys(q,keys);
            q.Parameters.Add("@take",SqlDbType.Int).Value=SqlCatalogFillWorkRanges.MaxHistoryTotal+1;
            q.Parameters.Add("@each",SqlDbType.Int).Value=SqlCatalogFillWorkRanges.MaxHistoryPerKey+1;
            using var cancel=SqlReadCancellation.Register(q,token); using var r=SqlReadCancellation.ExecuteReader(q,token);
            while (r.Read()) candidates.Add(new(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.IsDBNull(3)?null:r.GetDouble(3),r.IsDBNull(4)?null:r.GetDouble(4)));
        }
        var source=new SqlCatalogPurchaseSource(owner,members,candidates);
        var targets=(own?.AsEnumerable()??source.Choices().Keys).Order().ToArray();
        if (targets.Length!=0)
        {
            // Keep each empty incoming equality range even when the owner has no such rows yet.
            string Linked(int n,string table,string key)=>$"EXISTS(SELECT 1 FROM dbo.{table} AS l {Seek(n,key)} WHERE l.{key}=t.id)";
            var any=string.Join(" OR ",new[]{Linked(4,"act_lines","position_id"),Linked(5,"procurement","position_id"),
                Linked(6,"positions","parent_id"),Linked(7,"positions","stage_src"),Linked(8,"shipment_lines","position_id"),Linked(9,"movements","position_id")});
            using var q=new SqlCommand($"SELECT TOP(1) t.id FROM (VALUES {SqlCatalogFillWorkRanges.Values(targets.Length)}) AS t(id) WHERE {any};",c,tx);
            SqlCatalogFillWorkRanges.BindKeys(q,targets); using var cancel=SqlReadCancellation.Register(q,token);
            if (SqlReadCancellation.Scalar(q,token) is not null) throw new SqlWriteDependencyException("Пустая цена связана с закупкой, комплектующими, движением, КС или этапом. Ничего не изменено.");
        }
        return source;
    }
}
