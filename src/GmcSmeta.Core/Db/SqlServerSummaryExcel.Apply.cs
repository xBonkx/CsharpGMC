using System.Data;
using System.Data.Common;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerSummaryExcel
{
    public sealed record ApplyResult(int Changed, string Revision, UndoSnapshot Before, UndoSnapshot After);

    /// <summary>Reproduce the full preview with raw persisted inputs under one
    /// serializable transaction; every accepted edit succeeds or all roll back.
    /// No automatic retry after a failed/unknown commit.</summary>
    public static ApplyResult Apply(string connectionString, int contractId,
        SummaryRoundTrip.ReadResult file, SummaryRoundTripPlan.Preview expected)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        if (!builder.InitialCatalog.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Импорт разрешён только в GmcSmetaPilot_*.");
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (contractId <= 0 || expected.Identity.ContractId != contractId ||
            !SummaryRoundTripPlan.SameDocument(expected.Identity, file.Document) ||
            string.IsNullOrWhiteSpace(expected.Revision))
            throw new InvalidOperationException("Неверный документ или ревизия импорта.");

        using var conn = SqlServerDatabase.Open(connectionString);
        if (!conn.Database.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Открыта не тестовая база.");
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var revision = SqlServerDatabase.LockRevision(conn, tx);
        if (string.IsNullOrWhiteSpace(revision) || revision != expected.Revision)
            throw new DBConcurrencyException("Данные изменились после предпросмотра.");

        var snapshot = ReadWriteInputs(conn, tx, contractId, revision);
        var current = SummaryRoundTripPlan.Build(snapshot, file);
        var edits = SummaryRoundTripPlan.Confirm(expected, current);
        var beforeUndo = SqlServerUndo.Snapshot(conn, tx, contractId)
            ?? throw new DBConcurrencyException("Не удалось снять состояние до импорта.");
        var linkedPrices = new List<long>();
        var changed = 0;
        // Quantity and identity first, supplier after any accepted rename.
        // The entire set was checked against the same pre-write snapshot.
        foreach (var edit in edits.OrderBy(e => e.Field switch
                 { "name" => 0, "unit" => 1, "qty" => 2, "supplier" => 4, _ => 3 }))
        {
            if (edit.PositionId is not long id)
            {
                WriteTransport(conn, tx, contractId, edit);
                changed++;
                continue;
            }
            if (edit.Field == "supplier")
            {
                WriteSupplier(conn, tx, id, (string)edit.New!);
                changed++;
                continue;
            }
            if (edit.Field is "work_cost" or "work_sell")
            {
                using var update = new SqlCommand(
                    $"UPDATE dbo.positions SET [{edit.Field}]=@value WHERE id=@id", conn, tx);
                BindNumber(update, (decimal?)edit.New);
                update.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                RequireOne(update.ExecuteNonQuery());
                changed++;
                continue;
            }
            if (edit.Field is not ("name" or "unit" or "qty" or "price" or "purchase_price"))
                throw new InvalidDataException("Недопустимое поле импорта.");
            var input = edit.New switch
            {
                decimal n => n.ToString(CultureInfo.InvariantCulture),
                string s => s,
                null => "",
                _ => throw new InvalidDataException("Недопустимое значение.")
            };
            var error = SqlServerDatabase.ValidateCellInput(edit.Field, input,
                out var numeric, out var trimmed, out var value);
            if (error is not null) throw new InvalidDataException(error);
            if (numeric && !Equals(value, edit.New))
                throw new InvalidDataException("Число нельзя сохранить без изменения точности.");
            var saved = SqlServerDatabase.SaveCellCore(conn, tx, id, contractId, edit.Field,
                input, numeric, trimmed, value, revision, out var rowChanged, linkedPrices);
            if (!saved.Saved) throw new InvalidOperationException(saved.Error ?? "Изменение не сохранено.");
            if (!rowChanged) throw new DBConcurrencyException("Изменение больше не соответствует предпросмотру.");
            changed++;
        }
        SqlServerStages.RefreshLinkedPrices(conn, tx, contractId, linkedPrices);

        // Independent readback under the same lock catches side effects (e.g.
        // dependent area recalculation) and provider conversion before commit.
        var after = ReadWriteInputs(conn, tx, contractId, revision);
        var afterPlan = SummaryRoundTripPlan.Build(after, file);
        var accepted = edits.Select(e => (e.PositionId, e.Field)).ToHashSet();
        if (afterPlan.Changes.Any(c => accepted.Contains((c.Edit.PositionId, c.Edit.Field)) &&
            c.Status != SummaryRoundTripPlan.Status.AlreadyApplied))
            throw new DBConcurrencyException("Контрольное чтение не подтверждает импорт.");

        using (var log = new SqlCommand("""
            INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id)
            VALUES (SYSDATETIME(),@user,N'contract',@id,N'update',@details,@id,@object)
            """, conn, tx))
        {
            log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            log.Parameters.Add("@object", SqlDbType.BigInt).Value = snapshot.Document.Identity.ObjectId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = $"Сводная из Excel: {changed} полей";
            RequireOne(log.ExecuteNonQuery());
        }
        var afterUndo = SqlServerUndo.Snapshot(conn, tx, contractId)
            ?? throw new DBConcurrencyException("Не удалось снять состояние после импорта.");
        var committed = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new(changed, committed, beforeUndo, afterUndo);
    }

    private static void BindNumber(SqlCommand command, decimal? value) =>
        command.Parameters.Add("@value", SqlDbType.Float).Value =
            value is null ? DBNull.Value : (object)(double)value.Value;

    private static void RequireOne(int affected)
    {
        if (affected != 1) throw new DBConcurrencyException("Не совпало число изменённых строк. Импорт отменён.");
    }

    private static void WriteTransport(SqlConnection conn, SqlTransaction tx, int contractId,
        SummaryRoundTrip.Edit edit)
    {
        var sql = edit.Field switch
        {
            "transport_cost" => "UPDATE dbo.contracts SET transport_cost=@value,transport_note=N'' WHERE id=@id",
            "transport_amount" => "UPDATE dbo.contracts SET transport_amount=@value WHERE id=@id",
            _ => throw new InvalidDataException("Недопустимое поле транспорта.")
        };
        using var command = new SqlCommand(sql, conn, tx);
        BindNumber(command, (decimal?)edit.New);
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        RequireOne(command.ExecuteNonQuery());
    }

    private static void WriteSupplier(SqlConnection conn, SqlTransaction tx, long id, string name)
    {
        long? supplierId = null;
        if (name.Length != 0)
        {
            using (var find = new SqlCommand(
                "SELECT id FROM dbo.suppliers WITH(UPDLOCK,HOLDLOCK) WHERE name=@name ORDER BY id", conn, tx))
            {
                find.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name;
                using var r = find.ExecuteReader();
                if (r.Read())
                {
                    supplierId = SqlInteger.ReadInt64(r, 0);
                    if (r.Read()) throw new DBConcurrencyException("Неоднозначный поставщик.");
                }
            }
            if (supplierId is null)
            {
                using var create = new SqlCommand(
                    "INSERT dbo.suppliers(name,note) OUTPUT inserted.id VALUES(@name,N'')", conn, tx);
                create.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name;
                supplierId = SqlInteger.RequireInt64(create.ExecuteScalar());
            }
        }
        long? procurement = null;
        using (var read = new SqlCommand(
            "SELECT id FROM dbo.procurement WITH(UPDLOCK,HOLDLOCK) WHERE position_id=@id", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var r = read.ExecuteReader();
            if (r.Read())
            {
                procurement = SqlInteger.ReadInt64(r, 0);
                if (r.Read()) throw new DBConcurrencyException("Повторная строка закупки.");
            }
        }
        using var command = new SqlCommand(procurement is null ? """
            INSERT dbo.procurement(position_id,supplier_id,source,stage,order_ref,invoice_ref,
              responsible,replacement,direct_to_site,note,buy_name,updated_at,updated_by)
            SELECT id,@supplier,COALESCE(@source,N'buy'),N'plan',N'',N'',N'',N'',0,N'',name,SYSDATETIME(),@user
            FROM dbo.positions WHERE id=@id
            """ : """
            UPDATE dbo.procurement SET supplier_id=@supplier,source=COALESCE(@source,source),
                updated_at=SYSDATETIME(),updated_by=@user WHERE id=@proc AND position_id=@id
            """, conn, tx);
        command.Parameters.Add("@supplier", SqlDbType.BigInt).Value = supplierId is long s ? s : DBNull.Value;
        command.Parameters.Add("@source", SqlDbType.NVarChar, 16).Value = name.Length == 0 ? DBNull.Value :
            name.StartsWith("цех", StringComparison.OrdinalIgnoreCase) ? "shop" : "buy";
        command.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        command.Parameters.Add("@proc", SqlDbType.BigInt).Value = procurement is long p ? p : DBNull.Value;
        RequireOne(command.ExecuteNonQuery());
    }

    private static SummaryRoundTripPlan.Snapshot ReadWriteInputs(SqlConnection conn, SqlTransaction? tx,
        int contractId, string revision, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var hint = tx is null || tx.IsolationLevel == IsolationLevel.Snapshot ? "" : "WITH(UPDLOCK,HOLDLOCK)";
        SummaryRoundTripPlan.Document document;
        using (var command = new SqlCommand($"""
            SELECT c.id,c.object_id,c.created_at,o.name,c.name,c.locked,o.archived,c.stage_of,c.stage_rest,
                   c.transport_cost,c.transport_amount,
                   CASE WHEN EXISTS (SELECT 1 FROM dbo.contracts st WHERE st.stage_of=c.id
                     AND st.stage_sum IS NOT NULL AND ISNULL(st.stage_rest,0)=0) THEN 1 ELSE 0 END
            FROM dbo.contracts c {hint} JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id
            """, conn, tx))
        {
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var registration = SqlReadCancellation.Register(command, token);
            using var r = SqlReadCancellation.ExecuteReader(command, token);
            if (!r.Read()) throw new DBConcurrencyException("Документ недоступен.");
            document = new(new(SqlInteger.ReadInt64(r, 0), SqlInteger.ReadInt64(r, 1),
                    r.GetDateTime(2).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture)),
                Text(r, 3) + " · " + Text(r, 4), Flag(r, 5), Flag(r, 6), !r.IsDBNull(7), Flag(r, 8),
                Flag(r, 11), Raw(r, 9), Raw(r, 10) ?? 0m);
            if (r.Read()) throw new DBConcurrencyException("Повторный документ.");
        }
        var rows = new List<CostSummaryRow>();
        var systems = new Dictionary<long, string>();
        var dependencies = new Dictionary<long, SummaryRoundTripPlan.Dependencies>();
        using (var command = new SqlCommand($"""
            SELECT p.id,p.system_id,sy.name,p.name,p.unit,p.qty,p.price,p.purchase_price,
                   p.work_cost,p.work_sell,sup.name,
              CASE WHEN EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
                OR EXISTS(SELECT 1 FROM dbo.positions st WHERE st.stage_src=p.id) THEN 1 ELSE 0 END,
              CASE WHEN EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id) THEN 1 ELSE 0 END
            FROM dbo.positions p {hint}
            JOIN dbo.systems sy ON sy.id=p.system_id
            LEFT JOIN dbo.procurement pr ON pr.position_id=p.id
            LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id
            WHERE sy.contract_id=@id AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0
            """, conn, tx))
        {
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var registration = SqlReadCancellation.Register(command, token);
            using var r = SqlReadCancellation.ExecuteReader(command, token);
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = SqlInteger.ReadInt64(r, 0);
                var system = SqlInteger.ReadInt64(r, 1);
                var name = Text(r, 3);
                systems[system] = Text(r, 2);
                var children = Flag(r, 12);
                dependencies.Add(id, new(Flag(r, 11), children));
                rows.Add(new(id, system, name, Text(r, 4), Raw(r, 5) ?? 0m, Text(r, 10),
                    0m, 0m, 0m, 0m, false, false, false, false, null, Raw(r, 6) ?? 0m,
                    Raw(r, 8), Raw(r, 9), false, Raw(r, 7), children, EstimateStatistics.IsWorkName(name)));
            }
        }
        // Only input values/identity/dependencies are used by the pure planner.
        // These are not financial totals and must never be shown/exported.
        return new(document, new(systems.Select(s => (s.Key, s.Value, false)).ToArray(),
            rows, [], [], 0m), dependencies, revision);
    }

    private static string Text(DbDataReader reader, int index) => reader.IsDBNull(index) ? "" : reader.GetString(index);
    private static bool Flag(DbDataReader reader, int index) => !reader.IsDBNull(index) &&
        Convert.ToBoolean(reader.GetValue(index), CultureInfo.InvariantCulture);
    private static decimal? Raw(DbDataReader reader, int index) => reader.IsDBNull(index) ? null :
        Convert.ToDecimal(reader.GetValue(index), CultureInfo.InvariantCulture);
}
