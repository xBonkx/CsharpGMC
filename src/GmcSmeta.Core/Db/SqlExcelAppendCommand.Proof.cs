using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlExcelAppendCommand
{
    // Bounded identity lists, not an additional workbook or Undo snapshot.
    // The marker is part of the same transaction as the common v2 receipt.
    private sealed record Proof(long[] Sections, long[] Positions, long[] Logs, string Digest, long[] UndoLogs);
    private sealed record Marker(long Id, string Raw, Proof Proof);
    private int SectionCount => blocks.Sum(b => b.Sections.Count);
    private int PositionCount => blocks.Sum(b => b.PositionCount);
    private const int MaxMarkerChars = (MaxRows + MaxSections * 3) * 22 + 512;

    private static bool ExactIds(long[]? ids, int count) =>
        ids is not null && ids.Length == count && ids.All(id => id > 0) &&
        ids.SequenceEqual(ids.Distinct().OrderBy(id => id));

    private void RequireProof(Proof p, bool undo)
    {
        if (!ExactIds(p.Sections, SectionCount) || !ExactIds(p.Positions, PositionCount) ||
            !ExactIds(p.Logs, keys.Count) || !ExactIds(p.UndoLogs, undo ? keys.Count : 0) ||
            p.Logs.Intersect(p.UndoLogs).Any() || p.Digest is not { Length: 64 } ||
            p.Digest.Any(c => !Uri.IsHexDigit(c)))
            throw new SqlWriteDependencyException("Неполная карта импортированных строк или журнала Excel.");
    }

    private static long[] ReadIds(SqlConnection conn, SqlTransaction tx, string sql, int count)
    {
        using var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = 180 };
        using var reader = cmd.ExecuteReader();
        var ids = new List<long>(count);
        while (reader.Read())
        {
            if (ids.Count >= count) throw new DBConcurrencyException("Лишний ID в карте Excel.");
            ids.Add(SqlInteger.ReadInt64(reader, 0));
        }
        var result = ids.ToArray();
        if (reader.NextResult() || !ExactIds(result, count))
            throw new DBConcurrencyException("Неполная карта ID Excel.");
        return result;
    }

    private string MarkerPrefix(Guid operation) =>
        "ExcelAppendV3|" + operation.ToString("N") + "|" + payloadDigest + "|";

    private long WriteAndVerifyMarker(SqlConnection conn, SqlTransaction tx, Proof proof)
    {
        RequireProof(proof, RemovesImport);
        var raw = MarkerPrefix(Intent.OperationId) + JsonSerializer.Serialize(proof);
        if (raw.Length > MaxMarkerChars) throw new SqlWriteDependencyException("Карта Excel превышает предел журнала.");
        using var cmd = new SqlCommand("""
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
            VALUES(SYSDATETIME(),@user,N'contract',@id,@action,@details,@id,@object);
            """, conn, tx);
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value =
            Environment.UserName[..Math.Min(64, Environment.UserName.Length)];
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Identity.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
        cmd.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = RemovesImport ? "excel_append_undo" : "excel_append_operation";
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = raw;
        if (SqlDmlCount.Execute(cmd) != 1) throw new DBConcurrencyException("Не записана квитанция Excel.");
        var actual = ReadMarker(conn, tx, Intent.OperationId, RemovesImport, default);
        if (!StringComparer.Ordinal.Equals(actual.Raw, raw) ||
            proof.Logs.Contains(actual.Id) || proof.UndoLogs.Contains(actual.Id))
            throw new DBConcurrencyException("Квитанция Excel изменена после записи.");
        return actual.Id;
    }

    private Marker ReadMarker(SqlConnection conn, SqlTransaction tx, Guid operation, bool undo, CancellationToken token)
    {
        var prefix = MarkerPrefix(operation);
        using var cmd = new SqlCommand("""
            SELECT TOP(2) id,details FROM dbo.change_log
            WHERE entity=N'contract' AND action=@action
              AND entity_id=@id AND contract_id=@id AND object_id=@object
              AND LEFT(details,LEN(@prefix)) COLLATE Latin1_General_100_BIN2=@prefix
            ORDER BY id;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Identity.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
        cmd.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = undo ? "excel_append_undo" : "excel_append_operation";
        cmd.Parameters.Add("@prefix", SqlDbType.NVarChar, 128).Value = prefix;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read() || reader.IsDBNull(1) || reader.GetChars(1, 0, null, 0, 0) > MaxMarkerChars)
            throw new SqlWriteDependencyException("Нет допустимой квитанции Excel.");
        var id = SqlInteger.ReadInt64(reader, 0);
        var raw = reader.GetString(1);
        if (id <= 0 || reader.Read() || reader.NextResult() || !raw.StartsWith(prefix, StringComparison.Ordinal))
            throw new SqlWriteDependencyException("Неоднозначная квитанция Excel.");
        Proof? proof;
        try { proof = JsonSerializer.Deserialize<Proof>(raw[prefix.Length..]); }
        catch (JsonException) { throw new SqlWriteDependencyException("Некорректная карта квитанции Excel."); }
        if (proof is null) throw new SqlWriteDependencyException("Пустая карта квитанции Excel.");
        RequireProof(proof, undo);
        return new(id, raw, proof);
    }

    private void VerifyAudit(SqlConnection conn, SqlTransaction tx, Proof proof, Guid? undoOperation,
        CancellationToken token)
    {
        // Audit rows are append-only. Undo retires exactly the original log IDs
        // and keeps the original keys/history; redo creates fresh log IDs.
        using var cmd = new SqlCommand("""
            SELECT l.id,l.details,u.id,u.details FROM dbo.change_log l
            JOIN OPENJSON(@logs) WITH (id bigint '$') wanted ON wanted.id=l.id
            LEFT JOIN dbo.change_log u ON u.entity=N'excel_append' AND u.action=N'undo_key'
                 AND u.entity_id=l.id AND u.contract_id=@id AND u.object_id=@object
            WHERE l.entity=N'contract' AND l.action=N'excel_append'
              AND l.entity_id=@id AND l.contract_id=@id AND l.object_id=@object
            ORDER BY l.id,u.id;
            """, conn, tx) { CommandTimeout = 180 };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Identity.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
        AddIds(cmd, "@logs", proof.Logs);
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var remaining = keys.ToHashSet(StringComparer.Ordinal);
        var undoLogs = proof.UndoLogs.ToHashSet();
        var at = 0;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (at >= proof.Logs.Length || SqlInteger.ReadInt64(reader, 0) != proof.Logs[at++] ||
                reader.IsDBNull(1) || !remaining.Remove(reader.GetString(1)))
                throw new SqlWriteDependencyException("Изменены исходные записи журнала Excel.");
            if (undoOperation is Guid undo)
            {
                if (reader.IsDBNull(2) || reader.IsDBNull(3) ||
                    !undoLogs.Remove(SqlInteger.ReadInt64(reader, 2)) ||
                    !StringComparer.Ordinal.Equals(reader.GetString(3), undo.ToString("N")))
                    throw new SqlWriteDependencyException("Нет точной записи отмены исходного Excel-блока.");
            }
            else if (!reader.IsDBNull(2))
                throw new SqlWriteDependencyException("Этот импорт уже отменён.");
        }
        if (at != proof.Logs.Length || remaining.Count != 0 || undoLogs.Count != 0 || reader.NextResult())
            throw new SqlWriteDependencyException("Неполный журнал импорта Excel.");
    }

    private SqlCommand GraphCommand(SqlConnection conn, SqlTransaction tx, Proof proof, string sql)
    {
        var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = 180 };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Identity.ContractId;
        AddIds(cmd, "@sections", proof.Sections);
        AddIds(cmd, "@positions", proof.Positions);
        return cmd;
    }

    private void VerifyLive(SqlConnection conn, SqlTransaction tx, Proof proof, CancellationToken token)
    {
        RequireProof(proof, undo: false);
        using var cmd = GraphCommand(conn, tx, proof, """
            IF EXISTS (
                SELECT id FROM OPENJSON(@sections) WITH (id bigint '$')
                EXCEPT SELECT id FROM dbo.systems WHERE contract_id=@id
            ) OR EXISTS (
                SELECT id FROM OPENJSON(@positions) WITH (id bigint '$')
                EXCEPT SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                JOIN OPENJSON(@sections) WITH (id bigint '$') own ON own.id=s.id WHERE s.contract_id=@id
            ) OR EXISTS (
                SELECT p.id FROM dbo.positions p JOIN OPENJSON(@sections) WITH (id bigint '$') own ON own.id=p.system_id
                EXCEPT SELECT id FROM OPENJSON(@positions) WITH (id bigint '$')
            ) OR EXISTS (
                SELECT 1 FROM dbo.systems s JOIN OPENJSON(@sections) WITH (id bigint '$') own ON own.id=s.parent_id
                WHERE NOT EXISTS(SELECT 1 FROM OPENJSON(@sections) WITH (id bigint '$') child WHERE child.id=s.id)
            ) OR EXISTS (
                SELECT 1 FROM dbo.systems s JOIN OPENJSON(@sections) WITH (id bigint '$') own ON own.id=s.stage_sys_src
            ) OR EXISTS (
                SELECT 1 FROM dbo.positions p JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=p.parent_id
                WHERE NOT EXISTS(SELECT 1 FROM OPENJSON(@positions) WITH (id bigint '$') child WHERE child.id=p.id)
            ) OR EXISTS (
                SELECT 1 FROM dbo.positions p JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=p.stage_src
            ) OR EXISTS (
                SELECT 1 FROM dbo.act_lines a JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=a.position_id
            ) OR EXISTS (
                SELECT 1 FROM dbo.procurement p JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=p.position_id
            ) OR EXISTS (
                SELECT 1 FROM dbo.movements m JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=m.position_id
            ) OR EXISTS (
                SELECT 1 FROM dbo.shipment_lines l JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=l.position_id
            ) THROW 51007,'Excel imported graph has changed or acquired external links',1;
            """);
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        try { cmd.ExecuteNonQuery(); }
        catch (SqlException ex) when (ex.Number == 51007)
        { throw new SqlWriteDependencyException("Импортированные разделы или их связи уже изменились."); }
        if (ImportedDigest(conn, tx, original.Identity.ContractId, proof.Sections, token) != proof.Digest)
            throw new SqlWriteDependencyException("Импортированные данные уже изменились.");
        VerifyAudit(conn, tx, proof, null, token);
    }

    private void VerifyUndone(SqlConnection conn, SqlTransaction tx, Proof proof, Guid undo, CancellationToken token)
    {
        RequireProof(proof, undo: true);
        using var cmd = GraphCommand(conn, tx, proof, """
            IF EXISTS(SELECT 1 FROM dbo.systems s JOIN OPENJSON(@sections) WITH (id bigint '$') own ON own.id=s.id)
              OR EXISTS(SELECT 1 FROM dbo.positions p JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=p.id)
              OR EXISTS(SELECT 1 FROM dbo.systems s JOIN OPENJSON(@sections) WITH (id bigint '$') own ON own.id=s.parent_id OR own.id=s.stage_sys_src)
              OR EXISTS(SELECT 1 FROM dbo.positions p JOIN OPENJSON(@sections) WITH (id bigint '$') own ON own.id=p.system_id)
              OR EXISTS(SELECT 1 FROM dbo.positions p JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=p.parent_id OR own.id=p.stage_src)
              OR EXISTS(SELECT 1 FROM dbo.act_lines a JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=a.position_id)
              OR EXISTS(SELECT 1 FROM dbo.procurement p JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=p.position_id)
              OR EXISTS(SELECT 1 FROM dbo.movements m JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=m.position_id)
              OR EXISTS(SELECT 1 FROM dbo.shipment_lines l JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=l.position_id)
              THROW 51007,'An undone Excel identity still exists',1;
            """);
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        try { cmd.ExecuteNonQuery(); }
        catch (SqlException ex) when (ex.Number == 51007)
        { throw new SqlWriteDependencyException("Не подтверждено удаление собственных строк Excel."); }
        VerifyAudit(conn, tx, proof, undo, token);
    }

    private SqlWriteReceipt RemoveExactOwnImport(SqlConnection conn, SqlTransaction tx)
    {
        var id = original.Identity.ContractId;
        var previous = ReadMarker(conn, tx, history!.PreviousOperation, undo: false, default);
        var proof = previous.Proof;
        VerifyLive(conn, tx, proof, default);
        // A historical specification snapshot can contain imported identities
        // not covered by the plain graph. Refuse rather than infer safety.
        using (var spec = new SqlCommand("""
            IF EXISTS(SELECT 1 FROM dbo.spec_revisions WHERE contract_id=@id)
                THROW 51007,'Excel inverse has specification history',1;
            """, conn, tx))
        {
            spec.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            spec.ExecuteNonQuery();
        }
        var untouched = ExistingDigest(conn, tx, id, default, proof.Sections);
        using (var rows = GraphCommand(conn, tx, proof, """
            DELETE p FROM dbo.positions p
            JOIN OPENJSON(@positions) WITH (id bigint '$') own ON own.id=p.id
            JOIN dbo.systems s ON s.id=p.system_id
            JOIN OPENJSON(@sections) WITH (id bigint '$') sy ON sy.id=s.id
            WHERE s.contract_id=@id
            """))
            if (SqlDmlCount.Execute(rows) != proof.Positions.Length)
                throw new DBConcurrencyException("Неполное удаление собственных позиций Excel.");
        using (var sections = GraphCommand(conn, tx, proof, """
            DELETE s FROM dbo.systems s
            JOIN OPENJSON(@sections) WITH (id bigint '$') own ON own.id=s.id
            WHERE s.contract_id=@id
            """))
            if (SqlDmlCount.Execute(sections) != proof.Sections.Length)
                throw new DBConcurrencyException("Неполное удаление собственных разделов Excel.");
        // Do not delete shared catalog entries or the original audit history.
        using (var retire = new SqlCommand("""
            CREATE TABLE #excel_undo_log_ids(id bigint NOT NULL PRIMARY KEY);
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
              OUTPUT INSERTED.id INTO #excel_undo_log_ids
            SELECT SYSDATETIME(),@user,N'excel_append',l.id,N'undo_key',@operation,@id,@object
            FROM dbo.change_log l JOIN OPENJSON(@logs) WITH (id bigint '$') own ON own.id=l.id
            WHERE l.contract_id=@id AND l.object_id=@object AND l.entity_id=@id
              AND l.entity=N'contract' AND l.action=N'excel_append'
            """, conn, tx))
        {
            retire.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value =
                Environment.UserName[..Math.Min(64, Environment.UserName.Length)];
            retire.Parameters.Add("@operation", SqlDbType.NVarChar, 32).Value = Intent.OperationId.ToString("N");
            retire.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            retire.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
            AddIds(retire, "@logs", proof.Logs);
            if (SqlDmlCount.Execute(retire) != proof.Logs.Length)
                throw new DBConcurrencyException("Не все исходные ключи Excel отменены.");
        }
        var undone = proof with { UndoLogs = ReadIds(conn, tx, "SELECT id FROM #excel_undo_log_ids ORDER BY id", keys.Count) };
        var marker = WriteAndVerifyMarker(conn, tx, undone);
        VerifyUndone(conn, tx, undone, Intent.OperationId, default);
        RequireIndependent(conn, tx, id);
        if (SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, id) != original.Identity ||
            ExistingDigest(conn, tx, id, default, excludeAudit: [.. undone.UndoLogs, marker]) != untouched)
            throw new DBConcurrencyException("Отмена Excel затронула чужие строки или историю.");
        return ExactReceipt();
    }
}
