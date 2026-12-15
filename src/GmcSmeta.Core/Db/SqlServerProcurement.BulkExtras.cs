using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Atomic, fail-closed deletion of selected out-of-KP ROOT rows.</summary>
public static partial class SqlServerProcurement
{
    public sealed record ExtraDeleteDecision(long PositionId, string Name, string State, string Reason);
    public sealed record ExtraDeletePreview(string Revision, IReadOnlyList<ExtraDeleteDecision> Decisions)
    {
        public int Allowed => Decisions.Count(x => x.State == "READY");
        public int Blocked => Decisions.Count(x => x.State == "BLOCKED");
    }

    public static string? ExtraDeletionBlocker(bool found, bool locked, bool rootExtra,
        bool children, bool inActs, bool movements, bool shipments,
        bool requestedOrPaid, bool manuallyPriced)
    {
        if (!found) return "Позиция не найдена в данном договоре.";
        if (locked) return "Договор/ДС заблокирован.";
        if (!rootExtra) return "Это не корневая дополнительная закупка вне КП.";
        if (children) return "Есть комплектующие или связанные этапы; удаляйте их отдельным безопасным сценарием.";
        if (inActs) return "Позиция используется в КС; удаление запрещено.";
        if (movements) return "Есть проведённые движения/выдачи; удаление запрещено.";
        if (shipments) return "Есть ведомости выдачи; удаление запрещено.";
        if (requestedOrPaid) return "Есть заказ, заявка, счёт, оплата или назначенный статус.";
        if (manuallyPriced) return "Есть вручную назначенная цена; удаление запрещено.";
        return null;
    }

    internal sealed record ExtraInspection(ExtraDeleteDecision Decision, long SystemId, long ProcurementCount);

    // Keep every original dependency predicate and lock hint; project the system
    // identity in the same read and preserve input order for preview and audit.
    private static IReadOnlyList<ExtraInspection> InspectExtras(
        SqlConnection conn, SqlTransaction? tx, int contractId, IReadOnlyList<long> ids, CancellationToken token = default)
    {
        const string failed = "BLOCKED";
        const string sql = @"SELECT p.id,p.system_id,p.name,c.locked,
            CASE WHEN p.out_of_kp=1 AND p.parent_id IS NULL THEN 1 ELSE 0 END,
            CASE WHEN EXISTS(SELECT 1 FROM dbo.positions ch WITH(UPDLOCK,HOLDLOCK)
                             WHERE ch.parent_id=p.id OR ch.stage_src=p.id) THEN 1 ELSE 0 END,
            CASE WHEN EXISTS(SELECT 1 FROM dbo.act_lines a WITH(UPDLOCK,HOLDLOCK)
                             WHERE a.position_id=p.id) THEN 1 ELSE 0 END,
            CASE WHEN EXISTS(SELECT 1 FROM dbo.movements m WITH(UPDLOCK,HOLDLOCK)
                             WHERE m.position_id=p.id) THEN 1 ELSE 0 END,
            CASE WHEN EXISTS(SELECT 1 FROM dbo.shipment_lines sl WITH(UPDLOCK,HOLDLOCK)
                             WHERE sl.position_id=p.id) THEN 1 ELSE 0 END,
            CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement pr WITH(UPDLOCK,HOLDLOCK)
                        WHERE pr.position_id=p.id AND
                        (ISNULL(pr.order_ref,N'')<>N'' OR ISNULL(pr.invoice_ref,N'')<>N'' OR
                         ISNULL(pr.stage,N'')<>N'' OR pr.paid_date IS NOT NULL)) THEN 1 ELSE 0 END,
            CASE WHEN ISNULL(p.price,0)<>0 OR p.purchase_price IS NOT NULL OR p.work_price IS NOT NULL OR p.work_cost IS NOT NULL OR p.work_sell IS NOT NULL OR
                        EXISTS(SELECT 1 FROM dbo.procurement pr WITH(UPDLOCK,HOLDLOCK)
                               WHERE pr.position_id=p.id AND pr.cost_price IS NOT NULL)
                 THEN 1 ELSE 0 END,
            (SELECT COUNT_BIG(*) FROM dbo.procurement pr WITH(UPDLOCK,HOLDLOCK) WHERE pr.position_id=p.id)
            FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK)
            JOIN dbo.systems sy WITH(HOLDLOCK) ON sy.id=p.system_id
            JOIN dbo.contracts c WITH(UPDLOCK,HOLDLOCK) ON c.id=sy.contract_id
            JOIN dbo.objects o WITH(HOLDLOCK) ON o.id=c.object_id
            WHERE sy.contract_id=@contract AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0 AND p.id IN (";
        var found = new Dictionary<long, ExtraInspection>(ids.Count);
        foreach (var chunk in ids.Chunk(256))
        {
            // Preview is read-only; only the caller-owned write transaction
            // holds dependency ranges until the final DML and receipt.
            token.ThrowIfCancellationRequested();
            var query = tx is null || tx.IsolationLevel == IsolationLevel.Snapshot
                ? sql.Replace(" WITH(UPDLOCK,HOLDLOCK)", "", StringComparison.Ordinal)
                .Replace(" WITH(HOLDLOCK)", "", StringComparison.Ordinal) : sql;
            using var cmd = new SqlCommand(query +
                string.Join(",", Enumerable.Range(0, chunk.Length).Select(i => $"@p{i}")) + ")", conn, tx);
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            for (var i = 0; i < chunk.Length; i++)
                cmd.Parameters.Add($"@p{i}", SqlDbType.BigInt).Value = chunk[i];
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                var systemId = SqlInteger.ReadInt64(reader, 1);
                bool IsTrue(int ordinal) => SqlFlag.Read(reader, ordinal);
                var reason = ExtraDeletionBlocker(true, IsTrue(3), IsTrue(4), IsTrue(5),
                    IsTrue(6), IsTrue(7), IsTrue(8), IsTrue(9), IsTrue(10));
                var decision = new ExtraDeleteDecision(id, reader.GetString(2),
                    reason is null ? "READY" : failed, reason ?? "Можно безопасно удалить.");
                if (!found.TryAdd(id, new ExtraInspection(decision, systemId, SqlInteger.ReadInt64(reader, 11))))
                    throw new DBConcurrencyException("Повторные данные доппозиции.");
            }
            if (reader.NextResult())
                throw new InvalidDataException("Неоднозначный состав дополнительных закупок.");
        }
        var result = new ExtraInspection[ids.Count];
        for (var i = 0; i < ids.Count; i++)
            result[i] = found.TryGetValue(ids[i], out var item) ? item :
                new ExtraInspection(new ExtraDeleteDecision(ids[i], "", failed,
                    ExtraDeletionBlocker(false, false, false, false, false, false, false, false, false)!), 0, 0);
        return result;
    }

    public static ExtraDeletePreview PreviewDeleteExtras(string connectionString,
        int contractId, IReadOnlyList<long> positionIds)
    {
        if (positionIds.Count is 0 or > 2500 || positionIds.Any(x => x <= 0) ||
            positionIds.Distinct().Count() != positionIds.Count)
            throw new ArgumentException("Нужны уникальные положительные ID (1–2500).", nameof(positionIds));
        using var conn = SqlServerDatabase.Open(connectionString);
        var revision = SqlServerDatabase.Revision(conn);
        var decisions = InspectExtras(conn, null, contractId, positionIds).Select(item => item.Decision).ToArray();
        if (string.IsNullOrEmpty(revision) || SqlServerDatabase.Revision(conn) != revision)
            throw new InvalidOperationException("Данные изменились при подготовке удаления. Повторите предпросмотр.");
        return new ExtraDeletePreview(revision, decisions);
    }

    public static SqlServerDatabase.SaveResult DeleteExtras(string connectionString,
        int contractId, IReadOnlyList<long> positionIds, string expectedRevision)
    {
        if (positionIds.Count is 0 or > 2500 || positionIds.Any(x => x <= 0) ||
            positionIds.Distinct().Count() != positionIds.Count)
            return SqlServerDatabase.SaveResult.Fail("Выберите 1–2500 уникальных дополнительных позиций.", expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        if (!conn.Database.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Запись запрещена: фактическая БД не GmcSmetaPilot_*.");
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null || !string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return SqlServerDatabase.SaveResult.Fail("Ревизия SQL изменилась. Обновите предпросмотр.", rev ?? "");
        // Never rely on SQL Server ON DELETE CASCADE for any related record.
        using (var cascades = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM sys.foreign_keys WHERE referenced_object_id IN " +
            "(OBJECT_ID(N'dbo.positions'),OBJECT_ID(N'dbo.procurement')) AND delete_referential_action<>0", conn, tx))
        {
            if (SqlInteger.RequireInt64(cascades.ExecuteScalar()) > 0)
                return SqlServerDatabase.SaveResult.Fail(
                    "В SQL-схеме есть каскадные FK на позиции. Удаление заблокировано до отдельной миграции.", rev);
        }
        var plan = InspectExtras(conn, tx, contractId, positionIds);
        var problems = plan.Select(item => item.Decision).Where(x => x.State == "BLOCKED").Take(4).ToArray();
        if (problems.Length > 0)
            return SqlServerDatabase.SaveResult.Fail(
                "Удаление всей группы отменено: " +
                string.Join("; ", problems.Select(x => $"#{x.PositionId}: {x.Reason}")), rev);
        var deletedIds = plan.Select(p => p.Decision.PositionId).ToArray();
        ApplyExtraDeletion(conn, tx, contractId, plan);
        var next = SqlServerDatabase.BumpPositionRevision(conn, tx);
        // Verify after the last write, including any effects of revision-update triggers.
        if (!ExtraDeletionAbsent(conn, tx, deletedIds, default))
            throw new DBConcurrencyException("После удаления остались позиции, закупки или зависимые записи.");
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, next);
    }

    // Shared business DML. The caller owns admission, the exact original
    // dependency inspection, transaction and terminal proof. Legacy proves
    // absence after its revision bump; the owned executor proves it after Record.
    private static void ApplyExtraDeletion(SqlConnection conn, SqlTransaction tx, int contractId,
        IReadOnlyList<ExtraInspection> plan, IReadOnlyDictionary<long,long>? procurementIds = null)
    {
        if (!ReferenceEquals(tx.Connection, conn) || plan.Count == 0 ||
            plan.Any(item => item.Decision.State != "READY" || item.SystemId <= 0))
            throw new InvalidOperationException("Требуется проверенный атомарный план удаления.");
        var systems = plan.Select(item => item.SystemId).Distinct().ToArray();
        // Reuse the common exact DML-count batch (up to 128 commands).
        // NOCOUNT and triggers cannot be mistaken for a successful deletion.
        foreach (var chunk in plan.Chunk(32))
        {
            var commands = new List<SqlBatchCommand>(chunk.Length * 3);
            foreach (var item in chunk)
            {
                var id = item.Decision.PositionId;
                var procurement = new SqlBatchCommand("DELETE FROM dbo.procurement WHERE position_id=@id" +
                    (procurementIds is null ? "" : " AND id=@procurement"));
                procurement.Parameters.Add(new SqlParameter("@id", SqlDbType.BigInt) { Value = id });
                if (procurementIds is not null)
                    procurement.Parameters.Add(new SqlParameter("@procurement", SqlDbType.BigInt)
                    {
                        Value = procurementIds.TryGetValue(id, out var procurementId) ? (object)procurementId : DBNull.Value
                    });
                commands.Add(procurement);

                var remove = new SqlBatchCommand(
                    "DELETE p FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
                    "WHERE p.id=@id AND p.system_id=@sys AND sy.contract_id=@contract " +
                    "AND p.out_of_kp=1 AND p.parent_id IS NULL");
                remove.Parameters.Add(new SqlParameter("@id", SqlDbType.BigInt) { Value = id });
                remove.Parameters.Add(new SqlParameter("@sys", SqlDbType.BigInt) { Value = item.SystemId });
                remove.Parameters.Add(new SqlParameter("@contract", SqlDbType.BigInt) { Value = contractId });
                commands.Add(remove);

                var log = new SqlBatchCommand(
                    "INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id) " +
                    "VALUES(SYSDATETIME(),@user,N'position',@id,N'delete',@details,@contract)");
                log.Parameters.Add(new SqlParameter("@user", SqlDbType.NVarChar, 255) { Value = ChangeLog.CurrentUser });
                log.Parameters.Add(new SqlParameter("@id", SqlDbType.BigInt) { Value = id });
                log.Parameters.Add(new SqlParameter("@details", SqlDbType.NVarChar, -1) { Value = "Пакетное удаление вне КП без движений и связей" });
                log.Parameters.Add(new SqlParameter("@contract", SqlDbType.BigInt) { Value = contractId });
                commands.Add(log);
            }
            var counts = SqlDmlCount.ExecuteBatch(conn, tx, commands);
            for (var i = 0; i < chunk.Length; i++)
                if (counts[i * 3] != chunk[i].ProcurementCount ||
                    counts[i * 3 + 1] != 1 || counts[i * 3 + 2] != 1)
                    throw new DBConcurrencyException("Удаление позиции, закупки или запись аудита не подтверждены.");
        }
        // One deterministic, contract-local renumber instead of one SQL
        // round trip per system. Unique position IDs break ties within each
        // system; the existing order and NULL handling are unchanged.
        var systemIds = ExtraIdList(systems);
        using (var renumber = new SqlCommand(
            "WITH ordered AS (SELECT p.id, ROW_NUMBER() OVER(PARTITION BY p.system_id ORDER BY p.[order],p.id)-1 AS n " +
            "FROM dbo.positions p JOIN dbo.systems sy WITH(HOLDLOCK) ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@contract AND p.system_id IN (" + systemIds + ")) " +
            "UPDATE p SET [order]=o.n FROM dbo.positions p JOIN ordered o ON o.id=p.id " +
            "WHERE p.[order] IS NULL OR p.[order]<>o.n", conn, tx))
        {
            renumber.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            renumber.Parameters.Add("@systemCount", SqlDbType.Int).Value = systems.Length;
            // A trigger must not transfer/delete even an emptied system.
            // Drain the exact DML result and this postcondition before receipt.
            SqlDmlCount.Execute(renumber,
                "IF (SELECT COUNT_BIG(*) FROM dbo.systems WITH(HOLDLOCK) " +
                "WHERE contract_id=@contract AND id IN (" + systemIds + "))<>@systemCount " +
                "THROW 51000, N'Изменился владелец системы при удалении закупок.', 1;");
        }
    }

    // The same bounded native proof is used before COMMIT and in the later
    // authoritative Snapshot. A row outside the visible contract is not absent.
    private static bool ExtraDeletionAbsent(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<long> ids, CancellationToken token, IReadOnlyDictionary<long,long>? procurementIds = null)
    {
        if (ids.Count is < 1 or > 2500 || ids.Any(id => id <= 0))
            throw new ArgumentException("Exact deleted position IDs required.", nameof(ids));
        foreach (var chunk in ids.Chunk(256))
        {
            token.ThrowIfCancellationRequested();
            using var verify = BuildExtraDeletionAbsenceQuery(chunk, procurementIds);
            verify.Connection = conn;
            verify.Transaction = tx;
            using var cancel = SqlReadCancellation.Register(verify, token);
            using var reader = SqlReadCancellation.ExecuteReader(verify, token);
            if (reader.FieldCount != 1 || reader.GetName(0) != "gmc_extra_absent" ||
                reader.GetFieldType(0) != typeof(int) || !reader.Read() || reader.IsDBNull(0))
                throw new InvalidDataException("Unexpected extra deletion proof.");
            var absent = reader.GetInt32(0);
            if (absent is not (0 or 1) || reader.Read() || reader.NextResult())
                throw new InvalidDataException("Unexpected extra deletion proof.");
            if (absent == 0) return false;
        }
        return true;
    }
    // The second ID domain is disjoint: a procurement row moved to a different
    // position is still present. Bound both parameter sets to this same chunk.
    internal static SqlCommand BuildExtraDeletionAbsenceQuery(IReadOnlyList<long> chunk,
        IReadOnlyDictionary<long,long>? procurementIds)
    {
        var parameters = string.Join(",", Enumerable.Range(0, chunk.Count).Select(i => $"@id{i}"));
        var physicalIds = new List<long>();
        if (procurementIds is not null)
            foreach (var id in chunk)
                if (procurementIds.TryGetValue(id, out var physicalId)) physicalIds.Add(physicalId);
        var physicalGuard = physicalIds.Count == 0 ? "" : " OR id IN (" +
            string.Join(",", Enumerable.Range(0, physicalIds.Count).Select(i => $"@proc{i}")) + ")";
        var verify = new SqlCommand(
            "SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.positions WHERE id IN (" + parameters +
            ")) OR EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id IN (" + parameters + ")" + physicalGuard +
            ") OR EXISTS(SELECT 1 FROM dbo.positions WHERE parent_id IN (" + parameters +
            ") OR stage_src IN (" + parameters +
            ")) OR EXISTS(SELECT 1 FROM dbo.act_lines WHERE position_id IN (" + parameters +
            ")) OR EXISTS(SELECT 1 FROM dbo.movements WHERE position_id IN (" + parameters +
            ")) OR EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE position_id IN (" + parameters +
            ")) THEN 0 ELSE 1 END AS gmc_extra_absent");
        for (var i = 0; i < chunk.Count; i++)
            verify.Parameters.Add($"@id{i}", SqlDbType.BigInt).Value = chunk[i];
        for (var i = 0; i < physicalIds.Count; i++)
            verify.Parameters.Add($"@proc{i}", SqlDbType.BigInt).Value = physicalIds[i];
        return verify;
    }

}
