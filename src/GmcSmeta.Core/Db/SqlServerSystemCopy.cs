using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Копия раздела «П2 like П1» (builder.copy_system): раздел копируется со всеми
/// позициями и подразделами; количества правятся потом. Подраздел копируется как
/// подраздел той же системы. suggest_system_name: «П1» → «П2» (первый свободный номер).
/// </summary>
public static class SqlServerSystemCopy
{
    private static readonly Regex NumberTail = new("^(.*?)(\\d+)(\\D*)$", RegexOptions.Compiled);

    public sealed record CopyResult(SqlServerDatabase.SaveResult Save, long? SystemId)
    {
        /// <summary>Original → confirmed native position IDs for cross-document copies.</summary>
        public IReadOnlyDictionary<long, long>? PositionMap { get; init; }
    }

    /// <summary>«П1» → «П2» (первый свободный номер); иначе «имя (копия)».</summary>
    public static string SuggestName(string name, IReadOnlyList<string> existing)
    {
        var match = NumberTail.Match((name ?? "").Trim());
        if (!match.Success) return $"{name} (копия)";
        var used = existing.Select(x => x.Trim()).ToHashSet();
        if (!int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var previous) ||
            previous == int.MaxValue) return $"{name} (копия)";
        var n = previous + 1;
        string candidate;
        do
        {
            candidate = $"{match.Groups[1].Value}{n}{match.Groups[3].Value}";
            if (n == int.MaxValue && used.Contains(candidate)) return $"{name} (копия)";
            if (n < int.MaxValue) n++;
        }
        while (used.Contains(candidate));
        return candidate;
    }

    /// <summary>Скопировать раздел со всеми позициями и подразделами (builder.copy_system).</summary>
    public static SqlServerDatabase.SaveResult CopySystem(string connectionString, long contractId,
        long sourceSystemId, string newName, string expectedRevision) =>
        CopySystemTo(connectionString, contractId, sourceSystemId, contractId, newName, expectedRevision).Save;

    public static CopyResult CopySystemTo(string connectionString, long sourceContractId,
        long sourceSystemId, long targetContractId, string newName, string expectedRevision,
        CellWriteBaseline? sourceBaseline = null, CellWriteBaseline? targetBaseline = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        newName = (newName ?? "").Trim();
        if (sourceContractId <= 0 || targetContractId <= 0 || sourceSystemId <= 0 ||
            newName.Length is < 1 or > 255 || string.IsNullOrWhiteSpace(expectedRevision))
            return new(SqlServerDatabase.SaveResult.Fail("Некорректная система или название.", expectedRevision), null);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        CopyResult Fail(string message) => new(SqlServerDatabase.SaveResult.Fail(message, rev ?? expectedRevision), null);
        if (string.IsNullOrWhiteSpace(rev))
            return Fail("Нет метки ревизии в SQL Server.");
        var same = sourceContractId == targetContractId;
        CellWriteBaseline? targetBefore = null;
        if (sourceBaseline is null && targetBaseline is null)
        {
            if (!string.Equals(rev, expectedRevision, StringComparison.Ordinal))
                return Fail("Данные изменились. Обновите смету.");
        }
        else
        {
            // Require both original scopes for cross-document copies.
            if (sourceBaseline is null || (!same && targetBaseline is null) ||
                (same && targetBaseline is not null) ||
                sourceContractId > int.MaxValue || targetContractId > int.MaxValue)
                return Fail("Нет исходных снимков источника и назначения.");
            try
            {
                var sourceBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx,
                    (int)sourceContractId, expectedRevision, rev, sourceBaseline);
                targetBefore = same ? sourceBefore : SqlServerDatabase.RequireDocumentBaseline(conn, tx,
                    (int)targetContractId, expectedRevision, rev, targetBaseline);
            }
            catch (DBConcurrencyException ex) { return Fail(ex.Message); }
        }
        var graph = CopyGraphInTransaction(conn, tx, sourceContractId, sourceSystemId, targetContractId, newName, out var error);
        if (graph is null) return Fail(error!);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = targetBefore is null
            ? new SqlServerDatabase.SaveResult(true, null, updated)
            : SqlServerDatabase.DocumentWriteReceipt(conn, tx, (int)targetContractId,
                expectedRevision, rev, updated, targetBefore);
        // A legacy document receipt can describe state changed by a late trigger.
        // Confirm only our physical map before committing or returning that receipt.
        try { SqlPositionCopy.VerifySectionMap(conn, tx, sourceContractId, targetContractId, graph.ObjectId, graph.Positions.Count); }
        catch (SqlException ex) when (same && ex.Number == 51007)
        {
            // This read-only proof raised a known conflict before COMMIT, not a lost save reply.
            if (tx.Connection is not null) tx.Rollback();
            return Fail("Скопированные строки или подразделы изменились при сохранении.");
        }
        var positionMap = same ? null : graph.Positions;
        tx.Commit();
        return new(receipt, graph.RootId) { PositionMap = positionMap };
    }

    // Physical DML shared by callers: never opens a connection, reads/bumps meta.rev,
    // writes a protocol receipt or commits. The owner must validate the displayed
    // graph first and prove the terminal map AFTER its journal/audit side effects.
    internal sealed record CopiedGraph(long ObjectId, long RootId,
        IReadOnlyDictionary<long, long> Sections, IReadOnlyDictionary<long, long> Positions);

    internal static CopiedGraph? CopyGraphInTransaction(SqlConnection conn, SqlTransaction tx,
        long sourceContractId, long sourceSystemId, long targetContractId, string newName, out string? refusal,
        SqlSystemCopyCommand? scoped = null)
    {
        if (!ReferenceEquals(tx.Connection, conn) ||
            !(tx.IsolationLevel == IsolationLevel.Serializable && scoped is null ||
              tx.IsolationLevel == IsolationLevel.ReadCommitted && scoped?.OwnsCopy(sourceContractId, sourceSystemId, targetContractId, newName) == true) ||
            sourceContractId <= 0 || targetContractId <= 0 || sourceSystemId <= 0 ||
            newName is null || newName.Length is < 1 or > 255 || newName.Trim().Length != newName.Length)
            throw new ArgumentException("Для копирования нужна действующая транзакция и точный источник.");
        refusal = null;
        var same = sourceContractId == targetContractId;
        if (SqlServerWorkspace.IsKpArchived(conn, tx, sourceContractId) ||
            (!same && SqlServerWorkspace.IsKpArchived(conn, tx, targetContractId)))
        {
            refusal = "КП в архиве. Сначала верните его в работу.";
            return null;
        }
        // The legacy invocation and the original scoped invocation remain
        // same-object only. Only a scoped command can supply the two pinned owners.
        var reviewed = scoped?.CrossObjects;
        long objectId;
        using (var document = new SqlCommand(
            "SELECT target.object_id FROM dbo.contracts target WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.contracts source WITH (HOLDLOCK) ON source.id=@source " +
            "JOIN dbo.objects so WITH (HOLDLOCK) ON so.id=source.object_id AND ISNULL(so.archived,0)=0 " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=target.object_id " +
            "WHERE target.id=@target AND ISNULL(o.archived,0)=0 " +
            "AND ((@cross=0 AND source.object_id=target.object_id) OR " +
            "(@cross=1 AND source.object_id=@fromObject AND target.object_id=@toObject AND source.object_id<>target.object_id)) " +
            "AND ISNULL(target.locked,0)=0 AND target.stage_of IS NULL AND ISNULL(target.stage_rest,0)=0 " +
            "AND ISNULL(source.stage_rest,0)=0 AND target.kind IN (N'kp',N'main',N'dop')", conn, tx))
        {
            document.Parameters.Add("@cross",SqlDbType.Bit).Value = reviewed.HasValue;
            document.Parameters.Add("@fromObject",SqlDbType.BigInt).Value = reviewed?.FromObject ?? 0L;
            document.Parameters.Add("@toObject",SqlDbType.BigInt).Value = reviewed?.ToObject ?? 0L;
            document.Parameters.Add("@target", SqlDbType.BigInt).Value = targetContractId;
            document.Parameters.Add("@source", SqlDbType.BigInt).Value = sourceContractId;
            var owner = document.ExecuteScalar();
            if (owner is null or DBNull)
            {
                refusal = "Назначение недоступно: другой объект, архив, подпись или этап.";
                return null;
            }
            objectId = SqlInteger.RequireInt64(owner);
        }

        var (srcId, srcParent, _, _, srcLabel, srcSmr) = ReadSystem(conn, tx, sourceSystemId, sourceContractId);
        if (srcId < 0)
        {
            refusal = "Исходный раздел не найден в выбранном документе.";
            return null;
        }
        var subsection = same && srcParent is not null;
        var existing = ReadSectionOrder(conn, tx, targetContractId);
        var children = srcParent is null ? SubsectionsOf(conn, tx, sourceSystemId, sourceContractId) : new();
        var mappedPositions = new Dictionary<long, long>();
        SqlPositionCopy.BeginCrossDocumentMap(conn, tx);
        var targetParent = subsection ? srcParent : null;
        var newId = InsertSystem(conn, tx, sourceSystemId, srcParent, targetContractId, targetParent, newName, srcSmr);
        var mappedSections = new Dictionary<long, long> { [sourceSystemId] = newId };
        if (scoped is null) SqlPositionCopy.CopyMappedSection(conn, tx, sourceSystemId, newId, mappedPositions);
        var newChildren = new List<long>();
        foreach (var (subId, _, subName, subSmr, _) in children)
        {
            var subCopy = InsertSystem(conn, tx, subId, sourceSystemId, targetContractId, newId, subName, subSmr);
            mappedSections.Add(subId, subCopy);
            newChildren.Add(subCopy);
            if (scoped is null) SqlPositionCopy.CopyMappedSection(conn, tx, subId, subCopy, mappedPositions);
        }
        // A collapsed position can refer to a later subsection. Resolve it only
        // after every section ID has been generated in this transaction.
        if (scoped is not null)
            SqlPositionCopy.CopyMappedTree(conn, tx, sourceContractId, targetContractId, mappedSections, mappedPositions);
        var order = SystemCopySource.InsertCopyOrder(existing, same ? sourceSystemId : null,
            newId, newChildren, subsection);
        SqlServerDatabase.WriteContractSectionOrder(conn, tx, targetContractId, order);

        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'system',@id,N'copy',@details,@contract,(SELECT object_id FROM dbo.contracts WHERE id=@contract))", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", newId);
            log.Parameters.AddWithValue("@details", $"«{srcLabel}» → «{newName}» (из документа #{sourceContractId})");
            log.Parameters.AddWithValue("@contract", targetContractId);
            log.ExecuteNonQuery();
        }
        return new(objectId, newId,
            new System.Collections.ObjectModel.ReadOnlyDictionary<long, long>(mappedSections),
            new System.Collections.ObjectModel.ReadOnlyDictionary<long, long>(mappedPositions));
    }

    private static List<SystemCopySource.Section> ReadSectionOrder(SqlConnection conn, SqlTransaction tx, long contractId)
    {
        var rows = new List<SystemCopySource.Section>();
        using var cmd = new SqlCommand(
            "SELECT id,parent_id FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) WHERE contract_id=@id ORDER BY [order],id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            rows.Add(new(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture)));
        return rows;
    }

    // ---------------------------------------------------------------- внутреннее

    private static (long Id, long? Parent, int Order, string Name, string Label, decimal? Smr) ReadSystem(
        SqlConnection conn, SqlTransaction tx, long systemId, long contractId)
    {
        using var cmd = new SqlCommand(
            "SELECT sy.id, sy.parent_id, sy.[order], sy.name, sy.smr_amount, c.name " +
            "FROM dbo.systems sy WITH (HOLDLOCK) JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=sy.contract_id " +
            "WHERE sy.id=@id AND sy.contract_id=@cid", conn, tx);
        cmd.Parameters.AddWithValue("@id", systemId);
        cmd.Parameters.AddWithValue("@cid", contractId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return (-1, null, 0, "", "", null);
        var name = r.IsDBNull(3) ? "" : r.GetString(3);
        var parent = r.IsDBNull(1) ? (long?)null : SqlInteger.ReadInt64(r, 1);
        var label = parent is not null ? "" : name;
        return (
            SqlInteger.ReadInt64(r, 0),
            parent,
            SqlInteger.ReadInt32(r, 2),
            name,
            parent is null ? name : name, // label уточняется родителем в окне; для журнала достаточно имени
            r.IsDBNull(4) ? null : Money.FromDouble(Convert.ToDouble(r.GetValue(4), CultureInfo.InvariantCulture)));
    }

    private static List<(long Id, int Order, string Name, decimal? Smr, string Label)> SubsectionsOf(
        SqlConnection conn, SqlTransaction tx, long systemId, long contractId)
    {
        var list = new List<(long, int, string, decimal?, string)>();
        using var cmd = new SqlCommand(
            "SELECT id,[order],name,smr_amount FROM dbo.systems WITH (HOLDLOCK) WHERE parent_id=@id AND contract_id=@contract ORDER BY [order],id", conn, tx);
        cmd.Parameters.AddWithValue("@id", systemId);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add((
                SqlInteger.ReadInt64(r, 0),
                SqlInteger.ReadInt32(r, 1),
                r.IsDBNull(2) ? "" : r.GetString(2),
                r.IsDBNull(3) ? null : Money.FromDouble(Convert.ToDouble(r.GetValue(3), CultureInfo.InvariantCulture)),
                ""));
        return list;
    }

    private static long InsertSystem(SqlConnection conn, SqlTransaction tx, long source, long? sourceParent,
        long contractId, long? parentId, string name, decimal? smrAmount)
    {
        using var insert = new SqlCommand("""
            SET NOCOUNT ON;
            INSERT dbo.systems (contract_id,parent_id,name,[order],smr_amount,heading,source_num)
            OUTPUT @source,INSERTED.id,@sourceParent,INSERTED.parent_id,
                CONVERT(varbinary(max),INSERTED.name),CONVERT(varbinary(max),INSERTED.heading),
                CONVERT(varbinary(max),INSERTED.source_num),CONVERT(varbinary(max),INSERTED.smr_amount)
            INTO #cross_copy_sections(src,dst,src_parent,dst_parent,dst_name,dst_heading,dst_source_num,dst_smr_amount)
            VALUES (@cid,@parent,@name,0,@smr,N'',N'');
            SELECT dst FROM #cross_copy_sections WHERE src=@source;
            """, conn, tx);
        insert.Parameters.Add("@source", SqlDbType.BigInt).Value = source;
        insert.Parameters.Add("@sourceParent", SqlDbType.BigInt).Value = (object?)sourceParent ?? DBNull.Value;
        insert.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
        insert.Parameters.Add("@parent", SqlDbType.BigInt).Value = (object?)parentId ?? DBNull.Value;
        insert.Parameters.AddWithValue("@name", name);
        insert.Parameters.AddWithValue("@smr", smrAmount is null ? DBNull.Value : (object)(double)smrAmount.Value);
        return SqlInteger.RequireInt64(insert.ExecuteScalar());
    }
}
