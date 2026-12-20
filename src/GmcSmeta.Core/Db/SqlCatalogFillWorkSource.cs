using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Capture the same ordering and latest-positive rule as the legacy fill, not a supplied amount.
// The original blank targets are excluded from donor checks during forward, Undo and Redo.
internal sealed record SqlCatalogFillWorkSource(long OwnerId, IReadOnlyList<FillWorkRatePlan.Row> Rows,
    IReadOnlyDictionary<long, FillWorkRatePlan.Source> Latest)
{
    internal const int MaxRows = 1024;
    internal const int MaxTargets = 32;

    // Match WriteFillWorkRow: a root line with ISNULL(out_of_kp, 0) = 0.
    internal static bool IsEstimateLine(IDataRecord row) =>
        row.IsDBNull(5) && (row.IsDBNull(6) || !SqlFlag.Read(row, 6));

    internal static SqlCatalogFillWorkSource Read(SqlConnection conn, SqlTransaction tx, long owner,
        IReadOnlyList<long>? blanks = null, bool legacy = false)
    {
        if (!legacy) return SqlCatalogFillWorkRanges.Read(conn, tx, owner, blanks);
        using var select = new SqlCommand("""
            SELECT p.id,p.name,p.unit,p.catalog_item_id,p.work_price,p.parent_id,p.out_of_kp,sy.name
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@owner
            ORDER BY sy.[order],sy.id,p.[order],p.id;

            WITH wanted AS (
                SELECT DISTINCT p.catalog_item_id FROM dbo.positions p
                JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@owner AND p.catalog_item_id IS NOT NULL
            ), latest AS (
                SELECT p.catalog_item_id,MAX(p.id) AS position_id
                FROM dbo.positions p JOIN wanted w ON w.catalog_item_id=p.catalog_item_id
                WHERE p.work_price>0 GROUP BY p.catalog_item_id
            )
            SELECT l.catalog_item_id,p.id,p.work_price
            FROM latest l JOIN dbo.positions p ON p.id=l.position_id;
            """, conn, tx);
        select.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner;
        var rows = new List<FillWorkRatePlan.Row>();
        using var r = select.ExecuteReader();
        double Work(int ordinal) => Convert.ToDouble(r.GetValue(ordinal), CultureInfo.InvariantCulture);
        while (r.Read())
        {
            var name = r.IsDBNull(1) ? "" : r.GetString(1);
            rows.Add(new(SqlInteger.ReadInt64(r, 0), Catalog.Key(name, r.IsDBNull(2) ? "" : r.GetString(2)),
                r.IsDBNull(3) ? null : SqlInteger.ReadInt64(r, 3), r.IsDBNull(4) ? null : Work(4),
                IsEstimateLine(r),
                r.IsDBNull(7) ? "" : r.GetString(7), name));
        }
        if (!r.NextResult()) throw new SqlWriteDependencyException("Не прочитаны цены из справочника.");
        var latest = new Dictionary<long, FillWorkRatePlan.Source>();
        while (r.Read())
            latest.Add(SqlInteger.ReadInt64(r, 0), new(SqlInteger.ReadInt64(r, 1), Work(2)));
        if (r.NextResult()) throw new SqlWriteDependencyException("Лишний результат чтения цен из справочника.");
        return new(owner, rows, latest);
    }

    internal string Evidence(IReadOnlySet<long> blanks) => SqlWriteFingerprint.ComputeEvidence(writer =>
    {
        writer.Write(OwnerId);
        writer.Write(Rows.Count);
        foreach (var row in Rows)
        {
            writer.Write(row.Id);
            SqlWriteBinaryCodec.Text(writer, row.Key);
            SqlWriteBinaryCodec.Text(writer, row.SystemName);
            SqlWriteBinaryCodec.Text(writer, row.PositionName);
            SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(row.CatalogId));
            writer.Write(row.IsEstimateLine);
            SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(blanks.Contains(row.Id) ? null : row.Work));
        }
        writer.Write(Latest.Count);
        foreach (var (id, donor) in Latest.OrderBy(p => p.Key))
        {
            writer.Write(id);
            writer.Write(donor.PositionId);
            writer.Write(BitConverter.DoubleToInt64Bits(donor.Work));
        }
    });
}
