using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Never fall back to a scan in the scoped branch: these are exact native key ranges,
// including the empty ranges for new catalog candidates and new act associations.
internal static class SqlCatalogFillWorkRanges
{
    internal const int MaxCatalogKeys = 128;
    internal const int MaxHistoryPerKey = 256;
    internal const int MaxHistoryTotal = 2048;

    internal sealed record Indexes(string Systems, string Positions, string Catalog, string Acts, string Procurement);
    // Only compile-time table/column pairs are used to construct these probes.
    internal static readonly string IndexProofSql = BuildIndexProof(purchase: false);
    internal static string BuildIndexProof(bool purchase) =>
        BuildIndexProof(purchase ? SqlCatalogPurchaseIndexes.Ranges : SqlCatalogPurchaseIndexes.Ranges.Take(5),
            requireRowLocks:purchase, requirePhysicalTail:purchase);

    // Reuse the native leading-range proof outside catalog pricing too.
    // The supplied pairs are fixed domain constants, never UI/SQL identifiers.
    internal static string BuildLeadingRangeProof(IReadOnlyList<(string Table,string Key)> ranges)=>
        BuildIndexProof(ranges,requireRowLocks:true,requirePhysicalTail:false);

    internal static string BuildLeadingGuidRangeProof(IReadOnlyList<(string Table,string Key)> ranges)=>
        BuildIndexProof(ranges,requireRowLocks:true,requirePhysicalTail:false,guidKey:true);

    private static string BuildIndexProof(IEnumerable<(string Table,string Key)> ranges,
        bool requireRowLocks,bool requirePhysicalTail,bool guidKey=false)
    {
        var nativeType=guidKey ? "uniqueidentifier" : "bigint";
        var nativeLength=guidKey ? 16 : 8;
        var notNullable=guidKey ? " AND c.is_nullable=0" : "";
        var values = string.Join(",", ranges.Select((r,i) => $"({i+1},N'dbo.{r.Table}',N'{r.Key}')"));
        var physical = requireRowLocks ? """
                AND i.allow_row_locks=1 AND EXISTS(SELECT 1 FROM sys.tables st
                    WHERE st.object_id=i.object_id AND st.is_memory_optimized=0)
            """ : "";
        if(requirePhysicalTail) physical+="\n"+"""
                AND (wanted.slot<10 OR (i.type=1 AND i.is_unique=1 AND c.is_nullable=0 AND NOT EXISTS(
                    SELECT 1 FROM sys.index_columns more WHERE more.object_id=i.object_id
                    AND more.index_id=i.index_id AND more.key_ordinal>1)))
            """;
        return $"""
        SELECT wanted.slot,found.name
        FROM (VALUES {values}) AS wanted(slot,table_name,column_name)
        CROSS APPLY (
            SELECT TOP(1) i.name FROM sys.indexes AS i
            JOIN sys.index_columns AS k ON k.object_id=i.object_id AND k.index_id=i.index_id
                AND k.key_ordinal=1 AND k.is_included_column=0
            JOIN sys.columns AS c ON c.object_id=k.object_id AND c.column_id=k.column_id
            WHERE i.object_id=OBJECT_ID(wanted.table_name,N'U') AND i.type IN(1,2)
                AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
                AND c.name=wanted.column_name AND c.system_type_id=TYPE_ID(N'{nativeType}')
                AND c.user_type_id=c.system_type_id AND c.max_length={nativeLength} AND c.is_computed=0{notNullable}
            {physical}
            ORDER BY i.index_id
        ) AS found;
        """;
    }

    private static Indexes Prove(SqlConnection connection, SqlTransaction transaction)
    {
        var result = IndexNames(connection,transaction,IndexProofSql,default);
        if (!result.TryGetValue(1, out var systems) || !result.TryGetValue(2, out var positions) ||
            !result.TryGetValue(3, out var catalog) || !result.TryGetValue(4, out var acts) ||
            !result.TryGetValue(5, out var procurement))
            throw new SqlWriteDependencyException("Для заполнения цен нет подходящих индексов сметы, справочника, закупок или КС.");
        return new(systems, positions, catalog, acts, procurement);
    }

    internal static Dictionary<int,string> IndexNames(SqlConnection connection, SqlTransaction transaction,
        string proofSql,CancellationToken token)
    {
        using var select = new SqlCommand(proofSql,connection,transaction);
        using var cancel = SqlReadCancellation.Register(select,token);
        using var r = SqlReadCancellation.ExecuteReader(select,token);
        var names = new Dictionary<int,string>();
        while (r.Read()) names.Add(r.GetInt32(0),r.GetString(1));
        return names;
    }

    internal static string Seek(string index, string key, bool hold)
    {
        if (index.Length is < 1 or > 128) throw new InvalidDataException("Invalid range index name.");
        return $"WITH ({(hold ? "HOLDLOCK,ROWLOCK," : "")}FORCESEEK ([{index.Replace("]", "]]", StringComparison.Ordinal)}] ({key})))";
    }

    internal static string PositionSql(Indexes indexes, bool hold) => $"""
        DECLARE @systems TABLE(id bigint PRIMARY KEY, system_name nvarchar(max), display_order bigint);
        INSERT @systems SELECT TOP(@take) sy.id,sy.name,sy.[order]
            FROM dbo.systems AS sy {Seek(indexes.Systems, "contract_id", hold)} WHERE sy.contract_id=@owner;
        IF @@ROWCOUNT >= @take THROW 51064,N'Слишком много систем для заполнения цен работ.',1;
        WITH bounded AS (
            SELECT TOP(@take) p.id,p.name,p.unit,p.catalog_item_id,p.work_price,p.parent_id,p.out_of_kp,
                sy.system_name,sy.display_order,sy.id AS system_id,p.[order] AS position_order
            FROM @systems AS sy INNER LOOP JOIN dbo.positions AS p {Seek(indexes.Positions, "system_id", hold)}
                ON p.system_id=sy.id
        )
        SELECT id,name,unit,catalog_item_id,work_price,parent_id,out_of_kp,system_name
        FROM bounded ORDER BY display_order,system_id,position_order,id;
        """;

    internal static string Values(int count) => string.Join(",", Enumerable.Range(0, count).Select(i => "(@id" + i + ")"));

    internal static string CatalogSql(Indexes indexes, int count, bool hold) => $"""
        SELECT TOP(@totalTake) wanted.id,h.id,h.work_price
        FROM (VALUES {Values(count)}) AS wanted(id)
        CROSS APPLY (
            SELECT TOP(@keyTake) p.id,p.work_price
            FROM dbo.positions AS p {Seek(indexes.Catalog, "catalog_item_id", hold)}
            WHERE p.catalog_item_id=wanted.id
        ) AS h;
        """;

    internal static string ActSql(Indexes indexes, int count) => $"""
        SELECT TOP(1) linked.id FROM (VALUES {Values(count)}) AS wanted(id)
        CROSS APPLY (
            SELECT TOP(1) a.id FROM dbo.act_lines AS a {Seek(indexes.Acts, "position_id", true)} WHERE a.position_id=wanted.id
        ) AS linked;
        """;

    internal static string ProcurementSql(Indexes indexes, int count) => $"""
        SELECT TOP(1) linked.id FROM (VALUES {Values(count)}) AS wanted(id)
        CROSS APPLY (
            SELECT TOP(1) p.id FROM dbo.procurement AS p {Seek(indexes.Procurement, "position_id", true)} WHERE p.position_id=wanted.id
        ) AS linked;
        """;

    internal static long[] NeededCatalogKeys(IEnumerable<FillWorkRatePlan.Row> rows, IReadOnlySet<long> ownBlanks)
    {
        var image = rows.ToArray();
        var documentDonors = image.Where(r => !ownBlanks.Contains(r.Id) && (r.Work ?? 0d) != 0d)
            .Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        return image.Where(r => r.IsEstimateLine && (ownBlanks.Contains(r.Id) || r.Work is null) &&
                !documentDonors.Contains(r.Key) && r.CatalogId.HasValue)
            .Select(r => r.CatalogId!.Value).Distinct().Order().ToArray();
    }

    internal sealed class Winners(IReadOnlySet<long> ownBlanks)
    {
        private int total;
        private readonly Dictionary<long, int> counts = [];
        internal Dictionary<long, FillWorkRatePlan.Source> Latest { get; } = [];

        internal void Observe(long catalog, long position, double? work)
        {
            // TOP precedes reading price or excluding our own targets: a saturated
            // unordered sample cannot prove what the true latest positive donor is.
            var count = counts.GetValueOrDefault(catalog) + 1;
            if (++total > MaxHistoryTotal || count > MaxHistoryPerKey)
                throw new SqlWriteDependencyException("История цен справочника слишком велика для безопасного заполнения.");
            counts[catalog] = count;
            if (work is not > 0d || ownBlanks.Contains(position)) return;
            if (!Latest.TryGetValue(catalog, out var previous) || position > previous.PositionId)
                Latest[catalog] = new(position, work.Value);
        }
    }

    internal static SqlCatalogFillWorkSource Read(SqlConnection conn, SqlTransaction tx, long owner, IReadOnlyList<long>? blanks)
    {
        var hold = blanks is not null;
        if ((!hold && tx.IsolationLevel != IsolationLevel.Snapshot) ||
            (hold && (tx.IsolationLevel != IsolationLevel.ReadCommitted ||
                blanks!.Count is < 1 or > SqlCatalogFillWorkSource.MaxTargets ||
                blanks.Any(id => id <= 0) || blanks.Distinct().Count() != blanks.Count)))
            throw new SqlWriteDependencyException("Для заполнения не подтверждён снимок или список строк.");
        try
        {
            var indexes = Prove(conn, tx);
            var positions = new List<FillWorkRatePlan.Row>();
            using (var read = new SqlCommand(PositionSql(indexes, hold), conn, tx))
            {
                read.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner;
                read.Parameters.Add("@take", SqlDbType.Int).Value = SqlCatalogFillWorkSource.MaxRows + 1;
                using var r = read.ExecuteReader();
                while (r.Read())
                {
                    if (positions.Count == SqlCatalogFillWorkSource.MaxRows)
                        throw new SqlWriteDependencyException("Смета слишком велика для безопасного заполнения цен работ.");
                    var name = r.IsDBNull(1) ? "" : r.GetString(1);
                    positions.Add(new(SqlInteger.ReadInt64(r, 0), Catalog.Key(name, r.IsDBNull(2) ? "" : r.GetString(2)),
                        r.IsDBNull(3) ? null : SqlInteger.ReadInt64(r, 3), r.IsDBNull(4) ? null : r.GetDouble(4),
                        SqlCatalogFillWorkSource.IsEstimateLine(r), r.IsDBNull(7) ? "" : r.GetString(7), name));
                }
            }

            var own = blanks?.ToHashSet() ?? [];
            var keys = NeededCatalogKeys(positions, own);
            if (keys.Length > MaxCatalogKeys)
                throw new SqlWriteDependencyException("В смете слишком много позиций справочника для безопасного заполнения.");
            var donors = new Winners(own);
            if (keys.Length > 0)
            {
                using var history = new SqlCommand(CatalogSql(indexes, keys.Length, hold), conn, tx);
                BindKeys(history, keys);
                history.Parameters.Add("@keyTake", SqlDbType.Int).Value = MaxHistoryPerKey + 1;
                history.Parameters.Add("@totalTake", SqlDbType.Int).Value = MaxHistoryTotal + 1;
                using var r = history.ExecuteReader();
                while (r.Read()) donors.Observe(SqlInteger.ReadInt64(r, 0), SqlInteger.ReadInt64(r, 1),
                    r.IsDBNull(2) ? null : r.GetDouble(2));
            }

            if (blanks is not null)
            {
                using var links = new SqlCommand(ActSql(indexes, blanks.Count), conn, tx);
                BindKeys(links, blanks);
                if (links.ExecuteScalar() is not null)
                    throw new SqlWriteDependencyException("В пустой строке есть связь с КС. Заполнение цен отменено.");
                // An invoice or procurement link is not part of this writer's
                // graph. Prove native absence on each target; a late INSERT
                // or in-transaction trigger must not pass the terminal proof.
                using var procurement = new SqlCommand(ProcurementSql(indexes, blanks.Count), conn, tx);
                BindKeys(procurement, blanks);
                if (procurement.ExecuteScalar() is not null)
                    throw new SqlWriteDependencyException("В пустой строке есть запись закупки. Цены не изменены.");
            }
            return new(owner, positions, donors.Latest);
        }
        catch (SqlException error) when (error.Number is 8622 or 308 or 51064)
        {
            throw new SqlWriteDependencyException("Не подтверждён ограниченный поиск строк для заполнения цен. Ничего не изменено.");
        }
    }

    internal static void BindKeys(SqlCommand command, IReadOnlyList<long> keys)
    {
        for (var i = 0; i < keys.Count; i++)
            command.Parameters.Add("@id" + i, SqlDbType.BigInt).Value = keys[i];
    }
}
