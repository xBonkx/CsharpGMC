using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerActs
{
    public sealed record SummarySystem(long SystemId, string Name, bool IsSub, long ParentId = 0);

    public sealed record SummaryRow(
        long PositionId, long SystemId, string NumText, string Name, string Unit,
        decimal QtyByKp, decimal Price, decimal Done, decimal DoneSum, decimal Left, decimal LeftSum,
        decimal Issued, IReadOnlyDictionary<long, decimal> PerAct);

    public sealed record SummaryData(
        IReadOnlyList<SqlServerActs.ActInfo> Acts,
        IReadOnlyList<(SummarySystem System, bool SectionHeader)> Systems,
        IReadOnlyList<SummaryRow> Positions);

    /// <summary>
    /// «Сводная по выполнению» (acts.summary_rows): разделы/подразделы, позиции
    /// с количеством по каждому акту, сдано всего, остаток (может быть
    /// отрицательным), остаток ₽, выдано на объект.
    /// </summary>
    public static SummaryData SummarySheet(SqlConnection conn, long contractId, CancellationToken token = default,
        IReadOnlyList<ActInfo>? snapshotActs = null, TagRules? snapshotRules = null, string? snapshotForm = null,
        SqlTransaction? transaction = null, int? rehearsalSchema = null)
    {
        token.ThrowIfCancellationRequested();
        var acts = snapshotActs ?? (rehearsalSchema is int version
            ? ActsOfVersion(conn, contractId, transaction, version, token)
            : ActsOf(conn, contractId, transaction, token));
        var form = snapshotForm ?? "";
        if (snapshotForm is null)
        using (var read = new SqlCommand("SELECT ISNULL(form,N'') FROM dbo.contracts WHERE id=@id", conn, transaction))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            token.ThrowIfCancellationRequested();
            var value = token.CanBeCanceled
                ? read.ExecuteScalarAsync(token).GetAwaiter().GetResult() : read.ExecuteScalar();
            form = value is null or DBNull ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }
        token.ThrowIfCancellationRequested();
        var rules = snapshotRules ?? TagRules.Load(conn, token, transaction);
        token.ThrowIfCancellationRequested();
        var numManual = rules.Has(form, "num_manual");

        var systemRows = new List<(long Id, string Name, string Heading, long Parent)>();
        var positions = new List<(long Id, long SystemId, string Num, string Name, string Unit,
            decimal Qty, decimal Price)>();
        const string systemsQuery =
            "SELECT s.id, s.name, s.heading, ISNULL(s.parent_id,0) FROM dbo.systems s " +
            "WHERE s.contract_id=@id ORDER BY s.[order], s.id";
        const string positionsQuery =
            "SELECT p.id, p.system_id, p.num, p.name, p.unit, p.qty, p.price " +
            "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@cid AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0 " +
            "ORDER BY sy.[order], sy.id, p.[order], p.id";
        const string aggregatesQuery =
            "SELECT al.position_id, al.act_id, SUM(al.qty), SUM(al.qty*al.price) FROM dbo.act_lines al " +
            "JOIN dbo.acts a ON a.id=al.act_id WHERE a.contract_id=@cid " +
            "GROUP BY al.position_id, al.act_id";
        var batched = transaction?.IsolationLevel == IsolationLevel.Snapshot;

        void ReadSystems(IDataReader r)
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                systemRows.Add((
                    Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    r.IsDBNull(2) ? "" : r.GetString(2),
                    Convert.ToInt64(r.GetValue(3), CultureInfo.InvariantCulture)));
            }
        }

        void ReadPositions(IDataReader r)
        {
            decimal D(int i) => r.IsDBNull(i) ? 0m :
                Money.FromDouble(Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture));
            string S(int i) => r.IsDBNull(i) ? "" :
                Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                positions.Add((
                    Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture),
                    S(2), S(3), S(4), D(5), D(6)));
            }
        }

        void ReadPair(string first, string second, Action<IDataReader> readFirst, Action<IDataReader> readSecond)
        {
            using var read = new SqlCommand(first + "; " + second, conn, transaction);
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            using var cancellation = SqlReadCancellation.Register(read, token);
            using var r = SqlReadCancellation.ExecuteReader(read, token);
            readFirst(r);
            token.ThrowIfCancellationRequested();
            var hasNext = r.NextResult();
            token.ThrowIfCancellationRequested();
            if (!hasNext) throw new InvalidOperationException("Неполный пакет сводной КС.");
            readSecond(r);
            token.ThrowIfCancellationRequested();
            var hasMore = r.NextResult();
            token.ThrowIfCancellationRequested();
            if (hasMore) throw new InvalidOperationException("Лишний набор строк сводной КС.");
        }

        void ReadSingle(string query, string parameter, Action<IDataReader> consume)
        {
            using var read = new SqlCommand(query, conn, transaction);
            read.Parameters.Add(parameter, SqlDbType.BigInt).Value = contractId;
            using var cancellation = SqlReadCancellation.Register(read, token);
            using var r = SqlReadCancellation.ExecuteReader(read, token);
            consume(r);
        }

        if (batched)
            ReadPair(systemsQuery, positionsQuery, ReadSystems, ReadPositions);
        else
        {
            ReadSingle(systemsQuery, "@id", ReadSystems);
            ReadSingle(positionsQuery, "@cid", ReadPositions);
        }

        // The two native aggregates come from the same SQL row; keep one lookup for both.
        var byAct = new Dictionary<(long Pid, long ActId), (decimal Qty, decimal Sum)>();
        var withLines = new HashSet<long>();
        Dictionary<long, decimal> issued = new();
        SummaryData Project() => KsProgressProjection.Summary(acts, systemRows, positions,
            (pid, act) => byAct.GetValueOrDefault((pid, act)), issued, numManual, token, withLines);
        // Under Snapshot, root/non-extra membership is authoritative.
        // Skip aggregate and movement reads entirely for an empty projection.
        if (batched && positions.Count == 0)
            return Project();

        // Preserve the existing SQL SUM(float) and conversion semantics.
        var visibleIds = positions.Select(p => p.Id).ToHashSet();
        void ReadAggregates(IDataReader r)
        {
            decimal D(int i) => r.IsDBNull(i) ? 0m :
                Money.FromDouble(Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture));
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var key = (
                    Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture));
                if (!visibleIds.Contains(key.Item1))
                    continue;
                byAct[key] = (D(2), D(3));
                withLines.Add(key.Item1);
            }
        }

        if (batched)
            ReadPair(aggregatesQuery, IssuedQuery, ReadAggregates,
                r => issued = ReadIssuedQuantities(r, token, visibleIds));
        else
        {
            ReadSingle(aggregatesQuery, "@cid", ReadAggregates);
            issued = ReadIssued(conn, contractId, transaction, token);
        }
        return Project();
    }

    public sealed record ExtraRow(
        long PositionId, string System, string Name, string Unit,
        decimal SignedQty, decimal DraftQty, decimal? Price, decimal Amount,
        decimal SignedSum, decimal DraftSum, IReadOnlyList<string> Acts,
        IReadOnlyList<(long ActId, string Act, bool Signed, decimal Qty, decimal Price, decimal Amount)> Lines);

    /// <summary>
    /// «Вне подписанной сметы» (acts.extra_rows): строки актов, у которых позиция
    /// вне КП, группировано по позиции; подписанные отдельно от черновиков.
    /// </summary>
    public static IReadOnlyList<ExtraRow> ExtraRows(SqlConnection conn, long contractId) =>
        ReadExtraRows(conn, contractId, ActsOf(conn, contractId));

    /// <summary>One act list for both projections. Caller must fence the entire
    /// read with the SQL revision, as for the individual read APIs.</summary>
    public static (SummaryData Summary, IReadOnlyList<ExtraRow> Extras) SummaryWithExtras(
        SqlConnection conn, long contractId, CancellationToken token = default,
        IReadOnlyList<ActInfo>? snapshotActs = null, TagRules? snapshotRules = null, string? snapshotForm = null,
        SqlTransaction? transaction = null, int? rehearsalSchema = null)
    {
        var summary = SummarySheet(conn, contractId, token, snapshotActs, snapshotRules, snapshotForm, transaction, rehearsalSchema);
        return (summary, ReadExtraRows(conn, contractId, summary.Acts, token, transaction));
    }

    private static IReadOnlyList<ExtraRow> ReadExtraRows(SqlConnection conn, long contractId,
        IReadOnlyList<ActInfo> acts, CancellationToken token = default, SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        var actById = acts.ToDictionary(a => a.Id);
        var groups = new Dictionary<long, List<(long ActId, decimal Qty, decimal Price, decimal Amount)>>();
        using (var read = new SqlCommand(
            "SELECT al.position_id, al.act_id, al.qty, al.price " +
            "FROM dbo.act_lines al " +
            "JOIN dbo.acts a ON a.id=al.act_id " +
            "JOIN dbo.positions p ON p.id=al.position_id " +
            "WHERE a.contract_id=@cid AND ISNULL(p.out_of_kp,0)=1 " +
            "ORDER BY a.[date], a.id, al.id", conn, transaction))
        {
            read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            using var cancellation = SqlReadCancellation.Register(read, token);
            using var r = SqlReadCancellation.ExecuteReader(read, token);
            decimal D(int i) => r.IsDBNull(i) ? 0m :
                Money.FromDouble(Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture));
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var pid = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                if (!groups.TryGetValue(pid, out var list))
                    groups[pid] = list = new List<(long, decimal, decimal, decimal)>();
                var actId = Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture);
                var qty = D(2);
                var price = D(3);
                list.Add((actId, qty, price, decimal.Round(qty * price, 2)));
            }
        }

        var meta = new Dictionary<long, (string System, string Name, string Unit)>();
        if (groups.Count > 0)
        {
            // Derive the same position set from the owning act, not an
            // unbounded generated IN-list. Keep metadata separate from each
            // line so long text isn't repeated once per act.
            using var read = new SqlCommand(
                "SELECT p.id, sy.name, parent.name, p.name, p.unit FROM dbo.positions p " +
                "JOIN dbo.systems sy ON sy.id=p.system_id " +
                "LEFT JOIN dbo.systems parent ON parent.id=sy.parent_id " +
                "WHERE ISNULL(p.out_of_kp,0)=1 AND EXISTS (SELECT 1 FROM dbo.act_lines al " +
                "JOIN dbo.acts a ON a.id=al.act_id WHERE a.contract_id=@cid AND al.position_id=p.id)", conn, transaction);
            read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            using var cancellation = SqlReadCancellation.Register(read, token);
            using var r = SqlReadCancellation.ExecuteReader(read, token);
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var systemName = r.IsDBNull(1) ? "" : r.GetString(1);
                if (!r.IsDBNull(2) && !string.IsNullOrWhiteSpace(r.GetString(2)))
                    systemName = r.GetString(2) + " › " + systemName;
                var id = SqlInteger.ReadInt64(r, 0);
                if (groups.ContainsKey(id))
                    meta[id] = (systemName, r.IsDBNull(3) ? "" : r.GetString(3), r.IsDBNull(4) ? "" : r.GetString(4));
            }
        }

        return KsProgressProjection.Extras(actById, groups, meta, token);
    }
}
