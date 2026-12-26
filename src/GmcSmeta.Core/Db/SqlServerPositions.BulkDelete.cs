using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    /// <summary>
    /// Atomically deletes all selected positions (across sections) and the components of
    /// selected roots. A single protected row rejects the entire batch; never partially delete.
    /// Position IDs are always verified against the contract under the revision/SQL locks.
    /// </summary>
    public static SaveResult DeletePositions(string connectionString, long contractId,
        IReadOnlyCollection<long> positionIds, string expectedRevision,
        CellWriteBaseline? documentBaseline = null)
    {
        if (contractId <= 0 || positionIds is null || positionIds.Count == 0 ||
            positionIds.Any(id => id <= 0))
            return SaveResult.Fail("Выбери позиции для удаления.", expectedRevision);

        var selectedIds = positionIds.Distinct().Order().ToArray();
        if (selectedIds.Length > 10_000)
            return SaveResult.Fail("За один раз можно удалить не более 10 000 позиций.", expectedRevision);

        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var revision = LockRevision(conn, tx);
        if (revision is null)
            return SaveResult.Fail("Нет meta.rev.", expectedRevision);
        CellWriteBaseline? before;
        try
        {
            if (documentBaseline is not null && documentBaseline.ContractId != contractId)
                return SaveResult.Fail("Исходный снимок относится к другому договору.", revision);
            before = RequireDocumentBaseline(conn, tx, documentBaseline?.ContractId ?? 0,
                expectedRevision, revision, documentBaseline);
        }
        catch (DBConcurrencyException ex) { return SaveResult.Fail(ex.Message, revision); }
        if (SqlServerWorkspace.IsKpArchived(conn, tx, contractId))
            return SaveResult.Fail("КП в архиве. Сначала верните его в работу.", revision);

        var contract = LoadPositionContract(conn, tx, contractId);
        if (contract is null)
            return SaveResult.Fail("Документ не найден.", revision);
        if (contract.Value.Locked)
            return SaveResult.Fail("Подписанную смету менять нельзя.", revision);

        // Temporary ID table is filled in chunks to stay below SQL Server's 2100-parameter limit.
        CreateIdTable(conn, tx, "#selected_delete_positions", selectedIds);
        // Include components of selected roots. If a component itself is selected, remove
        // only that component; its unselected parent remains untouched.
        // A parameterized SqlCommand executes in sp_executesql scope. A local
        // temp table created inside that batch disappears when it returns.
        // Create it on the connection first, then populate it with parameters.
        using (var create = new SqlCommand(
            "CREATE TABLE #delete_positions (id BIGINT NOT NULL PRIMARY KEY, " +
            "system_id BIGINT NOT NULL, parent_id BIGINT NULL, name NVARCHAR(MAX) NULL)", conn, tx))
            create.ExecuteNonQuery();
        using (var build = new SqlCommand(
            "INSERT INTO #delete_positions (id,system_id,parent_id,name) " +
            "SELECT p.id,p.system_id,p.parent_id,p.name " +
            "FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.systems s WITH (UPDLOCK,HOLDLOCK) ON s.id=p.system_id " +
            "WHERE s.contract_id=@contract AND (" +
            "EXISTS (SELECT 1 FROM #selected_delete_positions d WHERE d.id=p.id) OR " +
            "EXISTS (SELECT 1 FROM #selected_delete_positions d WHERE d.id=p.parent_id))", conn, tx))
        {
            build.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            build.ExecuteNonQuery();
        }

        // The staging read already locked the contract-bound rows. Reuse its
        // ordered IDs for ownership and audit instead of a separate count query.
        var requested = new List<(long Id, string Name)>(selectedIds.Length);
        using (var cmd = new SqlCommand(
            "SELECT p.id,p.name FROM #delete_positions p " +
            "JOIN #selected_delete_positions d ON d.id=p.id ORDER BY p.id", conn, tx))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                requested.Add((SqlInteger.ReadInt64(reader, 0), reader.IsDBNull(1) ? "" : reader.GetString(1)));
            if (reader.NextResult())
                throw new DBConcurrencyException("Неожиданный результат проверки выделенных позиций.");
        }
        if (!requested.Select(row => row.Id).SequenceEqual(selectedIds))
            return SaveResult.Fail("Некоторые выделенные позиции отсутствуют в этом договоре. Обнови смету.", revision);

        // A structural deletion cannot silently detach a linked stage or
        // remove an incomplete cross-document/deeper component tree.
        using (var links = new SqlCommand("""
            SELECT TOP(1) p.id FROM dbo.positions p
            WHERE (EXISTS (SELECT 1 FROM #delete_positions d WHERE d.id=p.parent_id)
                    AND NOT EXISTS (SELECT 1 FROM #delete_positions d WHERE d.id=p.id))
               OR EXISTS (SELECT 1 FROM #delete_positions d WHERE d.id=p.stage_src)
            """, conn, tx))
            if (links.ExecuteScalar() is not null)
                return SaveResult.Fail("Удаление всей группы отменено: есть связанные этапы или вложенные позиции.", revision);

        // TreeOrder was used only as a validity check here. Its root/child
        // sorting, names and materialized lists were never used. Check the
        // same two-level invariant directly for all affected sections under
        // the existing transaction, including children not being deleted.
        using (var hierarchy = new SqlCommand("""
            SELECT TOP(1) p.id FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK)
            JOIN (SELECT DISTINCT system_id FROM #delete_positions) d ON d.system_id=p.system_id
            WHERE p.parent_id IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM dbo.positions root WITH (UPDLOCK,HOLDLOCK)
                WHERE root.id=p.parent_id AND root.system_id=p.system_id AND root.parent_id IS NULL);
            """, conn, tx))
            if (hierarchy.ExecuteScalar() is not null)
                throw new InvalidOperationException("Некорректная вложенность позиций; изменение отменено.");

        // The entire deletion is rejected even for a draft/unsigned KS-2 reference.
        using (var check = new SqlCommand(
            "SELECT TOP(1) p.name,a.number FROM dbo.act_lines al WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN #delete_positions d ON d.id=al.position_id " +
            "JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.acts a ON a.id=al.act_id", conn, tx))
        using (var reader = check.ExecuteReader())
        {
            if (reader.Read())
            {
                var name = reader.IsDBNull(0) ? "" : reader.GetString(0);
                var number = reader.IsDBNull(1) ? "" :
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "";
                return SaveResult.Fail(
                    $"Удаление всей группы отменено: «{name[..Math.Min(60, name.Length)]}» есть в КС-2 № {number}.",
                    revision);
            }
        }
        using (var check = new SqlCommand(
            "SELECT TOP(1) m.id FROM dbo.movements m WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN #delete_positions d ON d.id=m.position_id WHERE m.shipment_id IS NOT NULL", conn, tx))
            if (check.ExecuteScalar() is not null)
                return SaveResult.Fail("Удаление всей группы отменено: есть проведённая выдача.", revision);
        using (var check = new SqlCommand(
            "SELECT TOP(1) sl.id FROM dbo.shipment_lines sl WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN #delete_positions d ON d.id=sl.position_id " +
            "JOIN dbo.shipments sh ON sh.id=sl.shipment_id WHERE sh.fixed=1", conn, tx))
            if (check.ExecuteScalar() is not null)
                return SaveResult.Fail("Удаление всей группы отменено: есть закреплённая ведомость выдачи.", revision);

        if (!DeleteStagedPositionRows(conn,tx,contractId))
            return RollbackBulkDelete(tx, revision, "Состав строк изменился при удалении.");

        LogPositionChanges(conn, tx, contractId, contract.Value.ObjectId, "delete",
            requested.Select(row => (row.Id,
                $"{contract.Value.DocumentName} / {row.Name[..Math.Min(80, row.Name.Length)]} (пакетное удаление)")));
        var updatedRevision = BumpPositionRevision(conn, tx);
        var receipt = DocumentWriteReceipt(conn, tx, documentBaseline?.ContractId ?? 0,
            expectedRevision, revision, updatedRevision, before);
        // Row counts do not prove the final cascade after renumber, audit or
        // revision triggers. Check only native rows/links to the owned IDs.
        bool absent;
        using (var terminal = new SqlCommand(BulkDeleteNativeAbsentSql, conn, tx))
        using (var result = terminal.ExecuteReader())
            absent = ReadBulkDeleteProof(result);
        if (!absent)
            return RollbackBulkDelete(tx, revision, "После удаления остались выбранные позиции или их связи.");
        tx.Commit();
        return receipt;
    }

    // Only the exact native preimage enters the common cascade. An omitted or
    // reparented child cannot be silently adopted by a fresh WHERE parent_id IN (...).
    internal static void DeleteScopedPositionFamilies(SqlConnection conn,SqlTransaction tx,long contract,long[] ids,
        IReadOnlyDictionary<long,long> sections,IReadOnlyDictionary<long,long?> parents)
    {
        using (var table=new SqlCommand("CREATE TABLE #delete_positions (id bigint PRIMARY KEY, system_id bigint NOT NULL, parent_id bigint NULL);",conn,tx))
            table.ExecuteNonQuery();
        using (var rows=new SqlCommand("""
            INSERT #delete_positions(id,system_id,parent_id)
            SELECT id,system_id,parent_id FROM OPENJSON(@ids)
                WITH(id bigint '$.id',system_id bigint '$.system',parent_id bigint '$.parent');
            """,conn,tx))
        {
            rows.Parameters.Add("@ids",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(ids.Select(id=>new {id,system=sections[id],parent=parents[id]}));
            if(SqlDmlCount.Execute(rows)!=ids.Length)throw new SqlWriteDependencyException("Изменился состав выделенных позиций.");
        }
        if(!DeleteStagedPositionRows(conn,tx,contract))
            throw new SqlWriteDependencyException("Изменился состав удаляемых позиций.");
    }

    // One checked cascade and legacy order compaction for both protocols.
    // The caller owns its guard, journal, rollback and COMMIT.
    private static bool DeleteStagedPositionRows(SqlConnection conn,SqlTransaction tx,long contractId)
    {
        using var delete=new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @expectedProcurement bigint=(SELECT COUNT_BIG(*) FROM dbo.procurement t JOIN #delete_positions d ON d.id=t.position_id);
            DECLARE @expectedMovements bigint=(SELECT COUNT_BIG(*) FROM dbo.movements t JOIN #delete_positions d ON d.id=t.position_id);
            DECLARE @expectedShipmentLines bigint=(SELECT COUNT_BIG(*) FROM dbo.shipment_lines t JOIN #delete_positions d ON d.id=t.position_id);
            DECLARE @expectedChildren bigint=(SELECT COUNT_BIG(*) FROM #delete_positions WHERE parent_id IS NOT NULL);
            DECLARE @expectedRoots bigint=(SELECT COUNT_BIG(*) FROM #delete_positions WHERE parent_id IS NULL);

            DELETE t FROM dbo.procurement t JOIN #delete_positions d ON d.id=t.position_id;
            IF @@ROWCOUNT<>@expectedProcurement BEGIN SELECT CAST(0 AS int); RETURN; END;
            DELETE t FROM dbo.movements t JOIN #delete_positions d ON d.id=t.position_id WHERE t.shipment_id IS NULL;
            IF @@ROWCOUNT<>@expectedMovements BEGIN SELECT CAST(0 AS int); RETURN; END;
            DELETE t FROM dbo.shipment_lines t JOIN #delete_positions d ON d.id=t.position_id
                WHERE NOT EXISTS (SELECT 1 FROM dbo.shipments sh WHERE sh.id=t.shipment_id AND sh.fixed=1);
            IF @@ROWCOUNT<>@expectedShipmentLines BEGIN SELECT CAST(0 AS int); RETURN; END;

            DELETE p FROM dbo.positions p JOIN #delete_positions d ON d.id=p.id
                JOIN dbo.systems s ON s.id=p.system_id AND s.contract_id=@contract
                WHERE p.system_id=d.system_id AND p.parent_id=d.parent_id AND d.parent_id IS NOT NULL;
            IF @@ROWCOUNT<>@expectedChildren BEGIN SELECT CAST(0 AS int); RETURN; END;
            DELETE p FROM dbo.positions p JOIN #delete_positions d ON d.id=p.id
                JOIN dbo.systems s ON s.id=p.system_id AND s.contract_id=@contract
                WHERE p.system_id=d.system_id AND p.parent_id IS NULL AND d.parent_id IS NULL;
            IF @@ROWCOUNT<>@expectedRoots BEGIN SELECT CAST(0 AS int); RETURN; END;

            WITH ord AS (SELECT p.id,ROW_NUMBER() OVER
                (PARTITION BY p.system_id ORDER BY p.[order],p.id)-1 AS n
                FROM dbo.positions p JOIN (SELECT DISTINCT system_id FROM #delete_positions) s
                ON s.system_id=p.system_id)
            UPDATE p SET [order]=CONVERT(INT,ord.n)
                FROM dbo.positions p JOIN ord ON ord.id=p.id WHERE p.[order]<>ord.n;
            SELECT CAST(1 AS int);
            """, conn, tx);
        delete.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        using var result=delete.ExecuteReader();
        return ReadBulkDeleteProof(result);
    }

    private static SaveResult RollbackBulkDelete(SqlTransaction tx, string revision, string error)
    {
        // Only a completed rollback is a definite refusal. Provider failures
        // still propagate; the queue must not turn them into a retry.
        tx.Rollback();
        return SaveResult.Fail(error, revision);
    }

    internal static bool ReadBulkDeleteProof(DbDataReader reader)
    {
        if (reader.FieldCount != 1 || reader.GetFieldType(0) != typeof(int) ||
            !reader.Read() || reader.IsDBNull(0))
            throw new DBConcurrencyException("Не подтверждён результат пакетного удаления.");
        var status = SqlInteger.RequireInt64(reader.GetValue(0));
        if (reader.Read() || reader.NextResult() || status is not (0 or 1))
            throw new DBConcurrencyException("Неоднозначный результат пакетного удаления.");
        return status == 1;
    }

    private const string BulkDeleteNativeAbsentSql = """
        SELECT CAST(CASE WHEN
            EXISTS(SELECT 1 FROM dbo.positions p JOIN #delete_positions d ON d.id=p.id)
            OR EXISTS(SELECT 1 FROM dbo.positions p JOIN #delete_positions d ON d.id=p.parent_id)
            OR EXISTS(SELECT 1 FROM dbo.positions p JOIN #delete_positions d ON d.id=p.stage_src)
            OR EXISTS(SELECT 1 FROM dbo.procurement t JOIN #delete_positions d ON d.id=t.position_id)
            OR EXISTS(SELECT 1 FROM dbo.movements t JOIN #delete_positions d ON d.id=t.position_id)
            OR EXISTS(SELECT 1 FROM dbo.shipment_lines t JOIN #delete_positions d ON d.id=t.position_id)
            OR EXISTS(SELECT 1 FROM dbo.act_lines t JOIN #delete_positions d ON d.id=t.position_id)
        THEN 0 ELSE 1 END AS int);
        """;

}
