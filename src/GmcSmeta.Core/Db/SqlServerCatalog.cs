using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Команды каталога на SQL Server — перенос catalog-служебных операций builder
/// (SQLite-референс Domain/CatalogOperations.cs): переименование/слияние элемента,
/// удаление элемента и подстановка стоимости работ из каталога. Каждая операция —
/// одна транзакция Serializable с проверкой и заменой meta.rev и журналом.
/// </summary>
public static class SqlServerCatalog
{
    public sealed record MergeTarget(long Id, string Name, string Unit, long Uses);
    public sealed record MergePreview(long SourceId, string Key, string Revision, MergeTarget? Target);

    // Explicit no-target is also a confirmation: a newly appearing destination
    // must not turn a rename into a merge without the user's approval.
    public static MergePreview PreviewMerge(string connectionString, long itemId, string name, string unit,
        string expectedRevision, long expectedUses)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        ValidateMutationScope(itemId, expectedRevision, expectedUses);
        name = (name ?? "").Trim();
        unit = (unit ?? "").Trim();
        var key = Catalog.Key(name, unit);
        if (name.Length == 0 || unit.Length > 32 || key.Length > 600)
            throw new ArgumentException("Некорректное имя, единица или ключ каталога.");
        using var conn = SqlServerDatabase.Open(connectionString);
        if (SqlWriteClientAdmission.ReadLegacyRevision(conn) != expectedRevision)
            throw new DBConcurrencyException("Справочник изменился. Обновите данные.");
        var target = ReadMergeTarget(conn, null, itemId, key);
        if (SqlWriteClientAdmission.ReadLegacyRevision(conn) != expectedRevision)
            throw new DBConcurrencyException("Справочник изменился. Обновите данные.");
        return new MergePreview(itemId, key, expectedRevision, target);
    }

    private static MergeTarget? ReadMergeTarget(SqlConnection conn, SqlTransaction? tx, long itemId, string key)
    {
        var hint = tx is null ? "" : " WITH (UPDLOCK,HOLDLOCK)";
        using var cmd = new SqlCommand(
            "SELECT c.id,c.name,c.unit,(SELECT COUNT_BIG(*) FROM dbo.positions p" + hint +
            " WHERE p.catalog_item_id=c.id) FROM dbo.catalog_items c" + hint +
            " WHERE c.[key]=@key AND c.id<>@id", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 600).Value = key;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = itemId;
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var target = new MergeTarget(SqlInteger.ReadInt64(r, 0), r.GetString(1),
            r.IsDBNull(2) ? "" : r.GetString(2), SqlInteger.ReadInt64(r, 3));
        if (r.Read()) throw new DBConcurrencyException("Найдено несколько элементов назначения.");
        return target;
    }

    internal static void RequireMergePreview(MergePreview preview, long itemId, string key,
        string revision, MergeTarget? actual)
    {
        if (preview.SourceId != itemId || preview.Key != key || preview.Revision != revision ||
            preview.Target != actual)
            throw new DBConcurrencyException("Назначение объединения изменилось. Повторите подтверждение.");
    }

    /// <summary>
    /// Переименовать элемент каталога или, если такой ключ уже есть, слить позиции в него.
    /// Возвращает идентификатор результата: чужой элемент при слиянии, свой — при переименовании.
    /// </summary>
    public static long UpdateCatalogItem(string connectionString, long itemId, string name, string unit,
        string expectedRevision, long? expectedUses = null, MergePreview? preview = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        ValidateMutationScope(itemId, expectedRevision, expectedUses);
        name = (name ?? "").Trim();
        unit = (unit ?? "").Trim();
        var key = Catalog.Key(name, unit);
        if (itemId <= 0 || name.Length == 0 || unit.Length > 32 || key.Length > 600)
            throw new ArgumentException("Некорректное имя, единица или ключ каталога.");
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);

        string oldName, oldUnit;
        using (var read = new SqlCommand(
            "SELECT name,unit FROM dbo.catalog_items WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = itemId;
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new ArgumentException("Элемент каталога не найден.");
            oldName = r.GetString(0);
            oldUnit = r.IsDBNull(1) ? "" : r.GetString(1);
        }

        RequireUsageCount(conn, tx, itemId, expectedUses);

        var target = ReadMergeTarget(conn, tx, itemId, key);
        if (preview is not null) RequireMergePreview(preview, itemId, key, expectedRevision, target);

        if (target is { } mergeTarget)
        {
            var mergeInto = mergeTarget.Id;
            var otherName = mergeTarget.Name;
            CaptureCatalogLinks(conn, tx, itemId, mergeInto);
            // Preserve the source item's historic prices when merging duplicate keys.
            // FK cascading deletion would otherwise silently erase its price history.
            RedirectCatalogHistory(conn,tx,itemId,mergeInto);
            RedirectCatalogPositions(conn,tx,itemId,mergeInto,expectedUses);
            MergeRoot(conn,tx,itemId,oldName,otherName);
            SqlServerWorkspace.BumpRevision(conn, tx);
            RequireCatalogLinks(conn, tx, itemId, mergeInto);
            tx.Commit();
            return mergeInto;
        }

        if (oldName == name && oldUnit == unit) return itemId;
        RenameUnmerged(conn, tx, itemId, oldName, oldUnit, key, name, unit);
        SqlServerWorkspace.BumpRevision(conn, tx);
        RequireRenamedCatalogItem(conn, tx, itemId, key, name, unit);
        tx.Commit();
        return itemId;
    }

    internal static void RenameUnmerged(SqlConnection conn, SqlTransaction tx, long itemId, string oldName,
        string oldUnit, string key, string name, string unit)
    {
        LogCatalog(conn, tx, itemId, "update", $"«{oldName}|{oldUnit}» → «{name}|{unit}»");
        using (var update = new SqlCommand(
            "UPDATE dbo.catalog_items SET [key]=@key,name=@name,unit=@unit WHERE id=@id", conn, tx))
        {
            update.Parameters.Add("@key", SqlDbType.NVarChar, 600).Value = key;
            update.Parameters.Add("@name", SqlDbType.NVarChar, -1).Value = name;
            update.Parameters.Add("@unit", SqlDbType.NVarChar, 32).Value = unit;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = itemId;
            if (SqlDmlCount.Execute(update) != 1)
                throw new DBConcurrencyException("Элемент каталога был удалён.");
        }
    }

    /// <summary>Удалить элемент каталога: позиции просто теряют привязку (builder.delete_catalog_item).</summary>
    public static void DeleteCatalogItem(string connectionString, long itemId, string expectedRevision,
        long? expectedUses = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        ValidateMutationScope(itemId, expectedRevision, expectedUses);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);

        string name;
        using (var read = new SqlCommand(
            "SELECT name FROM dbo.catalog_items WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = itemId;
            var value = read.ExecuteScalar();
            if (value is null or DBNull) throw new ArgumentException("Элемент каталога не найден.");
            name = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }
        RequireUsageCount(conn, tx, itemId, expectedUses);
        CaptureCatalogLinks(conn, tx, itemId, null);
        using (var detach = new SqlCommand(
            "UPDATE dbo.positions SET catalog_item_id=NULL WHERE catalog_item_id=@id", conn, tx))
        {
            detach.Parameters.Add("@id", SqlDbType.BigInt).Value = itemId;
            var detached = SqlDmlCount.Execute(detach,
                "IF EXISTS (SELECT 1 FROM dbo.positions WHERE catalog_item_id=@id) THROW 51007,'Catalog positions were not detached.',1;");
            if (expectedUses is long uses && detached != uses)
                throw new DBConcurrencyException("Состав связанных позиций изменился при удалении.");
        }
        LogCatalog(conn, tx, itemId, "delete", name);
        DeleteRoot(conn, tx, itemId);
        SqlServerWorkspace.BumpRevision(conn, tx);
        RequireCatalogLinks(conn, tx, itemId, null);
        tx.Commit();
    }

    /// <summary>
    /// СМР «по позициям»: стоимость работы — сперва из первой подходящей строки текущей
    /// сметы (та же пара имя/единица), иначе из самой последней записи каталога
    /// (max id по catalog_item_id с work_price &gt; 0) — builder.fill_work_from_catalog.
    /// Формула work_price сбрасывается, строки неподписанных актов и их СМР синхронизируются.
    /// Возвращает количество обработанных строк (как счётчик Python — совпавшая цена
    /// тоже считается обработанной, но журнал не пишет).
    /// </summary>
    public static int FillWorkFromCatalog(string connectionString, long contractId, bool onlyEmpty,
        string expectedRevision) =>
        FillWorkFromCatalogWithRevision(connectionString, contractId, onlyEmpty, expectedRevision).Processed;

    public static (int Processed, int Changed, string Revision) FillWorkFromCatalogWithRevision(
        string connectionString, long contractId, bool onlyEmpty, string expectedRevision)
    {
        var result = FillWorkCore(connectionString, contractId, onlyEmpty, expectedRevision, false);
        return (result.Processed, result.Changed, result.Revision);
    }

    public sealed record FillWorkReceipt(int Processed, int Changed, string Revision,
        SqlServerDatabase.SaveResult? WriteReceipt);

    // Catalog history is a cross-document input, so retain the strict
    // original global revision. Only the Undo evidence is changed here.
    public static FillWorkReceipt FillWorkFromCatalogWithReceipt(string connectionString,
        int contractId, bool onlyEmpty, string expectedRevision) =>
        FillWorkCore(connectionString, contractId, onlyEmpty, expectedRevision, true);

    private static FillWorkReceipt FillWorkCore(string connectionString, long contractId,
        bool onlyEmpty, string expectedRevision, bool captureReceipt)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);

        var title = "";
        bool locked;
        using (var info = new SqlCommand(
            "SELECT c.name,c.locked,o.archived FROM dbo.contracts c " +
            "JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            info.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var r = info.ExecuteReader();
            if (!r.Read()) throw new ArgumentException("Документ не найден.");
            title = r.IsDBNull(0) ? "" : r.GetString(0);
            locked = Convert.ToBoolean(r.GetValue(1), CultureInfo.InvariantCulture);
            if (Convert.ToBoolean(r.GetValue(2), CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Архивный объект нельзя изменять.");
        }
        if (locked) throw new InvalidOperationException("Документ подписан.");
        EstimateMutationScope.RequireDocument(conn, tx, contractId, allowLocked: false);
        var before = captureReceipt
            ? SqlServerDatabase.ReadCellWriteBaseline(conn, tx, checked((int)contractId))
                ?? throw new DBConcurrencyException("Не прочитан исходный снимок для отмены СМР.")
            : null;

        var source = SqlCatalogFillWorkSource.Read(conn, tx, contractId, legacy: true);
        var rows = source.Rows;

        var touchedActs = new HashSet<long>();
        var written = captureReceipt ? new Dictionary<long, (double Work, string Formulas)>() : null;
        var processed = 0;
        var changed = 0;
        foreach (var choice in FillWorkRatePlan.Select(rows, source.Latest, onlyEmpty))
        {
            var row = choice.Target;
            var value = choice.Donor.Work;
            if (choice.ChangesValue)
            {
                // Формула work_price устаревает при любой записи значения (update_position).
                string? oldFormulas;
                using (var read = new SqlCommand(
                    "SELECT formulas FROM dbo.positions WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
                {
                    read.Parameters.Add("@id", SqlDbType.BigInt).Value = row.Id;
                    oldFormulas = Convert.ToString(read.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                var nextFormulas = FillWorkRatePlan.RemoveWorkFormula(oldFormulas);
                WriteFillWorkRow(conn, tx, contractId, row, value, nextFormulas);
                using (var acts = new SqlCommand(
                    "UPDATE dbo.act_lines SET work_price=@v WHERE position_id=@id " +
                    "AND act_id IN (SELECT id FROM dbo.acts WHERE signed=0 AND contract_id=@contract)", conn, tx))
                {
                    acts.Parameters.Add("@v", SqlDbType.Float).Value = value;
                    acts.Parameters.Add("@id", SqlDbType.BigInt).Value = row.Id;
                    acts.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
                    acts.ExecuteNonQuery();
                }
                foreach (var actId in SqlServerDatabase.TouchedUnsignedActs(conn, tx, row.Id, contractId))
                    touchedActs.Add(actId);
                LogFillWork(conn, tx, contractId, title, row, value);
                written?.Add(row.Id, (value, nextFormulas));
                changed++;
            }
            // builder.fill_work_from_catalog увеличивает счётчик даже при совпавшей цене.
            processed++;
        }
        SqlServerDatabase.SyncActWork(conn, tx, touchedActs);
        var revision = changed > 0 ? SqlServerDatabase.BumpPositionRevision(conn, tx) : expectedRevision;
        var receipt = captureReceipt && changed > 0
            ? SqlServerDatabase.DocumentWriteReceipt(conn, tx, checked((int)contractId),
                expectedRevision, expectedRevision, revision, before)
            : null;
        if (written is { Count: > 0 } &&
            (receipt?.CellAfter is not { } after || !FillWorkRatePlan.MatchesReceipt(rows, written, after.Rows("positions"))))
            throw new DBConcurrencyException("Контрольное чтение цен работ не совпало с результатом заполнения.");
        var result = new FillWorkReceipt(processed, changed, revision, receipt);
        tx.Commit();
        return result;
    }

    private static void LogCatalog(SqlConnection conn, SqlTransaction tx, long itemId,
        string action, string details)
    {
        using var cmd = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'catalog',@id,@action,@details,NULL,NULL)", conn, tx);
        cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = ChangeLog.CurrentUser;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = itemId;
        cmd.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = action;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        if (SqlDmlCount.Execute(cmd) != 1)
            throw new DBConcurrencyException("Запись журнала каталога не подтверждена.");
    }

    internal static void WriteFillWorkRow(SqlConnection conn, SqlTransaction tx, long contractId,
        FillWorkRatePlan.Row row, double value, string nextFormulas, bool compareOriginalFormula = false,
        string? originalFormula = null)
    {
        using var update = new SqlCommand(
            "UPDATE dbo.positions SET work_price=@v, formulas=@formulas WHERE id=@id " +
            "AND parent_id IS NULL AND ISNULL(out_of_kp,0)=0 " +
            "AND system_id IN (SELECT id FROM dbo.systems WHERE contract_id=@contract) " +
            "AND ((work_price IS NULL AND @old IS NULL) OR CONVERT(binary(8),work_price)=CONVERT(binary(8),@old))", conn, tx);
        if (compareOriginalFormula)
        {
            update.CommandText += " AND ((formulas IS NULL AND @oldFormula IS NULL) OR " +
                "(DATALENGTH(formulas)=DATALENGTH(@oldFormula) AND CONVERT(varbinary(max),formulas)=CONVERT(varbinary(max),@oldFormula)))";
            update.Parameters.Add("@oldFormula", SqlDbType.NVarChar, -1).Value = (object?)originalFormula ?? DBNull.Value;
        }
        update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        update.Parameters.Add("@old", SqlDbType.Float).Value = (object?)row.Work ?? DBNull.Value;
        update.Parameters.Add("@v", SqlDbType.Float).Value = value;
        update.Parameters.Add("@formulas", SqlDbType.NVarChar, -1).Value = nextFormulas;
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = row.Id;
        if (update.ExecuteNonQuery() != 1)
            throw new DBConcurrencyException("Позиция или её цена изменилась во время заполнения цен работ.");
    }

    internal static void LogFillWork(SqlConnection conn, SqlTransaction tx, long contractId, string title,
        FillWorkRatePlan.Row row, double value) => LogPosition(conn, tx, row.Id,
        $"{title} / {row.SystemName} / {row.PositionName}: work_price: " +
        $"«{(row.Work ?? 0d).ToString("R", CultureInfo.InvariantCulture)}» → " +
        $"«{value.ToString("R", CultureInfo.InvariantCulture)}»", contractId);

    private static void LogPosition(SqlConnection conn, SqlTransaction tx, long positionId,
        string details, long contractId)
    {
        using var cmd = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'position',@id,N'update',@details,@contract,NULL)", conn, tx);
        cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        cmd.ExecuteNonQuery();
    }

    internal static void ValidateMutationScope(long itemId, string expectedRevision, long? expectedUses)
    {
        if (itemId <= 0 || string.IsNullOrWhiteSpace(expectedRevision))
            throw new DBConcurrencyException("Справочник изменился. Обновите данные.");
        if (expectedUses is < 0) throw new ArgumentOutOfRangeException(nameof(expectedUses));
    }

    private static void RequireUsageCount(SqlConnection conn, SqlTransaction tx, long itemId, long? expectedUses)
    {
        if (expectedUses is null) return;
        using var cmd = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.positions WITH (UPDLOCK,HOLDLOCK) WHERE catalog_item_id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = itemId;
        if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) != expectedUses.Value)
            throw new DBConcurrencyException("Количество связанных позиций изменилось. Обновите справочник.");
    }

    // Like the existing contract deletion witness, keep exact affected IDs on
    // the server in the same transaction. Capture both merge participants
    // before ANY business DML; a matching affected count alone is insufficient.
    private static void CaptureCatalogLinks(SqlConnection conn, SqlTransaction tx, long itemId, long? destination)
    {
        // Parameterless batch: session-local temp tables remain visible to
        // subsequent parameterized commands in this same transaction.
        using (var create = new SqlCommand("""
            CREATE TABLE #catalog_position_witness (id bigint NOT NULL PRIMARY KEY);
            """ + (destination.HasValue ? """
            SELECT TOP (0) id+CONVERT(bigint,0) AS id,contract_id,
                CONVERT(binary(8),price) AS price_bits,CONVERT(binary(8),purchase_price) AS purchase_bits,
                DATALENGTH([date]) AS date_length,CONVERT(varbinary(max),[date]) AS date_bytes,created_at
            INTO #catalog_price_witness FROM dbo.price_history;
            CREATE UNIQUE CLUSTERED INDEX ix_catalog_price_witness ON #catalog_price_witness(id);
            SELECT TOP (0) DATALENGTH([key]) AS key_length,CONVERT(varbinary(max),[key]) AS key_bytes,
                DATALENGTH(name) AS name_length,CONVERT(varbinary(max),name) AS name_bytes,
                DATALENGTH(unit) AS unit_length,CONVERT(varbinary(max),unit) AS unit_bytes
            INTO #catalog_target_witness FROM dbo.catalog_items;
            """ : ""), conn, tx))
            create.ExecuteNonQuery();
        using var capture = new SqlCommand("""
            INSERT #catalog_position_witness(id)
              SELECT id FROM dbo.positions WITH (UPDLOCK,HOLDLOCK)
              WHERE catalog_item_id=@id OR catalog_item_id=@other;
            """ + (destination.HasValue ? """
            INSERT #catalog_price_witness(id,contract_id,price_bits,purchase_bits,date_length,date_bytes,created_at)
              SELECT id,contract_id,CONVERT(binary(8),price),CONVERT(binary(8),purchase_price),
                     DATALENGTH([date]),CONVERT(varbinary(max),[date]),created_at
              FROM dbo.price_history WITH (UPDLOCK,HOLDLOCK)
              WHERE item_id=@id OR item_id=@other;
            INSERT #catalog_target_witness
              SELECT DATALENGTH([key]),CONVERT(varbinary(max),[key]),
                     DATALENGTH(name),CONVERT(varbinary(max),name),
                     DATALENGTH(unit),CONVERT(varbinary(max),unit)
              FROM dbo.catalog_items WITH (UPDLOCK,HOLDLOCK) WHERE id=@other;
            """ : ""), conn, tx);
        AddCatalogLinkParameters(capture, itemId, destination);
        capture.ExecuteNonQuery();
    }

    private static void AddCatalogLinkParameters(SqlCommand cmd, long itemId, long? destination)
    {
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = itemId;
        cmd.Parameters.Add("@other", SqlDbType.BigInt).Value = destination.HasValue ? (object)destination.Value : DBNull.Value;
    }

    // Final persisted evidence after the last business audit and revision DML,
    // not OUTPUT (which describes the state before AFTER triggers).
    private static void RequireCatalogLinks(SqlConnection conn, SqlTransaction tx, long itemId, long? destination)
    {
        using var proof = new SqlCommand("""
            IF EXISTS (SELECT 1 FROM dbo.catalog_items WHERE id=@id)
              OR EXISTS (SELECT 1 FROM dbo.positions WHERE catalog_item_id=@id)
              OR EXISTS (
                SELECT 1 FROM #catalog_position_witness w
                LEFT JOIN dbo.positions p ON p.id=w.id
                WHERE p.id IS NULL
                  OR (@other IS NULL AND p.catalog_item_id IS NOT NULL)
                  OR (@other IS NOT NULL AND (p.catalog_item_id IS NULL OR p.catalog_item_id<>@other)))
              THROW 51007,'Catalog position postimage mismatch.',1;
            """ + (destination.HasValue ? """
            IF NOT EXISTS (
                SELECT 1 FROM dbo.catalog_items c CROSS JOIN #catalog_target_witness w
                WHERE c.id=@other AND NOT EXISTS (
                    SELECT w.key_length,w.key_bytes,w.name_length,w.name_bytes,w.unit_length,w.unit_bytes
                    EXCEPT
                    SELECT DATALENGTH(c.[key]),CONVERT(varbinary(max),c.[key]),
                           DATALENGTH(c.name),CONVERT(varbinary(max),c.name),
                           DATALENGTH(c.unit),CONVERT(varbinary(max),c.unit)))
              OR EXISTS (SELECT 1 FROM dbo.positions p WHERE p.catalog_item_id=@other
                         AND NOT EXISTS (SELECT 1 FROM #catalog_position_witness w WHERE w.id=p.id))
              OR EXISTS (SELECT 1 FROM dbo.price_history WHERE item_id=@id)
              OR EXISTS (
                SELECT 1 FROM #catalog_price_witness w
                FULL OUTER JOIN (SELECT id,contract_id,price,purchase_price,[date],created_at
                                 FROM dbo.price_history WHERE item_id=@other) p ON p.id=w.id
                WHERE w.id IS NULL OR p.id IS NULL OR EXISTS (
                    SELECT w.contract_id,w.price_bits,w.purchase_bits,w.date_length,w.date_bytes,w.created_at
                    EXCEPT
                    SELECT p.contract_id,CONVERT(binary(8),p.price),CONVERT(binary(8),p.purchase_price),
                           DATALENGTH(p.[date]),CONVERT(varbinary(max),p.[date]),p.created_at))
              THROW 51007,'Catalog merge postimage mismatch.',1;
            """ : ""), conn, tx);
        AddCatalogLinkParameters(proof, itemId, destination);
        proof.ExecuteNonQuery();
    }

    private static void RequireRenamedCatalogItem(SqlConnection conn, SqlTransaction tx, long itemId,
        string key, string name, string unit)
    {
        using var proof = new SqlCommand("SELECT [key],name,unit FROM dbo.catalog_items WHERE id=@id", conn, tx);
        proof.Parameters.Add("@id", SqlDbType.BigInt).Value = itemId;
        using var row = proof.ExecuteReader();
        if (!row.Read() || row.IsDBNull(0) || row.IsDBNull(1) || row.IsDBNull(2) ||
            row.GetString(0) != key || row.GetString(1) != name || row.GetString(2) != unit ||
            row.Read() || row.NextResult())
            throw new DBConcurrencyException("Сохранённые реквизиты каталога не совпадают с изменением.");
    }

    // Scoped leaf merge supplies the exact bounded position IDs and their previously
    // held native catalog range. Legacy keeps its original full redirect.
    internal static void RedirectCatalogPositions(SqlConnection conn,SqlTransaction tx,long itemId,long mergeInto,
        long? expectedUses,IReadOnlyList<long>? positions=null,string? index=null)
    {
        if(itemId<=0 || mergeInto<=0 || mergeInto==itemId ||
            positions is not null && (!SqlCatalogLeafMergeCommand.Supports(positions.Count) || expectedUses!=positions.Count ||
                string.IsNullOrEmpty(index) || positions.Any(id=>id<=0) || positions.Distinct().Count()!=positions.Count))
            throw new SqlWriteDependencyException("Недоступен точный состав позиций каталога.");
        var scope=positions is null?"":" AND id IN (SELECT id FROM (VALUES "+
            SqlCatalogFillWorkRanges.Values(positions.Count)+") wanted(id))";
        using var redirect = new SqlCommand(
            "UPDATE dbo.positions SET catalog_item_id=@other WHERE catalog_item_id=@id"+scope, conn, tx);
        redirect.Parameters.Add("@other",SqlDbType.BigInt).Value=mergeInto;
        redirect.Parameters.Add("@id",SqlDbType.BigInt).Value=itemId;
        if(positions is not null) SqlCatalogFillWorkRanges.BindKeys(redirect,positions);
        var hint=index is null?"":SqlCatalogFillWorkRanges.Seek(index,"catalog_item_id",true);
        var redirected=SqlDmlCount.Execute(redirect,
            "IF EXISTS (SELECT 1 FROM dbo.positions "+hint+" WHERE catalog_item_id=@id) THROW 51007,'Catalog positions were not redirected.',1;");
        if (expectedUses is long uses && redirected != uses)
            throw new DBConcurrencyException("Состав связанных позиций изменился при объединении.");
    }

    // Keep the existing native catalog key binding (<2100 SQL parameters
    // including the two fixed IDs). Validate the COMPLETE physical ID set
    // before issuing any DML; duplicate IDs across chunks must also fail.
    internal static long[][] CatalogHistoryRedirectBatches(IReadOnlyList<long> exactIds)
    {
        if(exactIds.Count>SqlCatalogRenameCommand.MaxHistoryRows || exactIds.Any(id=>id<=0) ||
            exactIds.Distinct().Count()!=exactIds.Count)
            throw new SqlWriteDependencyException("Недоступен точный состав истории цен.");
        return exactIds.Chunk(SqlCatalogFillWorkRanges.MaxHistoryTotal).ToArray();
    }

    // Same native item_id redirect in legacy merge and bounded scoped
    // history-only merge. Scoped callers already hold actual source/target
    // history ranges and pass the exact captured physical IDs. All chunks
    // belong to the SAME caller transaction and the one merge receipt.
    internal static void RedirectCatalogHistory(SqlConnection conn,SqlTransaction tx,long itemId,long mergeInto,
        IReadOnlyList<long>? exactIds=null,string? historyIndex=null)
    {
        if(itemId<=0 || mergeInto<=0 || mergeInto==itemId || !ReferenceEquals(tx.Connection,conn) ||
            exactIds is not null && string.IsNullOrEmpty(historyIndex))
            throw new SqlWriteDependencyException("Недоступен точный состав истории цен.");
        var batches=exactIds is null?null:CatalogHistoryRedirectBatches(exactIds);
        var hint=historyIndex is null?"":SqlCatalogFillWorkRanges.Seek(historyIndex,"item_id",true);
        var requireAbsent="IF EXISTS (SELECT 1 FROM dbo.price_history "+hint+" WHERE item_id=@id) THROW 51007,'Catalog price history was not redirected.',1;";
        if(batches is null) Redirect(null,true); // unchanged legacy redirect
        else for(int i=0;i<batches.Length;i++) Redirect(batches[i],i==batches.Length-1);

        void Redirect(IReadOnlyList<long>? ids,bool last)
        {
            var scope=ids is null?"":" AND id IN (SELECT id FROM (VALUES "+
                SqlCatalogFillWorkRanges.Values(ids.Count)+") wanted(id))";
            using var prices=new SqlCommand("UPDATE dbo.price_history SET item_id=@other WHERE item_id=@id"+scope,conn,tx);
            prices.Parameters.Add("@other",SqlDbType.BigInt).Value=mergeInto;
            prices.Parameters.Add("@id",SqlDbType.BigInt).Value=itemId;
            if(ids is not null) SqlCatalogFillWorkRanges.BindKeys(prices,ids);
            // Every chunk must move exactly its reviewed IDs. Only the last
            // checks source absence; the caller checks both complete native
            // digests once more after recording its single merge receipt.
            var affected=SqlDmlCount.Execute(prices,last?requireAbsent:"");
            if(ids is not null && affected!=ids.Count)
                throw new DBConcurrencyException("Состав истории цен изменился при объединении.");
        }
    }

    // Existing merge lifecycle. Scoped empty-card merge holds exact absent
    // link/history ranges and therefore needs no redirect of business rows.
    internal static void MergeRoot(SqlConnection conn,SqlTransaction tx,long itemId,string oldName,string otherName)
    {
        LogCatalog(conn, tx, itemId, "merge", $"«{oldName}» → «{otherName}»");
        DeleteRoot(conn, tx, itemId);
    }

    private static void DeleteRoot(SqlConnection conn, SqlTransaction tx, long itemId)
    {
        using var cmd = new SqlCommand("DELETE FROM dbo.catalog_items WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = itemId;
        if (SqlDmlCount.Execute(cmd,
            "IF EXISTS (SELECT 1 FROM dbo.catalog_items WHERE id=@id) THROW 51007,'Catalog item was not deleted.',1;") != 1)
            throw new DBConcurrencyException("Элемент каталога был удалён.");
    }
}
