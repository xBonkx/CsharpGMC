using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Extra purchases are procurement records, never priced estimate rows until moved to a dop.</summary>
public static partial class SqlServerProcurement
{
    public sealed record ExtraResult(bool Saved, long? Id, string? Error, string Revision)
    {
        internal long? CreatedSystemId { get; init; }
        internal long? CreatedProcurementId { get; init; }
        public static ExtraResult Fail(string message, string revision) => new(false, null, message, revision);
    }

    public static string? ValidateExtra(string? name, string? unit, decimal qty, decimal? cost = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 255)
            return "Название дополнительной закупки должно содержать 1–255 символов.";
        if (string.IsNullOrWhiteSpace(unit) || unit.Trim().Length > 32)
            return "Единица измерения должна содержать 1–32 символа.";
        if (qty <= 0m || qty > 1_000_000_000m || decimal.Round(qty, 6) != qty)
            return "Количество должно быть положительным (точность до 6 знаков).";
        if (cost is < 0m or > 1_000_000_000m)
            return "Закупочная цена должна быть неотрицательной.";
        return null;
    }

    /// <summary>
    /// Python add_out_of_kp. One transaction creates optional "Вне КП" system, position,
    /// optional procurement cost, log and revision. Does not affect KP or signed KS totals.
    /// </summary>
    public static ExtraResult AddExtra(string connectionString, int contractId, long? targetSystemId,
        string name, string unit, decimal qty, decimal? purchaseCost, string expectedRevision)
    {
        var validation = ValidateExtra(name, unit, qty, purchaseCost);
        if (validation is not null) return ExtraResult.Fail(validation, expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return ExtraResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (!string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return ExtraResult.Fail("Данные изменены. Обновите закупки.", rev);
        var applied = ApplyAddExtra(conn, tx, contractId, targetSystemId, name, unit, qty, purchaseCost);
        if (!applied.Saved) return applied with { Revision = rev };
        var next = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return applied with { Revision = next };
    }

    // One business implementation for the legacy and scoped transaction owner.
    // The operation marker is written atomically with the created row.
    private static ExtraResult ApplyAddExtra(SqlConnection conn, SqlTransaction tx, int contractId,
        long? targetSystemId, string name, string unit, decimal qty, decimal? purchaseCost, Guid? operation = null)
    {
        if (!ReferenceEquals(tx.Connection, conn)) throw new InvalidOperationException("Требуется активная транзакция.");
        var objectId = 0L;
        using (var contract = new SqlCommand(
            "SELECT c.object_id,c.locked FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE c.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            contract.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var reader = contract.ExecuteReader();
            if (!reader.Read()) return ExtraResult.Fail("Договор не найден.", "");
            objectId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            if (Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture))
                return ExtraResult.Fail("Подписанный документ заблокирован.", "");
        }
        var systemId = targetSystemId ?? 0L;
        if (systemId == 0)
        {
            using var find = new SqlCommand(
                "SELECT TOP(1) id FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) " +
                "WHERE contract_id=@id AND " + DefaultExtraSystemNameSql + " ORDER BY id", conn, tx);
            find.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            var value = find.ExecuteScalar();
            if (value is not null and not DBNull)
                systemId = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            else
            {
                using var create = new SqlCommand(
                    "SET NOCOUNT ON; DECLARE @created TABLE(id bigint NOT NULL); " +
                    "INSERT dbo.systems (contract_id,name,[order],parent_id,smr_amount,heading,source_num,stage_sys_src) " +
                    "OUTPUT INSERTED.id INTO @created VALUES (@id,N'Вне КП'," +
                    "(SELECT COALESCE(MAX([order]),-1)+1 FROM dbo.systems WHERE contract_id=@id)," +
                    "NULL,NULL,N'',N'',NULL); SELECT id FROM @created;", conn, tx);
                create.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
                systemId = ReadExtraInsertedId(create);
            }
        }
        using (var scope = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) WHERE id=@sys AND contract_id=@contract", conn, tx))
        {
            scope.Parameters.Add("@sys", SqlDbType.BigInt).Value = systemId;
            scope.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            if (SqlInteger.RequireInt64(scope.ExecuteScalar()) != 1)
                return ExtraResult.Fail("Выбранная система не принадлежит договору.", "");
        }
        long id;
        using (var insert = new SqlCommand(
            "SET NOCOUNT ON; DECLARE @created TABLE(id bigint NOT NULL); " +
            "INSERT dbo.positions (system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price," +
            "purchase_price,note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual," +
            "work_price,cost_note,cost_color,work_sell,work_cost) " +
            "OUTPUT INSERTED.id INTO @created VALUES (@system,NULL,NULL,N'',N'',@name,@unit,@qty,0," +
            "NULL,N'',N'',NULL,(SELECT COALESCE(MAX([order]),-1)+1 FROM dbo.positions WHERE system_id=@system)," +
            "1,N'',NULL,NULL,NULL,N'',N'',NULL,NULL); SELECT id FROM @created;", conn, tx))
        {
            insert.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
            insert.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name.Trim();
            insert.Parameters.Add("@unit", SqlDbType.NVarChar, 32).Value = unit.Trim();
            insert.Parameters.Add("@qty", SqlDbType.Float).Value = (double)qty;
            id = ReadExtraInsertedId(insert);
        }
        long? procurementId = null;
        if (purchaseCost is not null)
        {
            var captureId = operation.HasValue;
            using var cost = new SqlCommand(
                (captureId ? "SET NOCOUNT ON; DECLARE @created TABLE(id bigint NOT NULL); " : "") +
                "INSERT dbo.procurement (position_id,supplier_id,stage,order_ref,invoice_ref,cost_price," +
                "due_date,replacement,note,direct_to_site,source,updated_at,updated_by,responsible,buy_name) " +
                (captureId ? "OUTPUT INSERTED.id INTO @created " : "") +
                "VALUES (@id,NULL,N'',N'',N'',@cost,NULL,N'',N'',0,N'buy',SYSDATETIME(),@user,N'',@name)" +
                (captureId ? "; SELECT id FROM @created;" : ""), conn, tx);
            cost.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cost.Parameters.Add("@cost", SqlDbType.Float).Value = (double)purchaseCost.Value;
            cost.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name.Trim();
            cost.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            if (captureId) procurementId = ReadExtraInsertedId(cost);
            else if (SqlDmlCount.Execute(cost) != 1)
                throw new DBConcurrencyException("Закупочная строка не создана.");
        }
        using (var log = new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (SYSDATETIME(),@user,N'position',@id,N'create',@details,@contract,@object)", conn, tx))
        {
            log.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            // The owned receipt's desired value is predeclared, so the generated
            // keys travel in the same transactional operation-tagged audit row.
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = "вне КП: " + name.Trim() +
                (procurementId is long pk ? FormattableString.Invariant($" [S-01-PAIR:{id}:{systemId}:{pk}]") : "") +
                (operation is Guid op ? SqlActLifecycleCommand.CreationMarker(op) : "");
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Запись журнала создания не подтверждена.");
        }
        return new ExtraResult(true, id, null, "") { CreatedSystemId = systemId, CreatedProcurementId = procurementId };
    }

    // OUTPUT INTO must yield exactly one positive bigint ID, not a scalar
    // supplied by an earlier trigger result set.
    internal static long ReadExtraInsertedId(System.Data.Common.DbDataReader reader)
    {
        if (reader.FieldCount != 1 || reader.GetName(0) != "id" ||
            reader.GetFieldType(0) != typeof(long) || !reader.Read() || reader.IsDBNull(0))
            throw new DBConcurrencyException("Не подтверждён ID дополнительной закупки.");
        var id = reader.GetInt64(0);
        if (id <= 0 || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("Неоднозначный ID дополнительной закупки.");
        return id;
    }

    private static long ReadExtraInsertedId(SqlCommand command)
    {
        using var reader = command.ExecuteReader();
        return ReadExtraInsertedId(reader);
    }

    /// <summary>Change only an existing out-of-KP row, without changing client selling price.</summary>
    public static SqlServerDatabase.SaveResult EditExtra(
        string connectionString, int contractId, long positionId,
        string name, string unit, decimal qty, string expectedRevision)
    {
        var validation = ValidateExtra(name, unit, qty);
        if (validation is not null) return SqlServerDatabase.SaveResult.Fail(validation, expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (!string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return SqlServerDatabase.SaveResult.Fail("Данные изменены. Обновите закупки.", rev);
        if (!ApplyEditExtra(conn, tx, contractId, positionId, name.Trim(), unit.Trim(), (double)qty,
            qty.ToString("0.######", CultureInfo.InvariantCulture)))
            return SqlServerDatabase.SaveResult.Fail("Докупленная позиция не найдена, участвует в КС или документ заблокирован.", rev);
        var next = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, next);
    }

    // Same eligibility predicates and audit for both transaction owners.
    // The scoped caller freezes and compares native originals first.
    private static bool ApplyEditExtra(SqlConnection conn, SqlTransaction tx, int contractId, long positionId,
        string name, string unit, double qty, string auditQuantity, IReadOnlySet<string>? changedFields = null)
    {
        if (!ReferenceEquals(tx.Connection, conn)) throw new InvalidOperationException("Требуется активная транзакция.");
        var fields = new[] { "name", "unit", "qty" };
        if (changedFields is not null && (changedFields.Count == 0 || changedFields.Any(f => !fields.Contains(f))))
            throw new ArgumentException("Некорректный состав изменения закупки.");
        var assignments = string.Join(",", fields.Where(f => changedFields is null || changedFields.Contains(f))
            .Select(f => f + "=@" + f));
        using (var cmd = new SqlCommand(
            "UPDATE p SET " + assignments + " FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=sy.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE p.id=@id AND sy.contract_id=@contract AND p.out_of_kp=1 AND p.parent_id IS NULL AND c.locked=0 " +
            "AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0 " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=p.id) " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a JOIN dbo.positions ch ON ch.id=a.position_id WHERE ch.parent_id=p.id)", conn, tx))
        {
            cmd.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name;
            cmd.Parameters.Add("@unit", SqlDbType.NVarChar, 32).Value = unit;
            cmd.Parameters.Add("@qty", SqlDbType.Float).Value = qty;
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            if (SqlDmlCount.Execute(cmd) != 1) return false;
        }
        using (var log = new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (SYSDATETIME(),@user,N'position',@id,N'update',@details,@contract)", conn, tx))
        {
            log.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                "вне КП: " + name + ", " + auditQuantity;
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Запись журнала изменения не подтверждена.");
        }
        return true;
    }

    /// <summary>Single-row compatibility entrypoint shares the strict atomic bulk checks.</summary>
    public static SqlServerDatabase.SaveResult DeleteExtra(
        string connectionString, int contractId, long positionId, string expectedRevision) =>
        DeleteExtras(connectionString, contractId, new[] { positionId }, expectedRevision);

    /// <summary>
    /// Python dop_from_extras: move all out-of-KP ROOT positions (and children) to a
    /// new supplementary agreement in ONE transaction. Position IDs, movements,
    /// procurement, shipment links and history are retained.
    /// </summary>
    public static ExtraResult CreateDopFromExtras(
        string connectionString, int sourceContractId, string expectedRevision, IReadOnlyList<long>? expectedRoots = null)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return ExtraResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (!string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return ExtraResult.Fail("Данные изменены. Обновите закупки.", rev);
        var applied = ApplyCreateDopFromExtras(conn, tx, sourceContractId, expectedRoots, out var owner, out var movedRoots);
        if (!applied.Saved) return applied with { Revision = rev };
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        // Verify after the last write, including any effects of revision-update triggers.
        VerifyExtraTransferRoots(conn, tx, sourceContractId, applied.Id!.Value, owner, movedRoots);
        tx.Commit();
        return applied with { Revision = updated };
    }

    private readonly record struct ExtraTransferRoot(long SystemId, int Order, double Price);

    // Keep the existing business move independent of revision ownership.
    // The full linked graph still requires a serializable transaction until
    // the scoped lifecycle adapter proves its exact cross-document fences.
    private static ExtraResult ApplyCreateDopFromExtras(SqlConnection conn, SqlTransaction tx,
        int sourceContractId, IReadOnlyList<long>? expectedRoots,
        out long objectId, out Dictionary<long, ExtraTransferRoot> movedRoots)
    {
        objectId = 0;
        movedRoots = new();
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("Перенос докупленного требует активной Serializable-транзакции.");

        long? companyId;
        decimal vat;
        string form;
        using (var source = new SqlCommand(
            "SELECT c.object_id,c.kind,c.company_id,c.vat_rate,ISNULL(c.form,N''),c.locked " +
            "FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE c.id=@contract AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            source.Parameters.Add("@contract", SqlDbType.BigInt).Value = sourceContractId;
            using var reader = source.ExecuteReader();
            if (!reader.Read()) return ExtraResult.Fail("Договор не найден.", "");
            objectId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            var kind = reader.GetString(1);
            if (kind is not ("main" or "kp"))
                return ExtraResult.Fail("Допсоглашение создаётся только из основного договора или КП.", "");
            companyId = reader.IsDBNull(2) ? null :
                Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture);
            vat = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture);
            form = reader.GetString(4);
            if (Convert.ToBoolean(reader.GetValue(5), CultureInfo.InvariantCulture))
                return ExtraResult.Fail("Подписанный документ нельзя изменять: перенос отменён.", "");
        }
        var roots = new List<(long Id, long SystemId, string System, long? CatalogId, bool BadHierarchy, bool HasAct)>();
        using (var select = new SqlCommand(
            "SELECT TOP(2501) p.id,p.system_id,sy.name,p.catalog_item_id, " +
            "CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.positions ch WITH (UPDLOCK,HOLDLOCK) " +
            "WHERE ch.parent_id=p.id AND (ch.system_id<>p.system_id OR " +
            "EXISTS(SELECT 1 FROM dbo.positions g WHERE g.parent_id=ch.id))) THEN 1 ELSE 0 END AS bit), " +
            "CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id OR " +
            "al.position_id IN (SELECT id FROM dbo.positions WHERE parent_id=p.id)) THEN 1 ELSE 0 END AS bit) " +
            "FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@contract AND p.out_of_kp=1 AND p.parent_id IS NULL " +
            "ORDER BY sy.[order],sy.id,p.[order],p.id", conn, tx))
        {
            select.Parameters.Add("@contract", SqlDbType.BigInt).Value = sourceContractId;
            using var reader = select.ExecuteReader();
            while (reader.Read())
                roots.Add((
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
                    reader.GetBoolean(4), reader.GetBoolean(5)));
        }
        if (expectedRoots is not null && !roots.Select(root => root.Id).OrderBy(id => id)
            .SequenceEqual(expectedRoots.OrderBy(id => id)))
            return ExtraResult.Fail("Состав докупленного изменился. Обновите подтверждение.", "");
        if (roots.Count == 0) return ExtraResult.Fail("Вне КП нет докупленных позиций для ДС.", "");
        if (roots.Count > 2500) return ExtraResult.Fail("Слишком много дополнительных позиций.", "");

        // Validate the same complete hierarchy and act exclusions before
        // creating the destination, without two SQL commands per root.
        foreach (var root in roots)
        {
            if (root.BadHierarchy)
                return ExtraResult.Fail("Некорректная иерархия комплектующих; перенос отменён.", "");
            if (root.HasAct)
                return ExtraResult.Fail("Докупленная позиция участвует в КС-2; перенос отменён.", "");
        }

        long dopId;
        using (var insert = new SqlCommand(
            @"SET NOCOUNT ON; DECLARE @created TABLE(id bigint NOT NULL);
              INSERT dbo.contracts
              (object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,
               transport_amount,source_file,source_sheet,[order],created_at,
               company_id,base_contract_id,smr_mode,smr_percent,note,kp_phase,
               stage_rest,form,m2_mode,pnr_amount,transport_note,locked,locked_by)
              OUTPUT INSERTED.id INTO @created
              VALUES (@obj,N'dop',N'докупленное',N'',N'',N'',@vat,0,
                      0,N'',N'',(SELECT COALESCE(MAX([order]),0)+1 FROM dbo.contracts WHERE object_id=@obj),
                      SYSDATETIME(),@company,@base,N'sum',0,N'',N'',0,@form,N'',0,N'',0,N''); SELECT id FROM @created;", conn, tx))
        {
            insert.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            insert.Parameters.Add("@vat", SqlDbType.Float).Value = (double)vat;
            insert.Parameters.Add("@company", SqlDbType.BigInt).Value =
                companyId is null ? DBNull.Value : companyId.Value;
            insert.Parameters.Add("@base", SqlDbType.BigInt).Value = sourceContractId;
            insert.Parameters.Add("@form", SqlDbType.NVarChar, 32).Value = form;
            dopId = SqlInteger.RequireInt64(insert.ExecuteScalar());
            SqlServerAgreements.AttachNewDocument(conn, tx, dopId);
        }
        var destinations = new Dictionary<string, long>(StringComparer.Ordinal);
        var order = new Dictionary<long, int>();
        foreach (var extra in roots)
        {
            var name = extra.System == "Вне КП" ? "Дополнительно" : extra.System;
            if (!destinations.TryGetValue(name, out var destination))
            {
                using var add = new SqlCommand(
                    "SET NOCOUNT ON; DECLARE @created TABLE(id bigint NOT NULL); " +
                    "INSERT dbo.systems " +
                    "(contract_id,name,[order],parent_id,smr_amount,heading,source_num,stage_sys_src) " +
                    "OUTPUT INSERTED.id INTO @created VALUES (@contract,@name,@ord,NULL,NULL,N'',N'',NULL); " +
                    "SELECT id FROM @created;", conn, tx);
                add.Parameters.Add("@contract", SqlDbType.BigInt).Value = dopId;
                add.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name;
                add.Parameters.Add("@ord", SqlDbType.Int).Value = destinations.Count;
                destination = SqlInteger.RequireInt64(add.ExecuteScalar());
                destinations.Add(name, destination);
                order.Add(destination, 0);
            }
            decimal price = 0m;
            if (extra.CatalogId is long item)
            {
                using var catalog = new SqlCommand(
                    "SELECT TOP(1) price FROM dbo.price_history " +
                    "WHERE item_id=@item AND price>0 ORDER BY created_at DESC,id DESC", conn, tx);
                catalog.Parameters.Add("@item", SqlDbType.BigInt).Value = item;
                var found = catalog.ExecuteScalar();
                if (found is not null and not DBNull)
                    price = Convert.ToDecimal(found, CultureInfo.InvariantCulture);
            }
            if (price == 0m)
            {
                using var cost = new SqlCommand(
                    "SELECT COALESCE(pr.cost_price,p.purchase_price,0) " +
                    "FROM dbo.positions p LEFT JOIN dbo.procurement pr ON pr.position_id=p.id " +
                    "WHERE p.id=@id", conn, tx);
                cost.Parameters.Add("@id", SqlDbType.BigInt).Value = extra.Id;
                price = Convert.ToDecimal(cost.ExecuteScalar() ?? 0m, CultureInfo.InvariantCulture);
            }
            // Preserve child order and parent relationship. Do not recreate position IDs:
            // movements, supplier progress and shipment_lines remain attached.
            var nextOrder = order[destination];
            var moved = new ExtraTransferRoot(destination, nextOrder, (double)price);
            using (var relocate = new SqlCommand(
                "UPDATE dbo.positions SET system_id=@target,out_of_kp=0,price=@price,[order]=@ord " +
                "WHERE id=@id AND system_id=@source AND out_of_kp=1 AND parent_id IS NULL", conn, tx))
            {
                relocate.Parameters.Add("@target", SqlDbType.BigInt).Value = destination;
                relocate.Parameters.Add("@price", SqlDbType.Float).Value = moved.Price;
                relocate.Parameters.Add("@ord", SqlDbType.Int).Value = nextOrder++;
                relocate.Parameters.Add("@id", SqlDbType.BigInt).Value = extra.Id;
                relocate.Parameters.Add("@source", SqlDbType.BigInt).Value = extra.SystemId;
                if (SqlDmlCount.Execute(relocate) != 1)
                    throw new DBConcurrencyException("Дополнительная позиция изменилась.");
            }
            movedRoots.Add(extra.Id, moved);
            using (var children = new SqlCommand(
                "SELECT id FROM dbo.positions WITH (UPDLOCK,HOLDLOCK) WHERE parent_id=@root AND system_id=@source ORDER BY [order],id", conn, tx))
            {
                children.Parameters.Add("@root", SqlDbType.BigInt).Value = extra.Id;
                children.Parameters.Add("@source", SqlDbType.BigInt).Value = extra.SystemId;
                var ids = new List<long>();
                using (var reader = children.ExecuteReader())
                    while (reader.Read())
                        ids.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
                foreach (var id in ids)
                {
                    using var move = new SqlCommand(
                        "UPDATE dbo.positions SET system_id=@destination,[order]=@ord " +
                        "WHERE id=@id AND parent_id=@parent AND system_id=@source", conn, tx);
                    move.Parameters.Add("@destination", SqlDbType.BigInt).Value = destination;
                    move.Parameters.Add("@ord", SqlDbType.Int).Value = nextOrder++;
                    move.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                    move.Parameters.Add("@parent", SqlDbType.BigInt).Value = extra.Id;
                    move.Parameters.Add("@source", SqlDbType.BigInt).Value = extra.SystemId;
                    if (SqlDmlCount.Execute(move) != 1)
                        throw new DBConcurrencyException("Комплектующая изменилась.");
                }
            }
            order[destination] = nextOrder;
        }
        using (var log = new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (SYSDATETIME(),@user,N'contract',@id,N'create',@details,@id,@object)", conn, tx))
        {
            log.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = dopId;
            log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                $"ДС из докупленного: {roots.Count} позиций из договора {sourceContractId}";
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Запись журнала переноса не подтверждена.");
        }
        return new ExtraResult(true, dopId, null, "");
    }

    // Only the planned roots (at most 2500) and the two contract PKs.
    // This is not a proof of unchanged dependent history.
    private static void VerifyExtraTransferRoots(SqlConnection conn, SqlTransaction tx, int sourceId,
        long destinationId, long objectId, IReadOnlyDictionary<long, ExtraTransferRoot> roots)
    {
        using var command = new SqlCommand(
            "SELECT src.object_id,dst.object_id,dst.base_contract_id,dst.kind " +
            "FROM dbo.contracts src CROSS JOIN dbo.contracts dst WHERE src.id=@source AND dst.id=@destination; " +
            "SELECT p.id,p.system_id,sy.contract_id,p.parent_id,CONVERT(int,p.out_of_kp),p.[order],p.price " +
            "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE p.id IN (" + ExtraIdList(roots.Keys) + ");", conn, tx);
        command.Parameters.Add("@source", SqlDbType.BigInt).Value = sourceId;
        command.Parameters.Add("@destination", SqlDbType.BigInt).Value = destinationId;
        using var reader = command.ExecuteReader();
        if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != objectId ||
            SqlInteger.ReadInt64(reader, 1) != objectId || reader.IsDBNull(2) ||
            SqlInteger.ReadInt64(reader, 2) != sourceId || reader.IsDBNull(3) ||
            !string.Equals(reader.GetString(3), "dop", StringComparison.Ordinal) ||
            reader.Read() || !reader.NextResult())
            throw new DBConcurrencyException("Принадлежность созданного допсоглашения не подтверждена.");

        var seen = new HashSet<long>();
        while (reader.Read())
        {
            var id = SqlInteger.ReadInt64(reader, 0);
            if (!roots.TryGetValue(id, out var expected) || !seen.Add(id) ||
                SqlInteger.ReadInt64(reader, 1) != expected.SystemId ||
                SqlInteger.ReadInt64(reader, 2) != destinationId ||
                !reader.IsDBNull(3) || reader.IsDBNull(4) || reader.GetInt32(4) != 0 ||
                reader.IsDBNull(5) || SqlInteger.ReadInt64(reader, 5) != expected.Order ||
                reader.IsDBNull(6) || BitConverter.DoubleToInt64Bits(reader.GetDouble(6)) !=
                    BitConverter.DoubleToInt64Bits(expected.Price))
                throw new DBConcurrencyException("Точный результат переноса докупленной позиции не подтверждён.");
        }
        if (seen.Count != roots.Count || reader.NextResult())
            throw new DBConcurrencyException("Состав перенесённых докупленных позиций не подтверждён.");
    }

}
