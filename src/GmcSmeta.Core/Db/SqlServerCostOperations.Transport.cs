using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostOperations
{
    public sealed record SupplierCost(string Name, decimal Total, int Rows, int Missing, bool None);

    /// <summary>
    /// Python procurement.supplier_cost_sums, one SQL read of a contract (no N+1).
    /// Include components and out-of-KP purchased material; exclude installation rows.
    /// </summary>
    public static IReadOnlyList<SupplierCost> SupplierCosts(string connectionString, int contractId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return ReadSupplierCosts(conn, null, contractId, false, default);
    }

    // Only the transport calculator needs this aggregate. Use the same
    // calculation as the legacy dialog, with a transaction-owned range fence
    // for the calculated write (not for ordinary article edits or read-only UI).
    internal static IReadOnlyList<SupplierCost> ReadSupplierCosts(SqlConnection conn, SqlTransaction? tx,
        long contractId, bool lockForWrite, CancellationToken token)
    {
        if (lockForWrite && tx is null)
            throw new InvalidOperationException("Transport supplier proof requires a transaction.");
        var hint = lockForWrite ? " WITH (HOLDLOCK)" : "";
        using var cmd = new SqlCommand(
            "SELECT p.name, par.name, p.qty, p.purchase_price, pr.cost_price, sup.name, " +
            "p.price, p.out_of_kp " +
            "FROM dbo.positions p" + hint + " JOIN dbo.systems sy" + hint + " ON sy.id=p.system_id " +
            "LEFT JOIN dbo.positions par" + hint + " ON par.id=p.parent_id " +
            "LEFT JOIN dbo.procurement pr" + hint + " ON pr.position_id=p.id " +
            "LEFT JOIN dbo.suppliers sup" + hint + " ON sup.id=pr.supplier_id " +
            "WHERE sy.contract_id=@contract ORDER BY p.id", conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        var states = new Dictionary<string, (double Total, int Rows, int Missing)>(
            StringComparer.Ordinal);
        token.ThrowIfCancellationRequested();
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var name = r.IsDBNull(0) ? "" : r.GetString(0);
            var parent = r.IsDBNull(1) ? null : r.GetString(1);
            if (EstimateStatistics.IsWorkName(name) ||
                (parent is not null && EstimateStatistics.IsWorkName(parent)))
                continue;
            double Number(int i) => r.IsDBNull(i) ? 0d :
                Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture);
            var supplier = r.IsDBNull(5) ? "" : r.GetString(5).Trim();
            var current = states.GetValueOrDefault(supplier);
            var hasFact = !r.IsDBNull(4);
            var hasPlan = !r.IsDBNull(3);
            var qty = Number(2);
            if (hasFact || hasPlan)
                current = (current.Total + qty * (hasFact ? Number(4) : Number(3)),
                    current.Rows + 1, current.Missing);
            else if (parent is null && (r.IsDBNull(7) || !Convert.ToBoolean(r.GetValue(7), CultureInfo.InvariantCulture)) && qty * Number(6) != 0d)
                current = (current.Total, current.Rows, current.Missing + 1);
            states[supplier] = current;
        }
        return states
            .Where(x => x.Value.Rows != 0 || x.Value.Missing != 0)
            .Select(x => new SupplierCost(
                x.Key.Length == 0 ? "Поставщик не указан" : x.Key,
                (decimal)FinanceReader.PythonRound(x.Value.Total, 2),
                x.Value.Rows, x.Value.Missing, x.Key.Length == 0))
            .OrderBy(x => x.None ? 1 : 0).ThenByDescending(x => x.Total)
            .ThenBy(x => x.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(x => x.Name, StringComparer.Ordinal).ToList();
    }

    internal static string SupplierCostsFingerprint(IReadOnlyList<SupplierCost> costs) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(costs)));
}
