using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Revision-fenced read of the entire summary, its identity and
/// dependency flags. The separate Apply partial owns the write transaction.</summary>
public static partial class SqlServerSummaryExcel
{
    public static SummaryRoundTripPlan.Snapshot Capture(string connectionString, int contractId,
        string expectedRevision, CancellationToken token = default)
    {
        if (contractId <= 0 || string.IsNullOrWhiteSpace(expectedRevision))
            throw new ArgumentException("Нет актуального документа и ревизии.");
        using var conn = SqlReadCancellation.Open(connectionString, token);
        var before = SqlReadCancellation.Revision(conn, token);
        if (before != expectedRevision)
            throw new DBConcurrencyException("Сводная изменилась. Обновите документ.");
        SummaryRoundTripPlan.Document document;
        using (var command = new SqlCommand("""
            SELECT c.id,c.object_id,c.created_at,o.name,c.name,c.locked,o.archived,c.stage_of,c.stage_rest,
                   c.transport_cost,c.transport_amount,
                   CASE WHEN EXISTS (SELECT 1 FROM dbo.contracts st WHERE st.stage_of=c.id
                     AND st.stage_sum IS NOT NULL AND ISNULL(st.stage_rest,0)=0) THEN 1 ELSE 0 END
            FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id
            """, conn))
        {
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var cancel = SqlReadCancellation.Register(command, token);
            using var r = SqlReadCancellation.ExecuteReader(command, token);
            if (!r.Read()) throw new DBConcurrencyException("Документ недоступен.");
            string Text(int col) => r.IsDBNull(col) ? "" : r.GetString(col);
            bool Flag(int col) => !r.IsDBNull(col) && Convert.ToBoolean(r.GetValue(col), CultureInfo.InvariantCulture);
            decimal? Number(int col) => r.IsDBNull(col) ? null :
                Money.FromDouble(Convert.ToDouble(r.GetValue(col), CultureInfo.InvariantCulture));
            document = new(new(Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture),
                    r.GetDateTime(2).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture)),
                Text(3) + " · " + Text(4), Flag(5), Flag(6), !r.IsDBNull(7), Flag(8), Flag(11),
                Number(9), Number(10) ?? 0m);
            if (r.Read()) throw new DBConcurrencyException("Повторная запись документа.");
        }

        var summary = SqlServerCostSummary.Summary(conn, contractId, token);
        var dependencies = new Dictionary<long, SummaryRoundTripPlan.Dependencies>();
        using (var command = new SqlCommand("""
            SELECT p.id,
              CASE WHEN EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
                OR EXISTS(SELECT 1 FROM dbo.positions st WHERE st.stage_src=p.id)
                THEN 1 ELSE 0 END,
              CASE WHEN EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)
                THEN 1 ELSE 0 END
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@id AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0
            """, conn))
        {
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var cancel = SqlReadCancellation.Register(command, token);
            using var r = SqlReadCancellation.ExecuteReader(command, token);
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                dependencies.Add(Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                    new(Convert.ToBoolean(r.GetValue(1), CultureInfo.InvariantCulture),
                        Convert.ToBoolean(r.GetValue(2), CultureInfo.InvariantCulture)));
            }
        }
        var after = SqlReadCancellation.Revision(conn, token);
        if (before != after || !summary.Rows.Select(r => r.Id).ToHashSet().SetEquals(dependencies.Keys))
            throw new DBConcurrencyException("Данные изменились во время чтения сводной.");
        token.ThrowIfCancellationRequested();
        return new(document, summary, dependencies, after);
    }

    public static SummaryRoundTripPlan.Preview Preview(string connectionString, int contractId,
        string expectedRevision, SummaryRoundTrip.ReadResult file, CancellationToken token = default)
    {
        var snapshot = Capture(connectionString, contractId, expectedRevision, token);
        token.ThrowIfCancellationRequested();
        return SummaryRoundTripPlan.Build(snapshot, file);
    }
}
