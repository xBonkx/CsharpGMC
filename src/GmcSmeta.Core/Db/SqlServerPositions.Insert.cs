using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    // Caller owns admission, matching of the structural preimage and transaction completion.
    // The returned native IDs and order identify the inserted row; not a durable receipt.
    internal static (long PositionId, long SystemId, int Order, string? Error) ApplyAddPosition(
        SqlConnection conn, SqlTransaction tx, long contractId, long systemId, long? afterId,
        long? parentId, bool createFirstSection, Guid? operation = null, SqlCatalogRootInsert? catalog = null,
        IReadOnlyList<SqlSectionOrderOriginal.Entry>? expectedMembers = null)
    {
        if(expectedMembers is not null && (operation is null || createFirstSection || parentId is not null || catalog is not null))
            throw new InvalidOperationException("Locked insertion membership is only for a protected forward blank root.");
        if (catalog is not null && (operation is null || createFirstSection || parentId is not null))
            return (0, 0, 0, "Добавление из справочника требует существующий раздел и защищённую операцию.");
        if (operation is not null && createFirstSection)
            return (0, 0, 0, "Scoped-вставка требует существующий раздел.");
        if (SqlServerWorkspace.IsKpArchived(conn, tx, contractId))
            return (0, 0, 0, "КП в архиве. Сначала верните его в работу.");

        long objectId;
        string documentName;
        using (var system = new SqlCommand(
            createFirstSection
                ? "SELECT c.locked,c.object_id,c.name FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) " +
                  "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id WHERE c.id=@contract " +
                  "AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0 AND c.stage_of IS NULL"
                : "SELECT c.locked, c.object_id, c.name FROM dbo.systems sy WITH (UPDLOCK, HOLDLOCK) " +
            "JOIN dbo.contracts c WITH (UPDLOCK,HOLDLOCK) ON c.id = sy.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE sy.id = @system AND c.id = @contract AND ISNULL(o.archived,0)=0 " +
            "AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            system.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
            system.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var reader = system.ExecuteReader();
            if (!reader.Read())
                return (0, 0, 0, "Раздел больше не принадлежит этому документу.");
            if (Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture))
                return (0, 0, 0, "Подписанная смета заблокирована.");
            objectId = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
            documentName = reader.IsDBNull(2) ? "" : reader.GetString(2);
        }

        if (createFirstSection)
        {
            // Verify the empty document under the same revision and transaction locks.
            using (var exists = new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) WHERE contract_id=@contract", conn, tx))
            {
                exists.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
                if (SqlInteger.RequireInt64(exists.ExecuteScalar()) != 0)
                    return (0, 0, 0, "В документе уже есть раздел. Обнови смету.");
            }
            if (!TryPlanSectionInsertion([], false, null, out var firstSection, out var planError))
                throw new DBConcurrencyException(planError);
            systemId = InsertSectionInTransaction(conn, tx, contractId, FirstSectionName, firstSection).Id;
            using var sectionLog = new SqlCommand(
                "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
                "VALUES (@time,@user,N'system',@id,N'create',@details,@contract,@object)", conn, tx);
            sectionLog.Parameters.Add("@time", SqlDbType.DateTime2).Value = DateTime.Now;
            sectionLog.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            sectionLog.Parameters.Add("@id", SqlDbType.BigInt).Value = systemId;
            sectionLog.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = $"{documentName}: {FirstSectionName}";
            sectionLog.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            sectionLog.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            if (SqlDmlCount.Execute(sectionLog) != 1)
                throw new DBConcurrencyException("Не подтверждена запись истории первого раздела.");
        }

        var positions = new List<(long Id, long? Parent, int Order, bool OutOfKp)>();
        var protectedParent = false;
        // Match every native field of the displayed member tree before any
        // order shift/insert. The placement reader already pins this range.
        if(expectedMembers is not null)
            SqlSectionOrderOriginal.RequireTree(expectedMembers,SqlPositionOrderOriginal.MaxPositions,minEntries:0);
        var expected=expectedMembers?.OrderBy(row=>row.Order).ThenBy(row=>row.Id).ToArray();
        using (var list = new SqlCommand(
            (expected is null ? "SELECT id, parent_id, [order], out_of_kp, CASE WHEN id=@parent THEN extra_json END " :
                "SELECT " + SqlRootPositionInsertCommand.NativeMemberColumns + " ") +
            "FROM dbo.positions WITH (UPDLOCK, HOLDLOCK) " +
            "WHERE system_id = @system ORDER BY [order],id", conn, tx))
        {
            list.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
            list.Parameters.Add("@parent", SqlDbType.BigInt).Value = (object?)parentId ?? DBNull.Value;
            using var reader = list.ExecuteReader();
            while (reader.Read())
            {
                if(expected is not null)
                {
                    var member=SqlRootPositionInsertCommand.ReadNativeMember(reader);
                    if(positions.Count>=expected.Length || member!=expected[positions.Count])
                        throw new SqlWriteDependencyException("The displayed section membership or native order changed.");
                    positions.Add((member.Id,member.ParentId,member.Order,member.Outside==true));
                    continue;
                }
                positions.Add((Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
                    !reader.IsDBNull(3) && Convert.ToBoolean(reader.GetValue(3), CultureInfo.InvariantCulture)));
                if (!reader.IsDBNull(4) && Area.IsSummary(reader.GetString(4))) protectedParent = true;
            }
            if(expected is not null && positions.Count!=expected.Length)
                throw new SqlWriteDependencyException("The displayed section membership or native order changed.");
        }
        if (operation is not null && protectedParent)
            return (0, 0, 0, "Нельзя добавлять комплектующую к сводной строке площади.");

        var plan = PlanAddPosition(positions, afterId, parentId);
        if (plan.Error is not null) return (0, 0, 0, plan.Error);
        var nextOrder = plan.Order;

        // Shift with one SQL statement instead of one UPDATE per existing position (important for 2500+ rows).
        var shifted = positions.Count(p => p.Order >= nextOrder);
        if (shifted > 0) using (var shift = new SqlCommand(
            "UPDATE dbo.positions SET [order] = [order] + 1 " +
            "WHERE system_id = @system AND [order] >= @at", conn, tx))
        {
            shift.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
            shift.Parameters.Add("@at", SqlDbType.Int).Value = nextOrder;
            if (operation is null) shift.ExecuteNonQuery();
            else if (SqlDmlCount.Execute(shift) != shifted)
                throw new DBConcurrencyException("Не все исходные строки сдвинуты при вставке.");
        }

        // Guard triggers forbid bare OUTPUT on the owned table.
        // A first root also needs exact generated-ID shape for its aggregate readback.
        var owned = operation is not null;
        var exactId = owned || createFirstSection;
        long id;
        using (var insert = new SqlCommand(
            (exactId ? "SET NOCOUNT ON; DECLARE @created table(id bigint NOT NULL); " : "") +
            "INSERT INTO dbo.positions (system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price," +
            "purchase_price,note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual," +
            "work_price,cost_note,cost_color,work_sell,work_cost) " +
            (exactId ? "OUTPUT INSERTED.id INTO @created " : "OUTPUT INSERTED.id ") +
            (catalog is null
                ? "VALUES (@system,@parent,NULL,N'',N'',N'',N'шт',1,0,NULL,N'',N'',NULL,@at,0,N'',"
                : "VALUES (@system,@parent,@catalog,N'',N'',@name,@unit,@qty,@price,@purchase,N'',N'',NULL,@at,0,N'',") +
            "NULL,NULL,NULL,N'',N'',NULL,NULL)" +
            (exactId ? "; SELECT id FROM @created;" : ""), conn, tx))
        {
            insert.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
            insert.Parameters.Add("@parent", SqlDbType.BigInt).Value =
                parentId is null ? DBNull.Value : (object)parentId.Value;
            insert.Parameters.Add("@at", SqlDbType.Int).Value = nextOrder;
            if (catalog is not null) SqlRootPositionInsertCommand.BindCatalogInsert(insert,catalog);
            if (!exactId) id = SqlInteger.RequireInt64(insert.ExecuteScalar());
            else
            {
                // OUTPUT is only a generated ID, not an after-trigger receipt.
                // Drain the exact named result and reject trigger result sets.
                using var reader = insert.ExecuteReader();
                if (reader.FieldCount != 1 || reader.GetName(0) != "id" ||
                    reader.GetFieldType(0) != typeof(long) || !reader.Read() || reader.IsDBNull(0))
                    throw new DBConcurrencyException("Не подтверждён ID новой позиции.");
                id = SqlInteger.ReadInt64(reader, 0);
                if (id <= 0 || reader.Read() || reader.NextResult())
                    throw new DBConcurrencyException("Неоднозначный ID новой позиции.");
            }
        }

        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@time,@user,N'position',@id,N'create',@details,@contract,@object)", conn, tx))
        {
            log.Parameters.Add("@time", SqlDbType.DateTime2).Value = DateTime.Now;
            log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                $"{documentName}: добавлена {(parentId is null ? "позиция" : "комплектующая")}" +
                (operation is Guid op ? SqlActLifecycleCommand.CreationMarker(op) : "");
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            if (createFirstSection)
            {
                log.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
                log.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = FirstSectionName;
                log.Parameters.Add("@parent", SqlDbType.BigInt).Value = DBNull.Value;
                log.Parameters.Add("@order", SqlDbType.Int).Value = 0;
                if (SqlDmlCount.Execute(log, VerifyFirstRootAndSectionSql) != 1)
                    throw new DBConcurrencyException("Не подтверждена запись истории первой позиции.");
            }
            else if (!owned) log.ExecuteNonQuery();
            else if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Не подтверждена запись истории новой позиции.");
        }

        return (id, systemId, nextOrder, null);
    }

    internal const string FirstSectionName = "Новый раздел";

    // Final native readback after both creation audits, in the last existing
    // DML batch. Any divergence aborts the caller transaction, not just focus.
    private const string VerifyFirstRootAndSectionSql =
        "IF NOT (" + FirstSectionMatchesSql + ") OR NOT EXISTS (" +
        "SELECT 1 FROM dbo.positions p WHERE p.id=@id AND p.system_id=@system AND " +
        SqlRootPositionInsertCommand.BlankPositionMatchesSql + ") OR EXISTS (" +
        "SELECT 1 FROM dbo.positions WHERE system_id=@system AND id<>@id) " +
        "THROW 51038,'Created first section or root differs from the empty document plan.',1; ";

    // Same native placement rule for legacy DML and immutable scoped intent.
    internal static (int Order, string? Error) PlanAddPosition(
        List<(long Id, long? Parent, int Order, bool OutOfKp)> positions, long? afterId, long? parentId)
    {
        var next = positions.Count == 0 ? 0 : checked(positions[^1].Order + 1);
        if (parentId is long parent)
        {
            var parentRow = positions.FindIndex(p => p.Id == parent);
            if (parentRow < 0 || positions[parentRow].Parent is not null || positions[parentRow].OutOfKp)
                return (0, "Родительская позиция изменилась.");
            next = checked(positions.Where(p => p.Id == parent || p.Parent == parent).Last().Order + 1);
        }
        else if (afterId is long anchor)
        {
            var at = positions.FindIndex(p => p.Id == anchor);
            if (at < 0) return (0, "Позиция вставки уже отсутствует.");
            var root = positions[at].Parent ?? anchor;
            next = checked(positions.Where(p => p.Id == root || p.Parent == root).Last().Order + 1);
        }
        return (next, null);
    }
}
