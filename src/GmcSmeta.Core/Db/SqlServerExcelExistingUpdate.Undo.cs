using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed class ExcelExistingUndoCommitUncertainException : Exception
{
    public string OperationId { get; }
    internal SqlServerExcelExistingUpdate.ExcelAuditRecovery? Audit { get; init; }
    public ExcelExistingUndoCommitUncertainException(string operationId, Exception inner)
        : base("Исход COMMIT отмены Excel неизвестен. Проверь WasUndone; повтор запрещён. ID=" + operationId, inner)
    {
        OperationId = operationId;
    }
}

public static partial class SqlServerExcelExistingUpdate
{
    /// <summary>
    /// Read-only, versioned evidence; readback itself does not authorize rollback.
    /// </summary>
    public static ExcelExistingUndoSnapshot ReadUndoSnapshot(
        string connectionString, long contractId, string operationId)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        ValidateUndoArgs(contractId, operationId);
        using var conn = SqlServerDatabase.Open(connectionString);
        VerifyConnectedWritableTarget(conn, connectionString);
        return LoadUndoSnapshot(conn, null, contractId, operationId);
    }

    /// <summary>Reconcile an uncertain Undo COMMIT without replaying it.</summary>
    public static bool WasUndone(string connectionString, long contractId, string operationId)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        ValidateUndoArgs(contractId, operationId);
        using var conn = SqlServerDatabase.Open(connectionString);
        VerifyConnectedWritableTarget(conn, connectionString);
        return UndoJournalExists(conn, null, contractId, operationId);
    }

    /// <summary>
    /// Strict, versioned rollback for quantity-only Excel batches. For batches which
    /// inserted positions it refuses to delete anything, because later documents,
    /// purchases, child rows or price history can make deletion destructive.
    /// Must only be called after a separate explicit user approval of snapshot details.
    /// </summary>
    public static SqlServerDatabase.SaveResult UndoQuantities(
        string connectionString, long contractId, string operationId,
        string expectedRevision, CancellationToken cancellationToken = default)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        ValidateUndoArgs(contractId, operationId);
        if (string.IsNullOrWhiteSpace(expectedRevision))
            throw new ArgumentException("Не указана текущая ревизия SQL.");
        cancellationToken.ThrowIfCancellationRequested();

        using var conn = SqlServerDatabase.Open(connectionString);
        var target = VerifyConnectedWritableTarget(conn, connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        // Lock global rev first, then read the journal and validate contract/positions.
        var revision = SqlServerDatabase.LockRevision(conn, tx)
            ?? throw new DBConcurrencyException("Отсутствует meta.rev.");
        if (UndoJournalExists(conn, tx, contractId, operationId))
            throw new InvalidOperationException("Эта операция Excel уже была отменена. Повтор запрещён.");
        var snapshot = LoadUndoSnapshot(conn, tx, contractId, operationId);
        if (!string.Equals(expectedRevision, snapshot.AfterRevision, StringComparison.Ordinal))
            throw new DBConcurrencyException("Не совпадает подтверждённая ревизия операции Excel.");
        if (snapshot.AfterDocumentFingerprintV1 is null && revision != snapshot.AfterRevision)
            throw new DBConcurrencyException(
                "У старого журнала нет снимка области; после импорта изменилась ревизия. Undo небезопасен.");
        if (!snapshot.CanUndoQuantities)
            throw new InvalidOperationException(
                "Эта версия импорта добавляла строки либо не меняла количества. " +
                "Автоматическое удаление запрещено; нужен отдельный подтверждённый откат.");

        SqlServerWorkspace.RequireKpActive(conn, tx, contractId);
        if (snapshot.AfterDocumentFingerprintV1 is { } fingerprint)
        {
            if (contractId is <= 0 or > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(contractId));
            var now = SqlServerDatabase.ReadCellWriteBaseline(conn, tx, (int)contractId, cancellationToken);
            if (now is null || !string.Equals(now.DocumentFingerprintV1(), fingerprint, StringComparison.Ordinal))
                throw new DBConcurrencyException(
                    "После импорта изменились данные именно этой сметы. Автоматический Undo небезопасен.");
        }

        long objectId;
        string areaMode;
        using (var contract = new SqlCommand(
            @"SELECT c.object_id,c.locked,o.archived,
                  CASE WHEN c.base_contract_id IS NOT NULL OR c.stage_of IS NOT NULL
                    OR c.stage_rest=1 OR EXISTS(
                        SELECT 1 FROM dbo.contracts d WITH (HOLDLOCK)
                        WHERE d.base_contract_id=c.id OR d.stage_of=c.id)
                    THEN 1 ELSE 0 END,c.m2_mode
               FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK)
               JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id
               WHERE c.id=@contract", conn, tx))
        {
            contract.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var reader = contract.ExecuteReader();
            if (!reader.Read()) throw new DBConcurrencyException("Договор для Undo отсутствует.");
            objectId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            areaMode = ReadSpecificationAreaMode(reader, 4);
            if (Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture) ||
                Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture) ||
                Convert.ToBoolean(reader.GetValue(3), CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Связанный или заблокированный договор нельзя откатить.");
        }

        ValidateAreaUndo(conn, tx, contractId, areaMode, snapshot, cancellationToken);
        using (var create = new SqlCommand(
            @"CREATE TABLE #excel_undo_qty (
                id BIGINT NOT NULL PRIMARY KEY, sy BIGINT NOT NULL, parent BIGINT NULL,
                area_role INT NOT NULL, old_qty FLOAT NOT NULL, applied_qty FLOAT NOT NULL,
                old_name NVARCHAR(2000) NOT NULL, old_unit NVARCHAR(32) NOT NULL,
                old_price FLOAT NOT NULL, old_purchase_price FLOAT NULL,
                old_work_price FLOAT NULL, old_note NVARCHAR(MAX) NOT NULL,
                old_formula NVARCHAR(MAX) NOT NULL, old_extra NVARCHAR(MAX) NOT NULL, applied_extra NVARCHAR(MAX) NOT NULL,
                old_source_row INT NULL);" + ExcelAuditStagingSql, conn, tx))
            create.ExecuteNonQuery();
        var table = new DataTable();
        foreach (var (name, type) in new (string, Type)[] {
            ("id",typeof(long)), ("sy",typeof(long)), ("parent",typeof(long)),
            ("area_role",typeof(int)), ("old_qty",typeof(double)), ("applied_qty",typeof(double)),
            ("old_name",typeof(string)), ("old_unit",typeof(string)),
            ("old_price",typeof(double)), ("old_purchase_price",typeof(double)),
            ("old_work_price",typeof(double)), ("old_note",typeof(string)),
            ("old_formula",typeof(string)), ("old_extra",typeof(string)), ("applied_extra",typeof(string)),
            ("old_source_row",typeof(int)) })
            table.Columns.Add(name, type);
        foreach (var old in snapshot.QuantityEdits)
            table.Rows.Add(old.Id, old.SystemId,
                old.ParentId is long parent ? parent : DBNull.Value,
                AreaRole(areaMode, old), (double)old.BeforeQuantity, (double)old.AppliedQuantity,
                old.Name, old.Unit, (double)old.Price,
                old.PurchasePrice is decimal purchase ? (double)purchase : DBNull.Value,
                old.WorkPrice is decimal work ? (double)work : DBNull.Value,
                old.Note, old.Formulas, old.ExtraJson, old.AppliedExtraJson ?? old.ExtraJson,
                old.SourceRow is int source ? source : DBNull.Value);

        BulkCopy(conn, tx, "#excel_undo_qty", table);
        UndoStagedMatchedRowsInTransaction(conn, tx, contractId, snapshot.QuantityEdits.Count, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var undoDetail = UndoJournalDetail(operationId);
        using (var log = new SqlCommand(
            @"INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
              OUTPUT 1,INSERTED.id,INSERTED.ts INTO #excel_audit
              VALUES(SYSDATETIME(),@user,N'contract',@contract,
                N'excel_undo_v1',@details,@contract,@obj)", conn, tx))
        {
            CommonParams(log, contractId, objectId, snapshot.PlanId);
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = undoDetail;
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Undo-журнал не записан.");
        }
        SqlServerWorkspace.BumpRevision(conn, tx);
        ExcelAuditRecovery recovery;
        // The collateral witness below excludes the two values Undo owns.
        // Prove those values as stored after the business, audit and revision
        // writes, in the existing revision readback batch.
        using (var rev = new SqlCommand(ExcelAuditProofSql(undo: true) + """
            IF EXISTS (
                SELECT 1 FROM #excel_undo_qty e LEFT JOIN dbo.positions p ON p.id=e.id
                WHERE p.id IS NULL OR EXISTS (
                    SELECT CONVERT(binary(8),p.qty),DATALENGTH(p.extra_json),CONVERT(varbinary(max),p.extra_json)
                    EXCEPT
                    SELECT CONVERT(binary(8),e.old_qty),DATALENGTH(e.old_extra),CONVERT(varbinary(max),e.old_extra)
                )
            ) THROW 51007,'Excel Undo values differ after DML',1;
            SELECT [value] FROM dbo.meta WITH (HOLDLOCK) WHERE [key]=N'rev';
            """, conn, tx) { CommandTimeout = 180 })
        {
            CommonParams(rev, contractId, objectId, snapshot.PlanId);
            rev.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = undoDetail;
            AddExcelAuditOutputs(rev, undo: true);
            string undoneRevision;
            using (var reader = rev.ExecuteReader())
            {
                if (reader.FieldCount != 1 || !reader.Read() || reader.IsDBNull(0))
                    throw new DBConcurrencyException("Не найдена ревизия после Undo.");
                undoneRevision = reader.GetString(0);
                if (reader.Read() || reader.NextResult())
                    throw new DBConcurrencyException("Неоднозначная ревизия после Undo.");
            }
            var result = new SqlServerDatabase.SaveResult(true, null, undoneRevision)
            { MergedConcurrentChanges = revision != expectedRevision };
            recovery = CaptureExcelAuditRecovery(rev, target, result, undo: true);
        }
        VerifyExistingPreserved(conn, tx);
        cancellationToken.ThrowIfCancellationRequested();
        // After this point never assume a failed acknowledgement means rollback.
        try { tx.Commit(); }
        catch (Exception ex) { throw new ExcelExistingUndoCommitUncertainException(operationId, ex) { Audit = recovery }; }
        // Dedicated persistent Undo is not a generic full-document Undo step.
        return recovery.Result;
    }

    // Caller has admitted this inverse and staged #excel_undo_qty in the
    // same write transaction. Keep staging and the captured collateral until
    // the caller proves values and collateral after its journal, before commit.
    internal static void UndoStagedMatchedRowsInTransaction(SqlConnection conn, SqlTransaction tx,
        long contractId, int expectedRows, CancellationToken cancellationToken)
    {
        if (expectedRows <= 0) throw new ArgumentOutOfRangeException(nameof(expectedRows));
        if (conn.State != ConnectionState.Open || !ReferenceEquals(tx.Connection, conn))
            throw new InvalidOperationException("Для отмены Excel нужна активная транзакция записи.");

        cancellationToken.ThrowIfCancellationRequested();
        // A single changed linked document, child, formula, money field or imported
        // provenance invalidates the ENTIRE undo. We never partially revert rows.
        using (var validate = new SqlCommand(
            @"SELECT COUNT_BIG(*) FROM #excel_undo_qty e
              LEFT JOIN dbo.positions p WITH (UPDLOCK,HOLDLOCK) ON p.id=e.id
              LEFT JOIN dbo.systems s WITH (HOLDLOCK) ON s.id=p.system_id
              WHERE p.id IS NULL OR s.contract_id<>@contract OR p.system_id<>e.sy
                OR ISNULL(p.parent_id,-1)<>ISNULL(e.parent,-1)
                OR p.qty<>e.applied_qty OR p.price<>e.old_price
                OR EXISTS(SELECT p.purchase_price,p.work_price
                          EXCEPT SELECT e.old_purchase_price,e.old_work_price)
                OR p.name<>e.old_name OR p.unit<>e.old_unit
                OR ISNULL(p.note,N'')<>e.old_note
                OR ISNULL(p.formulas,N'')<>e.old_formula
                OR " + ExistingMetadataDiffers("e.applied_extra") + @"
                OR ISNULL(p.source_row,-1)<>ISNULL(e.old_source_row,-1)
                OR (e.area_role<>2 AND ISNULL(p.source_row,0)<=0 AND
                    ISNULL(p.extra_json,N'') NOT LIKE N'%""src""%')
                OR (ISNULL(p.formulas,N'') NOT IN (N'',N'{}'))
                OR (e.area_role<>2 AND EXISTS(SELECT 1 FROM dbo.positions child WITH (HOLDLOCK) WHERE child.parent_id=e.id))
                OR EXISTS(SELECT 1 FROM dbo.act_lines a WITH (HOLDLOCK) WHERE a.position_id=e.id)
                OR EXISTS(SELECT 1 FROM dbo.shipment_lines sh WITH (HOLDLOCK) WHERE sh.position_id=e.id)
                OR EXISTS(SELECT 1 FROM dbo.procurement q WITH (HOLDLOCK) WHERE q.position_id=e.id AND " + ProtectedProcurement + @")
                OR EXISTS(SELECT 1 FROM dbo.movements m WITH (HOLDLOCK) WHERE m.position_id=e.id)
                OR EXISTS(SELECT 1 FROM dbo.positions st WITH (HOLDLOCK) WHERE st.stage_src=e.id)
                OR p.stage_src IS NOT NULL OR (e.area_role<>1 AND p.parent_id IS NOT NULL)
                OR p.out_of_kp=1 OR p.area_manual IS NOT NULL", conn, tx))
        {
            validate.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            validate.CommandTimeout = 180;
            if (SqlInteger.RequireInt64(validate.ExecuteScalar()) != 0)
                throw new DBConcurrencyException(
                    "Undo отказан: количество, цены, формулы, дети, документы или происхождение строки изменились.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        CaptureExistingPreserved(conn, tx, undo: true);
        using (var update = new SqlCommand(
            @"UPDATE p SET qty=e.old_qty,extra_json=e.old_extra
              FROM dbo.positions p JOIN #excel_undo_qty e ON e.id=p.id", conn, tx))
        {
            update.CommandTimeout = 180;
            if (update.ExecuteNonQuery() != expectedRows)
                throw new DBConcurrencyException("Undo: не все количества восстановлены.");
        }
    }

    private static ExcelExistingUndoSnapshot LoadUndoSnapshot(
        SqlConnection conn, SqlTransaction? tx, long contractId, string operationId)
    {
        using var cmd = new SqlCommand(
            @"SELECT details FROM dbo.change_log WITH (HOLDLOCK)
              WHERE contract_id=@contract AND entity=N'contract'
                AND action=N'excel_snapshot_v1'
                AND CASE WHEN ISJSON(details)=1 THEN JSON_VALUE(details,'$.OperationId') ELSE NULL END=@operation", conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@operation", SqlDbType.NVarChar, 64).Value = operationId;
        string? details = null;
        using (var reader = cmd.ExecuteReader())
            while (reader.Read())
            {
                if (details is not null || reader.IsDBNull(0))
                    throw new InvalidOperationException("Повторяющиеся или пустые undo snapshots.");
                details = reader.GetString(0);
            }
        if (details is null)
            throw new InvalidOperationException("Версионированный снимок для Undo не найден.");
        return ExcelExistingUndoSnapshot.Parse(details, operationId, contractId);
    }

    private static bool UndoJournalExists(
        SqlConnection conn, SqlTransaction? tx, long contractId, string operationId)
    {
        using var cmd = new SqlCommand(
            @"SELECT COUNT_BIG(*) FROM dbo.change_log WITH (HOLDLOCK)
              WHERE contract_id=@contract AND entity=N'contract'
                AND action=N'excel_undo_v1' AND details=@details", conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = UndoJournalDetail(operationId);
        return SqlInteger.RequireInt64(cmd.ExecuteScalar()) > 0;
    }

    private static string UndoJournalDetail(string operationId) =>
        "ExcelUndo|" + operationId + "|v1";

    private static void ValidateUndoArgs(long contractId, string operationId)
    {
        if (contractId <= 0 || operationId is null || operationId.Length != 64 ||
            !operationId.All(Uri.IsHexDigit))
            throw new ArgumentException("Некорректный contractId или operationId для Excel Undo.");
    }
}
