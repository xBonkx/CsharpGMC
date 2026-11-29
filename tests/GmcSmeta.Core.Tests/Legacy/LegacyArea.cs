using GmcSmeta.Core.Db;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Domain;

/// <summary>Историческая запись площадей и СМР; чистые расчёты остаются в Area.</summary>
internal static class LegacyArea
{
    /// <summary>Лежит ли в базе сводная строка «м²» с этим id.</summary>
    public static bool IsSummary(SqliteConnection conn, long positionId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT extra_json FROM positions WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", positionId);
        var found = cmd.ExecuteScalar();
        return found is string json && Area.IsSummary(json);
    }

    /// <summary>
    /// Строка внутри сводной «м²» изменилась — количество сводной строки следует за ней.
    /// Как area.refresh_summary.
    /// </summary>
    public static void RefreshSummary(SqliteConnection conn, long summaryId)
    {
        if (!IsSummary(conn, summaryId)) return;

        var rows = new List<(string Name, string Unit, double Qty, double? Manual)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT name, unit, qty, area_manual FROM positions WHERE parent_id = $id";
            cmd.Parameters.AddWithValue("$id", summaryId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add((
                    r.IsDBNull(0) ? "" : r.GetString(0),
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    r.IsDBNull(2) ? 0 : r.GetDouble(2),
                    r.IsDBNull(3) ? null : r.GetDouble(3)));
        }
        var total = rows.Sum(x => Area.RowArea(x.Name, x.Unit, x.Qty, x.Manual) ?? 0);
        RowWriter.Update(conn, "positions", summaryId,
            new Dictionary<string, object?> { ["qty"] = Math.Round(total, 3, MidpointRounding.ToEven) });
    }

    /// <summary>SMR «по позициям»: сумма работ строк акта, как acts.sync_work.</summary>
    public static void SyncActSmr(SqliteConnection conn, long actId)
    {
        var total = 0m;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT qty, work_price FROM act_lines WHERE act_id = $id";
            cmd.Parameters.AddWithValue("$id", actId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var qty = r.IsDBNull(0) ? 0m : Money.FromDouble(r.GetDouble(0));
                var work = r.IsDBNull(1) ? 0m : Money.FromDouble(r.GetDouble(1));
                total += Money.Round2(qty * work);
            }
        }
        RowWriter.Update(conn, "acts", actId,
            new Dictionary<string, object?> { ["smr_amount"] = Money.Round2(total) });
    }
}
