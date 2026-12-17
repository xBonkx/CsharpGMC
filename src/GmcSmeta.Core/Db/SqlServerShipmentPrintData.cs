using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Read-only print data for a single existing shipment. Export never creates, fixes,
/// unfixes or changes a shipment. The object filter prevents printing another site's list.
/// </summary>
public static class SqlServerShipmentPrintData
{
    public sealed record Line(string Document, string System, string Name, string Unit,
        decimal Quantity, string Note, bool IsSub);
    // Immutable read evidence only; not a new edit baseline. Nullable native
    // columns remain NULL instead of being inferred from formatted captions.
    internal sealed record NativeLine(long LineId, long PositionId, long ContractId, long SystemId,
        long? ParentId, long? QuantityBits, long? SystemOrder, long? PositionOrder,
        string? Kind, string? Number, string? DocumentName, string? System, string? Name, string? Unit, string? Note);

    public sealed record Snapshot(string Number, DateTime Date, string ObjectName,
        string Recipient, string IssuedBy, string Note, bool Fixed, IReadOnlyList<Line> Lines)
    {
        internal long ObjectId { get; init; }
        internal long ShipmentId { get; init; }
        internal IReadOnlyList<NativeLine>? NativeLines { get; init; }
        internal SqlWriteFeedCursor? ReadCursor { get; init; }
        internal IReadOnlySet<string>? ReadKinds { get; init; }
    }

    public static Snapshot Read(SqlConnection conn, long objectId, long shipmentId,
        string? expectedRevision = null)
    {
        ArgumentNullException.ThrowIfNull(conn);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var before = SqlServerDatabase.Revision(conn);
            if (string.IsNullOrWhiteSpace(before) ||
                (expectedRevision is not null && before != expectedRevision))
                throw new InvalidOperationException("Ведомость изменилась. Обновите её перед выгрузкой.");
            var snapshot = ReadCore(conn, objectId, shipmentId);
            if (before == SqlServerDatabase.Revision(conn))
                return snapshot;
            if (expectedRevision is not null) break;
        }
        throw new InvalidOperationException("Ведомость изменилась во время экспорта. Повторите выгрузку.");
    }

    internal static Snapshot ReadOwnedOnWorker(string connectionString, string nonce, long objectId,
        SqlServerShipments.ShipmentInfo expected, SqlWriteFeedCursor displayed, SqlWriteFeedCursor requiredFloor,
        string expectedObjectName,
        IReadOnlyList<NativeLine> visibleLines, IReadOnlySet<string> expectedKinds, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (objectId <= 0 || expected.Id <= 0 || !requiredFloor.IsCompletedContinuationOf(displayed))
            throw new ArgumentException("Exact shipment and complete cursor required.");
        return SqlFeedSnapshot.RunOwnedSchema32OnWorker(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, requiredFloor, out var minimum);
            var kinds = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct);
            if (SqlFeedSnapshot.CannotRetainHistory(cursor, displayed, minimum) || !expectedKinds.SetEquals(kinds))
                throw new SqlWriteDependencyException("Изменилась история или допуск выдачи. Перечитайте ведомость.");
            var snapshot = ReadCore(conn, objectId, expected.Id, tx, ct, captureNative: true);
            if (snapshot.Number != expected.Number || snapshot.Date != expected.Date ||
                snapshot.ObjectName != expectedObjectName ||
                snapshot.Recipient != expected.Recipient || snapshot.IssuedBy != expected.IssuedBy ||
                snapshot.Note != expected.Note || snapshot.Fixed != expected.Fixed ||
                snapshot.Lines.Count != expected.Lines ||
                !SameDisplayedLines(visibleLines, snapshot.NativeLines))
                throw new SqlWriteDependencyException("Ведомость изменилась. Обновите её перед выгрузкой.");
            return snapshot with { ReadCursor = cursor, ReadKinds = kinds };
        }, token);
    }

    internal static Task<SqlWriteFeedCursor> RequireOwnedPrintCurrentAsync(string connectionString, string nonce,
        long objectId, long shipmentId, Snapshot? rendered, CancellationToken token = default)
    {
        if (rendered is not { ReadCursor.IsPartial: false } || rendered.NativeLines is null ||
            rendered.ObjectId != objectId || rendered.ShipmentId != shipmentId)
            throw new SqlWriteDependencyException("Нет полного снимка экспорта ведомости.");
        return SqlKpExportProjection.VerifyAsync(connectionString, nonce, rendered.ReadCursor, rendered.ReadKinds,
            (conn, tx, ct) => ReadCore(conn, objectId, shipmentId, tx, ct, captureNative: true),
            fresh => SamePrint(rendered, fresh), token);
    }

    // Display rows are stored by shipment line id, while the printed form
    // intentionally orders by document/system/position. Compare membership
    // by native id here and compare the actual order at final publication.
    internal static bool SameDisplayedLines(IReadOnlyList<NativeLine> displayed, IReadOnlyList<NativeLine>? current)
    {
        if (current is null || displayed.Count != current.Count) return false;
        var indexed = new Dictionary<long, NativeLine>(displayed.Count);
        foreach (var line in displayed)
            if (line.LineId <= 0 || line.PositionId <= 0 || line.ContractId <= 0 || line.SystemId <= 0 ||
                line.QuantityBits is null || !indexed.TryAdd(line.LineId, line)) return false;
        foreach (var line in current)
            if (!indexed.Remove(line.LineId, out var prior) || prior != line) return false;
        return indexed.Count == 0;
    }

    internal static bool SamePrint(Snapshot rendered, Snapshot fresh) =>
        rendered.NativeLines is { } lines && fresh.NativeLines is { } next &&
        lines.SequenceEqual(next) && rendered.Lines.SequenceEqual(fresh.Lines) &&
        rendered == fresh with
        {
            NativeLines = lines, Lines = rendered.Lines,
            ReadCursor = rendered.ReadCursor, ReadKinds = rendered.ReadKinds
        };

    private static Snapshot ReadCore(SqlConnection conn, long objectId, long shipmentId,
        SqlTransaction? transaction = null, CancellationToken token = default, bool captureNative = false)
    {
        if (objectId <= 0 || shipmentId <= 0)
            throw new ArgumentOutOfRangeException(nameof(shipmentId));
        using var cmd = new SqlCommand(
            "SELECT sh.number,sh.[date],o.name,ISNULL(sh.recipient,N'')," +
            "ISNULL(sh.issued_by,N''),ISNULL(sh.note,N''),sh.fixed " +
            "FROM dbo.shipments sh JOIN dbo.objects o ON o.id=sh.object_id " +
            "WHERE sh.id=@shipment AND sh.object_id=@object; " +
            "SELECT c.kind,ISNULL(c.number,N''),ISNULL(c.name,N''),sy.name,p.name,p.unit,sl.qty,p.parent_id,ISNULL(sl.note,N'')" +
            (captureNative ? ",sl.id,p.id,c.id,sy.id,sy.[order],p.[order],c.number,c.name,sl.note " : " ") +
            "FROM dbo.shipment_lines sl " +
            "JOIN dbo.positions p ON p.id=sl.position_id " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "JOIN dbo.contracts c ON c.id=sy.contract_id " +
            "WHERE sl.shipment_id=@shipment AND c.object_id=@object " +
            "ORDER BY c.id,sy.[order],sy.id,p.[order],p.id,sl.id; " +
            "SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE shipment_id=@shipment;", conn, transaction);
        cmd.Parameters.Add("@shipment", SqlDbType.BigInt).Value = shipmentId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var snapshot = ReadSnapshot(reader, token, captureNative);
        return captureNative ? snapshot with { ObjectId = objectId, ShipmentId = shipmentId } : snapshot;
    }

    // Same three independent result sets and revision fence; one data command.
    // The unfiltered count deliberately detects invalid or foreign-object links.
    internal static Snapshot ReadSnapshot(IDataReader reader, CancellationToken token = default, bool captureNative = false)
    {
        token.ThrowIfCancellationRequested();
        if (!reader.Read()) throw new InvalidOperationException("Ведомость объекта не найдена.");
        var number = reader.IsDBNull(0) ? "" : reader.GetString(0);
        var date = reader.IsDBNull(1) ? DateTime.MinValue : reader.GetDateTime(1);
        var objectName = reader.GetString(2);
        var recipient = reader.GetString(3);
        var issuedBy = reader.GetString(4);
        var note = reader.GetString(5);
        var fixedDocument = !reader.IsDBNull(6) && Convert.ToBoolean(reader.GetValue(6), CultureInfo.InvariantCulture);
        if (reader.Read() || !reader.NextResult())
            throw new InvalidOperationException("Неполная или неоднозначная шапка ведомости.");

        var lines = new List<Line>();
        var native = captureNative ? new List<NativeLine>() : null;
        long? NullableInt(int ordinal) => reader.IsDBNull(ordinal) ? null : SqlInteger.ReadInt64(reader, ordinal);
        string? NullableText(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var kind = reader.IsDBNull(0) ? "" : reader.GetString(0);
            var docNumber = reader.GetString(1);
            var docName = reader.GetString(2);
            var document = kind switch
            {
                "main" => "Договор",
                "dop" => "ДС",
                _ => "КП"
            };
            document += docNumber.Length == 0 ? "" : " № " + docNumber;
            if (docName.Length > 0) document += " — " + docName;
            lines.Add(new Line(document, reader.IsDBNull(3) ? "" : reader.GetString(3),
                reader.IsDBNull(4) ? "" : reader.GetString(4),
                reader.IsDBNull(5) ? "" : reader.GetString(5),
                reader.IsDBNull(6) ? 0m : Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                reader.IsDBNull(8) ? "" : reader.GetString(8), !reader.IsDBNull(7)));
            native?.Add(new NativeLine(SqlInteger.ReadInt64(reader, 9), SqlInteger.ReadInt64(reader, 10),
                SqlInteger.ReadInt64(reader, 11), SqlInteger.ReadInt64(reader, 12), NullableInt(7),
                reader.IsDBNull(6) ? null : BitConverter.DoubleToInt64Bits(
                    Convert.ToDouble(reader.GetValue(6), CultureInfo.InvariantCulture)), NullableInt(13), NullableInt(14),
                NullableText(0), NullableText(15), NullableText(16), NullableText(3), NullableText(4),
                NullableText(5), NullableText(17)));
        }
        if (!reader.NextResult() || !reader.Read() ||
            SqlInteger.ReadInt64(reader, 0) != lines.Count || reader.Read() || reader.NextResult())
            throw new InvalidOperationException("Ведомость содержит строки вне объекта или повреждённые ссылки. Экспорт отменён.");
        token.ThrowIfCancellationRequested();
        return new Snapshot(number, date, objectName, recipient, issuedBy, note, fixedDocument, lines)
        { NativeLines = native?.AsReadOnly() };
    }
}
