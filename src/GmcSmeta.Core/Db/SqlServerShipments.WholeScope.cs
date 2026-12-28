using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerShipments
{
    // Full-list operations use the original membership as well as each
    // displayed row. A scope for only some rows is never a full-list scope.
    private static bool MatchesWholeShipmentScope(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long? expectedObjectId, RowWriteScope scope)
    {
        if (scope.ObjectId <= 0 || scope.ObjectId != expectedObjectId ||
            scope.Shipment.Id != shipmentId || scope.Rows.Count != scope.Shipment.Lines ||
            scope.Rows.Any(row => row.Line is null ||
                row.Line.ShipmentId != shipmentId || row.Line.PositionId != row.Candidate.PositionId))
            return false;
        var current = ShipmentsOf(conn, scope.ObjectId, shipmentId, transaction: tx).SingleOrDefault();
        if (current != scope.Shipment) return false;
        // The raw line count is in ShipmentInfo; together with exact distinct
        // line IDs and quantities this excludes unseen added/removed rows.
        return scope.Rows.Count == 0 || MatchesRowWriteScope(conn, tx, shipmentId,
            expectedObjectId, scope.Rows.Select(row => row.Candidate.PositionId).ToArray(), scope);
    }

    private static bool MatchesDraftHeaderScope(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long? expectedObjectId, RowWriteScope scope)
    {
        if (scope.ObjectId <= 0 || scope.ObjectId != expectedObjectId ||
            scope.Shipment.Id != shipmentId || scope.Shipment.Fixed || scope.Rows.Count != 0)
            return false;
        var current = ShipmentsOf(conn, scope.ObjectId, shipmentId, transaction: tx).SingleOrDefault();
        // Draft header edits do not change positions or movements.
        return current is not null && (current with { Lines = 0 }) == (scope.Shipment with { Lines = 0 });
    }
    // Affected-row counts do not prove the final ledger: the audit and
    // other statements may run triggers. Read the full owned shipment once
    // within the existing serializable transaction, after all writes.
    internal sealed record FixedShipmentLineExpectation(long LineId, long Line, long Movement,
        SqlWriteValue Note, long SystemId, long ContractId);

    private static void RequireFixedShipmentTerminal(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long objectId, IReadOnlyDictionary<long, FixedShipmentLineExpectation> expected,
        DateTime date, string doc, string recipient, string user, SqlWriteValue[] expectedHeader)
    {
        using var cmd = new SqlCommand(ShipmentHeaderSql + """
            SELECT sl.position_id,sl.qty,
                CASE WHEN c.object_id=@object AND c.kind IN (N'main',N'dop') THEN 1 ELSE 0 END,
                sl.id,sl.note,p.system_id,sy.contract_id
            FROM dbo.shipment_lines sl
            LEFT JOIN dbo.positions p ON p.id=sl.position_id
            LEFT JOIN dbo.systems sy ON sy.id=p.system_id
            LEFT JOIN dbo.contracts c ON c.id=sy.contract_id
            WHERE sl.shipment_id=@id;
            SELECT position_id,kind,qty,[date],doc,note,[user] FROM dbo.movements WHERE shipment_id=@id;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        using var reader = cmd.ExecuteReader(CommandBehavior.SequentialAccess);
        RequireFixedShipmentTerminal(reader, objectId, expected, date, doc, recipient, user, expectedHeader);
    }

    internal static void RequireFixedShipmentTerminal(DbDataReader reader, long objectId,
        IReadOnlyDictionary<long, FixedShipmentLineExpectation> expected,
        DateTime date, string doc, string recipient, string user, SqlWriteValue[] expectedHeader)
    {
        const string mismatch = "Ведомость или её движения изменились при проведении. Проведение отменено.";
        static bool TextEquals(DbDataReader row, int ordinal, string value) =>
            !row.IsDBNull(ordinal) && string.Equals(row.GetString(ordinal), value, StringComparison.Ordinal);
        if (expected.Count == 0 || expectedHeader.Length != ShipmentHeaderCount ||
            !expectedHeader[1].MatchesNative(true) ||
            !expectedHeader[3].MatchesNative(user) ||
            SqlInteger.RequireInt64(expectedHeader[0].Value) != objectId)
            throw new DBConcurrencyException(mismatch);
        // The header check includes exact ordinal 0 evidence; do not seek
        // backward to object_id after consuming the rest of the header.
        var textBuffer = new char[4096];
        RequireNativeShipmentRow(reader, expectedHeader, mismatch, serverGeneratedOrdinal: 2, textBuffer: textBuffer);
        if (reader.Read() || !reader.NextResult())
            throw new DBConcurrencyException(mismatch);

        var seen = new HashSet<long>();
        void ReadLedger(bool movements)
        {
            if (reader.FieldCount != 7) throw new DBConcurrencyException(mismatch);
            var qty = movements ? 2 : 1;
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                if (!expected.TryGetValue(id, out var native) || !seen.Add(id) ||
                    (movements && !TextEquals(reader, 1, "out")) ||
                    reader.IsDBNull(qty) ||
                    BitConverter.DoubleToInt64Bits(reader.GetDouble(qty)) != (movements ? native.Movement : native.Line))
                    throw new DBConcurrencyException(mismatch);
                if (movements)
                {
                    if (reader.IsDBNull(3) || reader.GetDateTime(3) != date.Date ||
                        !TextEquals(reader, 4, doc) ||
                        !MatchesSequentialShipmentText(reader, 5, recipient, textBuffer) || !TextEquals(reader, 6, user))
                        throw new DBConcurrencyException(mismatch);
                }
                else if (!SqlFlag.Read(reader, 2) || SqlInteger.ReadInt64(reader, 3) != native.LineId ||
                    !MatchesSequentialShipmentText(reader, 4, native.Note.Value, textBuffer) ||
                    reader.IsDBNull(5) || SqlInteger.ReadInt64(reader, 5) != native.SystemId ||
                    reader.IsDBNull(6) || SqlInteger.ReadInt64(reader, 6) != native.ContractId)
                    throw new DBConcurrencyException(mismatch);
            }
            if (seen.Count != expected.Count) throw new DBConcurrencyException(mismatch);
            seen.Clear();
        }
        ReadLedger(movements: false);
        if (!reader.NextResult()) throw new DBConcurrencyException(mismatch);
        ReadLedger(movements: true);
        if (reader.NextResult()) throw new DBConcurrencyException(mismatch);
    }

    internal sealed record SetQtyBalanceSource(long SystemId, long ContractId, long? ParentId, long? QuantityBits)
    {
        public decimal Quantity => QuantityBits is long bits ? Money.FromDouble(BitConverter.Int64BitsToDouble(bits)) : 0m;
    }

    private const string SetQtyMismatch = "Количество выдачи или её движение изменилось. Операция отменена.";
    private const string SetQtySourceColumns = "p.system_id,s.contract_id,p.parent_id,p.qty";
    private const string SetQtySourceFrom = """
         FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
         JOIN dbo.contracts c ON c.id=s.contract_id
         LEFT JOIN dbo.positions parent ON parent.id=p.parent_id AND parent.system_id=p.system_id
        """;

    // Same position and kinds as IssuedOf, excluding only the proven edited movement.
    // Preserve native values: comparing two SUM(float) results is order-sensitive and
    // misses equal-total replacements. One narrow projection per existing read batch,
    // with an ordered streaming comparison at the end of the serializable transaction.
    private const string SetQtyResidualSql = """
        SELECT id,kind,shipment_id,qty
        FROM dbo.movements
        WHERE position_id=@pid AND kind IN (N'out',N'back') AND (@movement=0 OR id<>@movement)
        ORDER BY id;
        """;

    internal readonly record struct SetQtyResidualMovement(long Id, string Kind, long? ShipmentId, long? QuantityBits);

    private static (SetQtyBalanceSource Source, List<SetQtyResidualMovement> Residual) ReadSetQtyBalanceSource(
        SqlConnection conn, SqlTransaction tx, long positionId, long movementId)
    {
        using var cmd = new SqlCommand("SELECT " + SetQtySourceColumns + SetQtySourceFrom +
            " WHERE p.id=@pid;" + SetQtyResidualSql, conn, tx);
        cmd.Parameters.Add("@pid", SqlDbType.BigInt).Value = positionId;
        cmd.Parameters.Add("@movement", SqlDbType.BigInt).Value = movementId;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw new DBConcurrencyException(SetQtyMismatch);
        var source = DecodeSetQtySource(reader);
        if (reader.Read() || !reader.NextResult() || reader.FieldCount != 4)
            throw new DBConcurrencyException(SetQtyMismatch);
        var residual = new List<SetQtyResidualMovement>();
        while (reader.Read()) residual.Add(DecodeSetQtyResidualMovement(reader));
        if (reader.NextResult()) throw new DBConcurrencyException(SetQtyMismatch);
        return (source, residual);
    }

    private static SetQtyResidualMovement DecodeSetQtyResidualMovement(DbDataReader reader) =>
        new(SqlInteger.ReadInt64(reader, 0), reader.GetString(1),
            reader.IsDBNull(2) ? null : SqlInteger.ReadInt64(reader, 2),
            reader.IsDBNull(3) ? null : BitConverter.DoubleToInt64Bits(reader.GetDouble(3)));

    private static SetQtyBalanceSource DecodeSetQtySource(DbDataReader reader)
    {
        return new(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1),
            reader.IsDBNull(2) ? null : SqlInteger.ReadInt64(reader, 2),
            reader.IsDBNull(3) ? null : BitConverter.DoubleToInt64Bits(reader.GetDouble(3)));
    }

    private static long ReadSetQtyCreatedId(SqlCommand insert)
    {
        using var reader = insert.ExecuteReader();
        if (reader.FieldCount != 1 || reader.GetName(0) != "id" ||
            reader.GetFieldType(0) != typeof(long) || !reader.Read() || reader.IsDBNull(0))
            throw new DBConcurrencyException(SetQtyMismatch);
        var id = reader.GetInt64(0);
        if (id <= 0 || reader.Read() || reader.NextResult()) throw new DBConcurrencyException(SetQtyMismatch);
        return id;
    }

    // One point-target batch after the last write. Probe the old or freshly generated
    // IDs as well as the pair, so a detached row cannot look like successful deletion.
    private const string SetQtyTerminalSql =
        "SELECT " + SetQtySourceColumns + ",CONVERT(bit,sh.fixed),p.name" + SetQtySourceFrom + """
         JOIN dbo.shipments sh ON sh.object_id=c.object_id
         JOIN dbo.objects o ON o.id=sh.object_id
         WHERE sh.id=@sid AND p.id=@pid AND c.object_id=@obj AND ISNULL(o.archived,0)=0
           AND c.kind IN (N'main',N'dop') AND
        """ + " " + IssuableHierarchy + ";" + """

        SELECT TOP(2) id,shipment_id,position_id,qty
        FROM (
          SELECT id,shipment_id,position_id,qty FROM dbo.shipment_lines WHERE shipment_id=@sid AND position_id=@pid
          UNION ALL
          SELECT id,shipment_id,position_id,qty FROM dbo.shipment_lines WHERE id=@line AND (shipment_id<>@sid OR position_id<>@pid)
        ) AS lines;
        SELECT TOP(2) id,shipment_id,position_id,qty,kind
        FROM (
          SELECT id,shipment_id,position_id,qty,kind FROM dbo.movements WHERE shipment_id=@sid AND position_id=@pid
          UNION ALL
          SELECT id,shipment_id,position_id,qty,kind FROM dbo.movements
          WHERE id=@movement AND (shipment_id IS NULL OR shipment_id<>@sid OR position_id<>@pid)
        ) AS movements;
        """ + SetQtyResidualSql;

    private static void RequireSetQtyTerminal(SqlConnection conn, SqlTransaction tx, long shipmentId,
        long positionId, long objectId, bool fixedList, SetQtyBalanceSource source, long? quantity, long lineId, long movementId,
        IReadOnlyList<SetQtyResidualMovement> residual)
    {
        using var cmd = new SqlCommand(SetQtyTerminalSql, conn, tx);
        cmd.Parameters.Add("@sid", SqlDbType.BigInt).Value = shipmentId;
        cmd.Parameters.Add("@pid", SqlDbType.BigInt).Value = positionId;
        cmd.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
        cmd.Parameters.Add("@line", SqlDbType.BigInt).Value = lineId;
        cmd.Parameters.Add("@movement", SqlDbType.BigInt).Value = movementId;
        using var reader = cmd.ExecuteReader();
        RequireSetQtyTerminal(reader, shipmentId, positionId, fixedList, source, quantity, lineId, movementId, residual);
    }

    internal static void RequireSetQtyTerminal(DbDataReader reader, long shipmentId,
        long positionId, bool fixedList, SetQtyBalanceSource source, long? quantity, long lineId, long movementId,
        IReadOnlyList<SetQtyResidualMovement> residual)
    {
        if (reader.FieldCount != 6 || !reader.Read() || DecodeSetQtySource(reader) != source ||
            reader.IsDBNull(4) || SqlFlag.Read(reader, 4) != fixedList || reader.IsDBNull(5) ||
            EstimateStatistics.IsWorkName(reader.GetString(5)) || reader.Read() || !reader.NextResult())
            throw new DBConcurrencyException(SetQtyMismatch);
        RequirePairRow(lineId, quantity, movement: false);
        if (!reader.NextResult()) throw new DBConcurrencyException(SetQtyMismatch);
        RequirePairRow(movementId, fixedList ? quantity : null, movement: true);
        if (!reader.NextResult() || reader.FieldCount != 4) throw new DBConcurrencyException(SetQtyMismatch);
        foreach (var movement in residual)
            if (!reader.Read() || DecodeSetQtyResidualMovement(reader) != movement)
                throw new DBConcurrencyException(SetQtyMismatch);
        if (reader.Read() || reader.NextResult()) throw new DBConcurrencyException(SetQtyMismatch);

        void RequirePairRow(long id, long? bits, bool movement)
        {
            if (reader.FieldCount != (movement ? 5 : 4)) throw new DBConcurrencyException(SetQtyMismatch);
            if (bits is null)
            {
                if (reader.Read()) throw new DBConcurrencyException(SetQtyMismatch);
                return;
            }

            if (id <= 0 || !reader.Read() || SqlInteger.ReadInt64(reader, 0) != id ||
                reader.IsDBNull(1) || SqlInteger.ReadInt64(reader, 1) != shipmentId ||
                SqlInteger.ReadInt64(reader, 2) != positionId || reader.IsDBNull(3) ||
                BitConverter.DoubleToInt64Bits(reader.GetDouble(3)) != bits.Value ||
                (movement && (reader.IsDBNull(4) || reader.GetString(4) != "out")) || reader.Read())
                throw new DBConcurrencyException(SetQtyMismatch);
        }
    }

    // The existing serializable removal routes operate on one shipment.
    // Keep the expected survivors and only physical IDs of removed rows,
    // not a second UI projection. The final reader compares in ID order.
    internal sealed record ShipmentRemovalWitness(SqlWriteValue[] Header,
        IReadOnlyList<SqlWriteValue[]> Lines, IReadOnlyList<SqlWriteValue[]> Movements,
        IReadOnlyList<long> RemovedLineIds, IReadOnlyList<long> RemovedMovementIds)
    {
        public int RemovedMovements => RemovedMovementIds.Count;
    }

    private const int ShipmentHeaderCount = 10;
    private const string ShipmentHeaderColumns = """
        sh.object_id,CONVERT(bit,sh.fixed),sh.fixed_at,sh.fixed_by,
        sh.number,sh.[date],sh.recipient,sh.issued_by,sh.note,sh.created_at
        """;
    private const string ShipmentHeaderFrom =
        " FROM dbo.shipments sh JOIN dbo.objects o ON o.id=sh.object_id " +
        "WHERE sh.id=@id AND ISNULL(o.archived,0)=0;";
    private const string ShipmentHeaderSql = "SELECT " + ShipmentHeaderColumns + ShipmentHeaderFrom;

    // A draft header edit never reads the unrelated, potentially long note.
    private const int DraftDetailsCount = 9;
    private const string DraftDetailsSql = """
        SELECT sh.object_id,CONVERT(bit,sh.fixed),sh.fixed_at,sh.fixed_by,
            sh.number,sh.[date],sh.recipient,sh.issued_by,sh.created_at
        """ + ShipmentHeaderFrom;
    private const string DraftDetailsMismatch =
        "SQL не подтвердил точные реквизиты черновика или его принадлежность. Изменение отменено.";

    internal static SqlWriteValue[] ReadExpectedDraftDetails(DbDataReader before, string number, DateTime date,
        string recipient, string issuedBy)
    {
        if (before.FieldCount != DraftDetailsCount) throw new DBConcurrencyException(DraftDetailsMismatch);
        var expected = ReadNativeRow(before, DraftDetailsCount);
        expected[4] = SqlWriteValue.From(number);
        // SQL DATE has no time or .NET time-zone kind.
        expected[5] = SqlWriteValue.From(DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified));
        expected[6] = SqlWriteValue.From(recipient);
        expected[7] = SqlWriteValue.From(issuedBy);
        if (before.Read() || before.NextResult()) throw new DBConcurrencyException(DraftDetailsMismatch);
        return expected;
    }

    internal static void RequireDraftDetailsTerminal(DbDataReader reader, SqlWriteValue[] expected)
    {
        RequireNativeShipmentRow(reader, expected, DraftDetailsMismatch);
        if (reader.Read() || reader.NextResult()) throw new DBConcurrencyException(DraftDetailsMismatch);
    }

    private static SqlWriteValue[] ReadNativeRow(DbDataReader reader, int count)
    {
        var row = new SqlWriteValue[count];
        for (var index = 0; index < count; index++)
            row[index] = SqlWriteValue.From(reader.IsDBNull(index) ? null : reader.GetValue(index));
        return row;
    }

    internal static void RequireNativeShipmentRow(DbDataReader reader, SqlWriteValue[] expected,
        string mismatch, int serverGeneratedOrdinal = -1, char[]? textBuffer = null)
    {
        if (reader.FieldCount != expected.Length || !reader.Read())
            throw new DBConcurrencyException(mismatch);
        for (var index = 0; index < expected.Length; index++)
        {
            if (index == serverGeneratedOrdinal)
            {
                if (reader.IsDBNull(index)) throw new DBConcurrencyException(mismatch);
                continue;
            }
            bool matches = index == 8 && textBuffer is not null
                ? MatchesSequentialShipmentText(reader, index, expected[index].Value, textBuffer)
                : expected[index].MatchesNative(reader.IsDBNull(index) ? null : reader.GetValue(index));
            if (!matches) throw new DBConcurrencyException(mismatch);
        }
    }

    private const string ShipmentRemovalSql = ShipmentHeaderSql + """
        SELECT sl.position_id,sl.id,sl.qty,sl.note,p.system_id,sy.contract_id,c.object_id,c.kind
        FROM dbo.shipment_lines sl
        LEFT JOIN dbo.positions p ON p.id=sl.position_id
        LEFT JOIN dbo.systems sy ON sy.id=p.system_id
        LEFT JOIN dbo.contracts c ON c.id=sy.contract_id
        WHERE sl.shipment_id=@id ORDER BY sl.id;
        SELECT m.position_id,m.id,m.kind,m.qty,m.[date],m.doc,m.note,m.[user],m.created_at
        FROM dbo.movements m WHERE m.shipment_id=@id ORDER BY m.id;
        """;

    // A row moved to a different shipment by a trigger must not count as
    // deleted. Check primary keys globally in the same terminal SQL batch.
    private const string ShipmentRemovalAbsenceSql = """
        SELECT CASE WHEN EXISTS (
            SELECT 1 FROM @removed.nodes('/rows/l') AS k(n)
            JOIN dbo.shipment_lines sl ON sl.id=k.n.value('(@id)[1]','bigint')
        ) THEN 1 ELSE 0 END,
        CASE WHEN EXISTS (
            SELECT 1 FROM @removed.nodes('/rows/m') AS k(n)
            JOIN dbo.movements m ON m.id=k.n.value('(@id)[1]','bigint')
        ) THEN 1 ELSE 0 END;
        """;

    internal static string ShipmentRemovalIdsXml(ShipmentRemovalWitness expected) =>
        ShipmentRemovalIdsXml(expected.RemovedLineIds, expected.RemovedMovementIds);

    private static string ShipmentRemovalIdsXml(IEnumerable<long> lineIds, IEnumerable<long> movementIds)
    {
        var xml = new StringBuilder("<rows>");
        foreach (var id in lineIds)
            xml.Append(CultureInfo.InvariantCulture, $"<l id=\"{id}\" />");
        foreach (var id in movementIds)
            xml.Append(CultureInfo.InvariantCulture, $"<m id=\"{id}\" />");
        return xml.Append("</rows>").ToString();
    }

    private const string RemovalMismatch = "Ведомость или её движения изменились при удалении. Операция отменена.";

    private static ShipmentRemovalWitness ReadShipmentRemovalWitness(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long objectId, bool fixedList, IReadOnlySet<long>? removedPositions,
        IReadOnlyList<ShipmentLineSnapshot>? displayedLines = null, string? scopedSql = null, bool retainWholeFixed = false,
        bool retainWholeDraft = false)
    {
        using var cmd = new SqlCommand(scopedSql ?? ShipmentRemovalSql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        using var reader = cmd.ExecuteReader();
        return CaptureShipmentRemovalWitness(reader, objectId, fixedList, removedPositions, displayedLines, retainWholeFixed, retainWholeDraft);
    }

    // Null means Unfix: keep all lines, remove every movement and clear the
    // three fixation fields. A non-null set means remove precisely those rows.
    // The explicit fixed-header and draft-addition routes retain every original native row.
    internal static ShipmentRemovalWitness CaptureShipmentRemovalWitness(DbDataReader reader,
        long objectId, bool fixedList, IReadOnlySet<long>? removedPositions,
        IReadOnlyList<ShipmentLineSnapshot>? displayedLines = null, bool retainWholeFixed = false,
        bool retainWholeDraft = false)
    {
        var retainWhole = retainWholeFixed || retainWholeDraft;
        if (removedPositions is null && !fixedList || retainWholeFixed && retainWholeDraft ||
            (retainWhole ? fixedList != retainWholeFixed || removedPositions is not { Count: 0 } || retainWholeDraft && displayedLines is null
                : removedPositions is { Count: 0 }) ||
            reader.FieldCount != ShipmentHeaderCount || !reader.Read() ||
            SqlInteger.ReadInt64(reader, 0) != objectId || SqlFlag.Read(reader, 1) != fixedList)
            throw new DBConcurrencyException(RemovalMismatch);

        var header = ReadNativeRow(reader, ShipmentHeaderCount);
        if (reader.Read() || !reader.NextResult())
            throw new DBConcurrencyException(RemovalMismatch);

        var removedLines = new HashSet<long>();
        var removedMoves = new HashSet<long>();
        var removedLineIds = new List<long>();
        var removedMovementIds = new List<long>();
        var compared = 0;
        List<SqlWriteValue[]> ReadSurvivors(bool movements)
        {
            if (reader.FieldCount != (movements ? 9 : 8))
                throw new DBConcurrencyException(RemovalMismatch);
            var survivors = new List<SqlWriteValue[]>();
            long previousId = 0;
            while (reader.Read())
            {
                var positionId = SqlInteger.ReadInt64(reader, 0);
                var rowId = SqlInteger.ReadInt64(reader, 1);
                if (positionId <= 0 || rowId <= previousId)
                    throw new DBConcurrencyException(RemovalMismatch);
                previousId = rowId;
                if (!movements && displayedLines is not null)
                {
                    if (compared >= displayedLines.Count || reader.IsDBNull(2) || reader.IsDBNull(4) ||
                        reader.IsDBNull(5) || reader.IsDBNull(6) || SqlInteger.ReadInt64(reader, 6) != objectId)
                        throw new DBConcurrencyException(RemovalMismatch);
                    var native = new ShipmentLineSnapshot(rowId, positionId, BitConverter.DoubleToInt64Bits(reader.GetDouble(2)),
                        reader.IsDBNull(3) ? null : reader.GetString(3), SqlInteger.ReadInt64(reader, 5),
                        SqlInteger.ReadInt64(reader, 4), reader.IsDBNull(7) ? null : reader.GetString(7));
                    if (native != displayedLines[compared++] ||
                        ((retainWhole || removedPositions?.Contains(positionId) == true) && native.Kind is not ("main" or "dop")))
                        throw new DBConcurrencyException(RemovalMismatch);
                }
                var removing = removedPositions is null ? movements : removedPositions.Contains(positionId);
                if (!removing)
                {
                    survivors.Add(ReadNativeRow(reader, reader.FieldCount));
                    continue;
                }

                if (movements)
                {
                    if (!fixedList || reader.IsDBNull(2) || reader.GetString(2) != "out" ||
                        !removedMoves.Add(positionId))
                        throw new DBConcurrencyException(RemovalMismatch);
                    removedMovementIds.Add(rowId);
                }
                else
                {
                    if (!removedLines.Add(positionId)) throw new DBConcurrencyException(RemovalMismatch);
                    removedLineIds.Add(rowId);
                }
            }
            return survivors;
        }

        var lines = ReadSurvivors(movements: false);
        if ((displayedLines is not null && compared != displayedLines.Count) || !reader.NextResult())
            throw new DBConcurrencyException(RemovalMismatch);
        var moves = ReadSurvivors(movements: true);
        if (reader.NextResult() || !fixedList && moves.Count != 0)
            throw new DBConcurrencyException(RemovalMismatch);

        if (removedPositions is null)
        {
            if (lines.Count == 0 || removedMoves.Count != lines.Count ||
                !lines.All(line => removedMoves.Contains(Convert.ToInt64(line[0].Value, System.Globalization.CultureInfo.InvariantCulture))))
                throw new DBConcurrencyException(RemovalMismatch);
            header[1] = SqlWriteValue.From(false);
            header[2] = SqlWriteValue.From(null);
            header[3] = SqlWriteValue.From("");
        }
        else if (!removedLines.SetEquals(removedPositions) ||
            (fixedList ? !removedMoves.SetEquals(removedPositions) : removedMoves.Count != 0))
            throw new DBConcurrencyException(RemovalMismatch);

        return new(header, lines, moves, removedLineIds, removedMovementIds);
    }

    private static void RequireShipmentRemovalTerminal(SqlConnection conn, SqlTransaction tx,
        long shipmentId, ShipmentRemovalWitness expected, string? scopedSql = null)
    {
        using var cmd = new SqlCommand((scopedSql ?? ShipmentRemovalSql) + "\n" + ShipmentRemovalAbsenceSql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        cmd.Parameters.Add("@removed", SqlDbType.Xml).Value = ShipmentRemovalIdsXml(expected);
        using var reader = cmd.ExecuteReader(CommandBehavior.SequentialAccess);
        RequireShipmentRemovalTerminal(reader, expected);
    }

    internal static void RequireShipmentRemovalTerminal(DbDataReader reader, ShipmentRemovalWitness expected)
    {
        RequireNativeShipmentGraph(reader, expected, RemovalMismatch);
        if (!reader.NextResult() || reader.FieldCount != 2 || !reader.Read() ||
            SqlInteger.ReadInt64(reader, 0) != 0 || SqlInteger.ReadInt64(reader, 1) != 0 ||
            reader.Read() || reader.NextResult())
            throw new DBConcurrencyException(RemovalMismatch);
    }

    private static void RequireNativeShipmentGraph(DbDataReader reader, ShipmentRemovalWitness expected, string mismatch)
    {
        // One scratch buffer for the entire terminal result. Read strictly in
        // ordinal order; text is compared as UTF-16 code units, including any
        // trailing whitespace, without materializing another note or header.
        var textBuffer = new char[4096];
        void RequireRow(SqlWriteValue[] row, int noteOrdinal)
        {
            if (reader.FieldCount != row.Length || !reader.Read())
                throw new DBConcurrencyException(mismatch);

            for (var ordinal = 0; ordinal < row.Length; ordinal++)
            {
                var expectedValue = row[ordinal];
                bool matches = ordinal == noteOrdinal
                    ? MatchesSequentialShipmentText(reader, ordinal, expectedValue.Value, textBuffer)
                    : expectedValue.MatchesNative(reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal));
                if (!matches) throw new DBConcurrencyException(mismatch);
            }
        }

        RequireRow(expected.Header, noteOrdinal: 8);
        if (reader.Read() || !reader.NextResult()) throw new DBConcurrencyException(mismatch);
        foreach (var line in expected.Lines) RequireRow(line, noteOrdinal: 3);
        if (reader.Read() || !reader.NextResult()) throw new DBConcurrencyException(mismatch);
        foreach (var movement in expected.Movements) RequireRow(movement, noteOrdinal: 6);
        if (reader.Read()) throw new DBConcurrencyException(mismatch);
    }

    // Use this only for known native SQL note columns on a sequential reader.
    // IsDBNull must precede GetTextReader: SQL NULL is not the empty string.
    private static bool MatchesSequentialShipmentText(DbDataReader reader, int ordinal, object? expected, char[] buffer)
    {
        if (reader.IsDBNull(ordinal)) return expected is null;
        if (expected is not string text || reader.GetFieldType(ordinal) != typeof(string)) return false;
        using var noteReader = reader.GetTextReader(ordinal);
        for (int offset = 0; offset < text.Length;)
        {
            var count = noteReader.Read(buffer, 0, Math.Min(buffer.Length, text.Length - offset));
            if (count == 0 || !text.AsSpan(offset, count).SequenceEqual(buffer.AsSpan(0, count))) return false;
            offset += count;
        }
        return noteReader.Read(buffer, 0, 1) == 0;
    }
}
