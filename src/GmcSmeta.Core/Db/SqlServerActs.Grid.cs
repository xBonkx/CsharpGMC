using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Read-only sheets for the KS tab (ks_view.py): the act grid by systems with
/// «Сдано ранее / В этом акте / Остаток / Выдано на объект», the fulfilment
/// summary per act and the «Вне подписанной сметы» section. No writes here —
/// every edit goes through the existing transactional SqlServerActs methods.
/// </summary>
public static partial class SqlServerActs
{
    public sealed record ActSheetSystem(long SystemId, string Label, bool IsSub, long ParentId);

    public sealed record ActSheetRow(
        long PositionId, long SystemId, string NumText, string Name, string Unit,
        decimal QtyByKp, decimal Price, decimal WorkPrice, bool OutOfKp, string WorkCode,
        long? LineId, decimal LineQty, string LineFormula, decimal LinePrice, decimal LineWorkPrice,
        decimal ClosedByOthers, decimal Issued, bool TrackIssues)
    {
        // Exact operands from the same authoritative Snapshot, not the
        // rounded decimal display. Keep the public presentation/JSON shape.
        internal (long Qty, long Price, long WorkPrice)? NativeLineBits { get; init; }

        internal bool MatchesNativeActLine(SqlActExtraCommand.Line line) =>
            LineId == line.Id && PositionId == line.PositionId && LineFormula == line.Formula &&
            NativeLineBits is { } bits && bits == (BitConverter.DoubleToInt64Bits(line.Qty),
                BitConverter.DoubleToInt64Bits(line.Price), BitConverter.DoubleToInt64Bits(line.WorkPrice));
    }

    public sealed record ActSheetData(
        IReadOnlyList<ActSheetSystem> Systems,
        IReadOnlyList<ActSheetRow> Positions,
        IReadOnlyDictionary<long, string> RefNumbers,
        IReadOnlyDictionary<long, string> RefDisplay,
        bool NumManual, string Form)
    {
        internal (long Contract,long Act)? NativeOwner { get; init; }
    }

    /// <summary>
    /// Строки окна акта (ks_view._fill_act): верхние позиции сметы по системам,
    /// строки этого акта, закрыто другими актами, выдано на объект. Номера «№» —
    /// как kp_numbers/extra_numbers в export_ks.py; RefNumbers/RefDisplay —
    /// ссылки формул «КN» (act_qty.bind/display).
    /// </summary>
    public static ActSheetData ActSheet(SqlConnection conn, long actId, long contractId,
        CancellationToken token = default, TagRules? snapshotRules = null, string? snapshotForm = null,
        SqlTransaction? transaction = null, IReadOnlyDictionary<long, decimal>? positionTotals = null) =>
        ActSheetCore(conn, actId, contractId, token, snapshotRules, snapshotForm, transaction, positionTotals, null);

    private static ActSheetData ActSheetCore(SqlConnection conn, long actId, long contractId,
        CancellationToken token, TagRules? snapshotRules, string? snapshotForm, SqlTransaction? transaction,
        IReadOnlyDictionary<long, decimal>? positionTotals, IReadOnlyDictionary<long, decimal>? reviewedClosed)
    {
        token.ThrowIfCancellationRequested();
        var form = snapshotForm ?? "";
        if (snapshotForm is null)
        using (var read = new SqlCommand("SELECT ISNULL(form,N'') FROM dbo.contracts WHERE id=@id", conn, transaction))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            var value = token.CanBeCanceled ? read.ExecuteScalarAsync(token).GetAwaiter().GetResult() : read.ExecuteScalar();
            form = value is null or DBNull ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }
        var rules = snapshotRules ?? TagRules.Load(conn, token, transaction);
        var numManual = rules.Has(form, "num_manual");

        var systemRows = new List<(long Id, string Name, long Parent)>();
        var positions = new List<ActSheetRow>();
        const string systemsQuery =
            "SELECT s.id, s.name, ISNULL(s.parent_id,0) FROM dbo.systems s " +
            "WHERE s.contract_id=@cid ORDER BY s.[order], s.id";
        void ReadSystems(IDataReader r)
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                systemRows.Add((
                    SqlInteger.ReadInt64(r, 0),
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    SqlInteger.ReadInt64(r, 2)));
            }
        }

        void ReadPositions(IDataReader r, IReadOnlyDictionary<long, decimal> closedByOthers)
        {
            decimal D(int i) => r.IsDBNull(i) ? 0m :
                Money.FromDouble(Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture));
            string S(int i) => r.IsDBNull(i) ? "" :
                Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var positionId = SqlInteger.ReadInt64(r, 0);
                positions.Add(new ActSheetRow(
                    positionId,
                    SqlInteger.ReadInt64(r, 1),
                    S(2), S(3), S(4), D(5), D(6), D(7),
                    !r.IsDBNull(8) && SqlFlag.Read(r, 8),
                    S(9),
                    r.IsDBNull(10) ? null : SqlInteger.ReadInt64(r, 10),
                    D(11), S(12), D(13), D(14),
                    closedByOthers.GetValueOrDefault(positionId),
                    D(15), SqlFlag.Read(r, 16))
                {
                    NativeLineBits = transaction?.IsolationLevel == IsolationLevel.Snapshot &&
                        !r.IsDBNull(10) && !r.IsDBNull(11) && !r.IsDBNull(12) && !r.IsDBNull(13) && !r.IsDBNull(14)
                        ? (BitConverter.DoubleToInt64Bits(r.GetDouble(11)),
                           BitConverter.DoubleToInt64Bits(r.GetDouble(13)),
                           BitConverter.DoubleToInt64Bits(r.GetDouble(14))) : null
                });
            }
        }

        void ApplyClosedPositionTotals(IReadOnlyDictionary<long, decimal> totals)
        {
            var closed = ClosedByOthersFromPositionTotals(totals, positions);
            for (var i = 0; i < positions.Count; i++)
            {
                var row = positions[i];
                var value = closed.GetValueOrDefault(row.PositionId);
                if (row.ClosedByOthers != value)
                    positions[i] = row with { ClosedByOthers = value };
            }
        }

        // All three SELECTs observe the same transaction Snapshot. Keep
        // their original aggregation/conversion policy, including per-line
        // decimal closed quantities; do not replace it with SQL SUM(float).
        if (transaction?.IsolationLevel == IsolationLevel.Snapshot)
        {
            if ((reviewedClosed ?? positionTotals) is { } knownQuantities)
            {
                // Act lines were already read with their position IDs for the
                // financial list in the same Snapshot. Reuse them instead of
                // reading act_lines.qty again. The selected act's own quantities
                // are subtracted from the per-position totals below.
                using var read = new SqlCommand(systemsQuery + "; " + ActSheetPositionsQuery(),
                    conn, transaction);
                read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
                read.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
                using var cancellation = SqlReadCancellation.Register(read, token);
                using var r = SqlReadCancellation.ExecuteReader(read, token);
                ReadSystems(r);
                token.ThrowIfCancellationRequested();
                if (!r.NextResult()) throw new InvalidOperationException("Неполный пакет строк акта КС.");
                ReadPositions(r, knownQuantities);
                token.ThrowIfCancellationRequested();
                if (r.NextResult()) throw new InvalidOperationException("Лишний набор строк акта КС.");
                if (positionTotals is not null) ApplyClosedPositionTotals(positionTotals);
            }
            else
            {
                using var read = new SqlCommand(systemsQuery + "; " + ClosedByActsQuery + "; " +
                    ActSheetPositionsQuery(), conn, transaction);
                read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
                read.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
                read.Parameters.Add("@exclude", SqlDbType.BigInt).Value = actId;
                using var cancellation = SqlReadCancellation.Register(read, token);
                using var r = SqlReadCancellation.ExecuteReader(read, token);
                void Next()
                {
                    token.ThrowIfCancellationRequested();
                    var hasNext = r.NextResult();
                    token.ThrowIfCancellationRequested();
                    if (!hasNext) throw new InvalidOperationException("Неполный пакет строк акта КС.");
                }
                ReadSystems(r);
                Next();
                var closedByOthers = ReadClosedQuantities(r, token);
                Next();
                ReadPositions(r, closedByOthers);
                var hasMore = r.NextResult();
                token.ThrowIfCancellationRequested();
                if (hasMore) throw new InvalidOperationException("Лишний набор строк акта КС.");
            }
        }
        else if (positionTotals is not null)
        {
            using (var read = new SqlCommand(systemsQuery, conn, transaction))
            {
                read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
                using var cancellation = SqlReadCancellation.Register(read, token);
                using var r = SqlReadCancellation.ExecuteReader(read, token);
                ReadSystems(r);
            }
            using (var read = new SqlCommand(ActSheetPositionsQuery(), conn, transaction))
            {
                read.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
                read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
                using var cancellation = SqlReadCancellation.Register(read, token);
                using var r = SqlReadCancellation.ExecuteReader(read, token);
                ReadPositions(r, positionTotals);
            }
            ApplyClosedPositionTotals(positionTotals);
        }
        else
        {
            // Preserve separate executions for callers without Snapshot.
            using (var read = new SqlCommand(systemsQuery, conn, transaction))
            {
                read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
                using var cancellation = SqlReadCancellation.Register(read, token);
                using var r = SqlReadCancellation.ExecuteReader(read, token);
                ReadSystems(r);
            }
            var closedByOthers = ClosedByActs(conn, contractId, actId, transaction, token);
            using (var read = new SqlCommand(ActSheetPositionsQuery(), conn, transaction))
            {
                read.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
                read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
                using var cancellation = SqlReadCancellation.Register(read, token);
                using var r = SqlReadCancellation.ExecuteReader(read, token);
                ReadPositions(r, closedByOthers);
            }
        }

        var nameById = systemRows.ToDictionary(s => s.Id, s => s.Name);
        // System.label: «П1 › отметка +0,000» — подразделы с родителем
        var systems = systemRows
            .Select(s => new ActSheetSystem(s.Id,
                s.Parent != 0 ? nameById.GetValueOrDefault(s.Parent) + " › " + s.Name : s.Name,
                s.Parent != 0, s.Parent))
            .ToList();

        var (rows, refNumbers, refDisplay) = transaction?.IsolationLevel == IsolationLevel.Snapshot
            ? KsActSheetProjection.NumberLoadedRows(systemRows, positions, numManual, token)
            : KsActSheetProjection.NumberRows(systemRows, positions, numManual, token);
        token.ThrowIfCancellationRequested();
        return new ActSheetData(systems, rows, refNumbers, refDisplay, numManual, form)
        { NativeOwner=transaction?.IsolationLevel==IsolationLevel.Snapshot ? (contractId,actId) : null };
    }

    // Already-read per-position totals include the selected act. Subtract its
    // own line quantities, keeping the same per-line Money.FromDouble values.
    internal static Dictionary<long, decimal> ClosedByOthersFromPositionTotals(
        IReadOnlyDictionary<long, decimal> totals, IReadOnlyList<ActSheetRow> positions)
    {
        var own = new Dictionary<long, decimal>();
        foreach (var row in positions)
            if (row.LineId is not null)
                own[row.PositionId] = own.GetValueOrDefault(row.PositionId) + row.LineQty;
        var closed = new Dictionary<long, decimal>(totals.Count);
        foreach (var (positionId, total) in totals)
            closed[positionId] = total - own.GetValueOrDefault(positionId);
        foreach (var (positionId, quantity) in own)
            if (!closed.ContainsKey(positionId))
                closed[positionId] = 0m;
        return closed;
    }

    // One scoped movement aggregate provides both the quantity and existence
    // of ANY movement (including receipts and historical types). EXISTS avoids
    // multiplying act rows when several movements/procurement rows exist.
    internal static string ActSheetPositionsQuery() =>
        "WITH movement_totals AS (SELECT m.position_id, " +
        "SUM(CASE WHEN m.kind=N'out' THEN m.qty WHEN m.kind=N'back' THEN -m.qty ELSE 0 END) AS issued " +
        "FROM dbo.movements m JOIN dbo.positions mp ON mp.id=m.position_id " +
        "JOIN dbo.systems ms ON ms.id=mp.system_id " +
        "WHERE ms.contract_id=@cid AND mp.parent_id IS NULL GROUP BY m.position_id) " +
        "SELECT p.id, p.system_id, p.num, p.name, p.unit, p.qty, p.price, p.work_price, p.out_of_kp, p.basis, " +
        "al.id, al.qty, al.qty_formula, al.price, al.work_price, mt.issued, " +
        "CAST(CASE WHEN mt.position_id IS NOT NULL OR EXISTS (SELECT 1 FROM dbo.procurement pr " +
        "WHERE pr.position_id=p.id AND ISNULL(pr.stage,N'')<>N'') THEN 1 ELSE 0 END AS bit) " +
        "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
        "LEFT JOIN dbo.act_lines al ON al.act_id=@act AND al.position_id=p.id " +
        "LEFT JOIN movement_totals mt ON mt.position_id=p.id " +
        "WHERE sy.contract_id=@cid AND p.parent_id IS NULL " +
        "ORDER BY sy.[order], sy.id, p.[order], p.id";

    /// <summary>Выдано на объект (Position.issued): движения out минус back.</summary>
    public static Dictionary<long, decimal> ReadIssued(SqlConnection conn, long contractId,
        SqlTransaction? transaction = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(IssuedQuery, conn, transaction);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadIssuedQuantities(r, token);
    }

    private const string IssuedQuery =
        "SELECT m.position_id, " +
        "SUM(CASE WHEN m.kind=N'out' THEN m.qty WHEN m.kind=N'back' THEN -m.qty ELSE 0 END) " +
        "FROM dbo.movements m " +
        "JOIN dbo.positions p ON p.id=m.position_id " +
        "JOIN dbo.systems sy ON sy.id=p.system_id " +
        "WHERE sy.contract_id=@id GROUP BY m.position_id";

    private static Dictionary<long, decimal> ReadIssuedQuantities(IDataReader r,
        CancellationToken token, IReadOnlySet<long>? visibleIds = null)
    {
        var map = new Dictionary<long, decimal>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var pid = SqlInteger.ReadInt64(r, 0);
            if (visibleIds is not null && !visibleIds.Contains(pid)) continue;
            map[pid] = r.IsDBNull(1) ? 0m :
                Money.FromDouble(Convert.ToDouble(r.GetValue(1), CultureInfo.InvariantCulture));
        }
        return map;
    }
}
