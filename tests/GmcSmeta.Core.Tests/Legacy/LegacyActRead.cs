using GmcSmeta.Core.Domain;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

// Historical file-backed fixture reader only. Runtime act queries use SQL Server.
internal static class LegacyActRead
{
    public static IReadOnlyList<ActPosition> Positions(SqliteConnection conn, int actId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT al.id,p.name,p.unit,al.qty,al.price,c.form FROM act_lines al " +
            "JOIN positions p ON p.id=al.position_id JOIN acts a ON a.id=al.act_id " +
            "JOIN contracts c ON c.id=a.contract_id WHERE a.id=$id ORDER BY al.id";
        cmd.Parameters.AddWithValue("$id", actId);
        var rules = TagRules.Load(conn);
        using var r = cmd.ExecuteReader();
        var result = new List<ActPosition>();
        while (r.Read())
        {
            var qty = r.IsDBNull(3) ? 0 : r.GetDouble(3);
            var price = r.IsDBNull(4) ? 0 : r.GetDouble(4);
            var amount = rules.Has(r.IsDBNull(5) ? "" : r.GetString(5), "round_rows")
                ? FinanceReader.RoundHalfUp(qty * price) : FinanceReader.PythonRound(qty * price);
            result.Add(new ActPosition(r.GetInt32(0), r.IsDBNull(1) ? "" : r.GetString(1),
                r.IsDBNull(2) ? "" : r.GetString(2), (decimal)qty, (decimal)price, (decimal)amount));
        }
        return result;
    }
}
