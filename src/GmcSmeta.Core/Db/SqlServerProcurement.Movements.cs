using System.Data;
using System.Data.Common;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Atomic contract-scoped movements; the original single-row APIs remain available.</summary>
public static partial class SqlServerProcurement
{
    public sealed record MovementInput(long PositionId, decimal Quantity);

    /// <summary>Offline preflight, before any SQL call. Outgoing issues use fixed shipment lists.</summary>
    public static string? ValidateMovementBatch(IReadOnlyList<MovementInput> rows, string kind)
    {
        if (kind is not ("in" or "out" or "back" or "back_supplier"))
            return "Неизвестный вид движения.";
        if (rows is null || rows.Count == 0)
            return "Не выбраны позиции для движения.";
        if (rows.Count > 2500) return "За один раз можно провести не более 2500 позиций.";
        var ids = new HashSet<long>();
        foreach (var row in rows)
        {
            if (row.PositionId <= 0 || !ids.Add(row.PositionId))
                return "В движении есть повторяющиеся или некорректные позиции.";
            if (row.Quantity <= Eps || row.Quantity > 1_000_000_000m ||
                decimal.Round(row.Quantity, 6) != row.Quantity)
                return "Количество должно быть положительным числом (не более 6 знаков после запятой).";
        }
        return null;
    }

    /// <summary>
    /// Apply receipts/returns in ONE SERIALIZABLE transaction, protecting meta.rev and
    /// checking every position belongs to the supplied contract. No automatic retry after COMMIT.
    /// For "out" use IssueViaListBatch, which preserves shipment-linked history.
    /// </summary>
    public static SqlServerDatabase.SaveResult AddMovements(
        string connectionString, int contractId, IReadOnlyList<MovementInput> rows,
        string kind, DateTime? when, string doc, string note, string expectedRevision,
        CellWriteBaseline? documentBaseline = null)
    {
        var validation = ValidateMovementBatch(rows, kind);
        if (validation is not null)
            return SqlServerDatabase.SaveResult.Fail(validation, expectedRevision);
        if (kind == "out")
            return SqlServerDatabase.SaveResult.Fail(
                "Выдача оформляется только через ведомость выдачи.", expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        CellWriteBaseline? documentBefore;
        try { documentBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId, expectedRevision, rev, documentBaseline); }
        catch (DBConcurrencyException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }
        var count = rows.Count;
        var user = ChangeLog.CurrentUser;
        var problem = ApplyIndependentMovementBatch(conn, tx, contractId, rows, kind, when, doc, note, user);
        if (problem is not null) return SqlServerDatabase.SaveResult.Fail(problem, rev);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, contractId, expectedRevision, rev, updated, documentBefore);
        // A revision trigger can still alter a created row. Never return the
        // provisional receipt unless the staged rows survive the last write.
        List<long>? created = documentBefore is null ? null : new(count);
        VerifyIndependentMovementBatch(conn, tx, contractId, count, kind, when, doc, note, user, created);
        if (documentBefore is not null &&
            (receipt.CommittedDocumentBaseline is not { } after ||
             !MatchesIndependentMovementAppend(documentBefore.Snapshot.Rows("movements"),
                 after.Snapshot.Rows("movements"), created!)))
            throw new DBConcurrencyException("SQL не подтвердил точный состав движений договора.");
        tx.Commit();
        return receipt;
    }

    // Caller owns the transaction, admission, original values and final receipt.
    // Keep staging in this transaction for its terminal verification.
    private static string? ApplyIndependentMovementBatch(SqlConnection conn, SqlTransaction tx,
        int contractId, IReadOnlyList<MovementInput> rows, string kind, DateTime? when, string doc, string note, string user)
    {
        var names = ReadMovementTargets(conn, tx, contractId, rows, requireIssueHierarchy: false);
        if (names is null)
            return "Позиция не найдена в выбранном договоре. Операция отменена.";

        // Capture generated IDs, numeric inputs and exact target ownership.
        // Common movement text/date parameters are verified once per batch.
        using (var create = new SqlCommand(
            """
            CREATE TABLE #gmc_independent_movements(
                id bigint NOT NULL PRIMARY KEY, position_id bigint NOT NULL UNIQUE, qty float NOT NULL,
                system_id bigint NOT NULL, object_id bigint NOT NULL, name_bytes varbinary(max) NOT NULL,
                parent_id bigint NULL, stage_src bigint NULL, out_of_kp bigint NULL, position_qty_bytes binary(8) NULL,
                created_bytes varbinary(32) NULL);
            CREATE TABLE #gmc_independent_movement_audit(
                id bigint NOT NULL PRIMARY KEY, position_id bigint NOT NULL UNIQUE,
                ts_bytes varbinary(32) NULL, object_id bigint NULL,
                details_bytes varbinary(max) NOT NULL, details_length bigint NOT NULL);
            """, conn, tx))
            create.ExecuteNonQuery();
        // Preserve the per-row INSERT and audit statement order/trigger semantics,
        // but send at most 64 movement/audit pairs per provider batch.
        var pending = new List<SqlBatchCommand>(128);
        void FlushWrites()
        {
            if (pending.Count == 0) return;
            if (SqlDmlCount.ExecuteBatch(conn, tx, pending).Any(count => count != 1))
                throw new DBConcurrencyException("Не удалось записать движение позиции и его аудит.");
            pending.Clear();
        }
        foreach (var row in rows)
        {
            var target = names[row.PositionId];
            var name = target.Name;
            var basis = target.ResidualBasis ?? throw new InvalidDataException("Missing independent movement position evidence.");
            var insert = new SqlBatchCommand(
                "INSERT dbo.movements (position_id,kind,qty,[date],doc,note,[user],created_at) " +
                "OUTPUT INSERTED.id,@position,@qty,@system,@object,@name_bytes,@parent,@stage_src,@out_of_kp,@position_qty_bytes," +
                "CONVERT(varbinary(32),INSERTED.created_at) " +
                "INTO #gmc_independent_movements(id,position_id,qty,system_id,object_id,name_bytes,parent_id,stage_src,out_of_kp,position_qty_bytes,created_bytes) " +
                "VALUES (@position,@kind,@qty,@date,@doc,@note,@user,SYSDATETIME())");
            insert.Parameters.Add(new SqlParameter("@position", SqlDbType.BigInt) { Value = row.PositionId });
            insert.Parameters.Add(new SqlParameter("@kind", SqlDbType.NVarChar, 30) { Value = kind });
            insert.Parameters.Add(new SqlParameter("@qty", SqlDbType.Float) { Value = (double)row.Quantity });
            insert.Parameters.Add(new SqlParameter("@system", SqlDbType.BigInt) { Value = target.SystemId });
            insert.Parameters.Add(new SqlParameter("@object", SqlDbType.BigInt) { Value = target.ObjectId });
            insert.Parameters.Add(new SqlParameter("@name_bytes", SqlDbType.VarBinary, -1) { Value = target.NameBytes });
            insert.Parameters.Add(new SqlParameter("@parent", SqlDbType.BigInt) { Value = (object?)basis.ParentId ?? DBNull.Value });
            insert.Parameters.Add(new SqlParameter("@stage_src", SqlDbType.BigInt) { Value = (object?)basis.StageSource ?? DBNull.Value });
            insert.Parameters.Add(new SqlParameter("@out_of_kp", SqlDbType.BigInt) { Value = (object?)basis.Outside ?? DBNull.Value });
            insert.Parameters.Add(new SqlParameter("@position_qty_bytes", SqlDbType.Binary, 8) { Value = (object?)basis.QuantityBytes ?? DBNull.Value });
            insert.Parameters.Add(new SqlParameter("@date", SqlDbType.Date) { Value = (object?)when?.Date ?? DBNull.Value });
            insert.Parameters.Add(new SqlParameter("@doc", SqlDbType.NVarChar, -1) { Value = doc ?? "" });
            insert.Parameters.Add(new SqlParameter("@note", SqlDbType.NVarChar, -1) { Value = note ?? "" });
            insert.Parameters.Add(new SqlParameter("@user", SqlDbType.NVarChar, 255) { Value = user });
            pending.Add(insert);

            var log = new SqlBatchCommand(
                "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
                "OUTPUT INSERTED.id,@position,CONVERT(varbinary(32),INSERTED.ts),INSERTED.object_id," +
                "CONVERT(varbinary(max),@details),DATALENGTH(@details) " +
                "INTO #gmc_independent_movement_audit(id,position_id,ts_bytes,object_id,details_bytes,details_length) " +
                "VALUES (SYSDATETIME(),@user,N'movement',@position,@kind,@details,@contract)");
            log.Parameters.Add(new SqlParameter("@user", SqlDbType.NVarChar, 255) { Value = user });
            log.Parameters.Add(new SqlParameter("@position", SqlDbType.BigInt) { Value = row.PositionId });
            log.Parameters.Add(new SqlParameter("@kind", SqlDbType.NVarChar, 30) { Value = kind });
            log.Parameters.Add(new SqlParameter("@details", SqlDbType.NVarChar, -1) { Value =
                $"{name[..Math.Min(60, name.Length)]}: {MovementKindLabel(kind)} {row.Quantity:0.######}" +
                (when is null ? "" : $" ({when.Value:dd.MM.yyyy})") +
                (string.IsNullOrWhiteSpace(doc) ? "" : $", {doc}") });
            log.Parameters.Add(new SqlParameter("@contract", SqlDbType.BigInt) { Value = contractId });
            pending.Add(log);
            if (pending.Count >= 128) FlushWrites();
        }
        FlushWrites();
        return null;
    }

    private static void VerifyIndependentMovementBatch(SqlConnection conn, SqlTransaction tx,
        int contractId, int count, string kind, DateTime? when, string doc, string note, string user,
        List<long>? created)
    {
        // OUTPUT identifies the created rows before triggers run. Prove the
        // same rows, paired audit and owner at the caller's final transactional boundary.
        using (var verify = new SqlCommand("""
            IF (SELECT COUNT_BIG(*) FROM #gmc_independent_movements)<>@count
               OR (SELECT COUNT_BIG(*) FROM #gmc_independent_movement_audit)<>@count
               OR EXISTS(
                SELECT e.id FROM #gmc_independent_movements e
                LEFT JOIN dbo.movements m ON m.id=e.id
                LEFT JOIN dbo.positions p ON p.id=m.position_id
                LEFT JOIN dbo.systems sy ON sy.id=p.system_id
                LEFT JOIN dbo.contracts c ON c.id=sy.contract_id
                LEFT JOIN dbo.objects o ON o.id=c.object_id
                LEFT JOIN #gmc_independent_movement_audit a ON a.position_id=e.position_id
                LEFT JOIN dbo.change_log l ON l.id=a.id
                WHERE m.id IS NULL OR c.id IS NULL OR o.id IS NULL
                   OR c.id<>@contract OR c.locked IS NULL OR c.locked<>0
                   OR p.system_id<>e.system_id OR c.object_id<>e.object_id
                   OR p.name IS NULL OR DATALENGTH(p.name)<>DATALENGTH(e.name_bytes)
                   OR CONVERT(varbinary(max),p.name)<>e.name_bytes
                   OR ISNULL(o.archived,0)<>0 OR ISNULL(c.stage_rest,0)<>0
                   OR m.shipment_id IS NOT NULL
                   OR a.id IS NULL OR l.id IS NULL
                   OR EXISTS(
                    SELECT CONVERT(varbinary(32),l.ts),l.entity_id,l.contract_id,l.object_id,
                           CONVERT(varbinary(max),l.[user]),DATALENGTH(l.[user]),
                           CONVERT(varbinary(max),l.entity),DATALENGTH(l.entity),
                           CONVERT(varbinary(max),l.action),DATALENGTH(l.action),
                           CONVERT(varbinary(max),l.details),DATALENGTH(l.details)
                    EXCEPT
                    SELECT a.ts_bytes,e.position_id,@contract,a.object_id,
                           CONVERT(varbinary(max),@user),DATALENGTH(@user),
                           CONVERT(varbinary(max),N'movement'),DATALENGTH(N'movement'),
                           CONVERT(varbinary(max),@kind),DATALENGTH(@kind),
                           a.details_bytes,a.details_length)
                   OR EXISTS(
                    SELECT p.parent_id,p.stage_src,CONVERT(bigint,p.out_of_kp),CONVERT(binary(8),p.qty)
                    EXCEPT
                    SELECT e.parent_id,e.stage_src,e.out_of_kp,e.position_qty_bytes)
                   OR EXISTS(
                    SELECT m.position_id,m.qty,m.[date],CONVERT(varbinary(32),m.created_at),
                        CONVERT(varbinary(max),m.kind),DATALENGTH(m.kind),
                        CONVERT(varbinary(max),m.doc),DATALENGTH(m.doc),
                        CONVERT(varbinary(max),m.note),DATALENGTH(m.note),
                        CONVERT(varbinary(max),m.[user]),DATALENGTH(m.[user])
                    EXCEPT
                    SELECT e.position_id,e.qty,@date,e.created_bytes,
                        CONVERT(varbinary(max),@kind),DATALENGTH(@kind),
                        CONVERT(varbinary(max),@doc),DATALENGTH(@doc),
                        CONVERT(varbinary(max),@note),DATALENGTH(@note),
                        CONVERT(varbinary(max),@user),DATALENGTH(@user)))
                THROW 51007,'Independent movement batch readback mismatch',1;
            IF @returnIds=1 SELECT id FROM #gmc_independent_movements ORDER BY id;
            DROP TABLE #gmc_independent_movement_audit;
            DROP TABLE #gmc_independent_movements;
            """, conn, tx))
        {
            verify.Parameters.Add("@count", SqlDbType.Int).Value = count;
            verify.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            verify.Parameters.Add("@kind", SqlDbType.NVarChar, 30).Value = kind;
            verify.Parameters.Add("@date", SqlDbType.Date).Value = (object?)when?.Date ?? DBNull.Value;
            verify.Parameters.Add("@doc", SqlDbType.NVarChar, -1).Value = doc ?? "";
            verify.Parameters.Add("@note", SqlDbType.NVarChar, -1).Value = note ?? "";
            verify.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = user;
            verify.Parameters.Add("@returnIds", SqlDbType.Bit).Value = created is not null;
            if (created is null)
            {
                verify.ExecuteNonQuery();
                return;
            }
            using var reader = verify.ExecuteReader();
            while (reader.Read()) created.Add(SqlInteger.ReadInt64(reader, 0));
            if (created.Count != count || reader.NextResult())
                throw new DBConcurrencyException("SQL не подтвердил ID созданных движений.");
        }
    }

    // The existing document snapshots contain independent movements in native
    // ID order. Match their exact delta without a second ledger query or table copy.
    internal static bool MatchesIndependentMovementAppend(
        IReadOnlyList<Dictionary<string, object?>> before,
        IReadOnlyList<Dictionary<string, object?>> after, IReadOnlyList<long> created)
    {
        if (created.Count == 0 || after.Count - before.Count != created.Count) return false;
        int originalIndex = 0, createdIndex = 0;
        long lastId = 0;
        foreach (var row in after)
        {
            var raw = row.GetValueOrDefault("id");
            if (raw is not (byte or short or int or long)) return false;
            var id = SqlInteger.RequireInt64(raw);
            if (id <= lastId) return false;
            lastId = id;
            if (createdIndex < created.Count && id == created[createdIndex])
                createdIndex++;
            else if (originalIndex < before.Count && CellWriteBaseline.SameCanonicalRow(before[originalIndex], row))
                originalIndex++;
            else return false;
        }
        return originalIndex == before.Count && createdIndex == created.Count;
    }

    // Same exact contract/lock/archive/work-name guards as the original single
    // target reads. The additional hierarchy predicate belongs only to issue.
    // Read every chunk before the first movement or shipping-ledger mutation.
    private sealed record MovementTarget(string Name, long SystemId, long ObjectId, byte[] NameBytes,
        IndependentMovementBasis? ResidualBasis);

    // Keep native NULLs, and capture the physical position quantity without
    // decimal conversion/rounding. This is the position basis, not a ledger sum.
    internal sealed record IndependentMovementBasis(long? ParentId, long? StageSource, long? Outside, byte[]? QuantityBytes);

    internal static IndependentMovementBasis ReadIndependentMovementBasis(DbDataReader reader, int ordinal)
    {
        long? ReadId(int offset) => reader.IsDBNull(ordinal + offset) ? null : SqlInteger.ReadInt64(reader, ordinal + offset);
        var bytes = reader.IsDBNull(ordinal + 3) ? null : reader.GetFieldValue<byte[]>(ordinal + 3);
        if (bytes is not null && bytes.Length != 8)
            throw new InvalidDataException("Unexpected independent movement quantity evidence.");
        return new(ReadId(0), ReadId(1), ReadId(2), bytes);
    }

    private static Dictionary<long, MovementTarget>? ReadMovementTargets(
        SqlConnection conn, SqlTransaction tx, int contractId,
        IReadOnlyList<MovementInput> rows, bool requireIssueHierarchy)
    {
        var names = new Dictionary<long, MovementTarget>(rows.Count);
        foreach (var chunk in rows.Chunk(256))
        {
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            var parameters = new string[chunk.Length];
            for (var i = 0; i < chunk.Length; i++)
            {
                var parameter = "@p" + i.ToString(CultureInfo.InvariantCulture);
                parameters[i] = parameter;
                cmd.Parameters.Add(parameter, SqlDbType.BigInt).Value = chunk[i].PositionId;
            }
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            cmd.CommandText =
                "SELECT p.id,p.name,p.system_id,c.object_id,CONVERT(varbinary(max),p.name)" +
                (requireIssueHierarchy ? " " : ",p.parent_id,p.stage_src,CONVERT(bigint,p.out_of_kp),CONVERT(binary(8),p.qty) ") +
                "FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) " +
                "JOIN dbo.systems sy ON sy.id=p.system_id " +
                "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=sy.contract_id " +
                "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
                (requireIssueHierarchy
                    ? "LEFT JOIN dbo.positions parent ON parent.id=p.parent_id AND parent.system_id=p.system_id "
                    : "") +
                "WHERE sy.contract_id=@contract AND c.locked=0 " +
                "AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0 " +
                (requireIssueHierarchy
                    ? "AND (p.parent_id IS NULL OR (parent.id IS NOT NULL AND parent.parent_id IS NULL)) "
                    : "") +
                "AND p.id IN (" + string.Join(",", parameters) + ")";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                if (reader.IsDBNull(1)) return null;
                var name = reader.GetString(1);
                if (EstimateStatistics.IsWorkName(name) || !names.TryAdd(id, new MovementTarget(name,
                        SqlInteger.ReadInt64(reader, 2), SqlInteger.ReadInt64(reader, 3), reader.GetFieldValue<byte[]>(4),
                        requireIssueHierarchy ? null : ReadIndependentMovementBasis(reader, 5))))
                    return null;
            }
            if (chunk.Any(row => !names.ContainsKey(row.PositionId))) return null;
        }
        return names.Count == rows.Count ? names : null;
    }

    /// <summary>
    /// Edit an independent movement, never one tied to a fixed issue sheet.
    /// Revision/contract checks and update/log are atomic.
    /// </summary>
    public static SqlServerDatabase.SaveResult EditMovement(
        string connectionString, int contractId, long positionId, long movementId,
        decimal qty, DateTime? when, string doc, string note, string expectedRevision,
        CellWriteBaseline? documentBaseline = null)
    {
        var error = ValidateMovementBatch(new[] { new MovementInput(positionId, qty) }, "in");
        if (error is not null) return SqlServerDatabase.SaveResult.Fail(error, expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        CellWriteBaseline? documentBefore;
        try { documentBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId, expectedRevision, rev, documentBaseline); }
        catch (DBConcurrencyException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }
        var problem = ApplyIndependentMovementEdit(conn, tx, contractId, positionId, movementId, qty, when, doc, note,
            out var expected, out var ledger);
        if (problem is not null) return SqlServerDatabase.SaveResult.Fail(problem, rev);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, contractId, expectedRevision, rev, updated, documentBefore);
        // The revision write may run triggers too. Prove the same target and
        // position after all writes, while rollback still remains possible.
        VerifyIndependentMovementEdit(conn, tx, contractId, positionId, movementId, expected!);
        VerifyIndependentMovementLedger(conn, tx, positionId, movementId, ledger, BitConverter.DoubleToInt64Bits((double)qty));
        tx.Commit();
        return receipt;
    }

    private static string? ApplyIndependentMovementEdit(SqlConnection conn, SqlTransaction tx,
        int contractId, long positionId, long movementId, decimal qty, DateTime? when, string doc, string note,
        out MovementMutationOriginal? expected, out IndependentMovementLedger? ledger)
    {
        expected = null;
        ledger = null;
        var before = ReadMovementMutationOriginal(conn, tx, contractId, positionId, movementId, true, out var indexName);
        if (before is null || IndependentMovementError(before.Id, before.PositionId, before.Kind, before.ShipmentId, positionId) is not null)
            return "Движение не найдено или связано с ведомостью. Редактирование отменено.";
        ledger = CaptureIndependentMovementLedger(conn, tx, before, indexName);
        using (var update = new SqlCommand(
            "UPDATE m SET qty=@qty,[date]=@date,doc=@doc,note=@note " +
            "FROM dbo.movements m WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.positions p ON p.id=m.position_id " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=sy.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE m.id=@id AND m.position_id=@position AND sy.contract_id=@contract AND c.locked=0 " +
            "AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0 " +
            "AND m.shipment_id IS NULL AND m.kind IN (N'in',N'out',N'back',N'back_supplier')", conn, tx))
        {
            update.Parameters.Add("@qty", SqlDbType.Float).Value = (double)qty;
            update.Parameters.Add("@date", SqlDbType.Date).Value = (object?)when?.Date ?? DBNull.Value;
            update.Parameters.Add("@doc", SqlDbType.NVarChar, -1).Value = doc ?? "";
            update.Parameters.Add("@note", SqlDbType.NVarChar, -1).Value = note ?? "";
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = movementId;
            update.Parameters.Add("@position", SqlDbType.BigInt).Value = positionId;
            update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            if (SqlDmlCount.Execute(update) != 1)
                return "Движение не найдено или связано с ведомостью. Редактирование отменено.";
        }
        using (var log = new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (SYSDATETIME(),@user,N'movement',@id,N'edit',@details,@contract)", conn, tx))
        {
            log.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = movementId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                $"Изменено движение позиции {positionId}: {qty:0.######}, {when:dd.MM.yyyy}, {doc}";
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Не удалось записать аудит изменения движения.");
        }
        expected = before with { Quantity = (double)qty, Date = when?.Date,
            Document = doc ?? "", Note = note ?? "" };
        return null;
    }

    private static void VerifyIndependentMovementEdit(SqlConnection conn, SqlTransaction tx,
        int contractId, long positionId, long movementId, MovementMutationOriginal expected)
    {
        var actual = ReadMovementMutationOriginal(conn, tx, contractId, positionId, movementId);
        if (actual is null || actual != expected ||
            BitConverter.DoubleToInt64Bits(actual.Quantity) != BitConverter.DoubleToInt64Bits(expected.Quantity))
            throw new DBConcurrencyException("SQL не подтвердил точное изменение движения.");
    }

    // SQL-native originals are separate from the rounded/null-normalized
    // display history. Preserve identity, author, kind and owner on edit.
    private sealed record MovementMutationOriginal(long Id, long PositionId, string Kind,
        double Quantity, DateTime? Date, string? Document, string? Note, string? User,
        long? ShipmentId, string? PositionName, long SystemId, long ObjectId, DateTime? CreatedAt,
        (long? ParentId, long? StageSource, long? Outside, long? QuantityBits) PositionBasis);

    private static MovementMutationOriginal? ReadMovementMutationOriginal(SqlConnection conn, SqlTransaction tx,
        int contractId, long positionId, long movementId, bool lockRows = true,bool boundedText=false) =>
        ReadMovementMutationOriginal(conn, tx, contractId, positionId, movementId, false, out _, lockRows,boundedText);

    private static MovementMutationOriginal? ReadMovementMutationOriginal(SqlConnection conn, SqlTransaction tx,
        int contractId, long positionId, long movementId, bool findLedgerIndex, out string? indexName, bool lockRows = true,bool boundedText=false)
    {
        indexName = null;
        const string originalSql = """
            SELECT m.id,m.position_id,m.kind,m.qty,m.[date],m.doc,m.note,m.[user],
                   m.shipment_id,p.name,p.system_id,c.object_id,m.created_at,
                   p.parent_id,p.stage_src,CONVERT(bigint,p.out_of_kp),CONVERT(binary(8),p.qty)
            FROM dbo.movements m WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.positions p WITH (HOLDLOCK) ON p.id=m.position_id
            JOIN dbo.systems sy WITH (HOLDLOCK) ON sy.id=p.system_id
            JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=sy.contract_id
            JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id
            WHERE m.id=@mid AND m.position_id=@position AND sy.contract_id=@contract
              AND c.locked=0 AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0;
            """;
        var query = lockRows ? originalSql : originalSql.Replace(" WITH (UPDLOCK,HOLDLOCK)", "", StringComparison.Ordinal)
            .Replace(" WITH (HOLDLOCK)", "", StringComparison.Ordinal);
        using var read = new SqlCommand(query + (findLedgerIndex ? "\n" + IndependentMovementIndexSql : ""), conn, tx);
        read.Parameters.Add("@mid", SqlDbType.BigInt).Value = movementId;
        read.Parameters.Add("@position", SqlDbType.BigInt).Value = positionId;
        read.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        using var reader = read.ExecuteReader();
        if (!reader.Read())
        {
            if (!findLedgerIndex && reader.NextResult()) throw new InvalidDataException("Unexpected movement read result.");
            return null;
        }
        if(boundedText)
        {
            var budget=new SqlFeedProjectionBudget();
            foreach(var ordinal in new[]{2,5,6,7,9})budget.Charge(reader,ordinal);
        }
        string? Text(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        var basis = ReadIndependentMovementBasis(reader, 13);
        // Keep bytewise evidence in a value-equality tuple, not a byte[] reference.
        var original = new MovementMutationOriginal(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1),
            Text(2) ?? "", reader.GetDouble(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4),
            Text(5), Text(6), Text(7), reader.IsDBNull(8) ? null : SqlInteger.ReadInt64(reader, 8),
            Text(9), SqlInteger.ReadInt64(reader, 10), SqlInteger.ReadInt64(reader, 11),
            reader.IsDBNull(12) ? null : reader.GetDateTime(12),
            (basis.ParentId, basis.StageSource, basis.Outside,
                basis.QuantityBytes is { } bytes ? BitConverter.ToInt64(bytes) : null));
        if (reader.Read()) throw new InvalidDataException("Ambiguous movement original.");
        if (findLedgerIndex)
        {
            if (!reader.NextResult() || reader.FieldCount != 1)
                throw new InvalidDataException("Missing movement range metadata.");
            if (reader.Read())
            {
                indexName = reader.GetString(0);
                if (reader.Read()) throw new InvalidDataException("Ambiguous movement range metadata.");
            }
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected movement read result.");
        return original;
    }

    // Only the native, unfiltered leading position key can authorize this
    // extra proof; an unavailable/oversized range does not extend legacy admission.
    private const int IndependentMovementLedgerLimit = 4096;
    private const string LeadingPositionIndexPrefix = """
        SELECT TOP (1) i.name FROM sys.indexes i
        JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
          AND k.key_ordinal=1 AND k.is_included_column=0
        JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
        WHERE i.object_id=
        """;
    private const string LeadingPositionIndexSuffix = """
         AND i.type IN (1,2) AND i.data_space_id>0
          AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
          AND c.name=N'position_id' AND c.system_type_id=TYPE_ID(N'bigint')
          AND c.user_type_id=c.system_type_id AND c.max_length=8 AND c.is_computed=0
        ORDER BY i.index_id;
        """;
    internal const string IndependentMovementIndexSql = LeadingPositionIndexPrefix +
        "OBJECT_ID(N'dbo.movements',N'U')" + LeadingPositionIndexSuffix;

    internal readonly record struct IndependentMovementLedgerRow(long Id, string? Kind, long? Shipment, long? QuantityBits);
    private sealed record IndependentMovementLedger(string IndexName, IReadOnlyList<IndependentMovementLedgerRow> Rows);

    internal static string IndependentMovementLedgerSql(string indexName, bool boundedKind = false, bool lockRows = true)
    {
        if (string.IsNullOrEmpty(indexName) || indexName.Length > 128)
            throw new InvalidDataException("Invalid movement index name.");
        // Only a sys.indexes identifier is interpolated; brackets are escaped.
        // No ordering step: stock Pilot has (position_id, kind), not (position_id, id).
        var indexIdentifier = "[" + indexName.Replace("]", "]]", StringComparison.Ordinal) + "]";
        // The narrow receipt proof never materializes an unsupported long historical kind.
        var kind = boundedKind ? "CASE WHEN DATALENGTH(m.kind)<=64 THEN LEFT(m.kind,32) END" : "m.kind";
        return $"""
            SELECT TOP (@take) m.id,{kind},m.shipment_id,m.qty
            FROM dbo.movements AS m WITH ({(lockRows ? "HOLDLOCK," : "")}FORCESEEK ({indexIdentifier} (position_id)))
            WHERE m.position_id=@position;
            """;
    }

    private static IReadOnlyList<IndependentMovementLedgerRow>? ReadIndependentMovementLedger(
        SqlConnection conn, SqlTransaction tx, long positionId, string indexName, bool firstReceipt = false, bool lockRows = true, int? receiptRows = null)
    {
        if(receiptRows is not (null or 1 or 2 or 3)) throw new ArgumentOutOfRangeException(nameof(receiptRows));
        var limit = receiptRows ?? (firstReceipt ? 1 : IndependentMovementLedgerLimit);
        using var command = new SqlCommand(IndependentMovementLedgerSql(indexName, boundedKind: firstReceipt || receiptRows.HasValue, lockRows: lockRows), conn, tx);
        command.Parameters.Add("@take", SqlDbType.Int).Value = limit + 1;
        command.Parameters.Add("@position", SqlDbType.BigInt).Value = positionId;
        using var reader = command.ExecuteReader();
        var rows = new List<IndependentMovementLedgerRow>();
        while (reader.Read())
        {
            if (rows.Count == limit) return null;
            rows.Add(new(SqlInteger.ReadInt64(reader, 0), reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : SqlInteger.ReadInt64(reader, 2),
                reader.IsDBNull(3) ? null : BitConverter.DoubleToInt64Bits(reader.GetDouble(3))));
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected movement ledger result.");
        return rows;
    }

    private static IndependentMovementLedger? CaptureIndependentMovementLedger(SqlConnection conn, SqlTransaction tx,
        MovementMutationOriginal target, string? indexName)
    {
        if (indexName is null || ReadIndependentMovementLedger(conn, tx, target.PositionId, indexName) is not { } rows)
            return null;
        if (!rows.Contains(new(target.Id, target.Kind, target.ShipmentId, BitConverter.DoubleToInt64Bits(target.Quantity))))
            throw new DBConcurrencyException("Движение отсутствует в исходном журнале позиции.");
        return new(indexName, rows);
    }

    internal static bool MatchesIndependentMovementLedger(IReadOnlyList<IndependentMovementLedgerRow> before,
        IReadOnlyList<IndependentMovementLedgerRow>? after, long target, long? editedQuantityBits)
    {
        var deleting = editedQuantityBits is null;
        if (target <= 0 || after is null || after.Count != before.Count - (deleting ? 1 : 0)) return false;
        var remaining = new Dictionary<long, IndependentMovementLedgerRow>(before.Count);
        foreach (var row in before)
            if (row.Id <= 0 || !remaining.TryAdd(row.Id, row)) return false;
        if (!remaining.TryGetValue(target, out var original) || original.Shipment is not null) return false;
        if (deleting) remaining.Remove(target);
        else remaining[target] = original with { QuantityBits = editedQuantityBits };
        foreach (var row in after)
            if (!remaining.Remove(row.Id, out var expected) || expected != row) return false;
        return remaining.Count == 0;
    }

    private static void VerifyIndependentMovementLedger(SqlConnection conn, SqlTransaction tx, long positionId,
        long movementId, IndependentMovementLedger? ledger, long? editedQuantityBits)
    {
        if (ledger is not null && !MatchesIndependentMovementLedger(ledger.Rows,
            ReadIndependentMovementLedger(conn, tx, positionId, ledger.IndexName), movementId, editedQuantityBits))
            throw new DBConcurrencyException("SQL не подтвердил точный остаток движений позиции.");
    }

    /// <summary>
    /// Multi-line issue through a fixed dated shipment. All lines, backing movements,
    /// direct-to-site flags and revision are committed together, never partially.
    /// Shipment-linked movements cannot be edited/deleted directly.
    /// </summary>
    public static (long ShipmentId, string Revision) IssueViaListBatch(
        string connectionString, int contractId, IReadOnlyList<MovementInput> rows,
        DateTime when, string recipient, bool directToSite, string expectedRevision)
    {
        var result = IssueViaListBatch(connectionString, contractId, rows, when, recipient, directToSite, expectedRevision, null);
        return (result.ShipmentId, result.Receipt.Revision);
    }

    public static (long ShipmentId, SqlServerDatabase.SaveResult Receipt) IssueViaListBatch(
        string connectionString, int contractId, IReadOnlyList<MovementInput> rows,
        DateTime when, string recipient, bool directToSite, string expectedRevision,
        CellWriteBaseline? documentBaseline)
    {
        var error = ValidateMovementBatch(rows, "out");
        if (error is not null) throw new ArgumentException(error);
        if ((recipient?.Length ?? 0) > 255) throw new ArgumentException("Получатель: не более 255 символов.");
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) throw new InvalidOperationException("Отсутствует meta.rev.");
        var documentBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId,
            expectedRevision, rev, documentBaseline);

        long objectId;
        using (var obj = new SqlCommand(
            "SELECT object_id FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) " +
            "WHERE id=@contract AND locked=0 AND kind IN (N'main',N'dop')", conn, tx))
        {
            obj.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            var value = obj.ExecuteScalar();
            if (value is null or DBNull) throw new InvalidOperationException("Договор не найден.");
            objectId = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        // Validate ALL source positions before touching the shipping ledger.
        if (ReadMovementTargets(conn, tx, contractId, rows, requireIssueHierarchy: true) is null)
            throw new InvalidOperationException("Позиция вне договора; выдача отменена.");

        long shipmentId = 0;
        var created = false;
        using (var find = new SqlCommand(
            "SELECT TOP(1) id FROM dbo.shipments WITH (UPDLOCK,HOLDLOCK) " +
            "WHERE object_id=@object AND fixed=1 AND [date]=@date " +
            "AND (@recipient=N'' OR ISNULL(recipient,N'')=@recipient) ORDER BY id DESC", conn, tx))
        {
            find.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            find.Parameters.Add("@date", SqlDbType.Date).Value = when.Date;
            find.Parameters.Add("@recipient", SqlDbType.NVarChar, 255).Value = recipient ?? "";
            var result = find.ExecuteScalar();
            if (result is not null and not DBNull)
                shipmentId = Convert.ToInt64(result, CultureInfo.InvariantCulture);
        }
        if (shipmentId != 0 && SqlServerShipments.FixedLedgerProblem(conn, tx, shipmentId) is { } problem)
            throw new InvalidOperationException(problem);
        if (shipmentId == 0)
        {
            var number = 1;
            using (var nums = new SqlCommand(
                "SELECT number FROM dbo.shipments WITH (UPDLOCK,HOLDLOCK) WHERE object_id=@object", conn, tx))
            {
                nums.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
                using var reader = nums.ExecuteReader();
                while (reader.Read())
                {
                    var raw = (reader.IsDBNull(0) ? "" : reader.GetString(0)).Trim('№', ' ');
                    if (int.TryParse(raw, out var n) && n >= number)
                        number = n + 1;
                }
            }
            using var insert = new SqlCommand(
                "INSERT dbo.shipments (object_id,number,[date],recipient,issued_by,note," +
                "fixed,fixed_at,fixed_by) OUTPUT INSERTED.id " +
                "VALUES (@object,@number,@date,@recipient,N'',N'создана из «Закупок»',1,SYSDATETIME(),@user)", conn, tx);
            insert.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            insert.Parameters.Add("@number", SqlDbType.NVarChar, 50).Value = number.ToString(CultureInfo.InvariantCulture);
            insert.Parameters.Add("@date", SqlDbType.Date).Value = when.Date;
            insert.Parameters.Add("@recipient", SqlDbType.NVarChar, 255).Value = recipient ?? "";
            insert.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            shipmentId = SqlInteger.RequireInt64(insert.ExecuteScalar());
            created = true;
        }

        var originals = SqlServerShipments.ReadLinkedLineQuantities(conn, tx, shipmentId,
            rows.Select(row => row.PositionId).ToArray(), fixedList: true);
        var plans = new List<(long Id, bool Existing, decimal Total)>(rows.Count);
        foreach (var row in rows)
        {
            var current = originals.GetValueOrDefault(row.PositionId);
            var total = Math.Round(current + row.Quantity, 6);
            if (total > 1_000_000_000m) throw new ArgumentException("Количество превышает допустимый предел.");
            plans.Add((row.PositionId, current > Eps, total));
        }

        if (directToSite)
        {
            // Validate every selected procurement identity before modifying the ledger.
            foreach (var chunk in rows.Chunk(256))
            {
                using var count = new SqlCommand { Connection = conn, Transaction = tx };
                var names = new string[chunk.Length];
                for (var i = 0; i < chunk.Length; i++)
                {
                    names[i] = "@p" + i.ToString(CultureInfo.InvariantCulture);
                    count.Parameters.Add(names[i], SqlDbType.BigInt).Value = chunk[i].PositionId;
                }
                count.CommandText = "SELECT TOP(1) position_id FROM dbo.procurement WITH (UPDLOCK,HOLDLOCK) " +
                    "WHERE position_id IN (" + string.Join(",", names) + ") GROUP BY position_id HAVING COUNT_BIG(*)>1";
                if (count.ExecuteScalar() is not null)
                    throw new InvalidOperationException("У позиции несколько записей закупки. Требуется сверка.");
            }
        }

        // Unique targets and exact transactional line/movement evidence permit
        // choosing insert vs update without a speculative update on absent rows.
        // Keep per-position DML order and the original author/id on existing moves.
        foreach (var chunk in plans.Chunk(64))
        {
            using var batch = new SqlBatch(conn, tx);
            var exact = new List<SqlBatchCommand>(chunk.Length * 2);
            foreach (var plan in chunk)
            {
                var line = new SqlBatchCommand(plan.Existing
                    ? "UPDATE dbo.shipment_lines SET qty=@qty WHERE shipment_id=@shipment AND position_id=@id"
                    : "INSERT dbo.shipment_lines (shipment_id,position_id,qty) VALUES (@shipment,@id,@qty)");
                line.Parameters.Add(new SqlParameter("@shipment", SqlDbType.BigInt) { Value = shipmentId });
                line.Parameters.Add(new SqlParameter("@id", SqlDbType.BigInt) { Value = plan.Id });
                line.Parameters.Add(new SqlParameter("@qty", SqlDbType.Float) { Value = (double)plan.Total });
                batch.BatchCommands.Add(line);
                exact.Add(line);

                var movement = new SqlBatchCommand(plan.Existing
                    ? "UPDATE dbo.movements SET qty=@qty WHERE shipment_id=@shipment AND position_id=@id AND kind=N'out'"
                    : "INSERT dbo.movements (position_id,kind,qty,[date],doc,note,[user],shipment_id) " +
                      "SELECT @id,N'out',@qty,sh.[date],N'Ведомость № '+sh.number,ISNULL(sh.recipient,N'')," +
                      "@user,sh.id FROM dbo.shipments sh WHERE sh.id=@shipment");
                movement.Parameters.Add(new SqlParameter("@shipment", SqlDbType.BigInt) { Value = shipmentId });
                movement.Parameters.Add(new SqlParameter("@id", SqlDbType.BigInt) { Value = plan.Id });
                movement.Parameters.Add(new SqlParameter("@qty", SqlDbType.Float) { Value = (double)plan.Total });
                if (!plan.Existing)
                    movement.Parameters.Add(new SqlParameter("@user", SqlDbType.NVarChar, 255) { Value = ChangeLog.CurrentUser });
                batch.BatchCommands.Add(movement);
                exact.Add(movement);

                if (directToSite)
                {
                    var mark = new SqlBatchCommand(
                        "UPDATE dbo.procurement SET direct_to_site=1,updated_at=SYSDATETIME(),updated_by=@user " +
                        "WHERE position_id=@id; " +
                        "IF @@ROWCOUNT=0 INSERT dbo.procurement " +
                        "(position_id,supplier_id,stage,order_ref,invoice_ref,cost_price,due_date," +
                        "replacement,note,direct_to_site,source,responsible,buy_name,updated_at,updated_by) " +
                        "VALUES (@id,NULL,N'',N'',N'',NULL,NULL,N'',N'',1,N'buy',N''," +
                        "(SELECT name FROM dbo.positions WHERE id=@id),SYSDATETIME(),@user)");
                    mark.Parameters.Add(new SqlParameter("@id", SqlDbType.BigInt) { Value = plan.Id });
                    mark.Parameters.Add(new SqlParameter("@user", SqlDbType.NVarChar, 255) { Value = ChangeLog.CurrentUser });
                    batch.BatchCommands.Add(mark);
                    exact.Add(mark);
                }
            }
            batch.ExecuteNonQuery();
            if (exact.Any(command => command.RecordsAffected != 1))
                throw new DBConcurrencyException("Не удалось согласованно записать ведомость и движения.");
        }
        {
            using var log = new SqlCommand(
                "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,object_id) " +
                "VALUES (SYSDATETIME(),@user,N'shipment',@id,@action,@details,@object)", conn, tx);
            log.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                $"{(created ? "создана" : "дополнена")} из «Закупок», {rows.Count} позиций";
            log.Parameters.Add("@action", SqlDbType.NVarChar, 30).Value = created ? "create" : "edit";
            log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            log.ExecuteNonQuery();
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, contractId, expectedRevision, rev, updated, documentBefore);
        tx.Commit();
        return (shipmentId, receipt);
    }

}
