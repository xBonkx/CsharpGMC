using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerRateTransfer
{
    private const string RateRangeHint = " WITH (ROWLOCK,HOLDLOCK,FORCESEEK)";

    // Fixed SELECT templates only; no fallback to a scan or the legacy writer.
    // HOLDLOCK keeps the empty matching/protection ranges through COMMIT.
    internal static string HoldRateTables(string sql) =>
        System.Text.RegularExpressions.Regex.Replace(sql,
            @"\b(?:FROM|JOIN)\s+dbo\.\w+(?:\s+(?:AS\s+)?(?:rootSystem|stageSystem|stageDoc|allocated|src|sy|sp|pr|child|sl|m|al|a|c|o|p|km|map|t)(?=\s|$|\)))?",
            "$0" + RateRangeHint);

    // FORCESEEK alone does not establish a native leading range. Require the
    // exact business access paths before any locked reads, including absences.
    internal const string OwnedRateIndexedRangesSql = """
        SELECT TOP(1) CONCAT(N'dbo.',w.tbl,N'.',w.col) FROM (VALUES
            (N'contracts',N'id',127,1),(N'objects',N'id',127,1),
            (N'systems',N'id',127,1),(N'systems',N'contract_id',127,0),
            (N'positions',N'id',127,1),(N'positions',N'system_id',127,0),(N'positions',N'stage_src',127,0),
            (N'acts',N'id',127,1),(N'act_lines',N'position_id',127,0),
            (N'procurement',N'position_id',127,1),
            (N'tags',N'key',231,1),(N'meta',N'key',231,1),(N'agreement_migration_links',N'document_id',127,1)
        ) w(tbl,col,type_id,needs_unique) WHERE NOT EXISTS(
            SELECT 1 FROM sys.tables t
            JOIN sys.indexes i ON i.object_id=t.object_id
            JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
            JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
            WHERE t.object_id=OBJECT_ID(N'dbo.'+w.tbl,N'U') AND t.is_memory_optimized=0
              AND i.type IN(1,2) AND i.is_disabled=0 AND i.is_hypothetical=0
              AND i.has_filter=0 AND i.allow_row_locks=1 AND k.key_ordinal=1 AND k.is_included_column=0
              AND c.name=w.col AND c.is_computed=0 AND c.user_type_id=c.system_type_id AND c.system_type_id=w.type_id
              AND (w.needs_unique=0 OR (i.is_unique=1 AND i.ignore_dup_key=0 AND c.is_nullable=0 AND NOT EXISTS(
                  SELECT 1 FROM sys.index_columns x
                  WHERE x.object_id=i.object_id AND x.index_id=i.index_id AND x.key_ordinal>1)))
        ) ORDER BY w.tbl,w.col;
        """;

    internal static readonly string PurchaseRateIndexedRangesSql = OwnedRateIndexedRangesSql.Replace(
        "(N'procurement',N'position_id',127,1)", "(N'procurement',N'position_id',127,1)," +
        "(N'suppliers',N'id',127,1),(N'positions',N'parent_id',127,0),(N'movements',N'position_id',127,0),(N'shipment_lines',N'position_id',127,0)",
        StringComparison.Ordinal);

    internal static void RequireOwnedRateIndexedRanges(SqlConnection conn, SqlTransaction tx, CancellationToken token, bool purchase = false)
    {
        using var cmd = new SqlCommand(purchase ? PurchaseRateIndexedRangesSql : OwnedRateIndexedRangesSql, conn, tx) { CommandTimeout = 5 };
        using var cancel = SqlReadCancellation.Register(cmd, token);
        var missing = SqlReadCancellation.Scalar(cmd, token);
        if (missing is not null)
            throw new SqlWriteDependencyException(missing is string key
                ? $"Перенос цены недоступен: нет подходящего ведущего индекса для {key}. Данные не изменены."
                : "Перенос цены недоступен: не удалось подтвердить индексы двух КП. Данные не изменены.");
    }
}
