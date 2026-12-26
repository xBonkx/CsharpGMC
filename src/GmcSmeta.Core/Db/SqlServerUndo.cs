using System.Data;
using System.Data.Common;
using GmcSmeta.Core;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Снимок документа для отмены/повтора (smeta/undo.py): реквизиты договора, разделы,
/// позиции, закупки, движения без выдачи, акты КС-2 со строками, незакреплённые
/// строки выдачи и СМР-затраты. Равенство — по канонической JSON-строке, поэтому
/// сравнение снимков не зависит от типов конкретной ADO.NET-базы.
/// </summary>
public sealed class UndoSnapshot
{
    private readonly Dictionary<string, List<Dictionary<string, object?>>>? _tables;
    // SQL-owned immutable snapshots share read-only table containers. Large
    // position lists use the same paged copy-on-write storage as grid previews.
    private readonly Dictionary<string, IReadOnlyList<Dictionary<string, object?>>>? _sharedTables;
    private string? _canonical;

    public int ContractId { get; }

    public UndoSnapshot(int contractId, Dictionary<string, List<Dictionary<string, object?>>> tables)
        : this(contractId, tables, sqlReadback: false) { }

    // Only the SQL reader and audited receipt projections set this flag.
    // These snapshots are immutable by convention and contain SQL scalars.
    internal bool IsSqlReadback { get; }

    internal UndoSnapshot(int contractId, Dictionary<string, List<Dictionary<string, object?>>> tables,
        bool sqlReadback)
    {
        ContractId = contractId;
        IsSqlReadback = sqlReadback;
        if (!sqlReadback)
        {
            _tables = tables; // preserve the public/historical container contract
            return;
        }
        _sharedTables = new(tables.Count);
        foreach (var (key, rows) in tables)
            _sharedTables.Add(key, key == "positions" && rows.Count is >= 2500 and <= 100_000
                ? GridSnapshotBuffer<Dictionary<string, object?>>.CopyFrom(rows)
                : rows.AsReadOnly());
    }

    private UndoSnapshot(int contractId, Dictionary<string, IReadOnlyList<Dictionary<string, object?>>> sharedTables,
        bool sqlReadback)
    {
        ContractId = contractId;
        IsSqlReadback = sqlReadback;
        _sharedTables = sharedTables;
    }

    // Audited receipt/queue projections provide exact position indices.
    // Copy supplied dictionaries, retain untouched rows/tables/pages, and
    // keep hybrid comparison snapshots explicitly non-authoritative.
    internal UndoSnapshot ReplacePositionRows(IReadOnlyList<(int Index, Dictionary<string, object?> Row)> replacements,
        bool preserveSqlReadback = true)
    {
        if (_sharedTables is null)
        {
            var legacy = TableNames.ToDictionary(key => key, key => Rows(key).ToList());
            foreach (var (index, row) in replacements)
                legacy["positions"][index] = new(row);
            return new UndoSnapshot(ContractId, legacy, sqlReadback: false);
        }
        // A queue comparison image may share all receipt storage but is not
        // itself a SQL image. Never promote it to authoritative provenance.
        var sqlReadback = IsSqlReadback && preserveSqlReadback;
        if (replacements.Count == 0)
            return sqlReadback == IsSqlReadback ? this : new UndoSnapshot(ContractId, _sharedTables, sqlReadback);
        var tables = new Dictionary<string, IReadOnlyList<Dictionary<string, object?>>>(_sharedTables);
        var positions = tables["positions"];
        if (positions is GridSnapshotBuffer<Dictionary<string, object?>> paged)
        {
            var editor = paged.Edit();
            foreach (var (index, row) in replacements) editor[index] = new(row);
            tables["positions"] = editor.Freeze();
        }
        else
        {
            var copy = positions.ToList();
            foreach (var (index, row) in replacements) copy[index] = new(row);
            tables["positions"] = copy.AsReadOnly();
        }
        return new UndoSnapshot(ContractId, tables, sqlReadback);
    }

    // The local history runs on the Dispatcher after a confirmed write.
    // Reuse the same exact SQL snapshot comparison as document CAS, without
    // retaining two large canonical JSON strings for every receipt.
    // Public/historical snapshots keep their original equality implementation.
    internal bool SameHistorySnapshot(UndoSnapshot other) =>
        IsSqlReadback && other.IsSqlReadback && _canonical is null && other._canonical is null
            ? CellWriteBaseline.SameFullSnapshot(this, other)
            : Equals(other);

    /// <summary>Строки таблицы снимка; для contract — всегда одна строка.</summary>
    public IReadOnlyList<Dictionary<string, object?>> Rows(string table)
    {
        if (_sharedTables is not null)
            return _sharedTables.TryGetValue(table, out var sqlRows) ? sqlRows : Array.Empty<Dictionary<string, object?>>();
        return _tables!.TryGetValue(table, out var rows) ? rows : Array.Empty<Dictionary<string, object?>>();
    }

    public IReadOnlyCollection<string> TableNames => _sharedTables is not null ? _sharedTables.Keys : _tables!.Keys;
    public string Canonical => _canonical ??= _sharedTables is not null
        ? JsonSerializer.Serialize(_sharedTables, JsonOptions) : JsonSerializer.Serialize(_tables, JsonOptions);

    public override bool Equals(object? obj) => obj is UndoSnapshot other &&
        other.ContractId == ContractId && other.Canonical == Canonical;

    public override int GetHashCode() => HashCode.Combine(ContractId, Canonical);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
}

/// <summary>Итог применения undo/redo на сервере — одна транзакция снимает и сравнивает состояние.</summary>
public enum UndoApplyStatus { Applied, Nothing, Moved, Failed, Indeterminate }

public readonly record struct UndoApplyResult(UndoApplyStatus Status, UndoSnapshot? Restored, UndoSnapshot? Now)
{
    // Only populated by the transaction that actually committed the restore.
    public string? Revision { get; init; }
    // Failure diagnostics; null on success.
    public string? Error { get; init; }
}

/// <summary>
/// Отмена/повтор на SQL Server — перенос smeta/undo.py: снимок документа, при отмене
/// строки пишутся обратно с их исходными id (IDENTITY_INSERT), поэтому ссылки
/// (подпозиции, каталог) остаются верными. Закреплённые ведомости защищены: undo,
/// затирающее позицию проведённой выдачи, отвергается. Удалённые и заново вставленные
/// строки сравниваются с сохранённым снимком — расхождение откатывает операцию.
/// </summary>
public static partial class SqlServerUndo
{
    // Служебные колонки закупки не считаются изменением документа (как в Python).
    private static readonly string[] ProcurementSkip = { "updated_at", "updated_by" };

    // Keep result sets in the same order and with the same SQL scopes as the
    // old individual reads. One round trip instead of ten per checkpoint.
    private static readonly (string Key, string Sql)[] SnapshotQueries =
    {
        ("contract", "SELECT * FROM dbo.contracts WHERE id=@id"),
        ("systems", "SELECT * FROM dbo.systems WHERE contract_id=@id ORDER BY id"),
        ("positions", "SELECT * FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id) ORDER BY id"),
        ("procurement", "SELECT * FROM dbo.procurement WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id)) ORDER BY id"),
        // Shipment movements belong to the issuance history, not document Undo.
        ("movements", "SELECT * FROM dbo.movements WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id)) " +
            "AND shipment_id IS NULL ORDER BY id"),
        ("acts", "SELECT * FROM dbo.acts WHERE contract_id=@id ORDER BY id"),
        ("act_lines", "SELECT * FROM dbo.act_lines WHERE act_id IN " +
            "(SELECT id FROM dbo.acts WHERE contract_id=@id) ORDER BY id"),
        ("shipment_lines", "SELECT * FROM dbo.shipment_lines WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id)) " +
            "AND shipment_id NOT IN (SELECT id FROM dbo.shipments WHERE fixed=1) ORDER BY id"),
        ("smr_costs", "SELECT * FROM dbo.smr_costs WHERE contract_id=@id ORDER BY id"),
        ("spec_revisions", "SELECT * FROM dbo.spec_revisions WHERE contract_id=@id ORDER BY id"),
        ("stage_context", StageUndoContextSql),
    };

    private static readonly string SnapshotSql = string.Join(";\n", SnapshotQueries.Select(q => q.Sql));

    public static UndoSnapshot? Snapshot(SqlConnection conn, SqlTransaction? tx, int contractId,
        CancellationToken token = default) =>
        SnapshotCore(conn, tx, contractId, token, null, out _);

    // Keep the context SELECT in the same SQL batch as the snapshot. The
    // caller still owns the revision fence/transaction; this is not a new
    // consistency mechanism and all dependency result sets remain required.
    internal static UndoSnapshot? SnapshotWithContext(SqlConnection conn, SqlTransaction? tx,
        int contractId, string contextSql, CancellationToken token, out string? context) =>
        SnapshotCore(conn, tx, contractId, token, contextSql, out context);

    private static UndoSnapshot? SnapshotCore(SqlConnection conn, SqlTransaction? tx,
        int contractId, CancellationToken token, string? contextSql, out string? context)
    {
        context = null;
        token.ThrowIfCancellationRequested();
        // StartupTrace writes synchronously to disk and samples process memory.
        // Transactional snapshots may hold meta.rev (or other database locks).
        // Their owner records timing after transaction disposal; never emit
        // these nested diagnostics while the transaction is active.
        using var timing = tx is null ? StartupTrace.Measure("undo_snapshot_read") : null;
        var tables = new Dictionary<string, List<Dictionary<string, object?>>>();
        using var cmd = Exec(conn, tx, contextSql is null ? SnapshotSql : SnapshotSql + ";\n" + contextSql, contractId);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        for (var i = 0; i < SnapshotQueries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (i != 0)
            {
                var hasNext = reader.NextResult();
                token.ThrowIfCancellationRequested();
                if (!hasNext) throw new InvalidOperationException("Неполный снимок Undo: " + SnapshotQueries[i].Key);
            }
            var key = SnapshotQueries[i].Key;
            tables[key] = ReadRows(reader, key == "procurement" ? ProcurementSkip : null, token);
            if (i == 0 && tables[key].Count == 0) return null;
        }
        if (contextSql is not null)
        {
            if (!reader.NextResult() || !reader.Read())
                throw new DBConcurrencyException("Не прочитан контекст сохранения.");
            token.ThrowIfCancellationRequested();
            context = JsonSerializer.Serialize(Enumerable.Range(0, reader.FieldCount)
                .Select(i => reader.IsDBNull(i) ? null : reader.GetString(i)).ToArray());
            if (reader.Read())
                throw new DBConcurrencyException("Неоднозначный контекст сохранения.");
        }
        var extra = reader.NextResult();
        token.ThrowIfCancellationRequested();
        if (extra)
            throw new InvalidOperationException("Неожиданный результат SQL в снимке Undo.");
        if (tx is null && StartupTrace.Enabled)
            StartupTrace.Sample("undo_snapshot_volume", tables.Values.Sum(rows => (long)rows.Count), SnapshotQueries.Length);
        return new UndoSnapshot(contractId, tables, sqlReadback: true);
    }

    // Only for the non-transactional read before the first local edit.
    // Undo/Redo restoration still uses the original serializable transaction.
    public static UndoSnapshot? ReadConsistent(string connectionString, int contractId,
        string? expectedRevision = null, CancellationToken token = default)
    {
        using var conn = SqlReadCancellation.Open(connectionString, token);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var before = SqlReadCancellation.Revision(conn, token);
            if (string.IsNullOrWhiteSpace(before) ||
                (expectedRevision is not null && expectedRevision != before)) return null;
            var snapshot = Snapshot(conn, null, contractId, token);
            if (before != SqlReadCancellation.Revision(conn, token))
            {
                if (expectedRevision is not null) return null;
                continue;
            }
            // Do not retain a document-sized JSON string just to create an
            // Undo checkpoint. SQL history compares exact rows directly;
            // explicit fingerprint/serialization callers still get Canonical.
            token.ThrowIfCancellationRequested();
            return snapshot;
        }
        return null;
    }

    /// <summary>Отменить/повторить под одной транзакцией: сравнение снимка, восстановление, журнал, верификация.</summary>
    public static UndoApplyResult Apply(string connectionString, int contractId,
        UndoSnapshot target, UndoSnapshot? expectedCurrent, bool undo) =>
        ApplyCore(connectionString, contractId, target, expectedCurrent, undo, selective: false);

    // Only the explicit before/after pair of a confirmed local operation may
    // use selective replay. Legacy checkpoints keep the strict restore route.
    public static UndoApplyResult ApplyLocal(string connectionString, int contractId,
        UndoSnapshot target, UndoSnapshot? expectedCurrent, bool undo) =>
        ApplyCore(connectionString, contractId, target, expectedCurrent, undo, selective: true);

    private static UndoApplyResult ApplyCore(string connectionString, int contractId,
        UndoSnapshot target, UndoSnapshot? expectedCurrent, bool undo, bool selective)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (contractId <= 0 || target.ContractId != contractId ||
            expectedCurrent is null || expectedCurrent.ContractId != contractId)
            return new UndoApplyResult(UndoApplyStatus.Failed, null, null);

        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);

        // Match every other editor writer's lock order. Without the meta.rev lock
        // a second client can mutate rows between comparing and restoring a snapshot.
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null)
            return new UndoApplyResult(UndoApplyStatus.Failed, null, null);
        var now = Snapshot(conn, tx, contractId);
        if (now is null)
            return new UndoApplyResult(UndoApplyStatus.Failed, null, null);
        if (SqlServerWorkspace.IsKpArchived(conn, tx, contractId))
            return new UndoApplyResult(UndoApplyStatus.Failed, null, now)
                { Error = "КП в архиве. Сначала верните его в работу." };
        var patch = selective ? UndoCellPatch.TryCreate(expectedCurrent, target) : null;
        if (selective && patch is null)
            return new UndoApplyResult(UndoApplyStatus.Failed, null, now)
                { Error = "Операция не поддерживает выборочную отмену." };
        var intended = patch is null ? target : patch.Project(now, expectedCurrent);
        if (intended is null || (patch is null && !now.SameHistorySnapshot(expectedCurrent)))
            return new UndoApplyResult(UndoApplyStatus.Moved, null, now);

        if (SqlServerKsExplicitGroups.ForDocument(conn, tx, contractId).Groups
            .Any(g => g.Members.Any(m => m.ContractId == contractId)))
            return new UndoApplyResult(UndoApplyStatus.Failed, null, now);

        if (StageUndoProblem(conn, tx, contractId, target, now) is { } stageProblem)
            return new UndoApplyResult(UndoApplyStatus.Failed, null, now) { Error = stageProblem };

        // Restore currently rebuilds the document tree. Never delete and recreate
        // an immutable signed act, a fixed delivery, or the full KP with stages.
        // A child stage has its own permission/context checks and rest reconciliation.
        // A revision check alone cannot establish permission to rewrite these.
        using (var guard = new SqlCommand(@"
            SELECT TOP(1) c.id FROM dbo.contracts AS c WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.objects AS o WITH (HOLDLOCK) ON o.id=c.object_id
            WHERE c.id=@id AND (
                c.locked=1 OR o.archived=1 OR ISNULL(c.stage_rest,0)=1 OR
                EXISTS(SELECT 1 FROM dbo.contracts s WHERE s.stage_of=c.id) OR
                EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id AND a.signed=1) OR
                EXISTS(
                    SELECT 1 FROM dbo.shipment_lines sl
                    JOIN dbo.shipments sh ON sh.id=sl.shipment_id
                    JOIN dbo.positions p ON p.id=sl.position_id
                    JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=c.id AND sh.fixed=1) OR
                EXISTS(
                    SELECT 1 FROM dbo.movements m
                    JOIN dbo.positions p ON p.id=m.position_id
                    JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=c.id AND m.shipment_id IS NOT NULL))",
            conn, tx))
        {
            guard.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            if (guard.ExecuteScalar() is not null)
                return new UndoApplyResult(UndoApplyStatus.Failed, null, now);
        }
        bool commitAttempted = false;
        try
        {
            if (patch is null)
            {
                Restore(conn, tx, contractId, target);
                ReconcileStageUndo(conn, tx, contractId, target, now);
            }
            else
            {
                // SaveCellCore can propagate price/work to draft act lines.
                // Reject damaged cross-document relationships before touching
                // any cell; verification of our own snapshot alone would miss them.
                using (var links = new SqlCommand("""
                    SELECT TOP(1) p.id FROM dbo.positions p
                    JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=@id AND (
                        EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
                               WHERE al.position_id=p.id AND a.contract_id<>@id)
                        OR EXISTS(SELECT 1 FROM dbo.positions par JOIN dbo.systems ps ON ps.id=par.system_id
                                  WHERE par.id=p.parent_id AND ps.contract_id<>@id)
                        OR EXISTS(SELECT 1 FROM dbo.positions child JOIN dbo.systems cs ON cs.id=child.system_id
                                  WHERE child.parent_id=p.id AND cs.contract_id<>@id))
                    """, conn, tx))
                {
                    links.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
                    if (links.ExecuteScalar() is not null)
                        throw new InvalidOperationException("Есть связи с чужими строками. Выборочная отмена запрещена.");
                }
                RestoreOrderCells(conn, tx, contractId, patch.OrderEdits);
                foreach (var edit in patch.ProcurementEdits)
                    RestoreProcurementCell(conn, tx, contractId, edit);
                foreach (var edit in patch.TotalsEdits)
                {
                    var saved = SqlServerCostTotals.SaveTotalsFieldCore(conn, tx, contractId,
                        edit.Field, edit.Value, rev);
                    if (!saved.Saved) throw new InvalidOperationException(saved.Error);
                }
                foreach (var edit in patch.Edits)
                {
                    if (UndoCellPatch.IsDirectCostField(edit.Field))
                    {
                        RestoreDirectCostCell(conn, tx, contractId, edit);
                        continue;
                    }
                    var problem = SqlServerDatabase.ValidateCellInput(edit.Field, edit.Input,
                        out var numeric, out var trimmed, out var value);
                    if (problem is not null) throw new InvalidOperationException(problem);
                    var saved = SqlServerDatabase.SaveCellCore(conn, tx, edit.Id, contractId,
                        edit.Field, edit.Input, numeric, trimmed, value, rev, out _);
                    if (!saved.Saved) throw new InvalidOperationException(saved.Error);
                }
            }
            using (var log = new SqlCommand(
                "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details) " +
                "VALUES (@ts,@user,N'contract',@id,@action,@details)", conn, tx))
            {
                log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
                log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = ChangeLog.CurrentUser;
                log.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
                log.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = undo ? "undo" : "redo";
                log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = undo ? "Ctrl+Z" : "Ctrl+Y";
                log.ExecuteNonQuery();
            }
            var restored = Snapshot(conn, tx, contractId);
            if (restored is null || (patch is null ? !restored.SameHistorySnapshot(intended) :
                    !UndoCellPatch.Equivalent(restored, intended)))
                throw new InvalidOperationException(
                    "Восстановленный документ не совпал с ожидаемым результатом: " +
                    (restored is null ? "снимок пуст" : SnapshotDifference(intended, restored)));
            var committedRevision = SqlServerDatabase.BumpPositionRevision(conn, tx);
            commitAttempted = true;
            tx.Commit();
            return new UndoApplyResult(UndoApplyStatus.Applied, restored, null)
                { Revision = committedRevision };
        }
        catch (Exception ex)
        {
            // A network fault during COMMIT has an uncertain outcome. Do not
            // advertise a safe retry of this non-idempotent restoration.
            if (commitAttempted)
                return new UndoApplyResult(UndoApplyStatus.Indeterminate, null, null)
                    { Error = "Неизвестен результат COMMIT." };
            try { tx.Rollback(); } catch { /* SQL connection may already be lost. */ }
            return new UndoApplyResult(UndoApplyStatus.Failed, null, now)
                { Error = ex.Message };
        }
    }

    // ---------------------------------------------------------------- восстановление

    private static string SnapshotDifference(UndoSnapshot expected, UndoSnapshot actual)
    {
        foreach (var table in expected.TableNames.Union(actual.TableNames))
        {
            var left = expected.Rows(table);
            var right = actual.Rows(table);
            if (left.Count != right.Count)
                return $"{table}: строк {left.Count} → {right.Count}";
            for (var i = 0; i < left.Count; i++)
            {
                foreach (var key in left[i].Keys.Union(right[i].Keys))
                {
                    left[i].TryGetValue(key, out var lv);
                    right[i].TryGetValue(key, out var rv);
                    if (!Equals(lv, rv))
                        return $"{table}[{i}].{key}: {Show(lv)} → {Show(rv)}";
                }
            }
        }
        return "значения совпадают; различается порядок или тип";
        static string Show(object? value) => value is null ? "NULL" : $"{value} ({value.GetType().Name})";
    }

    private static void Restore(SqlConnection conn, SqlTransaction tx, int contractId, UndoSnapshot target)
    {
        var positionIds = IdList(conn, tx,
            "SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id)", contractId);
        var keepMoves = ReadRows(Exec(conn, tx,
            "SELECT * FROM dbo.movements WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id)) " +
            "AND shipment_id IS NOT NULL ORDER BY id", contractId));
        var keepLines = ReadRows(Exec(conn, tx,
            "SELECT * FROM dbo.shipment_lines WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id)) " +
            "AND shipment_id IN (SELECT id FROM dbo.shipments WHERE fixed=1) ORDER BY id", contractId));
        var restored = target.Rows("positions").Select(r => SqlInteger.RequireInt64(r["id"])).ToHashSet();
        if (keepMoves.Concat(keepLines).Any(r => !restored.Contains(SqlInteger.RequireInt64(r["position_id"]))))
            throw new InvalidOperationException("Отмена затёрла бы позицию в закреплённой ведомости.");

        // SQL Server каскадов не обещает: зависимые записи удаляем явно, детей первыми.
        Execute(conn, tx, "DELETE dbo.act_lines WHERE act_id IN " +
            "(SELECT id FROM dbo.acts WHERE contract_id=@id)", contractId);
        foreach (var detail in new[] { "procurement", "movements", "shipment_lines" })
            Execute(conn, tx, $"DELETE dbo.[{detail}] WHERE position_id IN " +
                "(SELECT id FROM dbo.positions WHERE system_id IN " +
                "(SELECT id FROM dbo.systems WHERE contract_id=@id))", contractId);
        // dbo.positions.parent_id uses NO ACTION: remove components first, then roots.
        Execute(conn, tx, "DELETE dbo.positions WHERE parent_id IS NOT NULL AND system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id)", contractId);
        Execute(conn, tx, "DELETE dbo.positions WHERE parent_id IS NULL AND system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id)", contractId);
        Execute(conn, tx, "DELETE dbo.acts WHERE contract_id=@id", contractId);
        Execute(conn, tx, "DELETE dbo.smr_costs WHERE contract_id=@id", contractId);
        Execute(conn, tx, "DELETE dbo.spec_revisions WHERE contract_id=@id", contractId);
        Execute(conn, tx, "DELETE dbo.systems WHERE contract_id=@id", contractId);

        UpdateContract(conn, tx, target);
        InsertRows(conn, tx, "systems", target.Rows("systems").ToList());
        InsertRows(conn, tx, "positions", target.Rows("positions").ToList());
        InsertRows(conn, tx, "procurement", target.Rows("procurement").ToList(), new Dictionary<string, object?>
        {
            ["updated_at"] = DateTime.Now,
            ["updated_by"] = ChangeLog.CurrentUser,
        });
        InsertRows(conn, tx, "movements", keepMoves.Where(r => restored.Contains(SqlInteger.RequireInt64(r["position_id"]))).ToList());
        InsertRows(conn, tx, "shipment_lines", keepLines.Where(r => restored.Contains(SqlInteger.RequireInt64(r["position_id"]))).ToList());
        InsertRows(conn, tx, "movements", target.Rows("movements").ToList());
        InsertRows(conn, tx, "acts", target.Rows("acts").ToList());
        InsertRows(conn, tx, "smr_costs", target.Rows("smr_costs").ToList());
        InsertRows(conn, tx, "spec_revisions", target.Rows("spec_revisions").ToList());
        InsertRows(conn, tx, "act_lines", target.Rows("act_lines").ToList());
        // Строки выдачи возвращаются только в черновики; закреплённые хранят свои (выше).
        var draftShipments = new List<long>();
        using (var draft = new SqlCommand(
            "SELECT id FROM dbo.shipments WHERE fixed=0", conn, tx))
        using (var dr = draft.ExecuteReader())
            while (dr.Read())
                draftShipments.Add(Convert.ToInt64(dr.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
        InsertRows(conn, tx, "shipment_lines", target.Rows("shipment_lines")
            .Where(r => draftShipments.Contains(SqlInteger.RequireInt64(r["shipment_id"]))).ToList());
    }

    private static void UpdateContract(SqlConnection conn, SqlTransaction tx, UndoSnapshot target)
    {
        var contract = target.Rows("contract").Single();
        var cols = contract.Keys.Where(k => k != "id").ToList();
        var set = string.Join(", ", cols.Select((c, i) => $"[{c}]=@c{i}"));
        using var cmd = new SqlCommand($"UPDATE dbo.contracts SET {set} WHERE id=@id", conn, tx);
        for (var i = 0; i < cols.Count; i++)
        {
            var value = contract[cols[i]] ?? DBNull.Value;
            SqlParameter parameter;
            if (value is DateTime dateTime)
                parameter = new SqlParameter($"@c{i}", SqlDbType.DateTime2) { Value = dateTime };
            else if (value is DateTimeOffset dateTimeOffset)
                parameter = new SqlParameter($"@c{i}", SqlDbType.DateTimeOffset) { Value = dateTimeOffset };
            else
                parameter = new SqlParameter($"@c{i}", value ?? DBNull.Value);
            cmd.Parameters.Add(parameter);
        }
        cmd.Parameters.AddWithValue("@id", contract["id"] ?? DBNull.Value);
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Документ исчез во время отмены.");
    }

    // Validate the entire forest before enabling IDENTITY_INSERT. SQL int,
    // smallint and bigint may all occur in snapshots from earlier deployments.
    internal static List<Dictionary<string, object?>> RestoreOrder(List<Dictionary<string, object?>> rows,
        IReadOnlySet<long>? provedLiveRoots = null)
    {
        var roots = new List<Dictionary<string, object?>>(rows.Count);
        var children = new Dictionary<long, List<Dictionary<string, object?>>>();
        var ids = new HashSet<long>();
        foreach (var row in rows)
        {
            if (!ids.Add(SqlInteger.RequireInt64(row["id"])))
                throw new InvalidOperationException("Повторяющийся ID в снимке.");
            if (!row.TryGetValue("parent_id", out var value) || value is null or DBNull ||
                provedLiveRoots?.Contains(SqlInteger.RequireInt64(value))==true)
                roots.Add(row);
            else
            {
                var parent = SqlInteger.RequireInt64(value);
                if (!children.TryGetValue(parent, out var group)) children[parent] = group = [];
                group.Add(row);
            }
        }
        if(provedLiveRoots is not null && (ids.Overlaps(provedLiveRoots) || provedLiveRoots.Any(id=>id<=0)))
            throw new InvalidOperationException("Сохраняемый родитель входит в восстанавливаемые строки.");
        for (var i = 0; i < roots.Count; i++)
            if (children.TryGetValue(SqlInteger.RequireInt64(roots[i]["id"]), out var group))
                roots.AddRange(group);
        if (roots.Count != rows.Count)
            throw new InvalidOperationException("Цикл или отсутствующий родитель в снимке.");
        return roots;
    }

    /// <summary>Восстановление исходных ID в транзакции вызывающей команды.</summary>
    internal static void InsertRows(SqlConnection conn, SqlTransaction tx, string table,
        List<Dictionary<string, object?>> rows, Dictionary<string, object?>? overrides = null,
        IReadOnlySet<long>? provedLiveRoots = null)
    {
        if (rows.Count == 0) return;
        if (table is not ("systems" or "positions" or "procurement" or "movements" or "shipment_lines" or
            "acts" or "smr_costs" or "spec_revisions" or "act_lines"))
            throw new InvalidOperationException("Неизвестная таблица восстановления.");
        if(provedLiveRoots is not null && (table!="positions" || overrides is not null))
            throw new InvalidOperationException("Живой родитель допустим только для точного восстановления позиций.");
        var batch = RestoreOrder(rows,provedLiveRoots);
        var cols = batch[0].Keys.Concat(overrides?.Keys.AsEnumerable() ?? []).Distinct().ToList();
        if (batch.Any(row => row.Count != batch[0].Count || row.Keys.Any(k => !batch[0].ContainsKey(k))))
            throw new InvalidOperationException("Неодинаковые поля строк в снимке.");
        using (var on = new SqlCommand($"SET IDENTITY_INSERT dbo.[{table}] ON", conn, tx))
            on.ExecuteNonQuery();
        try
        {
            foreach (var row in batch)
            {
                var names = string.Join(", ", cols.Select(c => "[" + c.Replace("]", "]]") + "]"));
                var pars = string.Join(", ", cols.Select((c, i) => $"@p{i}"));
                using var cmd = new SqlCommand(
                    $"INSERT dbo.[{table}] ({names}) VALUES ({pars})", conn, tx);
                for (var i = 0; i < cols.Count; i++)
                {
                    object? value = overrides is not null && overrides.TryGetValue(cols[i], out var over)
                        ? over : row.TryGetValue(cols[i], out var v) ? v : DBNull.Value;
                    SqlParameter parameter;
                    if (value is DateTime dateTime)
                        parameter = new SqlParameter($"@p{i}", SqlDbType.DateTime2) { Value = dateTime };
                    else if (value is DateTimeOffset dateTimeOffset)
                        parameter = new SqlParameter($"@p{i}", SqlDbType.DateTimeOffset) { Value = dateTimeOffset };
                    else
                        parameter = new SqlParameter($"@p{i}", value ?? DBNull.Value);
                    cmd.Parameters.Add(parameter);
                }
                cmd.ExecuteNonQuery();
            }
        }
        finally
        {
            try
            {
                using var off = new SqlCommand($"SET IDENTITY_INSERT dbo.[{table}] OFF", conn, tx);
                off.ExecuteNonQuery();
            }
            catch
            {
                // A failed session reset must not leak into a later pooled write.
                SqlConnection.ClearPool(conn);
                throw;
            }
        }
    }

    // ---------------------------------------------------------------- чтение

    private static SqlCommand Exec(SqlConnection conn, SqlTransaction? tx, string sql, long id)
    {
        var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        return cmd;
    }

    private static List<Dictionary<string, object?>> ReadRows(SqlCommand cmd, string[]? skip = null)
    {
        using (cmd)
        using (var reader = cmd.ExecuteReader())
            return ReadRows(reader, skip);
    }

    internal static List<Dictionary<string, object?>> ReadRows(DbDataReader reader, string[]? skip = null,
        CancellationToken token = default)
    {
        // Resolve field names and skipped columns once per result set, not once per row.
        var columns = Enumerable.Range(0, reader.FieldCount)
            .Select(i => (Index: i, Name: reader.GetName(i)))
            .Where(c => skip is null || !skip.Contains(c.Name)).ToArray();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var row = new Dictionary<string, object?>(columns.Length);
            foreach (var column in columns)
            {
                // GetValue returns DBNull for SQL NULL. Read each retained
                // ordinal once instead of IsDBNull followed by GetValue.
                var value = reader.GetValue(column.Index);
                if (value is byte[]) continue;
                row[column.Name] = value is DBNull ? null : value;
            }
            rows.Add(row);
        }
        token.ThrowIfCancellationRequested();
        return rows;
    }

    private static List<long> IdList(SqlConnection conn, SqlTransaction tx, string sql, long id)
    {
        var list = new List<long>();
        using var cmd = Exec(conn, tx, sql, id);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture));
        return list;
    }

    private static void Execute(SqlConnection conn, SqlTransaction tx, string sql, long id)
    {
        using var cmd = Exec(conn, tx, sql, id);
        cmd.ExecuteNonQuery();
    }
}
