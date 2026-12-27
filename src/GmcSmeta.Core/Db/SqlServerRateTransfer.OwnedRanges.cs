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
    internal const string OwnedRateIndexedRangesSql = SqlAdministrativeLeadingRanges.TypedMissingRangeHead + "\n" + """
            (N'contracts',N'id',127,1),(N'objects',N'id',127,1),
            (N'systems',N'id',127,1),(N'systems',N'contract_id',127,0),
            (N'positions',N'id',127,1),(N'positions',N'system_id',127,0),(N'positions',N'stage_src',127,0),
            (N'acts',N'id',127,1),(N'act_lines',N'position_id',127,0),
            (N'procurement',N'position_id',127,1),
            (N'tags',N'key',231,1),(N'meta',N'key',231,1),(N'agreement_migration_links',N'document_id',127,1)
        """ + "\n" + SqlAdministrativeLeadingRanges.TypedMissingRangeKeyProof + "\n" + SqlAdministrativeLeadingRanges.TypedMissingRangeTail;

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
