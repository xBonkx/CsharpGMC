using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Transaction-local stage protections. These methods never open a second SQL
/// connection: all checks participate in the caller's SERIALIZABLE transaction.
/// </summary>
public static partial class SqlServerStages
{
    private static string? StageGuardProblem(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, StageMutationPolicy.Operation operation)
    {
        using var cmd = new SqlCommand(
            "SELECT s.stage_of,s.stage_rest,s.locked,s.stage_sum," +
            "f.locked,f.kind,f.stage_of,o.archived,fo.archived,s.object_id,f.object_id " +
            "FROM dbo.contracts s WITH (UPDLOCK,HOLDLOCK) " +
            "LEFT JOIN dbo.contracts f WITH (UPDLOCK,HOLDLOCK) ON f.id=s.stage_of " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=s.object_id " +
            "LEFT JOIN dbo.objects fo WITH (HOLDLOCK) ON fo.id=f.object_id " +
            "WHERE s.id=@stage", conn, tx);
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return "Этап не найден.";
        if (r.IsDBNull(7) || r.IsDBNull(8) || r.IsDBNull(9) || r.IsDBNull(10) ||
            SqlInteger.ReadInt64(r, 9) != SqlInteger.ReadInt64(r, 10))
            return "Этап не принадлежит объекту полного КП.";
        if (SqlFlag.Read(r, 7) ||
            SqlFlag.Read(r, 8))
            return "Архивный объект нельзя изменять.";
        var state = new StageMutationPolicy.State(
            r.IsDBNull(0) ? null : SqlInteger.ReadInt64(r, 0),
            !r.IsDBNull(1) && SqlFlag.Read(r, 1),
            !r.IsDBNull(2) && SqlFlag.Read(r, 2),
            r.IsDBNull(3) ? null : Money.FromDouble(Convert.ToDouble(r.GetValue(3), CultureInfo.InvariantCulture)),
            !r.IsDBNull(4) && SqlFlag.Read(r, 4),
            r.IsDBNull(5) ? "" : r.GetString(5),
            r.IsDBNull(6) ? null : SqlInteger.ReadInt64(r, 6));
        return StageMutationPolicy.Denial(fullId, state, operation);
    }

    private static void RequireEditableStage(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, StageMutationPolicy.Operation operation)
    {
        if (StageGuardProblem(conn, tx, fullId, stageId, operation) is { } problem)
            throw new InvalidOperationException(problem);
    }

    private static long ParentForStage(SqlConnection conn, SqlTransaction tx, long stageId)
    {
        using var cmd = new SqlCommand(
            "SELECT stage_of FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE id=@id",
            conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
        var value = cmd.ExecuteScalar();
        if (value is null or DBNull)
            throw new InvalidOperationException("Выбранный документ не является этапом КП.");
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static void RequireEditableFull(SqlConnection conn, SqlTransaction tx, long fullId)
    {
        if (FullMutationProblem(conn, tx, fullId, CancellationToken.None) is { } problem)
            throw new InvalidOperationException(problem);
    }

    /// <summary>Advisory UI permission; callers must fence the read with meta.rev.
    /// Writers repeat the same policy with transaction-local locks.</summary>
    public static string? ReadFullStageMutationProblem(SqlConnection conn, long fullId, CancellationToken token) =>
        FullMutationProblem(conn, null, fullId, token);

    private static string? FullMutationProblem(SqlConnection conn, SqlTransaction? tx,
        long fullId, CancellationToken token)
    {
        // A scoped read-only snapshot must not acquire the writer's locks.
        var writing = tx is not null && tx.IsolationLevel != IsolationLevel.Snapshot;
        var contractHint = writing ? " WITH (UPDLOCK,HOLDLOCK)" : "";
        var objectHint = writing ? " WITH (HOLDLOCK)" : "";
        using var cmd = new SqlCommand(
            "SELECT c.kind,c.stage_of,c.locked,o.archived FROM dbo.contracts c" + contractHint +
            " JOIN dbo.objects o" + objectHint + " ON o.id=c.object_id WHERE c.id=@id",
            conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = fullId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        token.ThrowIfCancellationRequested();
        return FullMutationProblemFromRow(r.Read() ? r : null);
    }

    // Same four native columns in the already-admitted Snapshot header
    // and in the transaction-local writer permission check.
    private static string? FullMutationProblemFromRow(IDataRecord? r)
    {
        if (r is null || r.IsDBNull(0) ||
            !string.Equals(r.GetString(0), "kp", StringComparison.OrdinalIgnoreCase) ||
            !r.IsDBNull(1))
            return "Это не полное КП. Операция с остатком отменена.";
        if (!r.IsDBNull(2) && SqlFlag.Read(r, 2))
            return "Полное КП подписано или заблокировано.";
        if (r.IsDBNull(3) || SqlFlag.Read(r, 3))
            return "Архивный объект нельзя изменять.";
        return null;
    }

    private static bool HasReference(SqlConnection conn, SqlTransaction tx, string sql, long id)
    {
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        return cmd.ExecuteScalar() is not null;
    }

    /// <summary>
    /// Refuse to alter any row or component that has already entered a signed
    /// KS, issued shipment or fixed shipment. Existing unsigned KS references
    /// are still protected from deletion by DropStageRow.
    /// </summary>
    private static bool RequireUncommittedQuantity(SqlConnection conn, SqlTransaction tx,
        long stageRowId, decimal requestedQuantity)
    {
        if (!StageMutationPolicy.ChangesQuantity(CurrentQty(conn, tx, stageRowId), requestedQuantity))
            return false;
        RequireStageUncommitted(conn, tx, stageRowId);
        return true;
    }

    private static void RequireStageUncommitted(SqlConnection conn, SqlTransaction tx, long stageRowId)
    {
        switch (StageRowCommitment(conn, tx, stageRowId, includeSignedAct: true))
        {
            case 1: throw new InvalidOperationException(
                "Объём позиции проведён в подписанном КС-2. Изменение этапа отменено.");
            case 2: throw new InvalidOperationException(
                "Позиция уже связана с проведённой выдачей. Изменение объёма запрещено.");
            case 3: throw new InvalidOperationException(
                "Объём позиции входит в закреплённую ведомость выдачи.");
        }
    }

    private const string StageRowPositionSet = "(SELECT id FROM dbo.positions WHERE id=@id OR parent_id=@id)";

    // A structural scoped allocation may not delete another person's
    // uncommitted procurement/issue data. The legacy cascade remains behind
    // its original document guard until its exact structural receipt exists.
    private sealed record ScopedRemoval(long SystemId, int Children, long[]? PhysicalIds = null);

    private static ScopedRemoval RequireNoAllocationCascade(SqlConnection conn, SqlTransaction tx, long rowId,
        bool capturePhysicalIds = false)
    {
        using var cmd = new SqlCommand("SELECT root.system_id,(SELECT COUNT(*) FROM dbo.positions WHERE parent_id=@id), " +
            "CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id IN " +
            StageRowPositionSet + ") OR EXISTS(SELECT 1 FROM dbo.movements WHERE position_id IN " +
            StageRowPositionSet + ") OR EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE position_id IN " +
            StageRowPositionSet + ") OR EXISTS(SELECT 1 FROM dbo.positions WHERE stage_src IN " +
            StageRowPositionSet + ") OR EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=@id " +
            "AND child.system_id<>root.system_id) OR EXISTS(SELECT 1 FROM dbo.positions child " +
            "WHERE child.parent_id IN (SELECT id FROM dbo.positions WHERE parent_id=@id)) " +
            "THEN 1 ELSE 0 END FROM dbo.positions root WHERE root.id=@id AND root.parent_id IS NULL", conn, tx);
        if (capturePhysicalIds)
            cmd.CommandText += "; SELECT id FROM dbo.positions WHERE id=@id OR parent_id=@id ORDER BY id;";
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = rowId;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || reader.GetInt32(2) != 0)
            throw new SqlWriteDependencyException("У позиции этапа есть связанные закупки, выдачи или внешние ссылки; удаление требует отдельного подтверждения.");
        var proof = new ScopedRemoval(SqlInteger.ReadInt64(reader, 0), reader.GetInt32(1));
        if (reader.Read()) throw new InvalidDataException("Неоднозначный состав удаляемой позиции.");
        if (capturePhysicalIds)
        {
            if (!reader.NextResult() || reader.FieldCount != 1 || reader.GetName(0) != "id" ||
                proof.Children < 0 || proof.Children >= SqlWriteBinaryCodec.MaxItems)
                throw new InvalidDataException("Не подтверждён состав удаляемых строк остатка.");
            var ids = new List<long>();
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                if (id <= 0 || ids.Count > proof.Children || ids.Count != 0 && id <= ids[^1])
                    throw new InvalidDataException("Неоднозначный ID удаляемой строки остатка.");
                ids.Add(id);
            }
            if (ids.Count != proof.Children + 1 || !ids.Contains(rowId))
                throw new InvalidDataException("Не подтверждён состав удаляемых строк остатка.");
            proof = proof with { PhysicalIds = ids.ToArray() };
        }
        if (reader.NextResult()) throw new InvalidDataException("Неоднозначный состав удаляемой позиции.");
        return proof;
    }

    // The first blocking dependency wins, as before. Deletion has already
    // checked ANY act separately, so only the two shared shipment checks apply.
    private static int StageRowCommitment(SqlConnection conn, SqlTransaction tx,
        long stageRowId, bool includeSignedAct)
    {
        using var cmd = new SqlCommand("SELECT CASE " +
            (includeSignedAct ? "WHEN EXISTS (SELECT 1 FROM dbo.act_lines al " +
                "JOIN dbo.acts a ON a.id=al.act_id WHERE a.signed=1 AND al.position_id IN " +
                StageRowPositionSet + ") THEN 1 " : "") +
            "WHEN EXISTS (SELECT 1 FROM dbo.movements m WHERE m.shipment_id IS NOT NULL " +
                "AND m.position_id IN " + StageRowPositionSet + ") THEN 2 " +
            "WHEN EXISTS (SELECT 1 FROM dbo.shipment_lines sl " +
                "JOIN dbo.shipments sh ON sh.id=sl.shipment_id WHERE sh.fixed=1 " +
                "AND sl.position_id IN " + StageRowPositionSet + ") THEN 3 ELSE 0 END", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = stageRowId;
        return SqlInteger.RequireInt32(cmd.ExecuteScalar());
    }

    // One membership projection and one round trip for all deletion guards.
    // The existing caller owns the transaction and logical contract scopes.
    private static void RequireStageLifecycleSafety(SqlConnection conn, SqlTransaction tx,
        long stageId, long? fullId, bool checkDependents, CancellationToken token = default)
    {
        const string dependencies = """
            WHEN EXISTS(SELECT 1 FROM dbo.contracts WHERE base_contract_id=@stage OR stage_of=@stage) THEN 1
            WHEN EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@stage) THEN 2
            WHEN EXISTS(SELECT 1 FROM dbo.procurement p JOIN @positions own ON own.id=p.position_id) THEN 3
            WHEN EXISTS(SELECT 1 FROM dbo.movements m JOIN @positions own ON own.id=m.position_id) THEN 4
            WHEN EXISTS(SELECT 1 FROM dbo.shipment_lines l JOIN @positions own ON own.id=l.position_id) THEN 5
            """;
        const string links = """
            WHEN EXISTS(SELECT 1 FROM dbo.systems s JOIN @systems own ON own.id=s.id
                LEFT JOIN dbo.systems src ON src.id=s.stage_sys_src
                WHERE s.stage_sys_src IS NOT NULL AND (src.id IS NULL OR src.contract_id<>@full))
              OR EXISTS(SELECT 1 FROM dbo.positions p JOIN @positions own ON own.id=p.id
                LEFT JOIN dbo.positions src ON src.id=p.stage_src LEFT JOIN dbo.systems sy ON sy.id=src.system_id
                WHERE p.stage_src IS NOT NULL AND (src.id IS NULL OR sy.id IS NULL OR sy.contract_id<>@full))
              OR EXISTS(SELECT 1 FROM dbo.systems s WHERE s.contract_id<>@stage
                AND (s.parent_id IN(SELECT id FROM @systems) OR s.stage_sys_src IN(SELECT id FROM @systems)))
              OR EXISTS(SELECT 1 FROM dbo.positions p WHERE p.id NOT IN(SELECT id FROM @positions)
                AND (p.parent_id IN(SELECT id FROM @positions) OR p.stage_src IN(SELECT id FROM @positions)))
              OR EXISTS(SELECT 1 FROM dbo.act_lines a JOIN @positions p ON p.id=a.position_id)
            THEN 6
            """;
        using var cmd = new SqlCommand("""
            DECLARE @systems TABLE(id bigint PRIMARY KEY);
            INSERT @systems SELECT id FROM dbo.systems WHERE contract_id=@stage;
            DECLARE @positions TABLE(id bigint PRIMARY KEY);
            INSERT @positions SELECT p.id FROM dbo.positions p JOIN @systems s ON s.id=p.system_id;
            SELECT CASE
            """ + "\n" + (checkDependents ? dependencies : "") + "\n" +
            (fullId is not null ? links : "") + "\nELSE 0 END;", conn, tx);
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
        if (fullId is long full) cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = full;
        switch (SqlInteger.RequireInt32(SqlReadCancellation.Scalar(cmd, token)))
        {
            case 0: return;
            case 1: throw new InvalidOperationException("Этап связан с дочерним документом или ДС. Сначала проверь связи документов.");
            case 2: throw new InvalidOperationException("У этапа существуют КС-2. Удаление этапа и актов запрещено.");
            case 3: throw new InvalidOperationException("У этапа есть закупки. Удаление связанных движений запрещено.");
            case 4: throw new InvalidOperationException("У этапа есть движения материалов. Удаление связанных движений запрещено.");
            case 5: throw new InvalidOperationException("У этапа есть ведомости выдачи. Удаление связанных строк запрещено.");
            case 6: throw new SqlWriteDependencyException("У этапа есть внешние или некорректные связи строк. Удаление запрещено.");
            default: throw new InvalidDataException("Unexpected stage lifecycle guard result.");
        }
    }

    // The existing trash validation protects restorable data. Also refuse
    // external incoming row links before any cascading or SET NULL DML.
    internal static SqlServerTrash.StageDeletionProof CaptureScopedStageDeletionProof(SqlConnection conn,
        SqlTransaction tx, long fullId, long stageId, CancellationToken token = default)
    {
        RequireStageLifecycleSafety(conn, tx, stageId, fullId, checkDependents: true, token: token);
        return SqlServerTrash.CaptureStageDeletionProof(conn, tx, stageId);
    }

    internal static void RequireScopedStageDeleteLinks(SqlConnection conn, SqlTransaction tx, long fullId, long stageId) =>
        RequireStageLifecycleSafety(conn, tx, stageId, fullId, checkDependents: false);

    /// <summary>
    /// Computed rest is locked against direct edits, not against internal
    /// recomputation. If an act exists for it, do not mutate its row prices or
    /// quantities indirectly when a different stage is edited.
    /// </summary>
    private static void RequireRestNotUsedInActs(SqlConnection conn, SqlTransaction tx, long restId)
    {
        if (HasReference(conn, tx,
            "SELECT TOP(1) id FROM dbo.acts WHERE contract_id=@id", restId))
            throw new InvalidOperationException(
                "«Остаток» связан с КС-2. Автоматическая синхронизация остановлена, данные сохранены.");
    }
}
