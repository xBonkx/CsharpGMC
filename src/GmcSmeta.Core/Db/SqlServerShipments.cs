using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Выдача на объект — ведомости (shipments.py): обычная ведомость собирается,
/// затем «фиксируется» — каждая строка становится движением «выдано на объект».
/// Фиксированная ведомость правится с перепроведением движений. «Остаток к выдаче»
/// = количество по КП − выданное.
/// </summary>
public static partial class SqlServerShipments
{
    private const decimal Eps = 0.000001m;

    public sealed record ShipmentInfo(long Id, string Number, DateTime Date,
        string Recipient, string IssuedBy, bool Fixed, int Lines, string Note);

    public sealed record ShipmentLineRow(long LineId, long PositionId, long ShipmentId,
        string Name, string Unit, decimal Qty, decimal Price, decimal QtyByKp, decimal Issued)
    {
        public long ContractId { get; init; }
    }

    public sealed record IssuableRow(long ContractId, long PositionId, long SystemId,
        string SystemName, string Name, string Unit, decimal Qty, decimal Price,
        decimal Received, decimal Issued, bool OutOfKp, bool IsSub = false)
    {
        // System hierarchy is independent of the position/kit hierarchy.
        public bool IsSubsystem { get; init; }
    }

    public sealed record ShipmentDocument(long Id, string Title);

    // Immutable evidence from the displayed candidate and recorded line, not
    // from a fresh read at dispatch. Shipment line count is not a dependency
    // of editing distinct material rows; all header fields are.
    public sealed record RowWriteEvidence(IssuableRow Candidate, ShipmentLineRow? Line);
    public sealed record RowWriteScope(long ObjectId, ShipmentInfo Shipment,
        IReadOnlyList<RowWriteEvidence> Rows);

    private static bool MatchesRowWriteScope(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long? expectedObjectId, IReadOnlyList<long> positionIds, RowWriteScope scope)
    {
        if (scope.ObjectId <= 0 || scope.ObjectId != expectedObjectId || scope.Shipment.Id != shipmentId ||
            scope.Rows.Count != positionIds.Count || positionIds.Count == 0 ||
            !positionIds.ToHashSet().SetEquals(scope.Rows.Select(r => r.Candidate.PositionId)) ||
            scope.Rows.Select(r => r.Candidate.PositionId).Distinct().Count() != scope.Rows.Count)
            return false;
        var current = ShipmentsOf(conn, scope.ObjectId, shipmentId, transaction: tx).SingleOrDefault();
        if (current is null || (current with { Lines = 0 }) != (scope.Shipment with { Lines = 0 }))
            return false;
        var expected = scope.Rows.ToDictionary(r => r.Candidate.PositionId);
        foreach (var chunk in positionIds.Chunk(MaxIncrementalRows))
        {
            var candidates = IssuableRows(conn, scope.ObjectId, chunk, transaction: tx);
            var lines = LinesOf(conn, shipmentId, chunk, transaction: tx);
            if (candidates.Count != chunk.Length ||
                candidates.Select(r => r.PositionId).Distinct().Count() != candidates.Count ||
                lines.Select(r => r.PositionId).Distinct().Count() != lines.Count)
                return false;
            var byId = lines.ToDictionary(r => r.PositionId);
            foreach (var candidate in candidates)
                if (!expected.TryGetValue(candidate.PositionId, out var original) ||
                    original.Candidate != candidate || original.Line != byId.GetValueOrDefault(candidate.PositionId))
                    return false;
        }
        return true;
    }

    // Keep targeted queries well below SQL Server's 2100-parameter limit.
    public const int MaxIncrementalRows = 256;
    public sealed record ShipmentChanges(ShipmentInfo Shipment,
        IReadOnlyList<IssuableRow> Candidates, IReadOnlyList<ShipmentLineRow> Lines, string Revision);

    /// <summary>Read only positions affected by a successful shipment write.
    /// If the database revision no longer matches that write, the caller must reload everything.</summary>
    public static ShipmentChanges? ReadChangedRows(string connectionString, long objectId, long shipmentId,
        IReadOnlyList<long> positionIds, string committedRevision)
    {
        if (string.IsNullOrEmpty(committedRevision) || positionIds.Count == 0 ||
            positionIds.Count > MaxIncrementalRows || positionIds.Any(id => id <= 0) ||
            positionIds.Distinct().Count() != positionIds.Count) return null;
        using var conn = SqlServerDatabase.Open(connectionString);
        SqlWriteClientAdmission.RequireLegacyWorkspace(conn);
        if (SqlServerDatabase.Revision(conn) != committedRevision) return null;
        var shipment = ShipmentsOf(conn, objectId, shipmentId).SingleOrDefault();
        if (shipment is null) return null;
        var candidates = IssuableRows(conn, objectId, positionIds);
        var lines = LinesOf(conn, shipmentId, positionIds);
        if (SqlServerDatabase.Revision(conn) != committedRevision ||
            !CanPublishChangedRows(positionIds, candidates.Select(x => x.PositionId),
                lines.Select(x => x.PositionId))) return null;
        return new ShipmentChanges(shipment, candidates, lines, committedRevision);
    }

    public static bool CanPublishChangedRows(IReadOnlyList<long> requested,
        IEnumerable<long> candidates, IEnumerable<long> lines)
    {
        var ids = requested.ToHashSet();
        if (ids.Count == 0 || ids.Count != requested.Count || ids.Any(id => id <= 0)) return false;
        var actual = candidates.ToArray();
        var linked = lines.ToArray();
        return actual.Length == ids.Count && ids.SetEquals(actual) &&
            linked.Distinct().Count() == linked.Length && linked.All(ids.Contains);
    }

    private static string PositionFilter(IReadOnlyList<long>? ids)
    {
        if (ids is null) return "";
        if (ids.Count == 0 || ids.Count > MaxIncrementalRows)
            throw new ArgumentOutOfRangeException(nameof(ids));
        return " AND p.id IN (" + string.Join(",", Enumerable.Range(0, ids.Count).Select(i => $"@p{i}")) + ")";
    }

    private static void AddPositionParameters(SqlCommand cmd, IReadOnlyList<long>? ids)
    {
        if (ids is null) return;
        for (var i = 0; i < ids.Count; i++)
            cmd.Parameters.Add($"@p{i}", SqlDbType.BigInt).Value = ids[i];
    }

    private const string ShipmentDocumentsSql =
        "SELECT id,kind,number,[date],name FROM dbo.contracts " +
        "WHERE object_id=@obj AND kind IN (N'main',N'dop') ORDER BY id";

    /// <summary>Все договоры/ДС объекта, в том числе без доступных позиций.</summary>
    public static List<ShipmentDocument> DocumentsOf(SqlConnection conn, long objectId,
        CancellationToken token = default, SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(ShipmentDocumentsSql, conn, transaction);
        cmd.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadShipmentDocuments(reader, token);
    }

    private static List<ShipmentDocument> ReadShipmentDocuments(DbDataReader reader, CancellationToken token)
    {
        var list = new List<ShipmentDocument>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            string Text(int i) => reader.IsDBNull(i) ? "" :
                Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            list.Add(new ShipmentDocument(SqlInteger.ReadInt64(reader, 0),
                Documents.ContractTitleText(Text(1), Text(2), Text(3), Text(4))));
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    public static string TitleOf(string number) => $"Ведомость № {number}";

    /// <summary>Ведомости объекта (старые последними, как o.shipments).</summary>
    public static List<ShipmentInfo> ShipmentsOf(SqlConnection conn, long objectId, long? shipmentId = null,
        CancellationToken token = default, SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        var list = new List<ShipmentInfo>();
        using var cmd = new SqlCommand(
            "SELECT id,number,[date],recipient,issued_by,fixed,note," +
            "(SELECT COUNT_BIG(*) FROM dbo.shipment_lines sl WHERE sl.shipment_id=sh.id) " +
            "FROM dbo.shipments sh WHERE object_id=@id" +
            (shipmentId.HasValue ? " AND sh.id=@shipment" : "") + " ORDER BY id", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        if (shipmentId.HasValue) cmd.Parameters.Add("@shipment", SqlDbType.BigInt).Value = shipmentId.Value;
        cmd.Transaction = transaction;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            list.Add(new ShipmentInfo(
                SqlInteger.ReadInt64(r, 0),
                r.GetString(1),
                r.IsDBNull(2) ? DateTime.Today : Convert.ToDateTime(r.GetValue(2), CultureInfo.InvariantCulture),
                r.IsDBNull(3) ? "" : r.GetString(3),
                r.IsDBNull(4) ? "" : r.GetString(4),
                !r.IsDBNull(5) && SqlFlag.Read(r, 5),
                SqlInteger.ReadInt32(r, 7),
                r.IsDBNull(6) ? "" : r.GetString(6)));
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    /// <summary>Строки ведомости с данными позиций (для окна выдачи).</summary>
    public static List<ShipmentLineRow> LinesOf(SqlConnection conn, long shipmentId, IReadOnlyList<long>? positionIds = null,
        CancellationToken token = default, SqlTransaction? transaction = null) =>
        LinesOf(conn, shipmentId, positionIds, token, transaction, printEvidence: null);

    internal static List<ShipmentLineRow> LinesOf(SqlConnection conn, long shipmentId,
        IReadOnlyList<long>? positionIds, CancellationToken token, SqlTransaction? transaction,
        List<SqlServerShipmentPrintData.NativeLine>? printEvidence)
    {
        token.ThrowIfCancellationRequested();
        var list = new List<ShipmentLineRow>();
        using var cmd = CreateLinesReadCommand(conn, shipmentId, positionIds, includePrintEvidence: printEvidence is not null);
        cmd.Transaction = transaction;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            // Historical positions need not be currently issuable, but must still belong to this object.
            if (r.IsDBNull(9))
                throw new InvalidOperationException("Ведомость содержит строку вне объекта или повреждённую ссылку.");
            var positionId = SqlInteger.ReadInt64(r, 1);
            var qtyByKp = r.IsDBNull(6) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(6), CultureInfo.InvariantCulture));
            var price = r.IsDBNull(7) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(7), CultureInfo.InvariantCulture));
            var nativeQty = Convert.ToDouble(r.GetValue(5), CultureInfo.InvariantCulture);
            var line = new ShipmentLineRow(
                SqlInteger.ReadInt64(r, 0),
                positionId,
                SqlInteger.ReadInt64(r, 2),
                r.IsDBNull(3) ? "" : r.GetString(3),
                r.IsDBNull(4) ? "" : r.GetString(4),
                Money.FromDouble(nativeQty),
                price, qtyByKp, r.IsDBNull(8) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(8), CultureInfo.InvariantCulture)))
                { ContractId = SqlInteger.ReadInt64(r, 9) };
            list.Add(line);
            if (printEvidence is not null)
            {
                long? OptionalId(int ordinal) => r.IsDBNull(ordinal) ? null : SqlInteger.ReadInt64(r, ordinal);
                string? OptionalText(int ordinal) => r.IsDBNull(ordinal) ? null : r.GetString(ordinal);
                printEvidence.Add(new(line.LineId, line.PositionId, line.ContractId, SqlInteger.ReadInt64(r, 10),
                    OptionalId(11), BitConverter.DoubleToInt64Bits(nativeQty), OptionalId(12), OptionalId(13),
                    OptionalText(14), OptionalText(15), OptionalText(16), OptionalText(17), OptionalText(3),
                    OptionalText(4), OptionalText(18)));
            }
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    /// <summary>Выдано по строке вне ведомостей (movements out − back), для окна выдачи.</summary>
    public static decimal IssuedOf(SqlConnection conn, long positionId,
        SqlTransaction? transaction = null)
    {
        using var cmd = new SqlCommand(
            "SELECT ISNULL((SELECT SUM(m.qty) FROM dbo.movements m WHERE m.position_id=@id AND m.kind=N'out'),0)" +
            " - ISNULL((SELECT SUM(m.qty) FROM dbo.movements m WHERE m.position_id=@id AND m.kind=N'back'),0)", conn, transaction);
        cmd.Parameters.AddWithValue("@id", positionId);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? 0m : Money.FromDouble(Convert.ToDouble(value, CultureInfo.InvariantCulture));
    }

    /// <summary>Строки объекта, которые можно выдавать (shipments.object_positions):
    /// договоры/ДС, верхние строки и комплектующие первого уровня, не работы; вне КП тоже берутся.</summary>
    public static List<IssuableRow> IssuableRows(SqlConnection conn, long objectId, IReadOnlyList<long>? positionIds = null,
        CancellationToken token = default, SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = CreateIssuableReadCommand(conn, objectId, positionIds);
        cmd.Transaction = transaction;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadIssuableRows(r, token);
    }

    // One provider command for the two object-wide result sets. Both SQL
    // projections and decoders are shared with the existing standalone reads.
    public static (List<ShipmentDocument> Documents, List<IssuableRow> Candidates) ReadObjectCandidates(
        SqlConnection conn, long objectId, CancellationToken token = default, SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = CreateIssuableReadCommand(conn, objectId);
        cmd.CommandText = ShipmentDocumentsSql + ";\n" + cmd.CommandText;
        cmd.Transaction = transaction;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (reader.FieldCount != 5) throw new InvalidDataException("Unexpected shipment document projection.");
        var documents = ReadShipmentDocuments(reader, token);
        if (!reader.NextResult() || reader.FieldCount != 13)
            throw new InvalidDataException("Missing shipment candidate projection.");
        token.ThrowIfCancellationRequested();
        var candidates = ReadIssuableRows(reader, token);
        if (reader.NextResult()) throw new InvalidDataException("Unexpected shipment projection result.");
        token.ThrowIfCancellationRequested();
        return (documents, candidates);
    }

    private static List<IssuableRow> ReadIssuableRows(DbDataReader r, CancellationToken token)
    {
        var list = new List<IssuableRow>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var outOfKp = !r.IsDBNull(8) && SqlFlag.Read(r, 8);
            var name = r.IsDBNull(4) ? "" : r.GetString(4);
            if (EstimateStatistics.IsWorkName(name)) continue;
            list.Add(new IssuableRow(
                SqlInteger.ReadInt64(r, 0),
                SqlInteger.ReadInt64(r, 1),
                SqlInteger.ReadInt64(r, 2),
                r.IsDBNull(3) ? "" : r.GetString(3),
                name,
                r.IsDBNull(5) ? "" : r.GetString(5),
                r.IsDBNull(6) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(6), CultureInfo.InvariantCulture)),
                r.IsDBNull(7) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(7), CultureInfo.InvariantCulture)),
                r.IsDBNull(9) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(9), CultureInfo.InvariantCulture)),
                r.IsDBNull(10) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(10), CultureInfo.InvariantCulture)),
                outOfKp, !r.IsDBNull(11)) { IsSubsystem = !r.IsDBNull(12) });
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    // These factories are shared by production reads and opt-in actual-plan diagnostics.
    public static SqlCommand CreateLinesReadCommand(SqlConnection conn, long shipmentId,
        IReadOnlyList<long>? positionIds = null) =>
        CreateLinesReadCommand(conn, shipmentId, positionIds, includePrintEvidence: false);

    private static SqlCommand CreateLinesReadCommand(SqlConnection conn, long shipmentId,
        IReadOnlyList<long>? positionIds, bool includePrintEvidence)
    {
        var cmd = new SqlCommand(
            "WITH selected_lines AS (SELECT sl.id,sl.position_id,sl.shipment_id,p.name,p.unit,sl.qty AS line_qty," +
            "p.qty,p.price,CASE WHEN c.object_id=sh.object_id THEN c.id END AS contract_id" +
            (includePrintEvidence ? ",sy.id AS system_id,p.parent_id,sy.[order] AS system_order,p.[order] AS position_order," +
                "c.kind,c.number,c.name AS document_name,sy.name AS system_name,sl.note " : " ") +
            "FROM dbo.shipment_lines sl LEFT JOIN dbo.shipments sh ON sh.id=sl.shipment_id " +
            "LEFT JOIN dbo.positions p ON p.id=sl.position_id LEFT JOIN dbo.systems sy ON sy.id=p.system_id " +
            "LEFT JOIN dbo.contracts c ON c.id=sy.contract_id " +
            "WHERE sl.shipment_id=@id" + PositionFilter(positionIds) + "), movement_totals AS (" +
            "SELECT m.position_id,SUM(CASE WHEN m.kind=N'out' THEN m.qty END) AS qty_out," +
            "SUM(CASE WHEN m.kind=N'back' THEN m.qty END) AS qty_back FROM dbo.movements m " +
            "WHERE m.kind IN (N'out',N'back') AND EXISTS (SELECT 1 FROM selected_lines sl WHERE sl.position_id=m.position_id) " +
            "GROUP BY m.position_id) " +
            "SELECT sl.id,sl.position_id,sl.shipment_id,sl.name,sl.unit,sl.line_qty,sl.qty,sl.price," +
            "ISNULL(m.qty_out,0)-ISNULL(m.qty_back,0),sl.contract_id" +
            (includePrintEvidence ? ",sl.system_id,sl.parent_id,sl.system_order,sl.position_order,sl.kind,sl.number," +
                "sl.document_name,sl.system_name,sl.note " : " ") +
            "FROM selected_lines sl " +
            "LEFT JOIN movement_totals m ON m.position_id=sl.position_id ORDER BY sl.id", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        AddPositionParameters(cmd, positionIds);
        return cmd;
    }

    public static SqlCommand CreateIssuableReadCommand(SqlConnection conn, long objectId,
        IReadOnlyList<long>? positionIds = null)
    {
        var cmd = new SqlCommand(
            "WITH selected_positions AS (SELECT sy.contract_id,p.id,p.system_id,sy.name AS system_name,p.name,p.unit,p.qty,p.price," +
            "p.out_of_kp,p.parent_id,sy.parent_id AS system_parent_id,sy.[order] AS system_order,p.[order] AS position_order," +
            "COALESCE(parent.[order],p.[order]) AS root_order,COALESCE(parent.id,p.id) AS root_id " +
            "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id " +
            "LEFT JOIN dbo.positions parent ON parent.id=p.parent_id AND parent.system_id=p.system_id " +
            "WHERE c.object_id=@obj AND c.kind IN (N'main',N'dop') AND " + IssuableHierarchy + PositionFilter(positionIds) +
            "), movement_totals AS (SELECT m.position_id," +
            "SUM(CASE WHEN m.kind=N'in' THEN m.qty END) AS qty_in," +
            "SUM(CASE WHEN m.kind=N'back_supplier' THEN m.qty END) AS qty_back_supplier," +
            "SUM(CASE WHEN m.kind=N'out' THEN m.qty END) AS qty_out," +
            "SUM(CASE WHEN m.kind=N'back' THEN m.qty END) AS qty_back FROM dbo.movements m " +
            "WHERE m.kind IN (N'in',N'back_supplier',N'out',N'back') " +
            "AND EXISTS (SELECT 1 FROM selected_positions p WHERE p.id=m.position_id) GROUP BY m.position_id) " +
            "SELECT p.contract_id,p.id,p.system_id,p.system_name,p.name,p.unit,p.qty,p.price,p.out_of_kp," +
            "ISNULL(m.qty_in,0)-ISNULL(m.qty_back_supplier,0),ISNULL(m.qty_out,0)-ISNULL(m.qty_back,0)," +
            "p.parent_id,p.system_parent_id FROM selected_positions p LEFT JOIN movement_totals m ON m.position_id=p.id " +
            "ORDER BY p.contract_id,p.system_order,p.system_id,p.root_order,p.root_id," +
            "CASE WHEN p.parent_id IS NULL THEN 0 ELSE 1 END,p.position_order,p.id", conn);
        cmd.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
        AddPositionParameters(cmd, positionIds);
        return cmd;
    }

    // builder.ordered_positions: a top-level row followed by its immediate children.
    // A child must belong to the same system as its actual top-level parent.
    private const string IssuableHierarchy =
        "(p.parent_id IS NULL OR (parent.id IS NOT NULL AND parent.parent_id IS NULL))";

    // Narrow transactional writer projection. Use the same two independent SUMs
    // and decimal conversion as IssuedOf/QtyByKp; do not sum rounded row values.
    private static Dictionary<long, (decimal Qty, decimal Issued)> ReadIssuableEvidence(
        SqlConnection conn, SqlTransaction tx, long objectId, IReadOnlyList<long> positionIds,
        bool includeQuantities)
    {
        var result = new Dictionary<long, (decimal Qty, decimal Issued)>(positionIds.Count);
        foreach (var chunk in positionIds.Chunk(MaxIncrementalRows))
        {
            using var cmd = new SqlCommand(
                "SELECT p.id,p.name" + (includeQuantities
                    ? ",p.qty,ISNULL((SELECT SUM(m.qty) FROM dbo.movements m WHERE m.position_id=p.id AND m.kind=N'out'),0)" +
                      "-ISNULL((SELECT SUM(m.qty) FROM dbo.movements m WHERE m.position_id=p.id AND m.kind=N'back'),0)"
                    : "") +
                " FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
                "JOIN dbo.contracts c ON c.id=s.contract_id " +
                "LEFT JOIN dbo.positions parent ON parent.id=p.parent_id AND parent.system_id=p.system_id " +
                "WHERE c.object_id=@obj AND c.kind IN (N'main',N'dop') AND " +
                IssuableHierarchy + PositionFilter(chunk), conn, tx);
            cmd.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            AddPositionParameters(cmd, chunk);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(1) || EstimateStatistics.IsWorkName(reader.GetString(1))) continue;
                var id = SqlInteger.ReadInt64(reader, 0);
                decimal ReadQty(int ordinal) => reader.IsDBNull(ordinal) ? 0m :
                    Money.FromDouble(Convert.ToDouble(reader.GetValue(ordinal), CultureInfo.InvariantCulture));
                if (!result.TryAdd(id, includeQuantities ? (ReadQty(2), ReadQty(3)) : (0m, 0m)))
                    throw new DBConcurrencyException("Повторные позиции выдачи.");
            }
        }
        return result;
    }

    // Every command is a separate original DML statement, preserving trigger
    // boundaries and input order. The transaction owner alone may commit.
    private static bool ExecuteShipmentWriteBatch(SqlBatch batch)
    {
        batch.ExecuteNonQuery();
        return batch.BatchCommands.Cast<SqlBatchCommand>().All(command => command.RecordsAffected == 1);
    }

    private static SqlBatchCommand ShipmentTargetCommand(string sql, long shipmentId, long positionId)
    {
        var command = new SqlBatchCommand(sql);
        command.Parameters.Add(new SqlParameter("@sid", SqlDbType.BigInt) { Value = shipmentId });
        command.Parameters.Add(new SqlParameter("@pid", SqlDbType.BigInt) { Value = positionId });
        return command;
    }

    private static SqlBatchCommand InsertLinkedMovementCommand(long shipmentId, long positionId, decimal qty)
    {
        var command = ShipmentTargetCommand(
            "INSERT dbo.movements (position_id,kind,qty,[date],doc,note,[user],shipment_id) " +
            "SELECT @pid,N'out',@qty,sh.[date],N'Ведомость № '+sh.number,ISNULL(sh.recipient,N'')," +
            "@user,sh.id FROM dbo.shipments sh WHERE sh.id=@sid", shipmentId, positionId);
        command.Parameters.Add(new SqlParameter("@qty", SqlDbType.Float) { Value = (double)qty });
        command.Parameters.Add(new SqlParameter("@user", SqlDbType.NVarChar, 255) { Value = ChangeLog.CurrentUser });
        return command;
    }

    private static bool IsIssuablePosition(SqlConnection conn, SqlTransaction tx, long objectId, long positionId)
    {
        using var cmd = new SqlCommand(
            "SELECT p.name FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
            "JOIN dbo.contracts c ON c.id=s.contract_id " +
            "LEFT JOIN dbo.positions parent ON parent.id=p.parent_id AND parent.system_id=p.system_id " +
            "WHERE p.id=@pid AND c.object_id=@obj AND c.kind IN (N'main',N'dop') AND " +
            IssuableHierarchy, conn, tx);
        cmd.Parameters.AddWithValue("@pid", positionId);
        cmd.Parameters.AddWithValue("@obj", objectId);
        var name = cmd.ExecuteScalar();
        return name is string text && !EstimateStatistics.IsWorkName(text);
    }

    /// <summary>Создать ведомость (shipments.create): номер следующий, получатель —
    /// как у предыдущей; журнал shipment/create.</summary>
    public static long Create(string connectionString, long objectId, string expectedRevision,
        IReadOnlyList<ShipmentInfo>? originalShipments = null)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        if (originalShipments is null)
            SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
        else
        {
            var revision = SqlServerDatabase.LockRevision(conn, tx);
            if (string.IsNullOrWhiteSpace(revision) || string.IsNullOrWhiteSpace(expectedRevision) ||
                !ShipmentsOf(conn, objectId, transaction: tx).SequenceEqual(originalShipments))
                throw new DBConcurrencyException("Список ведомостей объекта изменился. Перечитайте данные.");
        }

        string objectName, lastRecipient = "", lastIssuedBy = "";
        using (var read = new SqlCommand(
            "SELECT name FROM dbo.objects WITH (UPDLOCK,HOLDLOCK) WHERE id=@id AND ISNULL(archived,0)=0", conn, tx))
        {
            read.Parameters.AddWithValue("@id", objectId);
            var value = read.ExecuteScalar();
            if (value is null or DBNull) throw new InvalidOperationException("Действующий объект не найден.");
            objectName = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }
        using (var last = new SqlCommand(
            "SELECT TOP(1) recipient,issued_by FROM dbo.shipments WHERE object_id=@id ORDER BY id DESC", conn, tx))
        {
            last.Parameters.AddWithValue("@id", objectId);
            using var r = last.ExecuteReader();
            if (r.Read())
            {
                lastRecipient = r.IsDBNull(0) ? "" : r.GetString(0);
                lastIssuedBy = r.IsDBNull(1) ? "" : r.GetString(1);
            }
        }
        int nextNumber = 1;
        using (var nums = new SqlCommand(
            "SELECT number FROM dbo.shipments WHERE object_id=@id", conn, tx))
        {
            nums.Parameters.AddWithValue("@id", objectId);
            using var r = nums.ExecuteReader();
            while (r.Read())
            {
                var raw = r.GetString(0).Trim('№', ' ');
                if (int.TryParse(raw, out var n) && n >= nextNumber) nextNumber = n + 1;
            }
        }
        long shipmentId;
        using (var insert = new SqlCommand(
            "INSERT dbo.shipments (object_id,number,[date],recipient,issued_by,note,fixed,fixed_by) " +
            "OUTPUT INSERTED.id VALUES (@obj,@number,SYSDATETIME(),@recipient,@issuedBy,N'',0,N'')", conn, tx))
        {
            insert.Parameters.AddWithValue("@obj", objectId);
            insert.Parameters.AddWithValue("@number", nextNumber.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("@recipient", lastRecipient);
            insert.Parameters.AddWithValue("@issuedBy", lastIssuedBy);
            shipmentId = SqlInteger.RequireInt64(insert.ExecuteScalar());
        }
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,object_id) " +
            "VALUES (@ts,@user,N'shipment',@id,N'create',@details,@object)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", shipmentId);
            log.Parameters.AddWithValue("@details", $"{objectName}: Ведомость № {nextNumber}");
            log.Parameters.AddWithValue("@object", objectId);
            log.ExecuteNonQuery();
        }
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
        return shipmentId;
    }

    /// <summary>Установить количество строки в ведомости (shipments.set_qty): сверх остатка
    /// нельзя (allow_over — для фиксированных перепроведений); пусто — убрать строку.</summary>
    public static SqlServerDatabase.SaveResult SetQty(string connectionString, long shipmentId,
        long positionId, decimal qty, bool allowOver, string expectedRevision, bool? expectedFixed = null,
        long? expectedObjectId = null, RowWriteScope? scope = null)
    {
        if (!ShipmentQuantityPolicy.IsValidEdit(qty))
            return SqlServerDatabase.SaveResult.Fail("Недопустимое количество: 0 или больше 0,000001, до 1 млрд, точность до 6 знаков.", expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (scope is null && !string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Обнови ведомости.", rev);
        if (!IsActiveShipment(conn, tx, shipmentId, expectedObjectId))
            return SqlServerDatabase.SaveResult.Fail("Ведомость не принадлежит действующему объекту.", rev);
        if (scope is not null && !MatchesRowWriteScope(conn, tx, shipmentId, expectedObjectId, new[] { positionId }, scope))
            return SqlServerDatabase.SaveResult.Fail("Изменились выбранные материалы или реквизиты ведомости. Перечитайте данные.", rev);
        bool fixedList;
        string number = "", objectName = "";
        long objectId;
        using (var read = new SqlCommand(
            "SELECT sh.fixed, sh.number, o.name, o.id FROM dbo.shipments sh " +
            "JOIN dbo.objects o ON o.id=sh.object_id WHERE sh.id=@id", conn, tx))
        {
            read.Parameters.AddWithValue("@id", shipmentId);
            using var r = read.ExecuteReader();
            if (!r.Read()) return SqlServerDatabase.SaveResult.Fail("Ведомость не найдена.", rev);
            fixedList = SqlFlag.Read(r, 0);
            number = r.GetString(1);
            objectName = r.GetString(2);
            objectId = SqlInteger.ReadInt64(r, 3);
        }

        if (expectedFixed.HasValue && fixedList != expectedFixed.Value)
            return SqlServerDatabase.SaveResult.Fail("Состояние ведомости изменилось. Перечитайте данные.", rev);
        if (qty < -Eps)
            return SqlServerDatabase.SaveResult.Fail("Количество не может быть отрицательным.", rev);
        // Same eligibility rule as the candidate list: individual materials, including children.
        if (!IsIssuablePosition(conn, tx, objectId, positionId))
            return SqlServerDatabase.SaveResult.Fail("Позиция не относится к выдаваемым материалам объекта.", rev);

        var lineNow = LineQty(conn, tx, shipmentId, positionId, out var lineId);
        var movementId = CheckLinkedLine(conn, tx, shipmentId, positionId, fixedList, lineNow);
        var (source, residual) = ReadSetQtyBalanceSource(conn, tx, positionId, movementId);
        var leftToIssue = ShipmentQuantityPolicy.AvailableForChange(source.Quantity,
            IssuedOf(conn, positionId, tx), fixedList ? lineNow : 0m);
        if (ShipmentQuantityPolicy.ExceedsRemaining(leftToIssue, qty) && !allowOver)
            return SqlServerDatabase.SaveResult.Fail($"Осталось выдать {leftToIssue:0.######}", rev);

        var old = lineNow;
        if (qty <= Eps)
        {
            Execute(conn, tx, "DELETE FROM dbo.shipment_lines WHERE shipment_id=@sid AND position_id=@pid",
                positionId, shipmentId);
        }
        else if (lineNow == 0m)
        {
            using var insert = new SqlCommand(
                "DECLARE @created TABLE(id bigint NOT NULL); " +
                "INSERT dbo.shipment_lines (shipment_id,position_id,qty) " +
                "OUTPUT INSERTED.id INTO @created VALUES (@sid,@pid,@q); SELECT id FROM @created;", conn, tx);
            insert.Parameters.AddWithValue("@sid", shipmentId);
            insert.Parameters.AddWithValue("@pid", positionId);
            insert.Parameters.AddWithValue("@q", (double)qty);
            lineId = ReadSetQtyCreatedId(insert);
        }
        else
        {
            using var update = new SqlCommand(
                "UPDATE dbo.shipment_lines SET qty=@q WHERE shipment_id=@sid AND position_id=@pid", conn, tx);
            update.Parameters.AddWithValue("@q", (double)qty);
            update.Parameters.AddWithValue("@sid", shipmentId);
            update.Parameters.AddWithValue("@pid", positionId);
            update.ExecuteNonQuery();
        }
        if (fixedList) movementId = SyncFixedLine(conn, tx, shipmentId, positionId, Math.Max(qty, 0m), movementId);
        if (fixedList && Math.Abs(old - qty) > Eps)
        {
            var positionName = PositionName(conn, tx, positionId);
            using (var log = new SqlCommand(
                "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details) " +
                "VALUES (@ts,@user,N'shipment',@id,N'edit',@details)", conn, tx))
            {
                log.Parameters.AddWithValue("@ts", DateTime.Now);
                log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
                log.Parameters.AddWithValue("@id", shipmentId);
                log.Parameters.AddWithValue("@details",
                    $"{TitleOf(number)}: {positionName[..Math.Min(60, positionName.Length)]} " +
                    $"{old:0.######} → {qty:0.######} (после фиксации)");
                log.ExecuteNonQuery();
            }
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        RequireSetQtyTerminal(conn, tx, shipmentId, positionId, objectId, fixedList, source,
            qty <= Eps ? null : BitConverter.DoubleToInt64Bits((double)qty), lineId, movementId, residual);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated)
            { MergedConcurrentChanges = expectedRevision != rev };
    }

    /// <summary>
    /// Add several rows to a draft shipment atomically. This avoids partially
    /// completed issuing lists when a later selected position is invalid or the
    /// database revision changed. No stock movement is created until Fix().
    /// </summary>
    public static SqlServerDatabase.SaveResult AddRowsBatch(
        string connectionString, long shipmentId,
        IReadOnlyList<(long PositionId, decimal Qty)> rows, string expectedRevision, bool expectedFixed = false,
        long? expectedObjectId = null, RowWriteScope? scope = null)
    {
        if (rows is null || rows.Count == 0)
            return SqlServerDatabase.SaveResult.Fail("Нет строк для добавления.", expectedRevision);
        rows = rows.ToArray(); // Freeze the complete input before validation/DML/readback.
        if (rows.Any(r => r.PositionId <= 0 || r.Qty <= Eps) ||
            rows.Select(r => r.PositionId).Distinct().Count() != rows.Count)
            return SqlServerDatabase.SaveResult.Fail("Список содержит неверные или повторные позиции.", expectedRevision);

        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null)
            return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (scope is null && !string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Обновите выдачу.", rev);
        if (!IsActiveShipment(conn, tx, shipmentId, expectedObjectId))
            return SqlServerDatabase.SaveResult.Fail("Ведомость не принадлежит действующему объекту.", rev);
        if (scope is not null && !MatchesRowWriteScope(conn, tx, shipmentId, expectedObjectId, rows.Select(r => r.PositionId).ToArray(), scope))
            return SqlServerDatabase.SaveResult.Fail("Изменились выбранные материалы или реквизиты ведомости. Перечитайте данные.", rev);

        long objectId;
        bool fixedList;
        SqlWriteValue[] header;
        using (var command = new SqlCommand(ShipmentHeaderSql, conn, tx))
        {
            command.Parameters.AddWithValue("@id", shipmentId);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return SqlServerDatabase.SaveResult.Fail("Ведомость не найдена.", rev);
            header = ReadNativeRow(reader, ShipmentHeaderCount);
            objectId = SqlInteger.ReadInt64(reader, 0);
            fixedList = SqlFlag.Read(reader, 1);
            if (fixedList != expectedFixed)
                return SqlServerDatabase.SaveResult.Fail("Состояние ведомости изменилось. Перечитайте данные.", rev);
        }

        var ids = rows.Select(row => row.PositionId).ToArray();
        var originalLines = ReadLinkedLineQuantities(conn, tx, shipmentId, ids, fixedList);
        var evidence = ReadIssuableEvidence(conn, tx, objectId, ids, includeQuantities: true);
        foreach (var (positionId, qty) in rows)
        {
            if (!evidence.TryGetValue(positionId, out var item))
                return SqlServerDatabase.SaveResult.Fail("Одна из позиций не относится к выдаваемым материалам объекта.", rev);
            if (originalLines.ContainsKey(positionId))
                return SqlServerDatabase.SaveResult.Fail($"Позиция {positionId} уже есть в ведомости.", rev);
            var remaining = ShipmentQuantityPolicy.Remaining(item.Qty, item.Issued);
            if (qty > remaining + Eps)
                return SqlServerDatabase.SaveResult.Fail(
                    $"По позиции {positionId} осталось выдать {remaining:0.######}, запрошено {qty:0.######}.", rev);
        }
        foreach (var chunk in rows.Chunk(64))
        {
            using var batch = new SqlBatch(conn, tx);
            foreach (var (positionId, qty) in chunk)
            {
                var insert = ShipmentTargetCommand(
                    "INSERT dbo.shipment_lines (shipment_id,position_id,qty) " +
                    "SELECT @sid,@pid,@qty WHERE NOT EXISTS " +
                    "(SELECT 1 FROM dbo.shipment_lines WITH (UPDLOCK,HOLDLOCK) " +
                    "WHERE shipment_id=@sid AND position_id=@pid)", shipmentId, positionId);
                insert.Parameters.Add(new SqlParameter("@qty", SqlDbType.Float) { Value = (double)qty });
                batch.BatchCommands.Add(insert);
                if (fixedList) batch.BatchCommands.Add(InsertLinkedMovementCommand(shipmentId, positionId, qty));
            }
            if (!ExecuteShipmentWriteBatch(batch))
                return SqlServerDatabase.SaveResult.Fail("Не удалось добавить все строки ведомости.", rev);
        }

        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,object_id) " +
            "VALUES (@ts,@user,N'shipment',@id,N'edit',@details,@obj)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", shipmentId);
            log.Parameters.AddWithValue("@details", $"Добавлено строк в {(fixedList ? "выданную ведомость" : "черновик")}: {rows.Count}");
            log.Parameters.AddWithValue("@obj", objectId);
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Не удалось записать добавление строк ведомости в журнал.");
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        // Verify persisted native quantities after all DML/audit, not only affected-row counts.
        var expectedNative = rows.ToDictionary(row => row.PositionId, row => (double)row.Qty);
        ReadLinkedLineQuantities(conn, tx, shipmentId, ids, fixedList, expectedNative, header);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated)
            { MergedConcurrentChanges = expectedRevision != rev };
    }

    /// <summary>Убрать выбранные позиции из черновика одной транзакцией.
    /// Не затрагивает смету и движения; любое нарушение откатывает весь пакет.</summary>
    public static SqlServerDatabase.SaveResult RemoveRowsBatch(
        string connectionString, long shipmentId,
        IReadOnlyList<long> positionIds, string expectedRevision, bool expectedFixed = false, long? expectedObjectId = null, RowWriteScope? scope = null)
    {
        if (positionIds is null)
            return SqlServerDatabase.SaveResult.Fail("Нет строк или список содержит неверные/повторные позиции.", expectedRevision);
        positionIds = positionIds.ToArray();
        if (positionIds.Count == 0 ||
            positionIds.Any(id => id <= 0) || positionIds.Distinct().Count() != positionIds.Count)
            return SqlServerDatabase.SaveResult.Fail("Нет строк или список содержит неверные/повторные позиции.", expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null)
            return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (scope is null && !string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Обновите выдачу.", rev);
        if (!IsActiveShipment(conn, tx, shipmentId, expectedObjectId))
            return SqlServerDatabase.SaveResult.Fail("Ведомость не принадлежит действующему объекту.", rev);
        if (scope is not null && !MatchesRowWriteScope(conn, tx, shipmentId, expectedObjectId, positionIds, scope))
            return SqlServerDatabase.SaveResult.Fail("Изменились выбранные материалы или реквизиты ведомости. Перечитайте данные.", rev);

        long objectId;
        bool fixedList;
        using (var read = new SqlCommand("SELECT object_id,fixed FROM dbo.shipments WHERE id=@id", conn, tx))
        {
            read.Parameters.AddWithValue("@id", shipmentId);
            using var reader = read.ExecuteReader();
            if (!reader.Read()) return SqlServerDatabase.SaveResult.Fail("Ведомость не найдена.", rev);
            objectId = SqlInteger.ReadInt64(reader, 0);
            fixedList = SqlFlag.Read(reader, 1);
            if (fixedList != expectedFixed)
                return SqlServerDatabase.SaveResult.Fail("Состояние ведомости изменилось. Перечитайте данные.", rev);
        }
        // Черновик не должен содержать складских движений; не скрывать повреждение данных.
        if (!fixedList)
        using (var check = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.movements WHERE shipment_id=@id", conn, tx))
        {
            check.Parameters.AddWithValue("@id", shipmentId);
            if (SqlInteger.RequireInt64(check.ExecuteScalar()) != 0)
                return SqlServerDatabase.SaveResult.Fail("У черновика есть движения. Требуется проверка ведомости.", rev);
        }
        var originalLines = ReadLinkedLineQuantities(conn, tx, shipmentId, positionIds, fixedList);
        if (positionIds.Any(id => !originalLines.ContainsKey(id)))
            return SqlServerDatabase.SaveResult.Fail("Одна из строк отсутствует или не принадлежит объекту.", rev);
        var terminal = ReadShipmentRemovalWitness(conn, tx, shipmentId, objectId, fixedList, positionIds.ToHashSet());
        foreach (var chunk in positionIds.Chunk(64))
        {
            using var batch = new SqlBatch(conn, tx);
            foreach (var positionId in chunk)
            {
                var delete = ShipmentTargetCommand(
                    "DELETE sl FROM dbo.shipment_lines sl " +
                    "JOIN dbo.positions p ON p.id=sl.position_id " +
                    "JOIN dbo.systems s ON s.id=p.system_id " +
                    "JOIN dbo.contracts c ON c.id=s.contract_id " +
                    "WHERE sl.shipment_id=@sid AND sl.position_id=@pid AND c.object_id=@obj " +
                    "AND c.kind IN (N'main',N'dop')", shipmentId, positionId);
                delete.Parameters.Add(new SqlParameter("@obj", SqlDbType.BigInt) { Value = objectId });
                batch.BatchCommands.Add(delete);
                if (fixedList)
                    batch.BatchCommands.Add(ShipmentTargetCommand(
                        "DELETE FROM dbo.movements WHERE shipment_id=@sid AND position_id=@pid AND kind=N'out'",
                        shipmentId, positionId));
            }
            if (!ExecuteShipmentWriteBatch(batch))
                return SqlServerDatabase.SaveResult.Fail("Одна из строк отсутствует или не принадлежит объекту.", rev);
        }
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,object_id) " +
            "VALUES (@ts,@user,N'shipment',@id,N'edit',@details,@obj)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", shipmentId);
            log.Parameters.AddWithValue("@details", $"Убрано строк из {(fixedList ? "выданной ведомости" : "черновика")}: {positionIds.Count}");
            log.Parameters.AddWithValue("@obj", objectId);
            log.ExecuteNonQuery();
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        RequireShipmentRemovalTerminal(conn, tx, shipmentId, terminal);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated)
            { MergedConcurrentChanges = expectedRevision != rev };
    }

    /// <summary>Провести ведомость (shipments.fix): каждая строка становится «выдано на объект».</summary>
    public static SqlServerDatabase.SaveResult Fix(string connectionString, long shipmentId,
        string expectedRevision, long? expectedObjectId = null, RowWriteScope? scope = null)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (string.IsNullOrWhiteSpace(expectedRevision) || (scope is null &&
            !string.Equals(rev, expectedRevision, StringComparison.Ordinal)))
            return SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Обновите ведомость.", rev);
        if (!IsActiveShipment(conn, tx, shipmentId, expectedObjectId))
            return SqlServerDatabase.SaveResult.Fail("Ведомость не принадлежит действующему объекту.", rev);
        if (scope is not null && !MatchesWholeShipmentScope(conn, tx, shipmentId, expectedObjectId, scope))
            return SqlServerDatabase.SaveResult.Fail("Изменились реквизиты или состав ведомости. Перечитайте данные.", rev);
        bool alreadyFixed;
        string number = "", objectName = "", recipient = "";
        DateTime date = DateTime.Today;
        long objectId;
        SqlWriteValue[] header;
        using (var read = new SqlCommand("SELECT " + ShipmentHeaderColumns + ",o.name" + ShipmentHeaderFrom, conn, tx))
        {
            read.Parameters.AddWithValue("@id", shipmentId);
            using var r = read.ExecuteReader();
            if (!r.Read()) return SqlServerDatabase.SaveResult.Fail("Ведомость не найдена.", rev);
            header = ReadNativeRow(r, ShipmentHeaderCount);
            objectId = SqlInteger.ReadInt64(r, 0);
            alreadyFixed = SqlFlag.Read(r, 1);
            number = r.GetString(4);
            date = r.IsDBNull(5) ? DateTime.Today : Convert.ToDateTime(r.GetValue(5), CultureInfo.InvariantCulture);
            recipient = r.IsDBNull(6) ? "" : r.GetString(6);
            objectName = r.GetString(10);
        }
        if (alreadyFixed)
        {
            if (FixedLedgerProblem(conn, tx, shipmentId) is { } problem)
                return SqlServerDatabase.SaveResult.Fail(problem, rev);
            return new SqlServerDatabase.SaveResult(true, null, rev);
        }
        using (var check = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.movements WHERE shipment_id=@id", conn, tx))
        {
            check.Parameters.AddWithValue("@id", shipmentId);
            if (SqlInteger.RequireInt64(check.ExecuteScalar()) != 0)
                return SqlServerDatabase.SaveResult.Fail("У черновика уже есть движения. Проведение остановлено.", rev);
        }
        var doc = TitleOf(number);
        var user = ChangeLog.CurrentUser;
        var lines = new List<(long PositionId, decimal Qty, double NativeQty, long LineId, SqlWriteValue Note, long SystemId, long ContractId)>();
        using (var read = new SqlCommand(
            "SELECT sl.position_id,sl.qty,sl.id,sl.note,p.system_id,sy.contract_id," +
            "CASE WHEN c.object_id=@obj AND c.kind IN (N'main',N'dop') THEN 1 ELSE 0 END " +
            "FROM dbo.shipment_lines sl LEFT JOIN dbo.positions p ON p.id=sl.position_id " +
            "LEFT JOIN dbo.systems sy ON sy.id=p.system_id LEFT JOIN dbo.contracts c ON c.id=sy.contract_id " +
            "WHERE sl.shipment_id=@id", conn, tx))
        {
            read.Parameters.AddWithValue("@id", shipmentId);
            read.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            using var r = read.ExecuteReader();
            while (r.Read())
            {
                var native = Convert.ToDouble(r.GetValue(1), CultureInfo.InvariantCulture);
                if (!SqlFlag.Read(r, 6))
                    return SqlServerDatabase.SaveResult.Fail("В ведомости есть позиции другого объекта или недоступного документа.", rev);
                lines.Add((SqlInteger.ReadInt64(r, 0), Money.FromDouble(native), native,
                    SqlInteger.ReadInt64(r, 2), SqlWriteValue.From(r.IsDBNull(3) ? null : r.GetValue(3)),
                    SqlInteger.ReadInt64(r, 4), SqlInteger.ReadInt64(r, 5)));
            }
        }
        if (lines.Count == 0)
            return SqlServerDatabase.SaveResult.Fail("Нельзя провести пустую ведомость.", rev);
        if (lines.Any(l => l.Qty <= Eps) || lines.Select(l => l.PositionId).Distinct().Count() != lines.Count)
            return SqlServerDatabase.SaveResult.Fail("В ведомости есть неверные количества или повторные позиции.", rev);
        // Validate all selected identities and the same hierarchy/work rule before any DML.
        var evidence = ReadIssuableEvidence(conn, tx, objectId,
            lines.Select(line => line.PositionId).ToArray(), includeQuantities: false);
        if (evidence.Count != lines.Count)
            return SqlServerDatabase.SaveResult.Fail("В ведомости есть невыдаваемые позиции.", rev);
        // Preserve the raw draft quantity separately from the legacy
        // decimal-to-FLOAT parameter actually used for the movement.
        var expected = lines.ToDictionary(row => row.PositionId, row =>
            new FixedShipmentLineExpectation(row.LineId, BitConverter.DoubleToInt64Bits(row.NativeQty),
                BitConverter.DoubleToInt64Bits((double)row.Qty), row.Note, row.SystemId, row.ContractId));
        foreach (var chunk in lines.Chunk(64))
        {
            using var batch = new SqlBatch(conn, tx);
            foreach (var row in chunk)
            {
                var positionId = row.PositionId;
                var qty = row.Qty;
                // Fix historically uses TitleOf(number) and the captured date (including
                // its NULL fallback), not the metadata of the direct-issue insert.
                var insert = new SqlBatchCommand(
                    "INSERT dbo.movements (position_id,kind,qty,[date],doc,note,[user],shipment_id) " +
                    "VALUES (@id,N'out',@qty,@date,@doc,@note,@user,@shipment)");
                insert.Parameters.Add(new SqlParameter("@id", SqlDbType.BigInt) { Value = positionId });
                insert.Parameters.Add(new SqlParameter("@qty", SqlDbType.Float) { Value = (double)qty });
                insert.Parameters.Add(new SqlParameter("@date", SqlDbType.DateTime2) { Value = date });
                insert.Parameters.Add(new SqlParameter("@doc", SqlDbType.NVarChar, -1) { Value = doc });
                insert.Parameters.Add(new SqlParameter("@note", SqlDbType.NVarChar, -1) { Value = recipient });
                insert.Parameters.Add(new SqlParameter("@user", SqlDbType.NVarChar, 255) { Value = user });
                insert.Parameters.Add(new SqlParameter("@shipment", SqlDbType.BigInt) { Value = shipmentId });
                batch.BatchCommands.Add(insert);
            }
            if (!ExecuteShipmentWriteBatch(batch))
                throw new DBConcurrencyException("Не удалось провести все строки ведомости.");
        }
        using (var mark = new SqlCommand(
            "UPDATE dbo.shipments SET fixed=1, fixed_at=SYSDATETIME(), fixed_by=@user WHERE id=@id AND object_id=@object AND fixed=0", conn, tx))
        {
            mark.Parameters.AddWithValue("@user", user);
            mark.Parameters.AddWithValue("@id", shipmentId);
            mark.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            if (SqlDmlCount.Execute(mark) != 1)
                throw new DBConcurrencyException("Не удалось зафиксировать ведомость.");
        }
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,object_id) " +
            "VALUES (@ts,@user,N'shipment',@id,N'fix',@details,@object)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", user);
            log.Parameters.AddWithValue("@id", shipmentId);
            log.Parameters.AddWithValue("@details", $"{objectName}: {doc}, строк {lines.Count}");
            log.Parameters.AddWithValue("@object", objectId);
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Не удалось записать проведение ведомости в журнал.");
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        header[1] = SqlWriteValue.From(true);
        header[3] = SqlWriteValue.From(user);
        RequireFixedShipmentTerminal(conn, tx, shipmentId, objectId, expected, date, doc, recipient, user, header);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated)
            { MergedConcurrentChanges = expectedRevision != rev };
    }

    /// <summary>Отменить выдачу (shipments.unfix): движения ведомости удаляются.</summary>
    public static SqlServerDatabase.SaveResult Unfix(string connectionString, long shipmentId,
        string expectedRevision, long? expectedObjectId = null, RowWriteScope? scope = null)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (string.IsNullOrWhiteSpace(expectedRevision) || (scope is null &&
            !string.Equals(rev, expectedRevision, StringComparison.Ordinal)))
            return SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Обновите ведомость.", rev);
        if (!IsActiveShipment(conn, tx, shipmentId, expectedObjectId))
            return SqlServerDatabase.SaveResult.Fail("Ведомость не принадлежит действующему объекту.", rev);
        if (scope is not null && !MatchesWholeShipmentScope(conn, tx, shipmentId, expectedObjectId, scope))
            return SqlServerDatabase.SaveResult.Fail("Изменились реквизиты или состав ведомости. Перечитайте данные.", rev);
        string number = "", objectName = "";
        long objectId;
        using (var read = new SqlCommand(
            "SELECT sh.number,o.name,sh.fixed,sh.object_id FROM dbo.shipments sh JOIN dbo.objects o ON o.id=sh.object_id WHERE sh.id=@id", conn, tx))
        {
            read.Parameters.AddWithValue("@id", shipmentId);
            using var r = read.ExecuteReader();
            if (!r.Read()) return SqlServerDatabase.SaveResult.Fail("Ведомость не найдена.", rev);
            number = r.GetString(0);
            objectName = r.GetString(1);
            if (!SqlFlag.Read(r, 2)) return SqlServerDatabase.SaveResult.Fail("Ведомость уже является черновиком.", rev);
            objectId = SqlInteger.ReadInt64(r, 3);
        }
        if (FixedLedgerProblem(conn, tx, shipmentId) is { } problem)
            return SqlServerDatabase.SaveResult.Fail(problem, rev);
        var terminal = ReadShipmentRemovalWitness(conn, tx, shipmentId, objectId, fixedList: true, removedPositions: null);
        using (var delete = new SqlCommand(
            "DELETE FROM dbo.movements WHERE shipment_id=@id AND kind=N'out'", conn, tx))
        {
            delete.Parameters.AddWithValue("@id", shipmentId);
            if (SqlDmlCount.Execute(delete) != terminal.RemovedMovements)
                throw new DBConcurrencyException("Изменился состав движений ведомости.");
        }
        using (var unmark = new SqlCommand(
            "UPDATE dbo.shipments SET fixed=0, fixed_at=NULL,fixed_by=N'' WHERE id=@id AND fixed=1", conn, tx))
        {
            unmark.Parameters.AddWithValue("@id", shipmentId);
            if (SqlDmlCount.Execute(unmark) != 1) throw new DBConcurrencyException("Состояние ведомости изменилось.");
        }
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,object_id) " +
            "VALUES (@ts,@user,N'shipment',@id,N'unfix',@details,@object)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", shipmentId);
            log.Parameters.AddWithValue("@details", $"{objectName}: {TitleOf(number)}");
            log.Parameters.AddWithValue("@object", objectId);
            log.ExecuteNonQuery();
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        RequireShipmentRemovalTerminal(conn, tx, shipmentId, terminal);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated)
            { MergedConcurrentChanges = expectedRevision != rev };
    }

    /// <summary>Every fixed line must have exactly one matching outgoing movement,
    /// and no extra movement may be deleted by Unfix. Validate in the writer's transaction.</summary>
    internal static string? FixedLedgerProblem(SqlConnection conn, SqlTransaction tx, long shipmentId)
    {
        const string message = "Строки проведённой ведомости не соответствуют движениям. Требуется сверка.";
        using var cmd = new SqlCommand(
            @"WITH lines AS (
                SELECT position_id,COUNT_BIG(*) AS n,MIN(qty) AS qty
                FROM dbo.shipment_lines WHERE shipment_id=@id GROUP BY position_id
              ), moves AS (
                SELECT position_id,COUNT_BIG(*) AS n,MIN(qty) AS qty,
                  SUM(CASE WHEN kind=N'out' THEN 0 ELSE 1 END) AS bad
                FROM dbo.movements WHERE shipment_id=@id GROUP BY position_id
              )
              SELECT TOP(1) 1 FROM lines l FULL OUTER JOIN moves m ON m.position_id=l.position_id
              LEFT JOIN dbo.positions p ON p.id=COALESCE(l.position_id,m.position_id)
              LEFT JOIN dbo.systems sy ON sy.id=p.system_id
              LEFT JOIN dbo.contracts c ON c.id=sy.contract_id
              JOIN dbo.shipments sh ON sh.id=@id
              WHERE l.n IS NULL OR m.n IS NULL OR l.n<>1 OR m.n<>1 OR m.bad<>0
                 OR l.qty IS NULL OR m.qty IS NULL OR l.qty<=0.000001
                 OR ABS(l.qty-m.qty)>0.000001 OR c.id IS NULL OR c.object_id<>sh.object_id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        if (cmd.ExecuteScalar() is not null) return message;
        using var count = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id=@id", conn, tx);
        count.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        return SqlInteger.RequireInt64(count.ExecuteScalar()) == 0 ? message : null;
    }

    private static bool IsActiveShipment(SqlConnection conn, SqlTransaction tx, long shipmentId, long? expectedObjectId)
    {
        using var cmd = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.shipments sh WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=sh.object_id " +
            "WHERE sh.id=@id AND ISNULL(o.archived,0)=0 AND (@object IS NULL OR sh.object_id=@object)", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = (object?)expectedObjectId ?? DBNull.Value;
        return SqlInteger.RequireInt64(cmd.ExecuteScalar()) == 1;
    }

    private static long ObjectIdOf(SqlConnection conn, SqlTransaction tx, long shipmentId)
    {
        using var cmd = new SqlCommand("SELECT object_id FROM dbo.shipments WHERE id=@id", conn, tx);
        cmd.Parameters.AddWithValue("@id", shipmentId);
        return SqlInteger.RequireInt64(cmd.ExecuteScalar() ?? 0L);
    }

    /// <summary>Delete a clean draft only; unexpected linked movements require reconciliation.</summary>
    public static SqlServerDatabase.SaveResult DeleteList(string connectionString, long shipmentId,
        string expectedRevision, long? expectedObjectId = null, RowWriteScope? scope = null)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (string.IsNullOrWhiteSpace(expectedRevision) || (scope is null &&
            !string.Equals(rev, expectedRevision, StringComparison.Ordinal)))
            return SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Обновите ведомость.", rev);
        if (!IsActiveShipment(conn, tx, shipmentId, expectedObjectId))
            return SqlServerDatabase.SaveResult.Fail("Ведомость не принадлежит действующему объекту.", rev);
        if (scope is not null && !MatchesWholeShipmentScope(conn, tx, shipmentId, expectedObjectId, scope))
            return SqlServerDatabase.SaveResult.Fail("Изменились реквизиты или состав ведомости. Перечитайте данные.", rev);
        bool fixedList;
        using (var read = new SqlCommand("SELECT fixed FROM dbo.shipments WHERE id=@id", conn, tx))
        {
            read.Parameters.AddWithValue("@id", shipmentId);
            var value = read.ExecuteScalar();
            if (value is null or DBNull) return SqlServerDatabase.SaveResult.Fail("Ведомость не найдена.", rev);
            fixedList = Convert.ToBoolean(value, CultureInfo.InvariantCulture);
        }
        if (fixedList)
            return SqlServerDatabase.SaveResult.Fail("Ведомость уже выдана. Сначала нажмите «Отменить выдачу».", rev);
        using (var check = new SqlCommand(
            "SELECT TOP(1) id FROM dbo.movements WHERE shipment_id=@id", conn, tx))
        {
            check.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
            if (check.ExecuteScalar() is not null)
                return SqlServerDatabase.SaveResult.Fail("У черновика есть складские движения. Удаление запрещено до сверки.", rev);
        }
        var objectId = ObjectIdOf(conn, tx, shipmentId);
        using (var delete = new SqlCommand(
            "DELETE FROM dbo.shipment_lines WHERE shipment_id=@id", conn, tx))
        {
            delete.Parameters.AddWithValue("@id", shipmentId);
            delete.ExecuteNonQuery();
        }
        using (var delete = new SqlCommand(
            "DELETE FROM dbo.shipments WHERE id=@id AND fixed=0", conn, tx))
        {
            delete.Parameters.AddWithValue("@id", shipmentId);
            if (delete.ExecuteNonQuery() != 1) throw new DBConcurrencyException("Ведомость изменилась.");
        }
        using (var log = new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,object_id) " +
            "VALUES (SYSDATETIME(),@user,N'shipment',@id,N'delete',N'Удалён черновик ведомости',@object)", conn, tx))
        {
            log.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
            log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            log.ExecuteNonQuery();
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated)
            { MergedConcurrentChanges = expectedRevision != rev };
    }

    /// <summary>Legacy partial-header writer disabled; use atomic SaveDetails.</summary>
    [Obsolete("Use SaveDetails with the full header and expected fixed state.")]
    public static SqlServerDatabase.SaveResult SaveHeader(string connectionString, long shipmentId,
        string field, string value, string expectedRevision) =>
        SqlServerDatabase.SaveResult.Fail(
            "Старый метод изменения шапки отключён. Сохраните все реквизиты ведомости.", expectedRevision);



    /// <summary>Все реквизиты и связанные движения сохраняются атомарно.
    /// Номер и дата имеют типы и пределы исходной SQL Server схемы Python.</summary>
    public static SqlServerDatabase.SaveResult SaveDetails(string connectionString, long shipmentId,
        string number, DateTime date, string recipient, string issuedBy, bool expectedFixed, string expectedRevision,
        long? expectedObjectId = null, RowWriteScope? scope = null)
    {
        number = number.Trim();
        recipient = recipient.Trim();
        issuedBy = issuedBy.Trim();
        if (number.Length == 0 || number.Length > 32 || recipient.Length > 255 || issuedBy.Length > 255)
            return SqlServerDatabase.SaveResult.Fail("Проверьте номер (1–32 знака), получателя и выдавшего (до 255 знаков).", expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (string.IsNullOrWhiteSpace(expectedRevision) || (scope is null &&
            !string.Equals(rev, expectedRevision, StringComparison.Ordinal)))
            return SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Обновите ведомость.", rev);
        if (!IsActiveShipment(conn, tx, shipmentId, expectedObjectId))
            return SqlServerDatabase.SaveResult.Fail("Ведомость не принадлежит действующему объекту.", rev);
        if (scope is not null && (expectedFixed ? !MatchesWholeShipmentScope(conn, tx, shipmentId, expectedObjectId, scope) :
                !MatchesDraftHeaderScope(conn, tx, shipmentId, expectedObjectId, scope)))
            return SqlServerDatabase.SaveResult.Fail("Изменились реквизиты или состав ведомости. Перечитайте данные.", rev);
        long objectId;
        SqlWriteValue[]? expectedDraft = null;
        using (var read = new SqlCommand(expectedFixed ? "SELECT object_id,fixed FROM dbo.shipments WHERE id=@id" :
            DraftDetailsSql, conn, tx))
        {
            read.Parameters.AddWithValue("@id", shipmentId);
            using var reader = read.ExecuteReader();
            if (!reader.Read()) return SqlServerDatabase.SaveResult.Fail("Ведомость не найдена.", rev);
            objectId = SqlInteger.ReadInt64(reader, 0);
            if (SqlFlag.Read(reader, 1) != expectedFixed)
                return SqlServerDatabase.SaveResult.Fail("Состояние ведомости изменилось.", rev);
            if (!expectedFixed) expectedDraft = ReadExpectedDraftDetails(reader, number, date, recipient, issuedBy);
        }
        // A scoped fixed-header change rewrites linked movements, so require a
        // consistent ledger before touching any of them.
        if (expectedFixed && scope is not null && FixedLedgerProblem(conn, tx, shipmentId) is { } problem)
            return SqlServerDatabase.SaveResult.Fail(problem, rev);
        using (var update = new SqlCommand(
            "UPDATE dbo.shipments SET number=@number,[date]=@date,recipient=@recipient,issued_by=@issued WHERE id=@id" +
            (expectedFixed ? "" : " AND object_id=@object AND fixed=0"), conn, tx))
        {
            update.Parameters.Add("@number", SqlDbType.NVarChar, 32).Value = number;
            update.Parameters.Add("@date", SqlDbType.Date).Value = date.Date;
            update.Parameters.Add("@recipient", SqlDbType.NVarChar, 255).Value = recipient;
            update.Parameters.Add("@issued", SqlDbType.NVarChar, 255).Value = issuedBy;
            update.Parameters.AddWithValue("@id", shipmentId);
            if (!expectedFixed) update.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            if (update.ExecuteNonQuery() != 1)
                return SqlServerDatabase.SaveResult.Fail("Не удалось сохранить ведомость.", rev);
        }
        if (expectedFixed)
            using (var sync = new SqlCommand(
                "UPDATE m SET m.[date]=sh.[date],m.doc=N'Ведомость № '+sh.number,m.note=sh.recipient " +
                "FROM dbo.movements m JOIN dbo.shipments sh ON sh.id=m.shipment_id " +
                "WHERE m.shipment_id=@id AND m.kind=N'out'", conn, tx))
            {
                sync.Parameters.AddWithValue("@id", shipmentId);
                sync.ExecuteNonQuery();
            }
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,object_id) " +
            "VALUES (@ts,@user,N'shipment',@id,N'edit',@details,@obj)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", shipmentId);
            log.Parameters.AddWithValue("@details", $"Реквизиты: {TitleOf(number)} от {date:dd.MM.yyyy}");
            log.Parameters.AddWithValue("@obj", objectId);
            log.ExecuteNonQuery();
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        if (expectedDraft is not null)
        {
            using var confirm = new SqlCommand(DraftDetailsSql, conn, tx);
            confirm.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
            using var terminal = confirm.ExecuteReader();
            RequireDraftDetailsTerminal(terminal, expectedDraft);
        }
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated)
            { MergedConcurrentChanges = expectedRevision != rev };
    }

    // Exact selected-line evidence shared by both shipment and procurement writers.
    // Two result sets, one execution per 256 IDs; no aggregate can hide duplicates
    // or a wrong-case movement kind. No MARS required.
    internal static Dictionary<long, decimal> ReadLinkedLineQuantities(
        SqlConnection conn, SqlTransaction tx, long shipmentId,
        IReadOnlyList<long> positionIds, bool fixedList,
        IReadOnlyDictionary<long, double>? expectedNative = null, SqlWriteValue[]? expectedHeader = null)
    {
        const string mismatch = "Строка ведомости не соответствует движениям. Изменение отменено; требуется сверка.";
        var quantities = new Dictionary<long, decimal>(positionIds.Count);
        var checkHeader = expectedHeader is not null;
        if (checkHeader && positionIds.Count == 0) throw new DBConcurrencyException(mismatch);
        foreach (var chunk in positionIds.Chunk(256))
        {
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            cmd.Parameters.Add("@sid", SqlDbType.BigInt).Value = shipmentId;
            AddPositionParameters(cmd, chunk);
            var ids = string.Join(",", Enumerable.Range(0, chunk.Length).Select(i => $"@p{i}"));
            cmd.CommandText =
                "SELECT position_id,qty FROM dbo.shipment_lines WHERE shipment_id=@sid AND position_id IN (" + ids + ");" +
                "SELECT position_id,kind,qty FROM dbo.movements WHERE shipment_id=@sid AND position_id IN (" + ids + ");";
            if (checkHeader)
            {
                cmd.CommandText += ShipmentHeaderSql;
                cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
            }
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                var native = reader.IsDBNull(1) ? 0d : Convert.ToDouble(reader.GetValue(1), CultureInfo.InvariantCulture);
                if (expectedNative is not null &&
                    (!expectedNative.TryGetValue(id, out var expected) || native != expected))
                    throw new InvalidOperationException(mismatch);
                var qty = Money.FromDouble(native);
                if (qty <= Eps || !quantities.TryAdd(id, qty))
                    throw new InvalidOperationException("Повторные строки или неверное количество ведомости.");
            }
            if (!reader.NextResult()) throw new InvalidOperationException(mismatch);
            var matched = new HashSet<long>();
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                if (!fixedList || !quantities.TryGetValue(id, out var qty) ||
                    reader.IsDBNull(1) || reader.GetString(1) != "out" || reader.IsDBNull(2) ||
                    Math.Abs(Money.FromDouble(Convert.ToDouble(reader.GetValue(2), CultureInfo.InvariantCulture)) - qty) > Eps ||
                    (expectedNative is not null &&
                        (!expectedNative.TryGetValue(id, out var expected) ||
                         Convert.ToDouble(reader.GetValue(2), CultureInfo.InvariantCulture) != expected)) ||
                    !matched.Add(id))
                    throw new InvalidOperationException(mismatch);
            }
            if (fixedList && chunk.Any(id => quantities.ContainsKey(id) && !matched.Contains(id)))
                throw new InvalidOperationException(mismatch);
            if (checkHeader)
            {
                if (!reader.NextResult()) throw new DBConcurrencyException(mismatch);
                RequireNativeShipmentRow(reader, expectedHeader!, mismatch);
                if (reader.Read() || reader.NextResult()) throw new DBConcurrencyException(mismatch);
                checkHeader = false;
            }
        }
        if (expectedNative is not null && quantities.Count != expectedNative.Count)
            throw new InvalidOperationException(mismatch);
        return quantities;
    }

    internal static decimal LineQty(SqlConnection conn, SqlTransaction tx, long shipmentId, long positionId, out long lineId)
    {
        using var cmd = new SqlCommand(
            "SELECT qty,id FROM dbo.shipment_lines WHERE shipment_id=@sid AND position_id=@pid", conn, tx);
        cmd.Parameters.AddWithValue("@sid", shipmentId);
        cmd.Parameters.AddWithValue("@pid", positionId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) { lineId = 0; return 0m; }
        var qty = reader.IsDBNull(0) ? 0m : Money.FromDouble(Convert.ToDouble(reader.GetValue(0), CultureInfo.InvariantCulture));
        lineId = SqlInteger.ReadInt64(reader, 1);
        if (reader.Read() || qty <= Eps || lineId <= 0)
            throw new InvalidOperationException("Повторные строки или неверное количество ведомости.");
        return qty;
    }

    internal static long CheckLinkedLine(SqlConnection conn, SqlTransaction tx, long shipmentId,
        long positionId, bool fixedList, decimal oldQty)
    {
        using var cmd = new SqlCommand(
            "SELECT kind,qty,id FROM dbo.movements WHERE shipment_id=@sid AND position_id=@pid", conn, tx);
        cmd.Parameters.Add("@sid", SqlDbType.BigInt).Value = shipmentId;
        cmd.Parameters.Add("@pid", SqlDbType.BigInt).Value = positionId;
        using var reader = cmd.ExecuteReader();
        var expectsMovement = fixedList && oldQty > Eps;
        if (!reader.Read())
        {
            if (!expectsMovement) return 0;
        }
        else if (expectsMovement && !reader.IsDBNull(0) && reader.GetString(0) == "out" &&
            !reader.IsDBNull(1) &&
            Math.Abs(Money.FromDouble(Convert.ToDouble(reader.GetValue(1), CultureInfo.InvariantCulture)) - oldQty) <= Eps)
        {
            var id = SqlInteger.ReadInt64(reader, 2);
            if (id > 0 && !reader.Read()) return id;
        }
        throw new InvalidOperationException("Строка ведомости не соответствует движениям. Изменение отменено; требуется сверка.");
    }

    private static string PositionName(SqlConnection conn, SqlTransaction tx, long positionId)
    {
        using var cmd = new SqlCommand("SELECT name FROM dbo.positions WHERE id=@id", conn, tx);
        cmd.Parameters.AddWithValue("@id", positionId);
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
    }

    /// <summary>Фиксированная ведомость держит закупку в соответствии: движение «выдано»
    /// следует за строкой (shipments._sync_line).</summary>
    internal static long SyncFixedLine(SqlConnection conn, SqlTransaction tx, long shipmentId,
        long positionId, decimal qty, long movementId)
    {
        // Keep the original movement identity and author on quantity edits (Python _sync_line).
        if (qty <= Eps)
        {
            using var delete = new SqlCommand(
                "DELETE FROM dbo.movements WHERE shipment_id=@sid AND position_id=@pid AND kind=N'out'", conn, tx);
            delete.Parameters.AddWithValue("@sid", shipmentId);
            delete.Parameters.AddWithValue("@pid", positionId);
            delete.ExecuteNonQuery();
            return movementId;
        }
        using (var update = new SqlCommand(
            "UPDATE dbo.movements SET qty=@qty WHERE shipment_id=@sid AND position_id=@pid AND kind=N'out'", conn, tx))
        {
            update.Parameters.AddWithValue("@sid", shipmentId);
            update.Parameters.AddWithValue("@pid", positionId);
            update.Parameters.AddWithValue("@qty", (double)qty);
            var affected = SqlDmlCount.Execute(update);
            if (affected == 1 && movementId > 0) return movementId;
            if (affected != 0 || movementId != 0) throw new InvalidOperationException("Обнаружены повторные движения ведомости.");
        }
        using (var insert = new SqlCommand(
            "DECLARE @created TABLE(id bigint NOT NULL); " +
            "INSERT dbo.movements (position_id,kind,qty,[date],doc,note,[user],shipment_id) " +
            "OUTPUT INSERTED.id INTO @created " +
            "SELECT @pid,N'out',@qty,sh.[date],N'Ведомость № '+sh.number,ISNULL(sh.recipient,N'')," +
            "@user,sh.id FROM dbo.shipments sh WHERE sh.id=@sid; SELECT id FROM @created;", conn, tx))
        {
            insert.Parameters.AddWithValue("@pid", positionId);
            insert.Parameters.AddWithValue("@qty", (double)qty);
            insert.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            insert.Parameters.AddWithValue("@sid", shipmentId);
            return ReadSetQtyCreatedId(insert);
        }
    }

    private static void Execute(SqlConnection conn, SqlTransaction tx, string sql,
        long positionId, long shipmentId)
    {
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("@pid", positionId);
        cmd.Parameters.AddWithValue("@sid", shipmentId);
        cmd.ExecuteNonQuery();
    }

    // Read-side affordance; transaction-level IsActiveShipment and revision checks remain authoritative.
    public static bool CanWriteObject(SqlConnection conn, long objectId, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (objectId <= 0 || !SqlSchemaCompatibility.IsWritablePilot(conn.Database, conn.DataSource))
            return false;
        using var cmd = new SqlCommand(
            "SELECT CASE WHEN ISNULL(archived,0)=0 AND " +
            "CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability'))=N'READ_WRITE' " +
            "THEN 1 ELSE 0 END FROM dbo.objects WHERE id=@id", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var canWrite = reader.Read() && SqlFlag.Read(reader, 0);
        token.ThrowIfCancellationRequested();
        return canWrite;
    }

    private static void RequirePilotWrite(string connectionString) =>
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
}
