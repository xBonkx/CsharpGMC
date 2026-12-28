using System.Data;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerShipments
{
    internal sealed record CreateState(string ObjectName, int NextNumber, string LastRecipient, string LastIssuedBy);
    internal sealed record ShipmentLineSnapshot(long LineId, long PositionId, long QtyBits, string? Note,
        long ContractId, long SystemId, string? Kind);

    // Reuse the native row evidence already captured for printing in the displayed
    // shipment snapshot. Never replace the user's confirmed draft by a fresh
    // SQL list having merely the same header and number of rows.
    internal static ShipmentLineSnapshot[] CaptureDisplayedShipmentLines(ShipmentInfo shipment,
        IReadOnlyList<SqlServerShipmentPrintData.NativeLine> lines)
    {
        if (lines.Count != shipment.Lines || lines.Any(row => row.QuantityBits is null))
            throw new SqlWriteDependencyException("Изменился состав ведомости. Обновите выдачу.");
        return ValidateShipmentLineSnapshot(shipment, lines.Select(row => new ShipmentLineSnapshot(
            row.LineId, row.PositionId, row.QuantityBits!.Value, row.Note,
            row.ContractId, row.SystemId, row.Kind)));
    }

    private static ShipmentLineSnapshot[] ValidateShipmentLineSnapshot(ShipmentInfo shipment,
        IEnumerable<ShipmentLineSnapshot> lines)
    {
        var ordered = lines.OrderBy(row => row.LineId).ToArray();
        if (ordered.Length != shipment.Lines ||
            ordered.Any(row => row.LineId <= 0 || row.PositionId <= 0 || row.ContractId <= 0 || row.SystemId <= 0) ||
            ordered.Select(row => row.LineId).Distinct().Count() != ordered.Length ||
            ordered.Select(row => row.PositionId).Distinct().Count() != ordered.Length)
            throw new SqlWriteDependencyException("Изменился состав ведомости. Обновите выдачу.");
        return ordered;
    }

    private static string ShipmentLinesDigest(IReadOnlyList<ShipmentLineSnapshot> lines) =>
        SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            writer.Write(lines.Count);
            foreach (var row in lines)
            {
                writer.Write(row.LineId);
                writer.Write(row.PositionId);
                writer.Write(row.QtyBits);
                SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(row.Note));
                writer.Write(row.ContractId);
                writer.Write(row.SystemId);
                SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(row.Kind));
            }
        });

    private static string? ReadActiveObjectName(SqlConnection conn, SqlTransaction tx, long objectId, bool locked)
    {
        using var cmd = new SqlCommand("SELECT name FROM dbo.objects " + (locked ? "WITH (UPDLOCK,HOLDLOCK) " : "") +
            "WHERE id=@id AND ISNULL(archived,0)=0", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    }

    private static CreateState? ReadCreateState(SqlConnection conn, SqlTransaction tx, long objectId, bool locked)
    {
        var objectName = ReadActiveObjectName(conn, tx, objectId, locked);
        if (objectName is null) return null;
        string lastRecipient = "", lastIssuedBy = "";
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
        var nextNumber = 1;
        using (var nums = new SqlCommand("SELECT number FROM dbo.shipments WHERE object_id=@id", conn, tx))
        {
            nums.Parameters.AddWithValue("@id", objectId);
            using var r = nums.ExecuteReader();
            while (r.Read())
            {
                var raw = r.GetString(0).Trim('№', ' ');
                if (int.TryParse(raw, out var n) && n >= nextNumber) nextNumber = n + 1;
            }
        }
        return new CreateState(objectName, nextNumber, lastRecipient, lastIssuedBy);
    }

    private static long InsertShipmentCore(SqlConnection conn, SqlTransaction tx, long objectId, CreateState state,
        out DateTime createdAt)
    {
        long shipmentId;
        // A reviewed schema can require created_at without a DEFAULT, and
        // protected shipments have an enabled INSERT trigger. Keep the same
        // native insert/transaction, using one server timestamp and OUTPUT INTO.
        using (var insert = new SqlCommand("""
            DECLARE @now datetime2(7)=SYSDATETIME();
            DECLARE @inserted TABLE(id bigint NOT NULL,created_at datetime2(7) NOT NULL);
            INSERT dbo.shipments (object_id,number,[date],recipient,issued_by,note,fixed,fixed_by,created_at)
            OUTPUT INSERTED.id,INSERTED.created_at INTO @inserted(id,created_at)
            VALUES (@obj,@number,@now,@recipient,@issuedBy,N'',0,N'',@now);
            SELECT id,created_at FROM @inserted;
            """, conn, tx))
        {
            insert.Parameters.AddWithValue("@obj", objectId);
            insert.Parameters.AddWithValue("@number", state.NextNumber.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("@recipient", state.LastRecipient);
            insert.Parameters.AddWithValue("@issuedBy", state.LastIssuedBy);
            using var reader = insert.ExecuteReader();
            if (reader.FieldCount != 2 || !reader.Read() || reader.IsDBNull(0) ||
                (shipmentId = SqlInteger.ReadInt64(reader, 0)) <= 0 || reader.IsDBNull(1))
                throw new DBConcurrencyException("Создание ведомости не подтвердило идентификатор.");
            createdAt = reader.GetDateTime(1);
            if (reader.Read() || reader.NextResult())
                throw new DBConcurrencyException("Создание ведомости вернуло лишние идентификаторы.");
        }
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,object_id) " +
            "VALUES (@ts,@user,N'shipment',@id,N'create',@details,@object)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", shipmentId);
            log.Parameters.AddWithValue("@details", $"{state.ObjectName}: Ведомость № {state.NextNumber}");
            log.Parameters.AddWithValue("@object", objectId);
            log.ExecuteNonQuery();
        }
        return shipmentId;
    }

    private static void DeleteListCore(SqlConnection conn, SqlTransaction tx, long shipmentId, long objectId,
        IReadOnlyList<ShipmentLineSnapshot> originals)
    {
        // The native preimage of the actual DELETE must be exactly what was
        // reviewed. A change after preparation must roll back, not silently
        // be deleted by the broad shipment_id predicate. OUTPUT INTO also
        // works when a reviewed table has triggers.
        using (var delete = new SqlCommand("""
            DECLARE @deleted TABLE(id bigint,position_id bigint,qty float,note nvarchar(max));
            DELETE FROM dbo.shipment_lines
            OUTPUT DELETED.id,DELETED.position_id,DELETED.qty,DELETED.note INTO @deleted
            WHERE shipment_id=@id;
            SELECT sl.id,sl.position_id,sl.qty,sl.note,c.id,p.system_id,c.kind,c.object_id
            FROM @deleted sl LEFT JOIN dbo.positions p ON p.id=sl.position_id
            LEFT JOIN dbo.systems sy ON sy.id=p.system_id LEFT JOIN dbo.contracts c ON c.id=sy.contract_id
            ORDER BY sl.id;
            """, conn, tx))
        {
            delete.Parameters.AddWithValue("@id", shipmentId);
            using var reader = delete.ExecuteReader();
            RequireExactShipmentLines(ReadShipmentLineSnapshots(reader, objectId), originals);
        }
        using (var delete = new SqlCommand(
            "DELETE FROM dbo.shipments WHERE id=@id AND object_id=@obj AND fixed=0 " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE shipment_id=@id) " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.movements WHERE shipment_id=@id)", conn, tx))
        {
            delete.Parameters.AddWithValue("@id", shipmentId);
            delete.Parameters.AddWithValue("@obj", objectId);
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
    }

    private static bool WriteDetailsCore(SqlConnection conn, SqlTransaction tx, long shipmentId, long objectId,
        string number, DateTime date, string recipient, string issuedBy, bool expectedFixed)
    {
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
            if (update.ExecuteNonQuery() != 1) return false;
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
        return true;
    }

    private static List<ShipmentLineSnapshot> ReadShipmentLinesRaw(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long objectId)
    {
        using var cmd = new SqlCommand(
            "SELECT sl.id,sl.position_id,sl.qty,sl.note,c.id,p.system_id,c.kind,c.object_id " +
            "FROM dbo.shipment_lines sl LEFT JOIN dbo.positions p ON p.id=sl.position_id " +
            "LEFT JOIN dbo.systems sy ON sy.id=p.system_id LEFT JOIN dbo.contracts c ON c.id=sy.contract_id " +
            "WHERE sl.shipment_id=@id ORDER BY sl.id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        using var reader = cmd.ExecuteReader();
        return ReadShipmentLineSnapshots(reader, objectId);
    }

    internal static List<ShipmentLineSnapshot> ReadShipmentLineSnapshots(System.Data.Common.DbDataReader reader, long objectId)
    {
        var lines = new List<ShipmentLineSnapshot>();
        if (reader.FieldCount != 8) throw new InvalidDataException("Неожиданный состав ведомости.");
        while (reader.Read())
        {
            if (reader.IsDBNull(2) || reader.IsDBNull(4) || reader.IsDBNull(5) || reader.IsDBNull(7) ||
                SqlInteger.ReadInt64(reader, 7) != objectId)
                throw new SqlWriteDependencyException("Изменился состав или принадлежность ведомости. Обновите выдачу.");
            lines.Add(new ShipmentLineSnapshot(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1),
                BitConverter.DoubleToInt64Bits(reader.GetDouble(2)), reader.IsDBNull(3) ? null : reader.GetString(3),
                SqlInteger.ReadInt64(reader, 4), SqlInteger.ReadInt64(reader, 5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }
        if (reader.NextResult()) throw new InvalidDataException("Неожиданный состав ведомости.");
        return lines;
    }

    private static void RequireExactShipmentLines(SqlConnection conn, SqlTransaction tx, long shipmentId,
        long objectId, IReadOnlyList<ShipmentLineSnapshot> expected)
    {
        RequireExactShipmentLines(ReadShipmentLinesRaw(conn, tx, shipmentId, objectId), expected);
    }

    internal static void RequireExactShipmentLines(IReadOnlyList<ShipmentLineSnapshot> current,
        IReadOnlyList<ShipmentLineSnapshot> expected)
    {
        if (current.Count != expected.Count || !current.SequenceEqual(expected))
            throw new SqlWriteDependencyException("Изменился состав ведомости. Обновите выдачу.");
    }

    private static bool ShipmentHasMovements(SqlConnection conn, SqlTransaction tx, long shipmentId)
    {
        using var cmd = new SqlCommand("SELECT TOP(1) id FROM dbo.movements WHERE shipment_id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        return cmd.ExecuteScalar() is not null;
    }

    private static void RequireShipmentCreatedTerminal(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long objectId, CreateState state, DateTime createdAt)
    {
        const string mismatch = "Созданная ведомость не соответствует подтверждённым реквизитам.";
        using (var cmd = new SqlCommand(
            "SELECT object_id,number,recipient,issued_by,CONVERT(bit,fixed),note,fixed_by,[date],created_at,fixed_at " +
            "FROM dbo.shipments WHERE id=@id " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE shipment_id=@id) " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.movements WHERE shipment_id=@id)", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
            using var reader = cmd.ExecuteReader();
            if (reader.FieldCount != 10 || !reader.Read() || reader.IsDBNull(0) ||
                SqlInteger.ReadInt64(reader, 0) != objectId || reader.IsDBNull(1) || reader.GetString(1) !=
                state.NextNumber.ToString(CultureInfo.InvariantCulture) || reader.IsDBNull(2) ||
                reader.GetString(2) != state.LastRecipient || reader.IsDBNull(3) ||
                reader.GetString(3) != state.LastIssuedBy || reader.IsDBNull(4) || reader.GetBoolean(4) ||
                reader.IsDBNull(5) || reader.GetString(5) != "" || reader.IsDBNull(6) || reader.GetString(6) != "" ||
                reader.IsDBNull(7) || reader.GetDateTime(7).Date != createdAt.Date || reader.IsDBNull(8) ||
                reader.GetDateTime(8).ToBinary() != createdAt.ToBinary() || !reader.IsDBNull(9) ||
                reader.Read() || reader.NextResult())
                throw new DBConcurrencyException(mismatch);
        }
        using (var audit = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'shipment' AND entity_id=@id " +
            "AND action=N'create' AND object_id=@obj AND details=@details", conn, tx))
        {
            audit.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
            audit.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            audit.Parameters.Add("@details", SqlDbType.NVarChar, 4000).Value =
                $"{state.ObjectName}: Ведомость № {state.NextNumber}";
            if (SqlInteger.RequireInt64(audit.ExecuteScalar()) != 1) throw new DBConcurrencyException(mismatch);
        }
    }

    private static void RequireShipmentDeletedTerminal(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long objectId, IReadOnlyList<ShipmentLineSnapshot> originals)
    {
        const string mismatch = "Удаление ведомости не подтверждено после записи.";
        using var cmd = new SqlCommand(
            "SELECT (SELECT COUNT_BIG(*) FROM dbo.shipments WHERE id=@id)," +
            "(SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id=@id)," +
            "(SELECT COUNT_BIG(*) FROM dbo.movements WHERE shipment_id=@id)," +
            "(SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'shipment' AND entity_id=@id " +
            "AND action=N'delete' AND object_id=@obj AND " +
            "CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@details))," +
            "(SELECT COUNT_BIG(*) FROM @removed.nodes('/rows/l') AS k(n) " +
            "JOIN dbo.shipment_lines sl ON sl.id=k.n.value('(@id)[1]','bigint'));", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        cmd.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, 128).Value = "Удалён черновик ведомости";
        cmd.Parameters.Add("@removed", SqlDbType.Xml).Value = ShipmentRemovalIdsXml(originals.Select(line => line.LineId), []);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || reader.FieldCount != 5 ||
            SqlInteger.ReadInt64(reader, 0) != 0 || SqlInteger.ReadInt64(reader, 1) != 0 ||
            SqlInteger.ReadInt64(reader, 2) != 0 || SqlInteger.ReadInt64(reader, 3) != 1 ||
            SqlInteger.ReadInt64(reader, 4) != 0 || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException(mismatch);
    }

    private static SqlWriteValue[] ReadFixedHeaderBefore(SqlConnection conn, SqlTransaction tx, long shipmentId)
    {
        using var cmd = new SqlCommand(ShipmentHeaderSql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        using var reader = cmd.ExecuteReader();
        if (reader.FieldCount != ShipmentHeaderCount || !reader.Read())
            throw new DBConcurrencyException("Ведомость не найдена.");
        var row = ReadNativeRow(reader, ShipmentHeaderCount);
        if (reader.Read() || reader.NextResult()) throw new DBConcurrencyException("Неоднозначная ведомость.");
        return row;
    }

    private static void RequireFixedHeaderTerminal(SqlConnection conn, SqlTransaction tx,
        long shipmentId, SqlWriteValue[] expectedHeader, DateTime date, string doc, string recipient, long expectedLines)
    {
        const string mismatch = "Реквизиты проведённой ведомости не подтверждены после записи.";
        if (FixedLedgerProblem(conn, tx, shipmentId) is { } problem)
            throw new DBConcurrencyException(problem);
        using var cmd = new SqlCommand(ShipmentHeaderSql +
            "SELECT position_id,kind,qty,[date],doc,note FROM dbo.movements WHERE shipment_id=@id ORDER BY id;", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        using var reader = cmd.ExecuteReader(CommandBehavior.SequentialAccess);
        RequireNativeShipmentRow(reader, expectedHeader, mismatch);
        if (reader.Read() || !reader.NextResult()) throw new DBConcurrencyException(mismatch);
        long count = 0;
        while (reader.Read())
        {
            if (reader.FieldCount != 6 || reader.IsDBNull(1) || reader.GetString(1) != "out" ||
                reader.IsDBNull(3) || reader.GetDateTime(3) != date.Date || reader.IsDBNull(4) ||
                reader.GetString(4) != doc || reader.IsDBNull(5) || reader.GetString(5) != recipient)
                throw new DBConcurrencyException(mismatch);
            count++;
        }
        if (reader.NextResult() || count == 0 || count != expectedLines)
            throw new DBConcurrencyException(mismatch);
    }

    internal static Task<OwnedShipmentCreate> PrepareOwnedShipmentCreateAsync(string connection, string nonce,
        long objectId, SqlWriteFeedCursor displayed, IReadOnlyList<ShipmentInfo> displayedShipments,
        Guid operation, Guid session, CancellationToken token = default)
    {
        if (objectId <= 0 || displayed is null || displayed.IsPartial || displayedShipments is null ||
            displayedShipments.Any(s => s.Id <= 0))
            throw new SqlWriteDependencyException("Нет полного исходного снимка ведомостей S-01.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed, null, null);
            if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentCreate.FixtureKind) ||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct))
                throw new SqlWriteDependencyException("Создание ведомости S-01 не допущено в этой тестовой сессии.");
            var expected = displayedShipments.ToArray();
            if (!ShipmentsOf(conn, objectId, transaction: tx).SequenceEqual(expected))
                throw new SqlWriteDependencyException("Список ведомостей объекта изменился. Перечитайте данные.");
            var state = ReadCreateState(conn, tx, objectId, locked: false) ??
                throw new SqlWriteDependencyException("Действующий объект не найден.");
            return new OwnedShipmentCreate(nonce, checkpoint.Cursor, objectId, expected, state, operation, session);
        }, token);
    }

    internal static Task<OwnedShipmentDelete> PrepareOwnedShipmentDeleteAsync(string connection, string nonce,
        long objectId, SqlWriteFeedCursor displayed, ShipmentInfo displayedShipment,
        IReadOnlyList<SqlServerShipmentPrintData.NativeLine> displayedLines,
        Guid operation, Guid session, CancellationToken token = default)
    {
        if (objectId <= 0 || displayed is null || displayed.IsPartial || displayedShipment is null ||
            displayedShipment.Id <= 0 || displayedLines is null)
            throw new SqlWriteDependencyException("Нет полного исходного снимка ведомости S-01.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed, null, null);
            if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentDelete.FixtureKind))
                throw new SqlWriteDependencyException("Удаление ведомости S-01 не допущено в этой тестовой сессии.");
            var current = ShipmentsOf(conn, objectId, displayedShipment.Id, ct, tx).SingleOrDefault();
            if (current is null || current != displayedShipment)
                throw new SqlWriteDependencyException("Ведомость изменилась. Перечитайте данные.");
            if (ReadActiveObjectName(conn, tx, objectId, locked: false) is null)
                throw new SqlWriteDependencyException("Действующий объект не найден.");
            if (current.Fixed)
                throw new SqlWriteDependencyException("Ведомость уже выдана. Сначала нажмите «Отменить выдачу».");
            if (ShipmentHasMovements(conn, tx, current.Id))
                throw new SqlWriteDependencyException("У черновика есть складские движения. Удаление запрещено до сверки.");
            var originals = CaptureDisplayedShipmentLines(displayedShipment, displayedLines);
            RequireExactShipmentLines(conn, tx, current.Id, objectId, originals);
            return new OwnedShipmentDelete(nonce, checkpoint.Cursor, objectId, current, originals, operation, session);
        }, token);
    }

    internal static Task<OwnedShipmentHeader> PrepareOwnedShipmentHeaderAsync(string connection, string nonce,
        long objectId, SqlWriteFeedCursor displayed, ShipmentInfo displayedShipment, RowWriteScope? scope,
        string number, DateTime date, string recipient, string issuedBy,
        Guid operation, Guid session, CancellationToken token = default)
    {
        number = number.Trim();
        recipient = recipient.Trim();
        issuedBy = issuedBy.Trim();
        if (number.Length == 0 || number.Length > 32 || recipient.Length > 255 || issuedBy.Length > 255)
            throw new ArgumentException("Проверьте номер (1–32 знака), получателя и выдавшего (до 255 знаков).");
        if (objectId <= 0 || displayed is null || displayed.IsPartial || displayedShipment is null ||
            displayedShipment.Id <= 0 || scope is null)
            throw new SqlWriteDependencyException("Нет полного исходного снимка ведомости S-01.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed, null, null);
            if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentHeader.FixtureKind))
                throw new SqlWriteDependencyException("Изменение реквизитов ведомости S-01 не допущено в этой тестовой сессии.");
            var current = ShipmentsOf(conn, objectId, displayedShipment.Id, ct, tx).SingleOrDefault();
            if (current is null || current != displayedShipment)
                throw new SqlWriteDependencyException("Ведомость изменилась. Перечитайте данные.");
            if (ReadActiveObjectName(conn, tx, objectId, locked: false) is null)
                throw new SqlWriteDependencyException("Действующий объект не найден.");
            if (scope.ObjectId != objectId || scope.Shipment.Id != current.Id || scope.Shipment != current)
                throw new SqlWriteDependencyException("Изменились реквизиты или состав ведомости. Перечитайте данные.");
            if (current.Fixed)
            {
                if (!MatchesWholeShipmentScope(conn, tx, current.Id, objectId, scope))
                    throw new SqlWriteDependencyException("Изменились реквизиты или состав ведомости. Перечитайте данные.");
                if (FixedLedgerProblem(conn, tx, current.Id) is { } problem)
                    throw new SqlWriteDependencyException(problem);
            }
            else if (!MatchesDraftHeaderScope(conn, tx, current.Id, objectId, scope))
                throw new SqlWriteDependencyException("Изменились реквизиты или состав ведомости. Перечитайте данные.");
            return new OwnedShipmentHeader(nonce, checkpoint.Cursor, objectId, current, scope,
                number, date.Date, recipient, issuedBy, operation, session);
        }, token);
    }

    internal sealed class OwnedShipmentCreate : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_shipment_create";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        private readonly SqlWriteScopePlan scope;
        private readonly long objectId;
        private readonly ShipmentInfo[] originalShipments;
        private readonly CreateState originalState;

        internal OwnedShipmentCreate(string nonce, SqlWriteFeedCursor cursor, long objectId,
            ShipmentInfo[] originalShipments, CreateState originalState, Guid operation, Guid session)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial ||
                objectId <= 0 || originalShipments.Any(s => s.Id <= 0) || originalState.NextNumber < 1)
                throw new SqlWriteDependencyException("Не подтверждён исходный снимок создания ведомости.");
            FixtureNonce = nonce;
            this.objectId = objectId;
            this.originalShipments = originalShipments;
            this.originalState = originalState;
            SqlWriteTarget Target(string field) => new(SqlWriteEntity.Object, objectId, field);
            var dependencies = new[]
            {
                new SqlWriteExpectation(Target("shipment_name"), SqlWriteValue.From(originalState.ObjectName)),
                new SqlWriteExpectation(Target("shipment_next_number"), SqlWriteValue.From(originalState.NextNumber)),
                new SqlWriteExpectation(Target("shipment_last_recipient"), SqlWriteValue.From(originalState.LastRecipient)),
                new SqlWriteExpectation(Target("shipment_last_issued_by"), SqlWriteValue.From(originalState.LastIssuedBy)),
                new SqlWriteExpectation(Target("shipment_count"), SqlWriteValue.From(originalShipments.Length))
            };
            Intent = new SqlWriteIntent(operation, session, FixtureKind,
                [new SqlWriteChange(Target("shipment_create"), SqlWriteValue.From((string?)null),
                    SqlWriteValue.From(operation.ToString("N")))],
                dependencies, protocolEpoch: cursor.ProtocolEpoch);
            scope = new SqlWriteScopePlan(new[]
            {
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, objectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, objectId, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive)
            }.Concat(Intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Exclusive))));
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new ArgumentException("Exact shipment create intent required.", nameof(intent));
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: false);
        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: true);

        private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool record)
        {
            RequireIntent(intent);
            var state = ReadCreateState(conn, tx, objectId, locked: true) ??
                throw new SqlWriteDependencyException("Действующий объект не найден.");
            if (state != originalState ||
                !ShipmentsOf(conn, objectId, transaction: tx).SequenceEqual(originalShipments))
                throw new SqlWriteDependencyException("Список ведомостей объекта изменился. Перечитайте данные.");
            var shipmentId = InsertShipmentCore(conn, tx, objectId, originalState, out var createdAt);
            var generated = SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [shipmentId]);
            var receipt = new SqlWriteReceipt(intent,
                intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = generated };
            if (record) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            RequireShipmentCreatedTerminal(conn, tx, shipmentId, objectId, originalState, createdAt);
            return receipt;
        }

        // Ordinary journal reconciliation intentionally reads only the common
        // receipt. Creation also needs its separate durable, owner-bound ID.
        // Never recover it from the latest row or repeat a confirmed INSERT.
        internal Task<SqlWriteExecutionResult> HydrateConfirmedAsync(string connection, Guid ownerSession,
            SqlWriteExecutionResult result, CancellationToken token = default)
        {
            var receipt = SqlWriteReceipt.RequireConfirmed(ownerSession, Intent, result);
            if (receipt.GeneratedIdentity is not null)
            {
                _ = ConfirmedId(ownerSession, result);
                return Task.FromResult(result);
            }
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection, FixtureNonce, (conn, tx, ct) =>
            {
                var payload = SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent),
                    SqlWriteGeneratedIds.PayloadBytes(1), ct) ??
                    throw new InvalidDataException("Нет подтверждённого идентификатора созданной ведомости.");
                return BindConfirmedGeneratedIdentity(ownerSession, result, payload);
            }, token);
        }

        internal SqlWriteExecutionResult BindConfirmedGeneratedIdentity(Guid ownerSession, SqlWriteExecutionResult result,
            byte[] payload)
        {
            var receipt = SqlWriteReceipt.RequireConfirmed(ownerSession, Intent, result);
            if (receipt.GeneratedIdentity is { } existing && !existing.AsSpan().SequenceEqual(payload))
                throw new InvalidDataException("Подтверждённый идентификатор ведомости изменился.");
            var hydrated = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(Intent, receipt.Changes) { GeneratedIdentity = payload.ToArray() }, result.AlreadyRecorded);
            _ = ConfirmedId(ownerSession, hydrated);
            return hydrated;
        }

        internal long ConfirmedId(Guid ownerSession, SqlWriteExecutionResult result)
        {
            var receipt = SqlWriteReceipt.RequireConfirmed(ownerSession, Intent, result);
            var payload = receipt.GeneratedIdentity ??
                throw new InvalidDataException("Нет подтверждённого идентификатора созданной ведомости.");
            var ids = SqlWriteGeneratedIds.Decode(payload, Intent, FixtureNonce, 1);
            if (originalShipments.Any(shipment => shipment.Id == ids[0]))
                throw new InvalidDataException("Идентификатор созданной ведомости уже присутствовал в исходном списке.");
            return ids[0];
        }

        internal bool MatchesReadback(IReadOnlyList<ShipmentInfo> shipments, Guid ownerSession, SqlWriteExecutionResult result)
        {
            var id = ConfirmedId(ownerSession, result);
            var matches = shipments.Where(s => s.Id == id).ToArray();
            return matches.Length == 1 && matches[0] is { Fixed: false, Lines: 0, Note: "" } row &&
                row.Number == originalState.NextNumber.ToString(CultureInfo.InvariantCulture) &&
                row.Recipient == originalState.LastRecipient && row.IssuedBy == originalState.LastIssuedBy;
        }
    }

    internal sealed class OwnedShipmentDelete : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_shipment_delete";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        private readonly SqlWriteScopePlan scope;
        private readonly long objectId;
        private readonly ShipmentInfo original;
        private readonly ShipmentLineSnapshot[] originalLines;
        internal long ShipmentId => original.Id;

        internal OwnedShipmentDelete(string nonce, SqlWriteFeedCursor cursor, long objectId,
            ShipmentInfo original, IReadOnlyList<ShipmentLineSnapshot> originalLines, Guid operation, Guid session)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial ||
                objectId <= 0 || original.Id <= 0 || original.Fixed)
                throw new SqlWriteDependencyException("Не подтверждён исходный снимок удаления ведомости.");
            FixtureNonce = nonce;
            this.objectId = objectId;
            this.original = original;
            this.originalLines = ValidateShipmentLineSnapshot(original, originalLines);
            SqlWriteTarget Target(string field) => new(SqlWriteEntity.Shipment, original.Id, field);
            var dependencies = new[]
            {
                new SqlWriteExpectation(Target("object_id"), SqlWriteValue.From(objectId)),
                new SqlWriteExpectation(Target("fixed"), SqlWriteValue.From(false)),
                new SqlWriteExpectation(Target("number"), SqlWriteValue.From(original.Number)),
                new SqlWriteExpectation(Target("date"), SqlWriteValue.From(NormalizeDate(original.Date))),
                new SqlWriteExpectation(Target("recipient"), SqlWriteValue.From(original.Recipient)),
                new SqlWriteExpectation(Target("issued_by"), SqlWriteValue.From(original.IssuedBy)),
                new SqlWriteExpectation(Target("lines"), SqlWriteValue.From(original.Lines)),
                new SqlWriteExpectation(Target("line_digest"), SqlWriteValue.From(ShipmentLinesDigest(this.originalLines)))
            };
            Intent = new SqlWriteIntent(operation, session, FixtureKind,
                [new SqlWriteChange(Target("present"), SqlWriteValue.From(true), SqlWriteValue.From(false))],
                dependencies, protocolEpoch: cursor.ProtocolEpoch);
            scope = new SqlWriteScopePlan(new[]
            {
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, objectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Shipment, original.Id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Shipment, original.Id, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive)
            }.Concat(Intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Exclusive))));
        }

        private static DateTime NormalizeDate(DateTime value) =>
            DateTime.SpecifyKind(value.Date, DateTimeKind.Unspecified);

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new ArgumentException("Exact shipment delete intent required.", nameof(intent));
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: false);
        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: true);

        private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool record)
        {
            RequireIntent(intent);
            if (!IsActiveShipment(conn, tx, original.Id, objectId))
                throw new SqlWriteDependencyException("Ведомость не принадлежит действующему объекту.");
            var current = ShipmentsOf(conn, objectId, original.Id, transaction: tx).SingleOrDefault();
            if (current is null || current != original || current.Fixed)
                throw new SqlWriteDependencyException("Ведомость изменилась. Перечитайте данные.");
            if (ShipmentHasMovements(conn, tx, original.Id))
                throw new SqlWriteDependencyException("У черновика есть складские движения. Удаление запрещено до сверки.");
            DeleteListCore(conn, tx, original.Id, objectId, originalLines);
            var receipt = new SqlWriteReceipt(intent,
                intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
            if (record) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            RequireShipmentDeletedTerminal(conn, tx, original.Id, objectId, originalLines);
            return receipt;
        }

        internal bool MatchesReadback(IReadOnlyList<ShipmentInfo> shipments, Guid ownerSession, SqlWriteExecutionResult result)
        {
            _ = SqlWriteReceipt.RequireConfirmed(ownerSession, Intent, result);
            return shipments.All(s => s.Id != original.Id);
        }
    }

    internal sealed class OwnedShipmentHeader : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_shipment_header";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        private readonly SqlWriteScopePlan scope;
        private readonly long objectId;
        private readonly ShipmentInfo original;
        private readonly RowWriteScope originalScope;
        private readonly string number;
        private readonly DateTime date;
        private readonly string recipient;
        private readonly string issuedBy;
        private bool expectedFixed => original.Fixed;

        internal OwnedShipmentHeader(string nonce, SqlWriteFeedCursor cursor, long objectId,
            ShipmentInfo original, RowWriteScope originalScope, string number, DateTime date,
            string recipient, string issuedBy, Guid operation, Guid session)
        {
            var normalizedDate = NormalizeDate(date);
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial ||
                objectId <= 0 || original.Id <= 0 || originalScope.Shipment != original ||
                number.Length == 0 || number.Length > 32 || recipient.Length > 255 || issuedBy.Length > 255)
                throw new SqlWriteDependencyException("Не подтверждён исходный снимок реквизитов ведомости.");
            FixtureNonce = nonce;
            this.objectId = objectId;
            this.original = original;
            this.originalScope = originalScope;
            this.number = number;
            this.date = normalizedDate;
            this.recipient = recipient;
            this.issuedBy = issuedBy;
            SqlWriteTarget Target(string field) => new(SqlWriteEntity.Shipment, original.Id, field);
            var changes = new List<SqlWriteChange>();
            void AddChange(string field, SqlWriteValue expectedValue, SqlWriteValue desiredValue)
            {
                if (!expectedValue.Equals(desiredValue))
                    changes.Add(new(Target(field), expectedValue, desiredValue));
            }
            AddChange("number", SqlWriteValue.From(original.Number), SqlWriteValue.From(number));
            AddChange("date", SqlWriteValue.From(NormalizeDate(original.Date)), SqlWriteValue.From(normalizedDate));
            AddChange("recipient", SqlWriteValue.From(original.Recipient), SqlWriteValue.From(recipient));
            AddChange("issued_by", SqlWriteValue.From(original.IssuedBy), SqlWriteValue.From(issuedBy));
            if (changes.Count == 0) throw new ArgumentException("Реквизиты ведомости не изменились.");
            var dependencies = new[]
            {
                new SqlWriteExpectation(Target("object_id"), SqlWriteValue.From(objectId)),
                new SqlWriteExpectation(Target("fixed"), SqlWriteValue.From(original.Fixed)),
                new SqlWriteExpectation(Target("number"), SqlWriteValue.From(original.Number)),
                new SqlWriteExpectation(Target("date"), SqlWriteValue.From(NormalizeDate(original.Date))),
                new SqlWriteExpectation(Target("recipient"), SqlWriteValue.From(original.Recipient)),
                new SqlWriteExpectation(Target("issued_by"), SqlWriteValue.From(original.IssuedBy)),
                new SqlWriteExpectation(Target("lines"), SqlWriteValue.From(original.Lines))
            };
            Intent = new SqlWriteIntent(operation, session, FixtureKind, changes, dependencies,
                protocolEpoch: cursor.ProtocolEpoch);
            scope = new SqlWriteScopePlan(new[]
            {
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, objectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Shipment, original.Id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Shipment, original.Id, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive)
            }.Concat(Intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Exclusive))));
        }

        private static DateTime NormalizeDate(DateTime value) =>
            DateTime.SpecifyKind(value.Date, DateTimeKind.Unspecified);

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new ArgumentException("Exact shipment header intent required.", nameof(intent));
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: false);
        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: true);

        private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool record)
        {
            RequireIntent(intent);
            if (!IsActiveShipment(conn, tx, original.Id, objectId))
                throw new SqlWriteDependencyException("Ведомость не принадлежит действующему объекту.");
            var current = ShipmentsOf(conn, objectId, original.Id, transaction: tx).SingleOrDefault();
            if (current is null || current != original || current.Fixed != expectedFixed)
                throw new SqlWriteDependencyException("Ведомость изменилась. Перечитайте данные.");
            if (original.Fixed)
            {
                if (!MatchesWholeShipmentScope(conn, tx, original.Id, objectId, originalScope))
                    throw new SqlWriteDependencyException("Изменились реквизиты или состав ведомости. Перечитайте данные.");
                if (FixedLedgerProblem(conn, tx, original.Id) is { } problem)
                    throw new SqlWriteDependencyException(problem);
            }
            else if (!MatchesDraftHeaderScope(conn, tx, original.Id, objectId, originalScope))
                throw new SqlWriteDependencyException("Изменились реквизиты или состав ведомости. Перечитайте данные.");

            SqlWriteValue[]? draftExpected = null;
            SqlWriteValue[]? fixedHeader = null;
            if (original.Fixed) fixedHeader = ReadFixedHeaderBefore(conn, tx, original.Id);
            else
            {
                using var read = new SqlCommand(DraftDetailsSql, conn, tx);
                read.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Id;
                using var reader = read.ExecuteReader();
                if (!reader.Read()) throw new SqlWriteDependencyException("Ведомость не найдена.");
                draftExpected = ReadExpectedDraftDetails(reader, number, date, recipient, issuedBy);
            }
            if (!WriteDetailsCore(conn, tx, original.Id, objectId, number, date, recipient, issuedBy, original.Fixed))
                throw new DBConcurrencyException("Не удалось сохранить ведомость.");
            var receipt = new SqlWriteReceipt(intent,
                intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
            if (record) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            if (original.Fixed)
            {
                var expectedHeader = fixedHeader!;
                expectedHeader[4] = SqlWriteValue.From(number);
                expectedHeader[5] = SqlWriteValue.From(NormalizeDate(date));
                expectedHeader[6] = SqlWriteValue.From(recipient);
                expectedHeader[7] = SqlWriteValue.From(issuedBy);
                RequireFixedHeaderTerminal(conn, tx, original.Id, expectedHeader, date,
                    TitleOf(number), recipient, original.Lines);
            }
            else
            {
                using var confirm = new SqlCommand(DraftDetailsSql, conn, tx);
                confirm.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Id;
                using var terminal = confirm.ExecuteReader();
                RequireDraftDetailsTerminal(terminal, draftExpected!);
            }
            return receipt;
        }

        internal bool MatchesReadback(IReadOnlyList<ShipmentInfo> shipments, Guid ownerSession, SqlWriteExecutionResult result)
        {
            _ = SqlWriteReceipt.RequireConfirmed(ownerSession, Intent, result);
            var matches = shipments.Where(s => s.Id == original.Id).ToArray();
            return matches.Length == 1 && matches[0] is { } row &&
                row.Number == number && row.Date.Date == date.Date &&
                row.Recipient == recipient && row.IssuedBy == issuedBy && row.Fixed == original.Fixed;
        }
    }
}
