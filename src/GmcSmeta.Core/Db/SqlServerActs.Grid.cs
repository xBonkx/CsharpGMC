using System.Data;
using System.Data.Common;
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
        ActSheetCore(conn, actId, contractId, token, snapshotRules, snapshotForm, transaction, positionTotals, null).Sheet;

    internal static (ActSheetData Sheet, ActDetails Details) ReadExactSheet(SqlConnection conn, SqlTransaction transaction,
        long actId, long contractId, TagRules rules, string form, IReadOnlyDictionary<long, decimal> positionTotals,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireActDetailsSnapshot(conn, transaction, 32, contractId);
        var (sheet, details) = ActSheetCore(conn, actId, contractId, token, rules, form, transaction,
            positionTotals, null, exactDetails: true);
        return (sheet, details ?? throw new InvalidOperationException("Не получены реквизиты акта."));
    }

    private static (ActSheetData Sheet, ActDetails? Details) ActSheetCore(SqlConnection conn, long actId, long contractId,
        CancellationToken token, TagRules? snapshotRules, string? snapshotForm, SqlTransaction? transaction,
        IReadOnlyDictionary<long, decimal>? positionTotals, IReadOnlyDictionary<long, decimal>? reviewedClosed, bool exactDetails = false)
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
        ActDetails? details = null;
        var numManual = rules.Has(form, "num_manual");

        var systemRows = new List<(long Id, string Name, long Parent)>();
        var positions = new List<ActSheetRow>();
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
            var selected = positionTotals is null ? null : new ClosedByOthersFromPositionTotals(positionTotals, positions);
            decimal D(int i) => r.IsDBNull(i) ? 0m :
                Money.FromDouble(Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture));
            string S(int i) => r.IsDBNull(i) ? "" :
                Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var positionId = SqlInteger.ReadInt64(r, 0);
                var row = new ActSheetRow(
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
                };
                if (selected is null) positions.Add(row); else selected.Add(row);
            }
            selected?.Finish();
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
                // are subtracted as each ordered position group is consumed.
                using var read = new SqlCommand(KnownActSheetQuery(exactDetails), conn, transaction);
                read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
                read.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
                using var cancellation = SqlReadCancellation.Register(read, token);
                using var r = SqlReadCancellation.ExecuteReader(read, token);
                details = ReadKnownSheetResults(r, exactDetails, actId, contractId, token, ReadSystems,
                    reader => ReadPositions(reader, knownQuantities));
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

        var systems = ProjectActSystems(systemRows);

        var (rows, refNumbers, refDisplay) = transaction?.IsolationLevel == IsolationLevel.Snapshot
            ? KsActSheetProjection.NumberLoadedRows(systemRows, positions, numManual, token)
            : KsActSheetProjection.NumberRows(systemRows, positions, numManual, token);
        token.ThrowIfCancellationRequested();
        return (new ActSheetData(systems, rows, refNumbers, refDisplay, numManual, form)
        { NativeOwner=transaction?.IsolationLevel==IsolationLevel.Snapshot ? (contractId,actId) : null }, details);
    }

    internal static IReadOnlyList<ActSheetSystem> ProjectActSystems(IReadOnlyList<(long Id,string Name,long Parent)> rows)
    {
        var nameById = rows.ToDictionary(s => s.Id, s => s.Name);
        // System.label: «П1 › отметка +0,000» — подразделы с родителем.
        return rows.Select(s => new ActSheetSystem(s.Id,
            s.Parent != 0 ? nameById.GetValueOrDefault(s.Parent) + " › " + s.Name : s.Name,
            s.Parent != 0, s.Parent)).ToList();
    }

    private const string systemsQuery =
        "SELECT s.id, s.name, ISNULL(s.parent_id,0) FROM dbo.systems s " +
        "WHERE s.contract_id=@cid ORDER BY s.[order], s.id";

    // Do not execute sheet reads when the exact act/line/stage predicate failed or
    // the header is ambiguous. @@ROWCOUNT must immediately follow the same SELECT.
    internal static string KnownActSheetQuery(bool exactDetails)
    {
        var sheet = systemsQuery + "; " + ActSheetPositionsQuery();
        return exactDetails ? ActDetailsQuery(schema31: true, exact: true) + "; IF @@ROWCOUNT = 1 BEGIN " + sheet + "; END" : sheet;
    }

    internal static ActDetails? ReadKnownSheetResults(DbDataReader r, bool exactDetails, long actId, long contractId,
        CancellationToken token, Action<IDataReader> readSystems, Action<IDataReader> readPositions)
    {
        void RequireFields(int fields)
        {
            token.ThrowIfCancellationRequested();
            if (r.FieldCount != fields) throw new InvalidOperationException("Неверный состав результата КС-2.");
        }
        void Next()
        {
            token.ThrowIfCancellationRequested();
            var present = r.NextResult();
            token.ThrowIfCancellationRequested();
            if (!present) throw new InvalidOperationException("Неполный пакет строк акта КС.");
        }

        ActDetails? details = null;
        if (exactDetails)
        {
            RequireFields(23);
            details = ReadActDetailsResult(r, true, contractId, token);
            if (details.Id != actId || details.ContractId != contractId)
                throw new SqlWriteDependencyException("Акт не принадлежит выбранному документу.");
            Next();
        }
        RequireFields(3);
        readSystems(r);
        Next();
        RequireFields(17);
        readPositions(r);
        token.ThrowIfCancellationRequested();
        var more = r.NextResult();
        token.ThrowIfCancellationRequested();
        if (more) throw new InvalidOperationException("Лишний набор строк акта КС.");
        return details;
    }

    // ActSheetPositionsQuery orders by system and position keys. All selected lines
    // of one position are contiguous, even when that position has duplicate lines.
    // Finish only that group's rows; untouched grid rows and unrelated totals need no pass.
    internal sealed class ClosedByOthersFromPositionTotals(
        IReadOnlyDictionary<long, decimal> totals, List<ActSheetRow> rows)
    {
        private long _position;
        private int _first;
        private decimal _own;

        internal void Add(ActSheetRow row)
        {
            if (row.PositionId != _position)
            {
                Finish();
                _position = row.PositionId;
            }
            if (row.LineId is not null) _own += row.LineQty;
            rows.Add(row);
        }

        internal void Finish()
        {
            if (_own != 0m && totals.TryGetValue(_position, out var total))
            {
                var closed = total - _own;
                if (closed != total)
                    for (int i = _first; i < rows.Count; i++)
                        rows[i] = rows[i] with { ClosedByOthers = closed };
            }
            _first = rows.Count;
            _own = 0m;
        }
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
