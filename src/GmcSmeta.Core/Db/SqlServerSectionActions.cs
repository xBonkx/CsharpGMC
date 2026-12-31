using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// SQL Server-only operations on entire sections and position groups. No SQLite fallback.
/// The lock order is always revision -> contract -> sections -> positions.
/// </summary>
public static partial class SqlServerDatabase
{
    private static List<SectionEntry> LoadContractSections(SqlConnection connection, SqlTransaction transaction, long contractId,
        bool native = false)
    {
        var result = new List<SectionEntry>();
        using var cmd = new SqlCommand(
            "SELECT id,parent_id,[order],name" + (native ? ",smr_amount,heading,source_num,stage_sys_src" : "") +
            " FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) " +
            "WHERE contract_id=@contract ORDER BY [order],id", connection, transaction);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        using var r = cmd.ExecuteReader();
        while (r.Read())
            result.Add(native ? ReadNativeSectionEntry(r) : new SectionEntry(SqlInteger.ReadInt64(r, 0),
                r.IsDBNull(1) ? null : SqlInteger.ReadInt64(r, 1),
                SqlInteger.ReadInt32(r, 2), r.GetString(3)));
        if (native && r.NextResult()) throw new InvalidDataException("Unexpected section tree result.");
        return result;
    }

    private static List<SectionEntry> FlattenSectionGroups(IReadOnlyList<SectionEntry> entries)
    {
        var roots = entries.Where(s => s.ParentId is null).OrderBy(s => s.Order).ThenBy(s => s.Id).ToList();
        var children = entries.Where(s => s.ParentId is not null)
            .GroupBy(s => s.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.Order).ThenBy(s => s.Id).ToList());
        var result = new List<SectionEntry>(entries.Count);
        foreach (var root in roots)
        {
            result.Add(root);
            if (children.TryGetValue(root.Id, out var subs)) result.AddRange(subs);
        }
        if (result.Count != entries.Count)
            throw new InvalidOperationException("Некорректные связи подразделов; операция отменена.");
        return result;
    }

    private static void RenumberContractSections(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<SectionEntry> sections) =>
        WriteContractSectionOrder(conn, tx, contractId, sections.Select(section => section.Id).ToArray());

    internal static void WriteContractSectionOrder(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<long> sectionIds, IReadOnlyList<SectionEntry>? restoredOrder=null)
    {
        using (var create = new SqlCommand("CREATE TABLE #new_section_order (id BIGINT PRIMARY KEY, ord INT NOT NULL)", conn, tx))
            create.ExecuteNonQuery();
        for (var offset = 0; offset < sectionIds.Count; offset += 250)
        {
            var chunk = sectionIds.Skip(offset).Take(250).ToList();
            using var insert = new SqlCommand { Connection = conn, Transaction = tx };
            var values = new List<string>();
            for (var i = 0; i < chunk.Count; i++)
            {
                var key = i.ToString(CultureInfo.InvariantCulture);
                values.Add($"(@id{key},@ord{key})");
                insert.Parameters.Add($"@id{key}", SqlDbType.BigInt).Value = chunk[i];
                insert.Parameters.Add($"@ord{key}", SqlDbType.Int).Value = restoredOrder?[offset+i].Order ?? offset + i;
            }
            insert.CommandText = "INSERT INTO #new_section_order(id,ord) VALUES " + string.Join(",", values);
            insert.ExecuteNonQuery();
        }
        using var update = new SqlCommand(
            "UPDATE sy SET [order]=s.ord FROM dbo.systems sy " +
            "JOIN #new_section_order s ON s.id=sy.id WHERE sy.contract_id=@contract", conn, tx);
        update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        if (SqlDmlCount.Execute(update) != sectionIds.Count)
            throw new DBConcurrencyException("Порядок разделов изменился во время сохранения.");
    }

    private static void CreateIdTable(SqlConnection conn, SqlTransaction tx, string name, IEnumerable<long> sourceIds)
    {
        // name comes exclusively from hard-coded call sites; never from user data.
        using (var create = new SqlCommand($"CREATE TABLE {name}(id BIGINT NOT NULL PRIMARY KEY)", conn, tx))
            create.ExecuteNonQuery();
        var ids = sourceIds.Distinct().Order().ToList();
        for (var offset = 0; offset < ids.Count; offset += 250)
        {
            var chunk = ids.Skip(offset).Take(250).ToList();
            using var insert = new SqlCommand { Connection = conn, Transaction = tx };
            var placeholders = new List<string>();
            for (var i = 0; i < chunk.Count; i++)
            {
                placeholders.Add($"(@p{i})");
                insert.Parameters.Add($"@p{i}", SqlDbType.BigInt).Value = chunk[i];
            }
            insert.CommandText = $"INSERT INTO {name}(id) VALUES " + string.Join(",", placeholders);
            insert.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Delete a subsection, or a root together with its direct subsections and every position.
    /// Reject even unsigned KS-2 references and all committed/fixed stock issues.
    /// </summary>
    public static SaveResult DeleteSection(string connectionString, long contractId, long sectionId,
        string expectedRevision, CellWriteBaseline? documentBaseline = null)
    {
        if (contractId is <= 0 or > int.MaxValue || sectionId <= 0)
            return SaveResult.Fail("Не выбран раздел.", expectedRevision);
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = LockRevision(conn, tx);
        if (rev is null) return SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        CellWriteBaseline? before;
        try { before = RequireDocumentBaseline(conn, tx, (int)contractId, expectedRevision, rev, documentBaseline); }
        catch (DBConcurrencyException ex) { return SaveResult.Fail(ex.Message, rev); }
        if (SqlServerWorkspace.IsKpArchived(conn, tx, contractId))
            return SaveResult.Fail("КП в архиве. Сначала верните его в работу.", rev);
        var contract = LoadPositionContract(conn, tx, contractId);
        if (contract is null) return SaveResult.Fail("Документ не найден.", rev);
        if (contract.Value.Locked) return SaveResult.Fail("Подписанный документ изменять нельзя.", rev);
        var sections = LoadContractSections(conn, tx, contractId, native: true);
        var chosen = sections.FirstOrDefault(s => s.Id == sectionId);
        if (chosen is null) return SaveResult.Fail("Раздел не принадлежит этому документу.", rev);
        FlattenSectionGroups(sections); // prevent deleting an inconsistent tree
        var removed = sections.Where(s => s.Id == sectionId || s.ParentId == sectionId).ToList();
        try { DeleteSectionClosure(conn,tx,contractId,chosen,removed); }
        catch(SqlWriteDependencyException e) { return SaveResult.Fail(e.Message,rev); }
        var remaining = PlanSectionDeletion(sections,sectionId);
        RenumberContractSections(conn, tx, contractId, remaining);
        var details = $"{contract.Value.DocumentName}: {chosen.Name} (включая подразделы: {removed.Count - 1})";
        var audit = InsertSectionLifecycleAudit(conn, tx, contractId, contract.Value.ObjectId, sectionId, details, deleting: true);
        var newRev = BumpPositionRevision(conn, tx);
        VerifySectionDeletion(conn, tx, contractId, contract.Value.ObjectId, remaining, sectionId, audit, details);
        var receipt = DocumentWriteReceipt(conn, tx, (int)contractId, expectedRevision, rev, newRev, before);
        tx.Commit();
        return receipt;
    }


    // The old revision writer and S-01 use the same physical closure and FK-safe deletion.
    private static void DeleteSectionClosure(SqlConnection conn,SqlTransaction tx,long contractId,
        SectionEntry chosen,IReadOnlyList<SectionEntry> removed,IReadOnlyCollection<long>? exactRows=null)
    {
        var sectionId=chosen.Id;
        CreateIdTable(conn, tx, "#doomed_sections", removed.Select(s => s.Id));
        // No parameters: these connection-local tables must outlive the SQL batch.
        // Capture physical auxiliary IDs before any DELETE trigger can move them.
        using (var create = new SqlCommand("""
            SELECT p.id,p.system_id,p.parent_id INTO #doomed_rows
            FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK)
            JOIN #doomed_sections s ON s.id=p.system_id;
            CREATE UNIQUE CLUSTERED INDEX IX_doomed_rows ON #doomed_rows(id);
            SELECT CAST(1 AS tinyint) AS kind,t.id,t.position_id INTO #doomed_aux
            FROM dbo.procurement t WITH (UPDLOCK,HOLDLOCK) JOIN #doomed_rows r ON r.id=t.position_id
            UNION ALL
            SELECT 2,t.id,t.position_id
            FROM dbo.movements t WITH (UPDLOCK,HOLDLOCK) JOIN #doomed_rows r ON r.id=t.position_id
            UNION ALL
            SELECT 3,t.id,t.position_id
            FROM dbo.shipment_lines t WITH (UPDLOCK,HOLDLOCK) JOIN #doomed_rows r ON r.id=t.position_id;
            CREATE UNIQUE CLUSTERED INDEX IX_doomed_aux ON #doomed_aux(kind,id);
            """, conn, tx))
            create.ExecuteNonQuery();

        if (exactRows is not null)
        {
            using var cmd = new SqlCommand("SELECT id FROM #doomed_rows ORDER BY id",conn,tx);
            using var reader = cmd.ExecuteReader();
            foreach(var id in exactRows.Order())
                if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=id)
                    throw new SqlWriteDependencyException("Состав удаляемых позиций изменился.");
            if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Состав удаляемых позиций изменился.");
        }

        // Never detach references outside the deletion closure, including a linked stage.
        using (var links = new SqlCommand("""
            SELECT TOP(1) 1 FROM dbo.systems sy
            WHERE (EXISTS (SELECT 1 FROM #doomed_sections d WHERE d.id=sy.parent_id)
                   AND NOT EXISTS (SELECT 1 FROM #doomed_sections d WHERE d.id=sy.id))
               OR EXISTS (SELECT 1 FROM #doomed_sections d WHERE d.id=sy.stage_sys_src)
            UNION ALL
            SELECT TOP(1) 1 FROM dbo.positions p
            WHERE (EXISTS (SELECT 1 FROM #doomed_rows d WHERE d.id=p.parent_id)
                   AND NOT EXISTS (SELECT 1 FROM #doomed_rows d WHERE d.id=p.id))
               OR EXISTS (SELECT 1 FROM #doomed_rows d WHERE d.id=p.stage_src)
               OR (EXISTS (SELECT 1 FROM #doomed_rows d WHERE d.id=p.id)
                   AND p.parent_id IS NOT NULL AND NOT EXISTS
                       (SELECT 1 FROM dbo.positions parent
                        WHERE parent.id=p.parent_id AND parent.system_id=p.system_id AND parent.parent_id IS NULL))
            """, conn, tx))
            if (links.ExecuteScalar() is not null)
                throw new SqlWriteDependencyException("Нельзя удалить раздел: есть связанные этапы или некорректная вложенность.");

        using (var check = new SqlCommand(
            "SELECT TOP(1) p.name FROM dbo.act_lines al WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN #doomed_rows r ON r.id=al.position_id JOIN dbo.positions p ON p.id=r.id", conn, tx))
        {
            var rowName = check.ExecuteScalar();
            if (rowName is not null)
                throw new SqlWriteDependencyException($"Нельзя удалить раздел: позиция «{rowName}» присутствует в КС-2.");
        }
        using (var check = new SqlCommand(
            "SELECT TOP(1) m.id FROM dbo.movements m WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN #doomed_rows r ON r.id=m.position_id WHERE m.shipment_id IS NOT NULL", conn, tx))
            if (check.ExecuteScalar() is not null)
                throw new SqlWriteDependencyException("Нельзя удалить раздел с проведённой выдачей.");
        using (var check = new SqlCommand(
            "SELECT TOP(1) sl.id FROM dbo.shipment_lines sl WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN #doomed_rows r ON r.id=sl.position_id " +
            "JOIN dbo.shipments sh ON sh.id=sl.shipment_id WHERE sh.fixed=1", conn, tx))
            if (check.ExecuteScalar() is not null)
                throw new SqlWriteDependencyException("Нельзя удалить раздел с закреплённой ведомостью выдачи.");

        // Same FK-safe deletion order, now with exact closure cardinality
        // and one provider command. A mismatch rolls back the outer transaction.
        using (var delete = new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @expected_rows bigint=(SELECT COUNT_BIG(*) FROM #doomed_rows);
            DECLARE @expected_sections bigint=(SELECT COUNT_BIG(*) FROM #doomed_sections);
            DELETE t FROM dbo.procurement t JOIN #doomed_aux a
                ON a.kind=1 AND a.id=t.id AND a.position_id=t.position_id;
            IF ROWCOUNT_BIG()<>(SELECT COUNT_BIG(*) FROM #doomed_aux WHERE kind=1)
                THROW 51007,'Section procurement closure changed',1;
            DELETE t FROM dbo.movements t JOIN #doomed_aux a
                ON a.kind=2 AND a.id=t.id AND a.position_id=t.position_id
                WHERE t.shipment_id IS NULL;
            IF ROWCOUNT_BIG()<>(SELECT COUNT_BIG(*) FROM #doomed_aux WHERE kind=2)
                THROW 51007,'Section movement closure changed',1;
            DELETE t FROM dbo.shipment_lines t JOIN #doomed_aux a
                ON a.kind=3 AND a.id=t.id AND a.position_id=t.position_id
                WHERE NOT EXISTS (SELECT 1 FROM dbo.shipments sh WHERE sh.id=t.shipment_id AND sh.fixed=1);
            IF ROWCOUNT_BIG()<>(SELECT COUNT_BIG(*) FROM #doomed_aux WHERE kind=3)
                THROW 51007,'Section shipment closure changed',1;
            -- Do not let a trigger-created dependent row disappear via FK cascade.
            IF EXISTS (SELECT 1 FROM dbo.act_lines t JOIN #doomed_rows r ON r.id=t.position_id)
                OR EXISTS (SELECT 1 FROM dbo.procurement t JOIN #doomed_rows r ON r.id=t.position_id)
                OR EXISTS (SELECT 1 FROM dbo.movements t JOIN #doomed_rows r ON r.id=t.position_id)
                OR EXISTS (SELECT 1 FROM dbo.shipment_lines t JOIN #doomed_rows r ON r.id=t.position_id)
                OR EXISTS (SELECT 1 FROM dbo.positions p JOIN #doomed_rows r ON r.id=p.stage_src)
                OR EXISTS (SELECT 1 FROM dbo.positions p JOIN #doomed_rows r ON r.id=p.parent_id
                    WHERE NOT EXISTS (SELECT 1 FROM #doomed_rows d WHERE d.id=p.id))
                OR EXISTS (SELECT 1 FROM dbo.systems sy JOIN #doomed_sections d ON d.id=sy.stage_sys_src)
                OR EXISTS (SELECT 1 FROM dbo.systems sy JOIN #doomed_sections d ON d.id=sy.parent_id
                    WHERE NOT EXISTS (SELECT 1 FROM #doomed_sections s WHERE s.id=sy.id))
                THROW 51007,'Section deletion dependencies changed',1;
            DELETE p FROM dbo.positions p JOIN #doomed_rows r ON r.id=p.id
                AND r.system_id=p.system_id AND r.parent_id=p.parent_id WHERE p.parent_id IS NOT NULL;
            DECLARE @deleted_rows bigint=ROWCOUNT_BIG();
            DELETE p FROM dbo.positions p JOIN #doomed_rows r ON r.id=p.id
                AND r.system_id=p.system_id WHERE p.parent_id IS NULL AND r.parent_id IS NULL;
            SET @deleted_rows=@deleted_rows+ROWCOUNT_BIG();
            IF @deleted_rows<>@expected_rows THROW 51007,'Section position closure changed',1;
            IF EXISTS (SELECT 1 FROM dbo.positions p JOIN #doomed_sections s ON s.id=p.system_id)
                OR EXISTS (SELECT 1 FROM dbo.systems sy JOIN #doomed_sections s ON s.id=sy.stage_sys_src)
                OR EXISTS (SELECT 1 FROM dbo.systems sy JOIN #doomed_sections s ON s.id=sy.parent_id
                    WHERE NOT EXISTS (SELECT 1 FROM #doomed_sections d WHERE d.id=sy.id))
                THROW 51007,'Section deletion dependencies changed after positions',1;
            DELETE sy FROM dbo.systems sy JOIN #doomed_sections s ON s.id=sy.id
                WHERE sy.parent_id IS NOT NULL AND sy.contract_id=@contract
                  AND ((sy.id=@section AND sy.parent_id=@parent) OR (sy.id<>@section AND sy.parent_id=@section));
            DECLARE @deleted_sections bigint=ROWCOUNT_BIG();
            DELETE sy FROM dbo.systems sy JOIN #doomed_sections s ON s.id=sy.id
                WHERE sy.parent_id IS NULL AND sy.contract_id=@contract AND sy.id=@section AND @parent IS NULL;
            SET @deleted_sections=@deleted_sections+ROWCOUNT_BIG();
            IF @deleted_sections<>@expected_sections THROW 51007,'Section closure changed',1;
            """, conn, tx))
        {
            delete.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            delete.Parameters.Add("@section", SqlDbType.BigInt).Value = sectionId;
            delete.Parameters.Add("@parent", SqlDbType.BigInt).Value = (object?)chosen.ParentId ?? DBNull.Value;
            delete.ExecuteNonQuery();
        }
    }

    internal static IReadOnlyList<SectionEntry> PlanSectionDeletion(IReadOnlyList<SectionEntry> sections,long sectionId) =>
        FlattenSectionGroups(sections.Where(s=>s.Id!=sectionId && s.ParentId!=sectionId).ToArray())
            .Select((s,order)=>s with {Order=order}).ToArray();

    // Return the native terminal verifier so the scoped caller can run the
    // same audit/physical absence checks AFTER its own durable journal write.
    internal static Action DeleteScopedSection(SqlConnection conn,SqlTransaction tx,
        SqlSectionCreateCommand.Original basis,long sectionId,IReadOnlyCollection<long> exactRows,Guid operation,
        IReadOnlyList<SectionEntry>? creationBaseline=null)
    {
        var owner=basis.Identity;
        var chosen=basis.Sections.Single(s=>s.Id==sectionId);
        FlattenSectionGroups(basis.Sections);
        var removed=basis.Sections.Where(s=>s.Id==sectionId || s.ParentId==sectionId).ToArray();
        DeleteSectionClosure(conn,tx,owner.ContractId,chosen,removed,exactRows);
        var remaining=creationBaseline??PlanSectionDeletion(basis.Sections,sectionId);
        WriteContractSectionOrder(conn,tx,owner.ContractId,remaining.Select(r=>r.Id).ToArray(),creationBaseline);
        var details=$"{basis.Title.Display}: {chosen.Name} (включая подразделы: {removed.Length-1})"+
            SqlActLifecycleCommand.CreationMarker(operation);
        var audit=InsertSectionLifecycleAudit(conn,tx,owner.ContractId,owner.ObjectId,sectionId,details,deleting:true);
        return ()=>VerifySectionDeletion(conn,tx,owner.ContractId,owner.ObjectId,remaining,sectionId,audit,details);
    }

    // Final proof after renumber, audit and revision triggers, including the
    // valid empty-document case. The global physical IDs must be absent,
    // not merely absent from their former parent/contract.
    private static void VerifySectionDeletion(SqlConnection conn, SqlTransaction tx,
        long contractId, long objectId, IReadOnlyList<SectionEntry> remaining,
        long sectionId, SectionLifecycleAudit audit, string details)
    {
        using var cmd = new SqlCommand("""
            IF NOT EXISTS (
                SELECT 1 FROM dbo.contracts c WITH (HOLDLOCK)
                JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id
                WHERE c.id=@contract AND c.object_id=@object AND c.locked=0
                  AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0 AND NOT
            """ + " " + SqlServerWorkspace.KpArchiveExistsForContractSql + " " + """
            )
                THROW 51007,'Section deletion owner changed',1;
            IF EXISTS (SELECT 1 FROM dbo.systems sy JOIN #doomed_sections s ON s.id=sy.id)
                OR EXISTS (SELECT 1 FROM dbo.systems sy JOIN #doomed_sections s ON s.id=sy.parent_id)
                OR EXISTS (SELECT 1 FROM dbo.systems sy JOIN #doomed_sections s ON s.id=sy.stage_sys_src)
                OR EXISTS (SELECT 1 FROM dbo.positions p JOIN #doomed_rows r ON r.id=p.id)
                OR EXISTS (SELECT 1 FROM dbo.positions p JOIN #doomed_rows r ON r.id=p.parent_id)
                OR EXISTS (SELECT 1 FROM dbo.positions p JOIN #doomed_rows r ON r.id=p.stage_src)
                OR EXISTS (SELECT 1 FROM dbo.positions p JOIN #doomed_sections s ON s.id=p.system_id)
                OR EXISTS (SELECT 1 FROM dbo.act_lines t JOIN #doomed_rows r ON r.id=t.position_id)
                OR EXISTS (SELECT 1 FROM dbo.procurement t JOIN #doomed_rows r ON r.id=t.position_id)
                OR EXISTS (SELECT 1 FROM dbo.movements t JOIN #doomed_rows r ON r.id=t.position_id)
                OR EXISTS (SELECT 1 FROM dbo.shipment_lines t JOIN #doomed_rows r ON r.id=t.position_id)
                OR EXISTS (SELECT 1 FROM dbo.procurement t JOIN #doomed_aux a ON a.kind=1 AND a.id=t.id)
                OR EXISTS (SELECT 1 FROM dbo.movements t JOIN #doomed_aux a ON a.kind=2 AND a.id=t.id)
                OR EXISTS (SELECT 1 FROM dbo.shipment_lines t JOIN #doomed_aux a ON a.kind=3 AND a.id=t.id)
                THROW 51007,'Section deletion closure survived',1;
            SELECT sy.id,sy.parent_id,sy.[order],sy.name,sy.smr_amount,sy.heading,sy.source_num,sy.stage_sys_src
            FROM dbo.systems sy WITH (HOLDLOCK)
            WHERE sy.contract_id=@contract ORDER BY sy.[order],sy.id;
            """ + "\n" + SectionLifecycleAuditReadSql(deleting: true, lockRows: true), conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = sectionId;
        cmd.Parameters.Add("@audit", SqlDbType.BigInt).Value = audit.Id;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        cmd.Parameters.Add("@audit_user", SqlDbType.NVarChar, 64).Value = audit.User;
        var timestamp = cmd.Parameters.Add("@audit_ts", SqlDbType.DateTime2);
        timestamp.Scale = 7;
        timestamp.Value = audit.Timestamp ?? throw new InvalidDataException("Missing section deletion audit timestamp.");
        using var reader = cmd.ExecuteReader();
        foreach (var expected in remaining)
        {
            if (!reader.Read())
                throw new DBConcurrencyException("SQL не подтвердил оставшийся состав разделов.");
            // Undo must also restore gaps in the original SQL order.
            var order = expected.Order;
            var actual = ReadNativeSectionEntry(reader);
            if (expected.Native is null || actual.Id != expected.Id || actual.ParentId != expected.ParentId ||
                actual.Order != order || actual.Native != expected.Native)
                throw new DBConcurrencyException("SQL не подтвердил точный результат удаления раздела.");
        }
        if (reader.Read())
            throw new DBConcurrencyException("SQL вернул лишние разделы при подтверждении удаления.");
        RequireSectionAuditId(reader, audit.Id, "SQL не подтвердил точный аудит удаления раздела.");
        if (reader.NextResult())
            throw new DBConcurrencyException("SQL вернул лишние результаты при подтверждении удаления.");
    }

    private static void LogSectionChange(SqlConnection conn, SqlTransaction tx, long sectionId,
        long contractId, long objectId, string action, string details)
    {
        using var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'system',@id,@action,@details,@contract,@object)", conn, tx);
        log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        log.Parameters.Add("@id", SqlDbType.BigInt).Value = sectionId;
        log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        log.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = action;
        log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        log.ExecuteNonQuery();
    }

    /// <summary>
    /// Move a root position and its components to the end of another section of the SAME contract.
    /// IDs are preserved so procurement/history/acts stay bound to the existing positions.
    /// A standalone component must never be moved to another section.
    /// </summary>
    public static SaveResult MovePositionToSection(string connectionString, long contractId,
        long sourceSectionId, long targetSectionId, long rootPositionId, string expectedRevision)
    {
        if (contractId <= 0 || sourceSectionId <= 0 || targetSectionId <= 0 || rootPositionId <= 0)
            return SaveResult.Fail("Не выбран раздел или позиция.", expectedRevision);
        if (sourceSectionId == targetSectionId)
            return SaveResult.Fail("Выбери другой раздел.", expectedRevision);
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = LockRevision(conn, tx);
        if (rev is null) return SaveResult.Fail("Нет meta.rev.", expectedRevision);
        if (!string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return SaveResult.Fail("Данные изменились на сервере. Обнови смету.", rev);
        var contract = LoadPositionContract(conn, tx, contractId);
        if (contract is null) return SaveResult.Fail("Документ не найден.", rev);
        if (contract.Value.Locked) return SaveResult.Fail("Подписанную смету нельзя редактировать.", rev);
        var sections = LoadContractSections(conn, tx, contractId);
        var from = sections.FirstOrDefault(s => s.Id == sourceSectionId);
        var to = sections.FirstOrDefault(s => s.Id == targetSectionId);
        if (from is null || to is null) return SaveResult.Fail("Раздел не принадлежит документу.", rev);
        var original = TreeOrder(LoadOrderedPositions(conn, tx, contractId, sourceSectionId));
        var moving = original.FirstOrDefault(p => p.Id == rootPositionId);
        if (moving is null || moving.ParentId is not null)
            return SaveResult.Fail("Переносить можно только обычную позицию с комплектующими.", rev);
        var group = original.Where(p => p.Id == rootPositionId || p.ParentId == rootPositionId).ToList();
        var destination = TreeOrder(LoadOrderedPositions(conn, tx, contractId, targetSectionId));
        var sourceRemaining = original.Where(p => p.Id != rootPositionId && p.ParentId != rootPositionId).ToList();
        var destinationNew = destination.Concat(group).ToList();

        // Update all members together. Invariant: parent and children always end in the same section.
        CreateIdTable(conn, tx, "#transfer_positions", group.Select(p => p.Id));
        using (var update = new SqlCommand(
            "UPDATE p SET system_id=@to FROM dbo.positions p " +
            "JOIN #transfer_positions r ON r.id=p.id WHERE p.system_id=@from", conn, tx))
        {
            update.Parameters.Add("@to", SqlDbType.BigInt).Value = targetSectionId;
            update.Parameters.Add("@from", SqlDbType.BigInt).Value = sourceSectionId;
            if (SqlDmlCount.Execute(update) != group.Count)
                throw new DBConcurrencyException("Состав комплектующих изменился во время переноса.");
        }
        WritePositionOrder(conn, tx, sourceSectionId, sourceRemaining);
        WritePositionOrder(conn, tx, targetSectionId, destinationNew);
        LogPositionChange(conn, tx, rootPositionId, contractId, contract.Value.ObjectId,
            "move", $"{moving.Name[..Math.Min(60, moving.Name.Length)]}: {from.Name} → {to.Name}");
        var updated = BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SaveResult(true, null, updated);
    }
}
