using System.Data;
using System.Data.Common;
using System.Xml.Linq;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    // One transaction-local DML loop for exact scoped single or selected
    // allocations. Do not call the public revision-based writer per cell.
    // The adapter proves every selected source and target before this call.
    internal static IReadOnlyList<StageMoneyRefresh> ApplyScopedAllocations(SqlConnection conn, SqlTransaction tx,
        long fullId, IReadOnlyList<SqlStageAllocationCommand.Edit> edits,
        IReadOnlyList<SqlStageAllocationCommand.OwnedSectionRemoval>? prune = null,
        Action<long, long, long>? onCreated = null, Func<bool>? afterFinalWrite = null,
        Action<long, long, long>? onCreatedSection = null,bool batchTransferRemovals=false)
    {
        var stages = edits.Select(edit => edit.Input.StageId).Distinct().OrderBy(id => id).ToArray();
        foreach (var stage in stages)
            RequireEditableStage(conn, tx, fullId, stage, StageMutationPolicy.Operation.Quantity);
        var audit = new List<(long Id, string Details)>(250);
        var names = StagesOf(conn, fullId, rest: false, tx: tx).ToDictionary(s => s.Id, s => s.Name);
        var objectId = ObjectOfContract(conn, tx, fullId);
        // Return/clear remove linked rows but preserve their sections. For
        // this homogeneous bulk shape prove the entire physical deletion set
        // before any DML, then use one set-based child/root delete. Inline
        // and mixed inverses reuse that exact deletion, with inline pruning
        // restricted to the affected derived section.
        var bulkRemoval = edits.All(e => !e.Input.Inline && SqlStageAllocationCommand.Removes(e.Input));
        if (bulkRemoval)
            DeleteScopedAllocationBatch(conn, tx, edits);
        else if(batchTransferRemovals)
            DeleteScopedAllocationBatch(conn,tx,edits.Where(e=>!e.Input.Inline && SqlStageAllocationCommand.Removes(e.Input)).ToArray());
        foreach (var edit in edits)
        {
            var input = edit.Input;
            var stageId = input.StageId;
            var root = edit.Current.Source[0];
            var prior = edit.Current.Destination(stageId).FirstOrDefault();
            if (SqlStageAllocationCommand.Removes(input))
            {
                if (prior is null) continue;
                if (!bulkRemoval && (!batchTransferRemovals || input.Inline))
                {
                    DeleteScopedAllocationBatch(conn, tx, [edit]);
                    if (input.Inline)
                        DropScopedEmptySystem(conn, tx, fullId, stageId, prior.SystemId);
                }
            }
            else if (input.NativeHistory is { } history)
                RestoreScopedNativeAllocation(conn, tx, fullId, edit, history, onCreated, onCreatedSection);
            else
            {
                // A native FLOAT change must pass the commitment guard even
                // if the displayed difference is <= the legacy epsilon.
                // This graph was reread and matched under the same scopes.
                var commitmentChecked = prior is not null &&
                    ScopedRootQuantityChanges(prior.Quantity, input.Quantity);
                if (commitmentChecked)
                    RequireStageUncommitted(conn, tx, prior!.Id);
                Action<long, long>? recordCreated = onCreated is null ? null :
                    (source, id) => onCreated(stageId, source, id);
                SetQtyCore(conn, tx, stageId, fullId, root.Id, root.SystemId, root.DisplayQuantity,
                    input.Quantity, prior?.Id, input.Formula, input.Inline,
                    scopedCommitmentChecked: commitmentChecked,
                    onCreatedComponent: recordCreated, onCreatedRoot: recordCreated, onCreatedSection: onCreatedSection);
            }
            audit.Add((root.Id, $"Распределение: {names[stageId]} / {prior?.DisplayQuantity ?? 0m:0.######} → {input.Quantity:0.######}"));
            if (audit.Count == 250)
            {
                SqlServerDatabase.LogPositionChanges(conn, tx, fullId, objectId, "edit", audit);
                audit.Clear();
            }
        }
        if (audit.Count != 0)
        {
            SqlServerDatabase.LogPositionChanges(conn, tx, fullId, objectId, "edit", audit);
        }
        if (prune is { Count: > 0 })
            PruneOwnedAllocationSections(conn, tx, fullId, prune);
        var moneyPlans = new List<StageMoneyRefresh>();
        RefreshAllocationMoneyAndRest(conn, tx, fullId, stages, verify: true, allocationPlans: moneyPlans,
            afterFinalWrite: afterFinalWrite);
        return moneyPlans;
    }

    // An inverse has the exact previously confirmed root and direct children.
    // Reuse the same copy/update DML, not the user parser or the child scaler.
    private static void RestoreScopedNativeAllocation(SqlConnection conn, SqlTransaction tx, long fullId,
        SqlStageAllocationCommand.Edit edit, IReadOnlyDictionary<long, SqlStageAllocationCommand.NativeCell> history,
        Action<long, long, long>? onCreated, Action<long, long, long>? onCreatedSection)
    {
        var stage = edit.Input.StageId;
        var source = edit.Current.Source;
        var root = source[0];
        var saved = edit.Current.Destination(stage);
        var wantedRoot = history[root.Id];
        if (saved.Count == 0)
        {
            var system = StageSystemFor(conn, tx, stage, fullId, root.SystemId, onCreated: onCreatedSection);
            var parent = CopyStageRow(conn, tx, stage, system, root.Id, wantedRoot.NativeQuantity, null, wantedRoot);
            onCreated?.Invoke(stage, root.Id, parent);
            foreach (var child in source.Skip(1))
            {
                var value = history[child.Id];
                var id = CopyStageRow(conn, tx, stage, system, child.Id, value.NativeQuantity, parent, value);
                onCreated?.Invoke(stage, child.Id, id);
            }
            return;
        }
        if (saved.Count != source.Count)
            throw new SqlWriteDependencyException("Изменился исходный состав комплектующих этапа.");
        var savedRoot = saved[0];
        var children = new List<(long Id, long Source, double? Qty, string? Formulas)>();
        foreach (var child in saved.Skip(1))
        {
            var sourceId = child.SourceId!.Value;
            var value = history[sourceId];
            if (!child.Quantity.Equals(value.Quantity) || !child.Formulas.Equals(value.Formulas))
                children.Add((child.Id, sourceId, value.NativeQuantity, value.NativeFormulas));
        }
        var quantityChanged = !savedRoot.Quantity.Equals(wantedRoot.Quantity);
        if (quantityChanged || children.Count != 0)
            RequireStageUncommitted(conn, tx, savedRoot.Id);
        if (quantityChanged || !savedRoot.Formulas.Equals(wantedRoot.Formulas))
            WriteStageRootQuantity(conn, tx, savedRoot.Id, wantedRoot.NativeQuantity, wantedRoot.NativeFormulas);
        foreach (var batch in children.Chunk(128))
            WriteStageChildQuantities(conn, tx, savedRoot.Id, batch);
    }

    internal static bool ScopedRootQuantityChanges(SqlWriteValue before, decimal requested) =>
        !before.Equals(SqlWriteValue.From((double)requested));

    // The batch is not confirmed by its first scalar: consume the exact
    // named result, its only row and the end of the provider batch.
    internal static bool ReadScopedAllocationProof(DbDataReader reader)
    {
        if (reader.FieldCount != 1 || reader.GetName(0) != "gmc_stage_proof" ||
            reader.GetFieldType(0) != typeof(int) || !reader.Read() || reader.IsDBNull(0))
            throw new InvalidDataException("Missing exact stage allocation proof.");
        var value = reader.GetInt32(0);
        if (value is not (0 or 1) || reader.Read() || reader.NextResult())
            throw new InvalidDataException("Unexpected stage allocation proof.");
        return value == 1;
    }

    // Only the confirmed inverse may supply this plan. Delete the exact
    // formerly absent canonical sections leaf-first, never sweep a stage.
    private static void PruneOwnedAllocationSections(SqlConnection conn, SqlTransaction tx,
        long fullId, IReadOnlyList<SqlStageAllocationCommand.OwnedSectionRemoval> sections)
    {
        using var cmd = new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @sections TABLE(id bigint PRIMARY KEY, source_id bigint NOT NULL, stage_id bigint NOT NULL,
                parent_id bigint NULL, depth int NOT NULL, amount float NULL);
            INSERT @sections
            SELECT n.value('(@id)[1]','bigint'),n.value('(@source)[1]','bigint'),
                n.value('(@stage)[1]','bigint'),NULLIF(n.value('(@parent)[1]','bigint'),0),
                n.value('(@depth)[1]','int'),
                CASE WHEN n.value('(@hasAmount)[1]','int')=1 THEN n.value('(@amount)[1]','float') END
            FROM @sectionRows.nodes('/rows/r') AS x(n);
            IF (SELECT COUNT(*) FROM @sections)<>@expected
                THROW 51007,'Unexpected owned section membership',1;
            IF EXISTS (SELECT 1 FROM sys.foreign_keys
                    WHERE referenced_object_id=OBJECT_ID(N'dbo.systems') AND delete_referential_action<>0)
                THROW 51007,'Unexpected section foreign-key cascade',1;
            IF EXISTS (SELECT 1 FROM @sections m
                LEFT JOIN dbo.systems sy WITH (UPDLOCK,HOLDLOCK) ON sy.id=m.id
                LEFT JOIN dbo.systems src WITH (HOLDLOCK) ON src.id=m.source_id
                WHERE sy.id IS NULL OR src.id IS NULL OR src.contract_id<>@full OR
                    sy.contract_id<>m.stage_id OR sy.stage_sys_src IS NULL OR sy.stage_sys_src<>m.source_id OR
                    (sy.parent_id IS NULL AND m.parent_id IS NOT NULL) OR
                    (sy.parent_id IS NOT NULL AND m.parent_id IS NULL) OR sy.parent_id<>m.parent_id OR
                    (sy.smr_amount IS NULL AND m.amount IS NOT NULL) OR
                    (sy.smr_amount IS NOT NULL AND m.amount IS NULL) OR sy.smr_amount<>m.amount OR
                    sy.source_num IS NULL OR DATALENGTH(sy.source_num)<>0 OR sy.[order]<>src.[order] OR
                    CONVERT(varbinary(max),sy.name)<>CONVERT(varbinary(max),src.name) OR
                    CONVERT(varbinary(max),sy.heading)<>CONVERT(varbinary(max),src.heading))
                THROW 51007,'Owned section original changed',1;
            IF EXISTS (SELECT 1 FROM dbo.positions p WITH (HOLDLOCK)
                    JOIN @sections m ON p.system_id=m.id) OR
               EXISTS (SELECT 1 FROM dbo.systems sy WITH (HOLDLOCK)
                    JOIN @sections m ON sy.parent_id=m.id
                    WHERE NOT EXISTS(SELECT 1 FROM @sections own WHERE own.id=sy.id)) OR
               EXISTS (SELECT 1 FROM dbo.systems sy WITH (HOLDLOCK)
                    JOIN @sections m ON sy.stage_sys_src=m.id)
                THROW 51007,'Owned section contains peer rows or links',1;
            DECLARE @depth int=(SELECT MAX(depth) FROM @sections);
            WHILE @depth>=0
            BEGIN
                DECLARE @wanted int=(SELECT COUNT(*) FROM @sections WHERE depth=@depth);
                DELETE sy FROM dbo.systems sy JOIN @sections m ON m.id=sy.id
                JOIN dbo.systems src ON src.id=m.source_id
                WHERE m.depth=@depth AND sy.contract_id=m.stage_id AND sy.stage_sys_src=m.source_id
                    AND src.contract_id=@full
                    AND (sy.parent_id=m.parent_id OR sy.parent_id IS NULL AND m.parent_id IS NULL)
                    AND (sy.smr_amount=m.amount OR sy.smr_amount IS NULL AND m.amount IS NULL)
                    AND DATALENGTH(sy.source_num)=0 AND sy.[order]=src.[order]
                    AND CONVERT(varbinary(max),sy.name)=CONVERT(varbinary(max),src.name)
                    AND CONVERT(varbinary(max),sy.heading)=CONVERT(varbinary(max),src.heading)
                    AND NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.system_id=sy.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.systems child WHERE child.parent_id=sy.id OR child.stage_sys_src=sy.id);
                IF @@ROWCOUNT<>@wanted THROW 51007,'Owned section deletion incomplete',1;
                SET @depth=@depth-1;
            END;
            SELECT CAST(1 AS int) AS gmc_stage_proof;
            """, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@expected", SqlDbType.Int).Value = sections.Count;
        cmd.Parameters.Add("@sectionRows", SqlDbType.Xml).Value = new XElement("rows", sections.Select(s =>
            new XElement("r", new XAttribute("id", s.Section.Id), new XAttribute("source", s.SourceSystem),
                new XAttribute("stage", s.StageId), new XAttribute("parent", s.Section.ParentId ?? 0),
                new XAttribute("depth", s.Depth), new XAttribute("hasAmount", s.Section.Smr.HasValue ? 1 : 0),
                new XAttribute("amount", s.Section.Smr ?? 0d)))).ToString(SaveOptions.DisableFormatting);
        using var reader = cmd.ExecuteReader();
        if (!ReadScopedAllocationProof(reader))
            throw new SqlWriteDependencyException("Не подтверждено удаление собственных разделов.");
    }

    internal static void VerifyScopedRemovedAllocationSections(SqlConnection conn, SqlTransaction tx,
        IReadOnlyCollection<long> ids, CancellationToken token = default)
    {
        if (ids.Count == 0) return;
        if (ids.Count > SqlWriteBinaryCodec.MaxItems || ids.Any(id => id <= 0) ||
            ids.Distinct().Count() != ids.Count)
            throw new SqlWriteDependencyException("Некорректные ID удаляемых разделов.");
        var hint = tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH (HOLDLOCK)";
        using var cmd = new SqlCommand($"""
            SET NOCOUNT ON;
            DECLARE @ids TABLE(id bigint PRIMARY KEY);
            INSERT @ids SELECT n.value('(@id)[1]','bigint') FROM @deletedRows.nodes('/rows/r') AS x(n);
            IF (SELECT COUNT(*) FROM @ids)<>@expected
                THROW 51007,'Unexpected section deletion readback membership',1;
            SELECT CASE WHEN
                EXISTS(SELECT 1 FROM dbo.systems s{hint} JOIN @ids d ON d.id=s.id OR d.id=s.parent_id OR d.id=s.stage_sys_src) OR
                EXISTS(SELECT 1 FROM dbo.positions p{hint} JOIN @ids d ON d.id=p.system_id)
                THEN 0 ELSE 1 END AS gmc_stage_proof;
            """, conn, tx);
        cmd.Parameters.Add("@deletedRows", SqlDbType.Xml).Value = new XElement("rows", ids.Select(id =>
            new XElement("r", new XAttribute("id", id)))).ToString(SaveOptions.DisableFormatting);
        cmd.Parameters.Add("@expected", SqlDbType.Int).Value = ids.Count;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var confirmed = ReadScopedAllocationProof(reader);
        token.ThrowIfCancellationRequested();
        if (!confirmed)
            throw new SqlWriteDependencyException("Собственный удалённый раздел или ссылки ещё существуют.");
    }

    private static void DeleteScopedAllocationBatch(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<SqlStageAllocationCommand.Edit> edits)
    {
        using var cmd = new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @members TABLE(id bigint PRIMARY KEY, system_id bigint NOT NULL,
                parent_id bigint NULL, stage_src bigint NOT NULL, stage_id bigint NOT NULL,
                source_system bigint NOT NULL);
            INSERT @members
            SELECT n.value('(@id)[1]','bigint'),n.value('(@system)[1]','bigint'),
                NULLIF(n.value('(@parent)[1]','bigint'),0),n.value('(@source)[1]','bigint'),
                n.value('(@stage)[1]','bigint'),n.value('(@sourceSystem)[1]','bigint')
            FROM @allocationRows.nodes('/rows/r') AS x(n);
            IF (SELECT COUNT(*) FROM @members)<>@expected
                THROW 51007,'Unexpected stage deletion membership',1;
            IF EXISTS (
                SELECT 1 FROM @members m
                LEFT JOIN dbo.positions p WITH (UPDLOCK,HOLDLOCK) ON p.id=m.id
                LEFT JOIN dbo.systems s WITH (HOLDLOCK) ON s.id=p.system_id
                WHERE p.id IS NULL OR p.system_id<>m.system_id OR s.id IS NULL OR
                    s.contract_id<>m.stage_id OR s.stage_sys_src IS NULL OR s.stage_sys_src<>m.source_system OR
                    p.stage_src IS NULL OR p.stage_src<>m.stage_src OR ISNULL(p.out_of_kp,1)<>0 OR
                    (p.parent_id IS NULL AND m.parent_id IS NOT NULL) OR
                    (p.parent_id IS NOT NULL AND m.parent_id IS NULL) OR p.parent_id<>m.parent_id)
                THROW 51007,'Stage deletion row ownership changed',1;
            IF EXISTS (SELECT 1 FROM dbo.positions p WITH (HOLDLOCK)
                    JOIN @members m ON p.parent_id=m.id
                    WHERE NOT EXISTS(SELECT 1 FROM @members own WHERE own.id=p.id)) OR
               EXISTS (SELECT 1 FROM dbo.positions p WITH (HOLDLOCK)
                    JOIN @members m ON p.stage_src=m.id) OR
               EXISTS (SELECT 1 FROM dbo.act_lines a WITH (HOLDLOCK)
                    JOIN @members m ON m.id=a.position_id) OR
               EXISTS (SELECT 1 FROM dbo.procurement p WITH (HOLDLOCK)
                    JOIN @members m ON m.id=p.position_id) OR
               EXISTS (SELECT 1 FROM dbo.movements p WITH (HOLDLOCK)
                    JOIN @members m ON m.id=p.position_id) OR
               EXISTS (SELECT 1 FROM dbo.shipment_lines p WITH (HOLDLOCK)
                    JOIN @members m ON m.id=p.position_id)
                THROW 51007,'Stage deletion has dependent data',1;
            IF EXISTS (SELECT 1 FROM sys.foreign_keys
                    WHERE referenced_object_id=OBJECT_ID(N'dbo.positions')
                      AND delete_referential_action<>0)
                THROW 51007,'Unexpected stage foreign-key cascade',1;
            -- No auxiliary row is approved for deletion. Do not execute a
            -- cascade DELETE even if it would currently match zero rows.
            DELETE p FROM dbo.positions p JOIN @members m ON m.id=p.id
                WHERE m.parent_id IS NOT NULL AND p.parent_id=m.parent_id
                  AND p.system_id=m.system_id AND p.stage_src=m.stage_src AND p.out_of_kp=0;
            IF @@ROWCOUNT<>@children THROW 51007,'Stage component membership changed',1;
            DELETE p FROM dbo.positions p JOIN @members m ON m.id=p.id
                WHERE m.parent_id IS NULL AND p.parent_id IS NULL
                  AND p.system_id=m.system_id AND p.stage_src=m.stage_src AND p.out_of_kp=0;
            IF @@ROWCOUNT<>(@expected-@children) THROW 51007,'Stage root membership changed',1;
            SELECT CAST(1 AS int) AS gmc_stage_proof;
            """, conn, tx);
        if (!BindScopedAllocationRemoval(cmd, edits)) return;
        using var reader = cmd.ExecuteReader();
        if (!ReadScopedAllocationProof(reader))
            throw new SqlWriteDependencyException("Не подтверждён состав удалённых строк этапов.");
    }

    // One typed XML parameter instead of thousands of SQL parameters. The
    // input graph is already read under the caller's exact allocation scope.
    internal static bool BindScopedAllocationRemoval(SqlCommand cmd,
        IReadOnlyList<SqlStageAllocationCommand.Edit> edits)
    {
        var ids = new HashSet<long>();
        var payload = new XElement("rows");
        var children = 0;
        foreach (var edit in edits)
        {
            if (!SqlStageAllocationCommand.Removes(edit.Input))
                throw new SqlWriteDependencyException("Требуется точное удаление распределения этапа.");
            var rows = edit.Current.Destination(edit.Input.StageId);
            if (rows.Count == 0) continue;
            var root = rows[0];
            if (edit.Current.Source.Count == 0 || root.SourceId != edit.Input.SourceId ||
                edit.Input.SourceId != edit.Current.Id || root.SystemId <= 0 ||
                edit.Current.Source[0].SystemId <= 0)
                throw new SqlWriteDependencyException("Некорректная принадлежность удаляемой позиции.");
            var sourceSystem = edit.Current.Source[0].SystemId;
            foreach (var row in rows)
            {
                if (row.Id <= 0 || row.SystemId != root.SystemId || row.SourceSystem != sourceSystem ||
                    row.SourceId is not long source ||
                    source <= 0 || edit.Input.StageId <= 0 ||
                    (row.Id == root.Id ? row.ParentId is not null : row.ParentId != root.Id) ||
                    ids.Count >= SqlWriteBinaryCodec.MaxItems || !ids.Add(row.Id))
                    throw new SqlWriteDependencyException("Некорректный состав удаления этапов.");
                if (row.ParentId is not null) children++;
                payload.Add(new XElement("r", new XAttribute("id", row.Id),
                    new XAttribute("system", row.SystemId), new XAttribute("parent", row.ParentId ?? 0),
                    new XAttribute("source", source), new XAttribute("stage", edit.Input.StageId),
                    new XAttribute("sourceSystem", sourceSystem)));
            }
        }
        if (ids.Count == 0) return false;
        cmd.Parameters.Add("@allocationRows", SqlDbType.Xml).Value = payload.ToString(SaveOptions.DisableFormatting);
        cmd.Parameters.Add("@expected", SqlDbType.Int).Value = ids.Count;
        cmd.Parameters.Add("@children", SqlDbType.Int).Value = children;
        return true;
    }

    // Read after all DML, audit and derived refresh, not OUTPUT/row counts.
    // A row that lost its stage_src must not masquerade as a deletion.
    internal static void VerifyScopedRemovedAllocationRows(SqlConnection conn, SqlTransaction tx,
        IReadOnlyCollection<long> ids, CancellationToken token = default)
    {
        if (ids.Count == 0) return;
        if (ids.Count > SqlWriteBinaryCodec.MaxItems || ids.Any(id => id <= 0) ||
            ids.Distinct().Count() != ids.Count)
            throw new SqlWriteDependencyException("Некорректные ID удаляемого распределения.");
        var hint = tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH (HOLDLOCK)";
        using var cmd = new SqlCommand($"""
            SET NOCOUNT ON;
            DECLARE @ids TABLE(id bigint PRIMARY KEY);
            INSERT @ids SELECT n.value('(@id)[1]','bigint') FROM @deletedRows.nodes('/rows/r') AS x(n);
            IF (SELECT COUNT(*) FROM @ids)<>@expected
                THROW 51007,'Unexpected stage deletion readback membership',1;
            SELECT CASE WHEN
                EXISTS(SELECT 1 FROM dbo.positions p{hint} JOIN @ids d ON d.id=p.id) OR
                EXISTS(SELECT 1 FROM dbo.positions p{hint} JOIN @ids d ON d.id=p.parent_id) OR
                EXISTS(SELECT 1 FROM dbo.positions p{hint} JOIN @ids d ON d.id=p.stage_src) OR
                EXISTS(SELECT 1 FROM dbo.act_lines p{hint} JOIN @ids d ON d.id=p.position_id) OR
                EXISTS(SELECT 1 FROM dbo.procurement p{hint} JOIN @ids d ON d.id=p.position_id) OR
                EXISTS(SELECT 1 FROM dbo.movements p{hint} JOIN @ids d ON d.id=p.position_id) OR
                EXISTS(SELECT 1 FROM dbo.shipment_lines p{hint} JOIN @ids d ON d.id=p.position_id)
                THEN 0 ELSE 1 END AS gmc_stage_proof;
            """, conn, tx);
        cmd.Parameters.Add("@deletedRows", SqlDbType.Xml).Value =
            new XElement("rows", ids.Select(id => new XElement("r", new XAttribute("id", id))))
                .ToString(SaveOptions.DisableFormatting);
        cmd.Parameters.Add("@expected", SqlDbType.Int).Value = ids.Count;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var confirmed = ReadScopedAllocationProof(reader);
        token.ThrowIfCancellationRequested();
        if (!confirmed)
            throw new SqlWriteDependencyException("Удалённые строки этапа или связанные записи ещё существуют.");
    }
}
