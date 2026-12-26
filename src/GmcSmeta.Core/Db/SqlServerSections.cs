using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Server-side equivalent of builder.add_system / add_subsection. The *entire* change
/// (ordering, history, revision) is atomic; a supplied baseline fences the original document.
/// </summary>
public static partial class SqlServerDatabase
{
    public sealed record InsertSectionResult(bool Saved, long? SystemId, string? Error, string Revision)
    {
        public SaveResult? WriteReceipt { get; init; }
        public static InsertSectionResult Fail(string error, string revision) =>
            new(false, null, error, revision);
    }

    internal sealed record SectionEntry(long Id, long? ParentId, int Order, string Name)
    {
        internal SectionNativeFields? Native { get; init; }
    }

    // Display/planning normalizes the name; transaction evidence must not.
    internal sealed record SectionNativeFields(string? Name, long? SmrBits,
        string? Heading, string? SourceNumber, long? StageSource);

    internal readonly record struct SectionOrderRow(long Id, long? ParentId);

    internal sealed record SectionInsertionPlan(
        long? ParentId, string ParentName, IReadOnlyList<SectionOrderRow> ExistingRows, int InsertionIndex);

    // Input is the document's [order],id sequence. Bucket children without
    // changing root/sibling order; never use hash enumeration as display order.
    internal static bool TryPlanSectionInsertion(IReadOnlyList<SectionEntry> original,
        bool subsection, long? anchorId, [NotNullWhen(true)] out SectionInsertionPlan? plan, out string error)
    {
        plan = null;
        error = "Некорректная структура подразделов. Сначала исправь базу.";
        var byId = new Dictionary<long, SectionEntry>(original.Count);
        var childrenByRoot = new Dictionary<long, List<SectionEntry>>();
        SectionEntry? previous = null;
        foreach (var section in original)
        {
            if (section.Id <= 0 ||
                (previous is not null && (previous.Order > section.Order ||
                    (previous.Order == section.Order && previous.Id > section.Id))) ||
                !byId.TryAdd(section.Id, section))
                return false;
            previous = section;
            if (section.ParentId is not long parent) continue;
            if (!childrenByRoot.TryGetValue(parent, out var children))
                childrenByRoot.Add(parent, children = []);
            children.Add(section);
        }
        foreach (var parentId in childrenByRoot.Keys)
            if (!byId.TryGetValue(parentId, out var parent) || parent.ParentId is not null)
                return false;

        SectionEntry? anchor = null;
        if ((anchorId is long id && !byId.TryGetValue(id, out anchor)) ||
            (subsection && anchor is null))
        {
            error = "Выбранный раздел отсутствует в документе.";
            return false;
        }

        var anchorRoot = anchor?.ParentId ?? anchor?.Id;
        var rows = new List<SectionOrderRow>(original.Count);
        var insertionIndex = original.Count;
        var parentName = "";
        foreach (var root in original)
        {
            if (root.ParentId is not null) continue;
            rows.Add(new(root.Id, null));
            var anchorsGroup = root.Id == anchorRoot;
            if (subsection && anchorsGroup)
                parentName = root.Name;
            if (childrenByRoot.TryGetValue(root.Id, out var children))
            {
                foreach (var child in children)
                {
                    rows.Add(new(child.Id, child.ParentId));
                    if (subsection && child.Id == anchorId)
                        insertionIndex = rows.Count;
                }
            }
            if (anchorsGroup && (!subsection || anchor!.ParentId is null))
                insertionIndex = rows.Count;
        }
        plan = new(subsection ? anchorRoot : null, parentName, rows.AsReadOnly(), insertionIndex);
        error = "";
        return true;
    }

    /// <param name="anchorSystemId">For a top-level section, insert after its whole group.
    /// For a subsection, identifies the parent group and, when itself a subsection, the position.</param>
    public static InsertSectionResult AddSection(string connectionString, long contractId,
        string name, bool subsection, long? anchorSystemId, string expectedRevision,
        CellWriteBaseline? documentBaseline = null)
    {
        var cleanName = (name ?? "").Trim();
        if (cleanName.Length == 0) return InsertSectionResult.Fail("Название раздела не может быть пустым.", expectedRevision);
        if (cleanName.Length > 255) return InsertSectionResult.Fail("Название раздела длиннее 255 символов.", expectedRevision);
        if (contractId is <= 0 or > int.MaxValue) return InsertSectionResult.Fail("Не указан документ.", expectedRevision);
        if (subsection && anchorSystemId is null)
            return InsertSectionResult.Fail("Для подраздела выбери существующий раздел.", expectedRevision);

        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);

        // Consistent lock order with SaveCell and AddPosition: meta.rev -> contract -> sections.
        var currentRev = LockRevision(conn, tx);
        if (currentRev is null)
            return InsertSectionResult.Fail("На сервере отсутствует meta.rev.", expectedRevision);
        CellWriteBaseline? before;
        try { before = RequireDocumentBaseline(conn, tx, (int)contractId, expectedRevision, currentRev, documentBaseline); }
        catch (DBConcurrencyException ex) { return InsertSectionResult.Fail(ex.Message, currentRev); }

        long objectId;
        SectionAuditTitleBasis titleBasis;
        using (var doc = new SqlCommand(
            "SELECT c.locked,c.object_id,c.kind,c.number,c.[date],c.name FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE c.id=@contract AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0 AND NOT " +
            SqlServerWorkspace.KpArchiveExistsForContractSql, conn, tx))
        {
            doc.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var r = doc.ExecuteReader();
            if (!r.Read()) return InsertSectionResult.Fail("Документ не найден.", currentRev);
            if (SqlFlag.Read(r, 0))
                return InsertSectionResult.Fail("Подписанную смету менять нельзя.", currentRev);
            objectId = SqlInteger.ReadInt64(r, 1);
            titleBasis = SectionAuditTitleBasis.ReadLegacy(r, start: 2);
        }

        var original = new List<SectionEntry>();
        using (var list = new SqlCommand(
            "SELECT id,parent_id,[order],name,smr_amount,heading,source_num,stage_sys_src " +
            "FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) " +
            "WHERE contract_id=@contract ORDER BY [order],id", conn, tx))
        {
            list.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var r = list.ExecuteReader();
            while (r.Read()) original.Add(ReadNativeSectionEntry(r));
            if (r.NextResult()) throw new InvalidDataException("Unexpected section tree result.");
        }

        if (!TryPlanSectionInsertion(original, subsection, anchorSystemId, out var plan, out var error))
            return InsertSectionResult.Fail(error, currentRev);

        var inserted = InsertSectionInTransaction(conn, tx, contractId, cleanName, plan);
        var id = inserted.Id;

        var title = titleBasis.Display;
        var details = subsection ? $"{title}: {plan.ParentName} › {cleanName}" : $"{title}: {cleanName}";
        var auditId = InsertSectionAudit(conn, tx, contractId, objectId, id, details);

        var identity = $"{Environment.UserName}@{Environment.MachineName}#{Environment.ProcessId}";
        var newRev = $"{identity}|{Guid.NewGuid():N}|{DateTime.Now:HH:mm:ss}";
        using (var update = new SqlCommand(
            "UPDATE dbo.meta SET [value]=@rev WHERE [key]=N'rev'", conn, tx))
        {
            update.Parameters.Add("@rev", SqlDbType.NVarChar, -1).Value = newRev;
            if (SqlDmlCount.Execute(update) != 1)
                throw new DBConcurrencyException("Не удалось обновить meta.rev.");
        }
        // Audit/revision triggers run after the insertion kernel's own checks.
        // Confirm their final effect before making any receipt or COMMIT visible.
        VerifySectionInsertion(conn, tx, contractId, objectId, cleanName, original, inserted, auditId, details,
            titleBasis: titleBasis);
        var receipt = DocumentWriteReceipt(conn, tx, (int)contractId, expectedRevision, currentRev, newRev, before);
        tx.Commit();
        return new InsertSectionResult(true, id, null, newRev) { WriteReceipt = receipt };
    }

    internal sealed record SectionAuditTitleBasis(string? Kind, string? Number, string? Date, string? Name)
    {
        internal string Display => Documents.ContractTitleText(Kind ?? "kp", Number ?? "", Date ?? "", Name ?? "");
        internal SqlWriteValue? LegacyNativeDate { get; init; }

        internal static SectionAuditTitleBasis ReadLegacy(DbDataReader reader, int start = 0)
        {
            string? Text(int i) => reader.IsDBNull(start + i) ? null : reader.GetString(start + i);
            var nativeDate = reader.IsDBNull(start + 2) ? null : reader.GetValue(start + 2);
            // Old audit labels formatted dates for display; their SQL witness must not round them.
            return new(Text(0), Text(1), Convert.ToString(nativeDate, CultureInfo.InvariantCulture), Text(3))
                { LegacyNativeDate = SqlWriteValue.From(nativeDate) };
        }

        internal static SectionAuditTitleBasis Read(SqlDataReader reader)
        {
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            return new(Text(0), Text(1), Text(2), Text(3));
        }
    }

    internal sealed record SectionInsertionEvidence(long Id, IReadOnlyList<SectionOrderRow> OrderedRows);

    internal static long InsertSectionAudit(SqlConnection conn, SqlTransaction tx,
        long contractId, long objectId, long id, string details) =>
        InsertSectionLifecycleAudit(conn, tx, contractId, objectId, id, details, deleting: false).Id;

    private sealed record SectionLifecycleAudit(long Id, DateTime? Timestamp, string User);

    private static SectionLifecycleAudit InsertSectionLifecycleAudit(SqlConnection conn, SqlTransaction tx,
        long contractId, long objectId, long id, string details, bool deleting)
    {
        var user = Environment.UserName;
        var mode = deleting
            ? (Columns: "id bigint NOT NULL,ts datetime2 NOT NULL", Output: "OUTPUT INSERTED.id,INSERTED.ts INTO @audit",
                Action: "N'delete'", Readback: "id,ts", Failure: "удаления")
            : (Columns: "id bigint NOT NULL", Output: "OUTPUT INSERTED.id INTO @audit",
                Action: "N'create'", Readback: "id", Failure: "создания");
        using var log = new SqlCommand($"""
            DECLARE @audit table ({mode.Columns});
            INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id)
            {mode.Output}
            VALUES (@time,@user,N'system',@id,{mode.Action},@details,@contract,@object);
            SELECT {mode.Readback} FROM @audit;
            """, conn, tx);
        log.Parameters.Add("@time", SqlDbType.DateTime2).Value = DateTime.Now;
        log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = user;
        log.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        using var auditReader = log.ExecuteReader();
        if (auditReader.FieldCount != (deleting ? 2 : 1) || auditReader.GetName(0) != "id" ||
            auditReader.GetFieldType(0) != typeof(long) || !auditReader.Read() || auditReader.IsDBNull(0) ||
            (deleting && (auditReader.GetName(1) != "ts" || auditReader.GetFieldType(1) != typeof(DateTime) || auditReader.IsDBNull(1))))
            throw new DBConcurrencyException($"Не подтверждён ID аудита {mode.Failure} раздела.");
        var auditId = SqlInteger.ReadInt64(auditReader, 0);
        // OUTPUT is pre-trigger evidence: terminal SELECT still checks the exact row.
        DateTime? timestamp = deleting ? auditReader.GetDateTime(1) : null;
        if (auditId <= 0 || auditReader.Read() || auditReader.NextResult())
            throw new DBConcurrencyException($"Неоднозначный ID аудита {mode.Failure} раздела.");
        return new(auditId, timestamp, user);
    }

    private static string SectionLifecycleAuditReadSql(bool deleting, bool lockRows)
    {
        var action = deleting ? "N'delete'" : "N'create'";
        var lockHint = lockRows ? "WITH (HOLDLOCK)" : "";
        return $"""
            SELECT log.id FROM dbo.change_log log {lockHint}
            WHERE log.id=@audit AND log.entity_id=@id
              AND log.contract_id=@contract AND log.object_id=@object
              AND DATALENGTH(log.entity)=DATALENGTH(N'system')
              AND CONVERT(varbinary(max),log.entity)=CONVERT(varbinary(max),N'system')
              AND DATALENGTH(log.action)=DATALENGTH({action})
              AND CONVERT(varbinary(max),log.action)=CONVERT(varbinary(max),{action})
              AND DATALENGTH(log.details)=DATALENGTH(@details)
              AND CONVERT(varbinary(max),log.details)=CONVERT(varbinary(max),@details)
            """ + (deleting ? """
              AND log.ts=@audit_ts
              AND DATALENGTH(log.[user])=DATALENGTH(@audit_user)
              AND CONVERT(varbinary(max),log.[user])=CONVERT(varbinary(max),@audit_user)
            """ : "") + ";";
    }

    private static void RequireSectionAuditId(SqlDataReader reader, long auditId, string error)
    {
        if (!reader.NextResult() || reader.FieldCount != 1 || reader.GetName(0) != "id" ||
            !reader.Read() || reader.IsDBNull(0) || SqlInteger.ReadInt64(reader, 0) != auditId ||
            reader.Read())
            throw new DBConcurrencyException(error);
    }

    internal static SectionEntry ReadNativeSectionEntry(SqlDataReader reader)
    {
        string? Text(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        var native = new SectionNativeFields(Text(3),
            reader.IsDBNull(4) ? null : BitConverter.DoubleToInt64Bits(reader.GetDouble(4)),
            Text(5), Text(6), reader.IsDBNull(7) ? null : SqlInteger.ReadInt64(reader, 7));
        return new SectionEntry(SqlInteger.ReadInt64(reader, 0),
            reader.IsDBNull(1) ? null : SqlInteger.ReadInt64(reader, 1),
            SqlInteger.ReadInt32(reader, 2), native.Name ?? "") { Native = native };
    }

    // The creation owns a new empty system and a complete renumber only.
    // Reuse the locked originals and the kernel's exact ordered IDs; stream
    // the final rows instead of retaining a second document snapshot.
    internal static void VerifySectionInsertion(SqlConnection conn, SqlTransaction tx,
        long contractId, long objectId, string cleanName, IReadOnlyList<SectionEntry> original,
        SectionInsertionEvidence inserted, long auditId, string details, CancellationToken token = default,
        SectionAuditTitleBasis? titleBasis = null, bool requireIndependentOwner = false,
        SqlSectionCreateCommand.SnapshotTree? snapshotTree = null)
    {
        if (inserted.OrderedRows.Count != original.Count + 1)
            throw new DBConcurrencyException("Некорректная квитанция создания раздела.");
        var byId = original.ToDictionary(row => row.Id);
        var created = new SectionNativeFields(cleanName, null, "", "", null);
        var lockHint = tx.IsolationLevel == IsolationLevel.Snapshot ? "" : "WITH (HOLDLOCK)";
        var rows = snapshotTree?.RowsIn(conn, tx, contractId, objectId);
        // The entire native tree is already known in this exact read Snapshot.
        // Still check the new row's owner and all incoming references globally,
        // including foreign sections. Writes retain the full terminal SQL read.
        var fields = rows is null ? "sy.id,sy.parent_id,sy.[order],sy.name,sy.smr_amount,sy.heading,sy.source_num,sy.stage_sys_src" : "sy.id";
        using var cmd = new SqlCommand($"""
            SELECT {fields}
            FROM dbo.systems sy {lockHint}
            JOIN dbo.contracts c {lockHint} ON c.id=sy.contract_id
            JOIN dbo.objects o {lockHint} ON o.id=c.object_id
            WHERE sy.contract_id=@contract AND c.object_id=@object AND c.locked=0
              AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0
              AND NOT
            """ + " " + SqlServerWorkspace.KpArchiveExistsForContractSql + " " +
            (requireIndependentOwner ? $" AND NOT EXISTS (SELECT 1 FROM dbo.contracts d {lockHint} WHERE d.stage_of=@contract OR d.base_contract_id=@contract) " : "") + $"""
              AND NOT EXISTS (SELECT 1 FROM dbo.positions p {lockHint} WHERE p.system_id=@id)
              AND NOT EXISTS (SELECT 1 FROM dbo.systems linked {lockHint} WHERE linked.parent_id=@id)
              AND NOT EXISTS (SELECT 1 FROM dbo.systems linked {lockHint} WHERE linked.stage_sys_src=@id)
            """ + (rows is null ? " ORDER BY sy.[order],sy.id;" : " AND sy.id=@id;") +
            "\n" + SectionLifecycleAuditReadSql(deleting: false, lockRows: lockHint.Length != 0) +
            (titleBasis is null ? "" : $"""
            SELECT c.kind,c.number,c.[date],c.name FROM dbo.contracts c {lockHint}
            WHERE c.id=@contract AND c.object_id=@object;
            """), conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = inserted.Id;
        cmd.Parameters.Add("@audit", SqlDbType.BigInt).Value = auditId;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        if (rows is not null && (rows.Count != inserted.OrderedRows.Count ||
            !reader.Read() || SqlInteger.ReadInt64(reader, 0) != inserted.Id))
            throw new DBConcurrencyException("SQL не подтвердил состав разделов или связи нового раздела.");
        for (var order = 0; order < inserted.OrderedRows.Count; order++)
        {
            token.ThrowIfCancellationRequested();
            if (rows is null && !reader.Read())
                throw new DBConcurrencyException("SQL не подтвердил полный состав разделов после создания.");
            var expected = inserted.OrderedRows[order];
            var actual = rows is null ? ReadNativeSectionEntry(reader) : rows[order];
            var expectedNative = expected.Id == inserted.Id ? created :
                byId.GetValueOrDefault(expected.Id)?.Native;
            if (expectedNative is null || actual.Id != expected.Id || actual.ParentId != expected.ParentId ||
                actual.Order != order || actual.Native != expectedNative)
                throw new DBConcurrencyException("SQL не подтвердил точный результат создания раздела.");
        }
        if (reader.Read())
            throw new DBConcurrencyException("SQL вернул лишние разделы при подтверждении создания.");
        RequireSectionAuditId(reader, auditId, "SQL не подтвердил точный аудит создания раздела.");
        if (titleBasis is not null && (!reader.NextResult() || !reader.Read() ||
            (titleBasis.LegacyNativeDate is null ?
                SectionAuditTitleBasis.Read(reader) : SectionAuditTitleBasis.ReadLegacy(reader)) != titleBasis || reader.Read()))
            throw new DBConcurrencyException("SQL не подтвердил нативные реквизиты заголовка создания системы.");
        if (reader.NextResult()) throw new DBConcurrencyException("SQL вернул неоднозначное подтверждение создания раздела.");
    }

    // Caller owns admission, locked originals, audit and the transaction outcome.
    // The returned proof describes only this kernel's final section writes.
    internal static SectionInsertionEvidence InsertSectionInTransaction(SqlConnection conn, SqlTransaction tx,
        long contractId, string cleanName, SectionInsertionPlan plan)
    {
        if (!ReferenceEquals(tx.Connection, conn) || conn.State != ConnectionState.Open)
            throw new InvalidOperationException("Для создания раздела нужна активная транзакция.");
        if (contractId is <= 0 or > int.MaxValue || cleanName.Length is 0 or > 255 ||
            plan.InsertionIndex < 0 || plan.InsertionIndex > plan.ExistingRows.Count)
            throw new ArgumentException("Некорректный план создания раздела.");

        var onlySection = plan.ExistingRows.Count == 0;
        if (onlySection && plan.ParentId is not null)
            throw new ArgumentException("У первого раздела не может быть родителя.", nameof(plan));

        long id;
        using (var insert = new SqlCommand(
            "DECLARE @created table(id bigint NOT NULL); " +
            "INSERT INTO dbo.systems (contract_id,name,[order],parent_id,smr_amount,heading,source_num,stage_sys_src) " +
            "OUTPUT INSERTED.id INTO @created VALUES (@contract,@name,@order,@parent,NULL,N'',N'',NULL); " +
            (onlySection ? VerifyFirstSectionInsertSql : "") +
            "SELECT id FROM @created;", conn, tx))
        {
            insert.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            insert.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = cleanName;
            insert.Parameters.Add("@order", SqlDbType.Int).Value = plan.ExistingRows.Count;
            insert.Parameters.Add("@parent", SqlDbType.BigInt).Value = plan.ParentId is long parentId ? (object)parentId : DBNull.Value;
            // OUTPUT identifies the new row; only the later readback proves what persisted.
            using var reader = insert.ExecuteReader();
            if (reader.FieldCount != 1 || reader.GetName(0) != "id" ||
                reader.GetFieldType(0) != typeof(long) || !reader.Read() || reader.IsDBNull(0))
                throw new DBConcurrencyException("Не подтверждён ID нового раздела.");
            id = SqlInteger.ReadInt64(reader, 0);
            if (id <= 0 || reader.Read() || reader.NextResult() || plan.ExistingRows.Any(row => row.Id == id))
                throw new DBConcurrencyException("Неоднозначный ID нового раздела.");
        }

        // The first row is already rank zero; no temp table or renumber is needed.
        if (onlySection) return new(id, Array.AsReadOnly(new[] { new SectionOrderRow(id, null) }));

        var ordered = new List<SectionOrderRow>(plan.ExistingRows);
        ordered.Insert(plan.InsertionIndex, new(id, plan.ParentId));

        // Renumber as one set-based update: no intermediate ordering visible to other editors.
        // A temporary table avoids the 2100-parameter limit for unusually long estimates.
        using (var temp = new SqlCommand("CREATE TABLE #section_order (id BIGINT PRIMARY KEY, ord INT NOT NULL, parent_id BIGINT NULL)", conn, tx))
            temp.ExecuteNonQuery();
        for (var offset = 0; offset < ordered.Count; offset += 250)
        {
            var count = Math.Min(250, ordered.Count - offset);
            var values = new List<string>(count);
            using var fill = new SqlCommand { Connection = conn, Transaction = tx };
            for (var i = 0; i < count; i++)
            {
                var suffix = i.ToString(CultureInfo.InvariantCulture);
                values.Add($"(@id{suffix},@ord{suffix},@parent{suffix})");
                var row = ordered[offset + i];
                fill.Parameters.Add($"@id{suffix}", SqlDbType.BigInt).Value = row.Id;
                fill.Parameters.Add($"@ord{suffix}", SqlDbType.Int).Value = offset + i;
                fill.Parameters.Add($"@parent{suffix}", SqlDbType.BigInt).Value = row.ParentId is long parent ? (object)parent : DBNull.Value;
            }
            fill.CommandText = "INSERT INTO #section_order (id,ord,parent_id) VALUES " + string.Join(",", values);
            fill.ExecuteNonQuery();
        }
        using (var renumber = new SqlCommand(
            "UPDATE sy SET [order]=o.ord FROM dbo.systems AS sy " +
            "JOIN #section_order AS o ON o.id=sy.id WHERE sy.contract_id=@contract", conn, tx))
        {
            renumber.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            renumber.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            renumber.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = cleanName;
            renumber.Parameters.Add("@parent", SqlDbType.BigInt).Value = plan.ParentId is long parentId ? (object)parentId : DBNull.Value;
            renumber.Parameters.Add("@order", SqlDbType.Int).Value = plan.InsertionIndex;
            if (SqlDmlCount.Execute(renumber, VerifyInsertedSectionSql) != ordered.Count)
                throw new DBConcurrencyException("Порядок разделов изменился во время записи.");
        }

        return new(id, ordered.AsReadOnly());
    }

    private const string SectionValuesMatchSql = """
        sy.contract_id=@contract AND sy.[order]=@order
        AND (sy.parent_id=@parent OR (sy.parent_id IS NULL AND @parent IS NULL))
        AND DATALENGTH(CONVERT(nvarchar(max),sy.name))=DATALENGTH(@name)
        AND CONVERT(varbinary(max),CONVERT(nvarchar(max),sy.name))=CONVERT(varbinary(max),@name)
        AND sy.smr_amount IS NULL AND sy.stage_sys_src IS NULL
        AND DATALENGTH(sy.heading)=0 AND DATALENGTH(sy.source_num)=0
        """;

    private const string FirstSectionMatchesSql = """
        EXISTS (SELECT 1 FROM dbo.systems AS sy WHERE sy.id=@system AND
        """ + " " + SectionValuesMatchSql + """
        ) AND NOT EXISTS (SELECT 1 FROM dbo.systems WHERE contract_id=@contract AND id<>@system)
        """;

    private const string VerifyFirstSectionInsertSql =
        "DECLARE @system bigint; SELECT @system=MIN(id) FROM @created; " +
        "IF (SELECT COUNT(*) FROM @created)<>1 OR NOT (" + FirstSectionMatchesSql +
        ") THROW 51038,'Created first section differs from the empty document plan.',1; ";

    // Runs after the INSERT and set-based order UPDATE (including their triggers)
    // in the existing renumber command; the count alone cannot prove ID/order.
    private const string VerifyInsertedSectionSql = """
        IF EXISTS (
            SELECT 1 FROM #section_order AS o
            LEFT JOIN dbo.systems AS sy ON sy.id=o.id AND sy.contract_id=@contract
            WHERE sy.id IS NULL OR sy.[order] IS NULL OR sy.[order]<>o.ord
               OR sy.parent_id<>o.parent_id
               OR (sy.parent_id IS NULL AND o.parent_id IS NOT NULL)
               OR (sy.parent_id IS NOT NULL AND o.parent_id IS NULL)
        ) OR EXISTS (
            SELECT 1 FROM dbo.systems AS sy
            LEFT JOIN #section_order AS o ON o.id=sy.id
            WHERE sy.contract_id=@contract AND o.id IS NULL
        ) OR NOT EXISTS (
            SELECT 1 FROM dbo.systems AS sy
            WHERE sy.id=@id AND
        """ + " " + SectionValuesMatchSql + """
        )
            THROW 51038,'Created section or document section order differs from the plan.',1;
        DROP TABLE #section_order;
        """;

    /// <summary>Port of builder.rename_system: unchanged names do not alter revision or history.</summary>
    public static SaveResult RenameSection(string connectionString, long contractId,
        long systemId, string name, string expectedRevision, CellWriteBaseline? documentBaseline = null)
    {
        var next = (name ?? "").Trim();
        if (next.Length == 0)
            return SaveResult.Fail("Название раздела не может быть пустым.", expectedRevision);
        if (next.Length > 255)
            return SaveResult.Fail("Название раздела длиннее 255 символов.", expectedRevision);
        if (contractId is <= 0 or > int.MaxValue || systemId <= 0)
            return SaveResult.Fail("Не выбран раздел сметы.", expectedRevision);

        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var currentRev = LockRevision(conn, tx);
        if (currentRev is null)
            return SaveResult.Fail("На сервере отсутствует meta.rev.", expectedRevision);
        CellWriteBaseline? before;
        try { before = RequireDocumentBaseline(conn, tx, (int)contractId, expectedRevision, currentRev, documentBaseline); }
        catch (DBConcurrencyException ex) { return SaveResult.Fail(ex.Message, currentRev); }

        long objectId;
        string previous;
        using (var find = new SqlCommand(
            "SELECT sy.name,c.object_id,c.locked FROM dbo.systems sy WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.contracts c WITH (UPDLOCK,HOLDLOCK) ON c.id=sy.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id AND ISNULL(o.archived,0)=0 " +
            "AND ISNULL(c.stage_rest,0)=0 " +
            "WHERE sy.id=@id AND c.id=@contract AND NOT " + SqlServerWorkspace.KpArchiveExistsForContractSql, conn, tx))
        {
            find.Parameters.Add("@id", SqlDbType.BigInt).Value = systemId;
            find.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var r = find.ExecuteReader();
            if (!r.Read()) return SaveResult.Fail("Раздел не найден в документе.", currentRev);
            previous = r.IsDBNull(0) ? "" : r.GetString(0);
            objectId = SqlInteger.ReadInt64(r, 1);
            if (SqlFlag.Read(r, 2))
                return SaveResult.Fail("Подписанную смету менять нельзя.", currentRev);
        }
        if (string.Equals(previous, next, StringComparison.Ordinal))
        {
            var unchanged = UnchangedDocumentWriteReceipt((int)contractId, expectedRevision, currentRev, before);
            tx.Commit();
            return unchanged;
        }
        using (var update = new SqlCommand(
            "UPDATE dbo.systems SET name=@name WHERE id=@id AND contract_id=@contract", conn, tx))
        {
            update.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = next;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = systemId;
            update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            if (SqlDmlCount.Execute(update) != 1)
                throw new DBConcurrencyException("Раздел исчез при переименовании.");
        }
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@time,@user,N'system',@id,N'rename',@details,@contract,@object)", conn, tx))
        {
            log.Parameters.Add("@time", SqlDbType.DateTime2).Value = DateTime.Now;
            log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = systemId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = $"«{previous}» → «{next}»";
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            log.ExecuteNonQuery();
        }
        var identity = $"{Environment.UserName}@{Environment.MachineName}#{Environment.ProcessId}";
        var newRev = $"{identity}|{Guid.NewGuid():N}|{DateTime.Now:HH:mm:ss}";
        using (var revUpdate = new SqlCommand(
            "UPDATE dbo.meta SET [value]=@rev WHERE [key]=N'rev'", conn, tx))
        {
            revUpdate.Parameters.Add("@rev", SqlDbType.NVarChar, -1).Value = newRev;
            if (SqlDmlCount.Execute(revUpdate) != 1)
                throw new DBConcurrencyException("Не удалось обновить meta.rev.");
        }
        var receipt = DocumentWriteReceipt(conn, tx, (int)contractId, expectedRevision, currentRev, newRev, before);
        tx.Commit();
        return receipt;
    }

}
