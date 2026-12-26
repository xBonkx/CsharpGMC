using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Варианты КП и этапы на SQL Server — перенос stages.py (базовое ядро): создание
/// этапа полного КП, установка количеств строк в этапе (с комплектующими и защитой
/// актов/выдач), чтение таблицы распределения. Пользовательский интерфейс режим
/// «этапы» и «Остаток» — следующий блок; до него команды недоступны из окна.
/// </summary>
public static partial class SqlServerStages
{
    private const double Eps = 1e-6;
    internal const string RestAutomaticLockOwner = "этапы — количества считаются сами";

    public sealed record StageInfo(long Id, int No, bool Rest, string Name, string Title, decimal? StageSum)
    {
        public bool Locked { get; init; }
        internal bool EmptyAutomaticRestCandidate { get; init; }
    }

    /// <summary>Этапы полного КП; «Остаток» последним (stages.stages_of).</summary>
    public static List<StageInfo> StagesOf(SqlConnection conn, long fullId, bool rest = true,
        SqlTransaction? tx = null) =>
        ReadStagesOf(conn, fullId, rest, tx, CancellationToken.None);

    private const string StageHeaderFields = "SELECT id,stage_no,stage_rest,name,stage_sum,locked";
    private const string StageHeaderFamily = " FROM dbo.contracts c WHERE stage_of=@full ORDER BY stage_no,id";
    private const string StageHeadersSql = StageHeaderFields + StageHeaderFamily;
    // A display hint only, read with the same snapshot as the distribution.
    // The writer rechecks the full native graph before confirmation and commit.
    private const string ScopedStageHeadersSql = StageHeaderFields + """
        ,CONVERT(bit,CASE WHEN stage_rest=1 AND locked=1 AND stage_sum IS NULL AND locked_at IS NOT NULL
            AND CONVERT(nvarchar(max),locked_by) COLLATE Latin1_General_100_BIN2=@automatic
            AND DATALENGTH(CONVERT(nvarchar(max),locked_by))=DATALENGTH(@automatic)
            AND NOT EXISTS(SELECT 1 FROM dbo.systems sy WHERE sy.contract_id=c.id) THEN 1 ELSE 0 END) AS empty_automatic_rest
        """ + StageHeaderFamily;

    private static List<StageInfo> ReadStagesOf(SqlConnection conn, long fullId, bool rest,
        SqlTransaction? tx, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(StageHeadersSql, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var list = new List<StageInfo>();
        ReadStageHeaders(r, list, token);
        if (r.NextResult()) throw new InvalidDataException("Неоднозначный список этапов.");
        token.ThrowIfCancellationRequested();
        return rest ? list.OrderBy(x => x.Rest).ToList() : list.Where(x => !x.Rest).ToList();
    }

    private static void ReadStageHeaders(IDataReader r, List<StageInfo> list, CancellationToken token, bool scoped = false)
    {
        if (r.FieldCount != (scoped ? 7 : 6) || scoped && r.GetName(6) != "empty_automatic_rest" || r.GetName(0) != "id" || r.GetName(1) != "stage_no" ||
            r.GetName(2) != "stage_rest" || r.GetName(3) != "name" ||
            r.GetName(4) != "stage_sum" || r.GetName(5) != "locked")
            throw new InvalidDataException("Неверный список этапов.");
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var rowNo = r.IsDBNull(1) ? 0 : SqlInteger.ReadInt32(r, 1);
            var isRest = !r.IsDBNull(2) && SqlFlag.Read(r, 2);
            var stageName = r.IsDBNull(3) ? "" : r.GetString(3);
            list.Add(new StageInfo(
                SqlInteger.ReadInt64(r, 0),
                rowNo, isRest, stageName,
                Documents.ContractTitleText("kp", "", "", stageName),
                r.IsDBNull(4) ? null : Money.FromDouble(Convert.ToDouble(r.GetValue(4), CultureInfo.InvariantCulture)))
                {
                    Locked = !r.IsDBNull(5) && SqlFlag.Read(r, 5),
                    EmptyAutomaticRestCandidate = scoped && SqlFlag.Read(r, 6)
                });
        }
        token.ThrowIfCancellationRequested();
    }

    /// <summary>Полное КП этапа (stages.full_of): сам документ или его stage_of.</summary>
    public static long FullOf(SqlConnection conn, long contractId)
    {
        using var cmd = new SqlCommand(
            "SELECT COALESCE(stage_of, id) FROM dbo.contracts WHERE id=@id", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        return SqlInteger.RequireInt64(cmd.ExecuteScalar() ?? contractId);
    }

    public static async Task<long> FullOfAsync(SqlConnection conn, long contractId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(
            "SELECT COALESCE(stage_of, id) FROM dbo.contracts WHERE id=@id", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        var result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Convert.ToInt64(result ?? contractId, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Новый пустой этап полного КП (stages.create_stage): реквизиты и режим СМР из
    /// полного КП, суммы нулевые, номер — следующий; строки заходят установкой количеств.
    /// </summary>
    public static long CreateStage(string connectionString, long fullId, string expectedRevision,
        CellWriteBaseline? documentBaseline = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckStageRevision(conn, tx, fullId, expectedRevision, documentBaseline);
        RequireEditableFull(conn, tx, fullId);

        var stageId = ApplyCreateStage(conn, tx, fullId);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
        return stageId;
    }

    internal static long ApplyCreateStage(SqlConnection conn, SqlTransaction tx, long fullId,
        Guid? operation = null)
    {
        string objectName, fullName, fullTitle;
        using (var read = new SqlCommand(
            "SELECT c.name,c.number,c.[date],c.locked,c.stage_of,o.name " +
            "FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = fullId;
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new ArgumentException("Полное КП не найдено.");
            fullName = r.IsDBNull(0) ? "" : r.GetString(0);
            var number = r.IsDBNull(1) ? "" : r.GetString(1);
            var date = r.IsDBNull(2) ? "" : r.GetString(2);
            if (!r.IsDBNull(4) && SqlInteger.ReadInt64(r, 4) != fullId)
                throw new ArgumentException("Это этап другого документа — этап создаётся у полного КП.");
            objectName = r.IsDBNull(5) ? "" : r.GetString(5);
            if (!r.IsDBNull(3) && SqlFlag.Read(r, 3))
                throw new InvalidOperationException("Полное КП подписано — этапы создавать нельзя.");
            fullTitle = Documents.ContractTitleText("kp", number, date, fullName);
        }
        var stageId = CreateStageCore(conn, tx, fullId, fullName, out var nextNo);
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'contract',@id,N'create',@details,@contract,NULL)", conn, tx))
        {
            log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
            log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                $"{objectName}: этап {nextNo} из «{fullTitle}»" +
                (operation is Guid op ? SqlActLifecycleCommand.CreationMarker(op) : "");
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = stageId;
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Создание этапа не записано в журнал.");
        }
        return stageId;
    }

    /// <summary>
    /// Установить в этапе количество строки полного КП (stages.set_qty): 0 — убрать
    /// из этапа; комплектующие масштабируются, разделы этапа создаются по stage_sys_src,
    /// удаление — с защитой актов и выдач. Журнал position/edit на строке полного КП.
    /// </summary>
    public static SqlServerDatabase.SaveResult SetStageQty(string connectionString, long stageId,
        long srcPositionId, decimal qty, string expectedRevision,
        decimal? expectedStageQty = null, decimal? expectedRest = null, string? qtyFormula = null,
        CellWriteBaseline? documentBaseline = null)
    {
        var prepared = StageAllocationCommandPolicy.PrepareQuantity(stageId, srcPositionId, qty, qtyFormula);
        if (prepared.Error is { } inputError)
            return SqlServerDatabase.SaveResult.Fail(inputError, expectedRevision);
        qty = prepared.Quantity;
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (documentBaseline is null && !string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Сначала обнови смету.", rev);

        // Never edit a signed stage, a computed rest, or an unrelated
        // contract. Verify the actual stage document under this transaction.
        long fullId;
        using (var stage = new SqlCommand(
            "SELECT stage_of, stage_rest, locked FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE id=@id",
            conn, tx))
        {
            stage.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            using var r = stage.ExecuteReader();
            if (!r.Read() || r.IsDBNull(0))
                return SqlServerDatabase.SaveResult.Fail("Выбранный документ не является этапом полного КП.", rev);
            fullId = SqlInteger.ReadInt64(r, 0);
            if (fullId <= 0 || (!r.IsDBNull(1) && SqlFlag.Read(r, 1)))
                return SqlServerDatabase.SaveResult.Fail("Остаток рассчитывается автоматически и не редактируется.", rev);
            if (!r.IsDBNull(2) && SqlFlag.Read(r, 2))
                return SqlServerDatabase.SaveResult.Fail("Подписанный этап заблокирован.", rev);
        }
        if (StageGuardProblem(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Quantity) is { } blocker)
            return SqlServerDatabase.SaveResult.Fail(blocker, rev);
        CellWriteBaseline? documentBefore = null;
        if (documentBaseline is not null)
        {
            if (documentBaseline.ContractId != fullId)
                return SqlServerDatabase.SaveResult.Fail("Исходный снимок относится к другому полному КП.", rev);
            try { documentBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx, documentBaseline.ContractId,
                expectedRevision, rev, documentBaseline); }
            catch (DBConcurrencyException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }
        }
        if (SetStageQtyCore(conn, tx, fullId, stageId, srcPositionId, qty,
                expectedStageQty, expectedRest, qtyFormula) is { } problem)
            return SqlServerDatabase.SaveResult.Fail(problem, rev);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, documentBefore?.ContractId ?? 0,
            expectedRevision, rev, updated, documentBefore);
        tx.Commit();
        return receipt;
    }

    // Reuse the live domain mutation after admission and displayed-original proof.
    // The caller owns transaction, revision/receipt and commit; no new writer.
    private static string? SetStageQtyCore(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, long srcPositionId, decimal qty,
        decimal? expectedStageQty, decimal? expectedRest, string? qtyFormula)
    {
        string stageTitle, srcName;
        var srcSystemId = 0L;
        decimal srcQty, oldQty = 0m;
        using (var read = new SqlCommand(
            "SELECT p.name, p.qty, sy.id, c.name FROM dbo.positions p " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "JOIN dbo.contracts c ON c.id=sy.contract_id " +
            "WHERE p.id=@id AND sy.contract_id=@full AND p.parent_id IS NULL AND p.out_of_kp=0", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = srcPositionId;
            read.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            using var r = read.ExecuteReader();
            if (!r.Read()) return "Строка полного КП не найдена.";
            srcName = r.IsDBNull(0) ? "" : r.GetString(0);
            srcQty = r.IsDBNull(1) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(1), CultureInfo.InvariantCulture));
            srcSystemId = SqlInteger.ReadInt64(r, 2);
            stageTitle = r.IsDBNull(3) ? "" : r.GetString(3);
        }
 
        // Существующая строка этапа по stage_src.
        var current = StageExistingRowReader.Read(conn, tx, stageId, srcPositionId);
        long? currentId = current?.Id;
        oldQty = current?.Quantity ?? 0m;

        if (expectedStageQty is decimal seen &&
            !StageAllocationCommandPolicy.MatchesQuantity(oldQty, seen))
            return "Количество этапа изменено в другом окне. Обнови смету.";
        if (expectedRest is decimal expectedRemaining)
        {
            // Match Python stage_mode.save's snapshot check in the SAME
            // serializable transaction, not against UI-cached values only.
            decimal assignedElsewhere = 0m;
            using (var allocations = new SqlCommand(
                "SELECT p.qty FROM dbo.positions p " +
                "JOIN dbo.systems sy ON sy.id=p.system_id " +
                "JOIN dbo.contracts c ON c.id=sy.contract_id " +
                "WHERE c.stage_of=@full AND ISNULL(c.stage_rest,0)=0 " +
                "AND p.stage_src=@src AND p.parent_id IS NULL AND p.out_of_kp=0", conn, tx))
            {
                allocations.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
                allocations.Parameters.Add("@src", SqlDbType.BigInt).Value = srcPositionId;
                using var reader = allocations.ExecuteReader();
                while (reader.Read())
                    assignedElsewhere += reader.IsDBNull(0) ? 0m :
                        Money.FromDouble(Convert.ToDouble(reader.GetValue(0), CultureInfo.InvariantCulture));
            }
            var actualRest = srcQty - assignedElsewhere;
            if (!StageAllocationCommandPolicy.MatchesQuantity(actualRest, expectedRemaining))
                return "Распределение по этапам изменилось. Сначала обнови смету.";
        }

        SetQtyCore(conn, tx, stageId, fullId, srcPositionId, srcSystemId,
            srcQty, qty, currentId, qtyFormula, inlineEdit: true);

        if (Math.Abs(oldQty - qty) > (decimal)Eps)
        {
            var objectId = ObjectOfContract(conn, tx, fullId);
            using (var log = new SqlCommand(
                "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
                "VALUES (@ts,@user,N'position',@id,N'edit',@details,@contract,@object)", conn, tx))
            {
                log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
                log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
                log.Parameters.Add("@id", SqlDbType.BigInt).Value = srcPositionId;
                log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                    $"{stageTitle}: {srcName[..Math.Min(60, srcName.Length)]} " +
                    $"{oldQty.ToString("0.######", CultureInfo.InvariantCulture)} → " +
                    $"{qty.ToString("0.######", CultureInfo.InvariantCulture)} (этапы)";
                log.Parameters.Add("@contract", SqlDbType.BigInt).Value = fullId;
                log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
                log.ExecuteNonQuery();
            }
        }
        // The full KP is never modified by allocating a stage. Both the
        // stage's money and any computed «Остаток» stay in this transaction.
        RefreshAllocationMoneyAndRest(conn, tx, fullId, [stageId], stageId);
        return null;
    }

    // ---------------------------------------------------------------- внутреннее

    private static string RemoveQtyFormula(SqlConnection conn, SqlTransaction tx, long positionId) =>
        StageQtyFormulas(conn, tx, positionId, null);

    private static string StageQtyFormulas(SqlConnection conn, SqlTransaction tx, long positionId, string? formula)
    {
        using var read = new SqlCommand(
            "SELECT formulas FROM dbo.positions WHERE id=@id", conn, tx);
        read.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
        return StageQtyFormulas(Convert.ToString(read.ExecuteScalar(), CultureInfo.InvariantCulture), formula);
    }

    internal static string StageQtyFormulas(string? raw, string? formula)
    {
        System.Text.Json.Nodes.JsonObject? node;
        try
        {
            node = string.IsNullOrWhiteSpace(raw) ? new() :
                System.Text.Json.Nodes.JsonNode.Parse(raw) as System.Text.Json.Nodes.JsonObject
                ?? throw new FormatException("Некорректный JSON формул.");
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException)
        {
            throw new InvalidOperationException("Нельзя безопасно обновить формулы позиции: " + ex.Message);
        }
        if (string.IsNullOrEmpty(formula)) node.Remove("qty");
        else node["qty"] = formula;
        return node.ToJsonString();
    }

    /// <summary>Раздел этапа по источнику: создаются недостающие с привязкой stage_sys_src.</summary>
    private static long StageSystemFor(SqlConnection conn, SqlTransaction tx, long stageId,
        long fullId, long srcSystemId, HashSet<long>? creating = null,
        Action<long, long, long>? onCreated = null)
    {
        creating ??= new HashSet<long>();
        if (creating.Count >= 128 || !creating.Add(srcSystemId))
            throw new SqlWriteDependencyException("Некорректная иерархия разделов полного КП.");
        long? srcParentId;
        // The source identity and existing mapping are read together. The
        // old recursively computed source path was never consumed.
        using (var read = new SqlCommand("""
            SELECT TOP(2) src.parent_id,dst.id,
                CASE WHEN dst.id IS NULL OR (src.parent_id IS NULL AND dst.parent_id IS NULL)
                    OR (src.parent_id IS NOT NULL AND sp.contract_id=@full AND
                        dp.contract_id=@stage AND dp.stage_sys_src=src.parent_id)
                    THEN 1 ELSE 0 END
            FROM dbo.systems src LEFT JOIN dbo.systems dst
                ON dst.contract_id=@stage AND dst.stage_sys_src=src.id
            LEFT JOIN dbo.systems sp ON sp.id=src.parent_id
            LEFT JOIN dbo.systems dp ON dp.id=dst.parent_id
            WHERE src.id=@src AND src.contract_id=@full
            """, conn, tx))
        {
            read.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
            read.Parameters.Add("@src", SqlDbType.BigInt).Value = srcSystemId;
            read.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new SqlWriteDependencyException("Раздел не принадлежит полному КП.");
            srcParentId = r.IsDBNull(0) ? null : SqlInteger.ReadInt64(r, 0);
            var found = r.IsDBNull(1) ? (long?)null : SqlInteger.ReadInt64(r, 1);
            if (r.GetInt32(2) != 1)
                throw new SqlWriteDependencyException("Раздел этапа привязан к неверному родителю.");
            if (r.Read()) throw new SqlWriteDependencyException("Повторная привязка раздела этапа.");
            if (found is long id) return id;
        }
        long? parentStageId = srcParentId is long parent
            ? StageSystemFor(conn, tx, stageId, fullId, parent, creating, onCreated) : null;
        // Копия раздела: имя/порядок/заголовок от источника, привязка stage_sys_src.
        long newId;
        using (var insert = new SqlCommand(
            @"DECLARE @created TABLE(id bigint NOT NULL); INSERT dbo.systems (contract_id,parent_id,name,[order],smr_amount,heading,source_num,stage_sys_src)
              OUTPUT INSERTED.id INTO @created
              SELECT @stage,@parent,sy.name,sy.[order],NULL,sy.heading,N'',sy.id
              FROM dbo.systems sy WHERE sy.id=@src AND sy.contract_id=@full; SELECT id FROM @created;", conn, tx))
        {
            insert.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
            insert.Parameters.Add("@parent", SqlDbType.BigInt).Value =
                parentStageId is null ? DBNull.Value : parentStageId.Value;
            insert.Parameters.Add("@src", SqlDbType.BigInt).Value = srcSystemId;
            insert.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            newId = SqlInteger.RequireInt64(insert.ExecuteScalar());
        }
        onCreated?.Invoke(stageId, srcSystemId, newId);
        return newId;
    }

    private static long CopyStageRow(SqlConnection conn, SqlTransaction tx, long stageId,
        long stageSystemId, long srcPositionId, double? qty, long? parentId,
        SqlStageAllocationCommand.NativeCell? native = null)
    {
        var formulas = native is null ? "p.formulas" : "@nativeFormulas";
        using var insert = new SqlCommand(
            $@"DECLARE @created TABLE(id bigint NOT NULL); INSERT dbo.positions
              (system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,purchase_price,
               note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual,
               work_price,cost_note,cost_color,work_sell,work_cost)
              OUTPUT INSERTED.id INTO @created
              SELECT @system,@parent,p.catalog_item_id,p.num,p.basis,p.name,p.unit,@qty,p.price,
                     p.purchase_price,p.note,p.extra_json,NULL,p.[order],0,{formulas},p.id,
                     p.area_manual,p.work_price,p.cost_note,p.cost_color,p.work_sell,p.work_cost
              FROM dbo.positions p WHERE p.id=@src; SELECT id FROM @created;", conn, tx);
        insert.Parameters.Add("@system", SqlDbType.BigInt).Value = stageSystemId;
        insert.Parameters.Add("@parent", SqlDbType.BigInt).Value =
            parentId is null ? DBNull.Value : parentId.Value;
        insert.Parameters.Add("@qty", SqlDbType.Float).Value = (object?)qty ?? DBNull.Value;
        insert.Parameters.Add("@src", SqlDbType.BigInt).Value = srcPositionId;
        if (native is not null)
            insert.Parameters.Add("@nativeFormulas", SqlDbType.NVarChar, -1).Value =
                (object?)native.NativeFormulas ?? DBNull.Value;
        long id;
        using (var reader = insert.ExecuteReader())
        {
            if (reader.FieldCount != 1 || reader.GetName(0) != "id" ||
                reader.GetFieldType(0) != typeof(long) || !reader.Read() || reader.IsDBNull(0))
                throw new DBConcurrencyException("Не подтверждён ID скопированной позиции этапа.");
            id = SqlInteger.ReadInt64(reader, 0);
            if (id <= 0 || reader.Read() || reader.NextResult())
                throw new DBConcurrencyException("Неоднозначный ID скопированной позиции этапа.");
        }
        if (native is not null) return id; // exact own history already supplied its formula bytes
        // The source KP may use qty="=2*3". A stage's assigned quantity is
        // independent and must never retain the source qty formula.
        using (var clear = new SqlCommand(
            "UPDATE dbo.positions SET formulas=@formulas WHERE id=@id", conn, tx))
        {
            clear.Parameters.Add("@formulas", SqlDbType.NVarChar, -1).Value =
                RemoveQtyFormula(conn, tx, id);
            clear.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (SqlDmlCount.Execute(clear) != 1)
                throw new DBConcurrencyException("Не подтверждена формула скопированной позиции.");
        }
        return id;
    }

    /// <summary>
    /// Replicate the source KP components and scale their quantities exactly
    /// as Python stages._scaled. Children never become independent stage rows.
    /// The helper also repairs a previously missing component without
    /// rewriting already existing documents outside this transaction.
    /// </summary>
    private static void SyncStageChildren(SqlConnection conn, SqlTransaction tx,
        long stageId, long sourceParentId, long stageParentId, long stageSystemId,
        decimal sourceQty, decimal assignedQty, bool commitmentChecked = false,
        bool exactNativeQuantity = false, Action<long, long>? onCreated = null)
    {
        var sourceChildren = new List<(long Id, double Qty)>();
        var existing = new Dictionary<long, (long Id, string? Formulas, double? Quantity)>();
        using (var read = new SqlCommand("""
            SELECT id,qty FROM dbo.positions WHERE parent_id=@source AND out_of_kp=0 ORDER BY [order],id;
            SELECT id,stage_src,formulas,qty FROM dbo.positions WHERE parent_id=@parent AND stage_src IS NOT NULL;
            """, conn, tx))
        {
            read.Parameters.Add("@source", SqlDbType.BigInt).Value = sourceParentId;
            read.Parameters.Add("@parent", SqlDbType.BigInt).Value = stageParentId;
            using var reader = read.ExecuteReader();
            if (reader.FieldCount != 2 || reader.GetName(0) != "id" || reader.GetName(1) != "qty")
                throw new InvalidDataException("Нет исходных комплектующих этапа.");
            while (reader.Read())
                sourceChildren.Add((SqlInteger.ReadInt64(reader, 0), reader.IsDBNull(1) ? 0d :
                    Convert.ToDouble(reader.GetValue(1), CultureInfo.InvariantCulture)));
            if (!reader.NextResult() || reader.FieldCount != 4 ||
                reader.GetName(0) != "id" || reader.GetName(1) != "stage_src" ||
                reader.GetName(2) != "formulas" || reader.GetName(3) != "qty")
                throw new InvalidDataException("Нет состава комплектующих этапа.");
            while (reader.Read())
                if (!existing.TryAdd(SqlInteger.ReadInt64(reader, 1),
                    (SqlInteger.ReadInt64(reader, 0), reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.IsDBNull(3) ? null : reader.GetDouble(3))))
                    throw new InvalidOperationException("Повторяющееся комплектующее этапа.");
            if (reader.NextResult()) throw new InvalidDataException("Неоднозначный состав комплектующих этапа.");
        }
        var changes = new List<(long Id, long Source, double? Qty, string? Formulas)>(128);
        foreach (var child in sourceChildren)
        {
            var value = StageAllocationCommandPolicy.ScaleChild(child.Qty, sourceQty, assignedQty);
            if (existing.TryGetValue(child.Id, out var current))
            {
                var formulas = StageQtyFormulas(current.Formulas, null);
                if (MatchesNativeStageChildQuantity(current.Quantity, value) && current.Formulas == formulas) continue;
                RequireCommitmentCheck();
                changes.Add((current.Id, child.Id, value, formulas));
                if (changes.Count == 128)
                {
                    WriteStageChildQuantities(conn, tx, stageParentId, changes);
                    changes.Clear();
                }
            }
            else
            {
                RequireCommitmentCheck();
                var created = CopyStageRow(conn, tx, stageId, stageSystemId, child.Id,
                    exactNativeQuantity ? value : (double)Convert.ToDecimal(value, CultureInfo.InvariantCulture),
                    stageParentId);
                onCreated?.Invoke(child.Id, created);
            }
        }
        if (changes.Count != 0) WriteStageChildQuantities(conn, tx, stageParentId, changes);

        void RequireCommitmentCheck()
        {
            if (commitmentChecked) return;
            RequireStageUncommitted(conn, tx, stageParentId);
            commitmentChecked = true;
        }
    }

    // The native receipt compares FLOAT bits, not a rounded display value.
    // Avoid allocating scalar wrappers for every child of a large group.
    internal static bool MatchesNativeStageChildQuantity(double? stored, double desired) =>
        stored is double value && double.IsFinite(value) && double.IsFinite(desired) &&
        BitConverter.DoubleToInt64Bits(value) == BitConverter.DoubleToInt64Bits(desired);

    private static void WriteStageChildQuantities(SqlConnection conn, SqlTransaction tx, long parent,
        IReadOnlyList<(long Id, long Source, double? Qty, string? Formulas)> changes)
    {
        using var update = new SqlCommand { Connection = conn, Transaction = tx };
        update.Parameters.Add("@parent", SqlDbType.BigInt).Value = parent;
        var values = new string[changes.Count];
        for (var index = 0; index < changes.Count; index++)
        {
            var change = changes[index];
            values[index] = $"(@id{index},@src{index},@qty{index},@f{index})";
            update.Parameters.Add($"@id{index}", SqlDbType.BigInt).Value = change.Id;
            update.Parameters.Add($"@src{index}", SqlDbType.BigInt).Value = change.Source;
            update.Parameters.Add($"@qty{index}", SqlDbType.Float).Value = (object?)change.Qty ?? DBNull.Value;
            update.Parameters.Add($"@f{index}", SqlDbType.NVarChar, -1).Value = (object?)change.Formulas ?? DBNull.Value;
        }
        update.CommandText = "SET NOCOUNT ON; UPDATE p SET qty=v.qty,formulas=v.formulas FROM dbo.positions p " +
            "JOIN (VALUES " + string.Join(",", values) + ") v(id,src,qty,formulas) ON v.id=p.id " +
            "WHERE p.parent_id=@parent AND p.stage_src=v.src";
        if (SqlDmlCount.Execute(update) != changes.Count)
            throw new DBConcurrencyException("Состав комплектующих этапа изменился.");
    }

    private static void DropStageRow(SqlConnection conn, SqlTransaction tx, long rowId, ScopedRemoval? proof = null)
    {
        // Защита как у удаления позиции: любая ссылка в КС-2, проведённая или закреплённая выдача.
        using (var check = new SqlCommand(
            "SELECT TOP(1) p.name,a.number FROM dbo.act_lines al " +
            "JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.acts a ON a.id=al.act_id " +
            "WHERE al.position_id IN (SELECT id FROM dbo.positions WHERE id=@id OR parent_id=@id)", conn, tx))
        {
            check.Parameters.Add("@id", SqlDbType.BigInt).Value = rowId;
            using var r = check.ExecuteReader();
            if (r.Read())
            {
                var name = r.IsDBNull(0) ? "" : r.GetString(0);
                var number = r.IsDBNull(1) ? "" : Convert.ToString(r.GetValue(1), CultureInfo.InvariantCulture) ?? "";
                throw new InvalidOperationException(
                    $"«{name[..Math.Min(60, name.Length)]}» есть в КС-2 № {number}. Сначала убери строку из акта.");
            }
        }
        switch (StageRowCommitment(conn, tx, rowId, includeSignedAct: false))
        {
            case 2: throw new InvalidOperationException("Позиция связана с проведённой выдачей. Проверь ведомость выдачи.");
            case 3: throw new InvalidOperationException("Позиция связана с закреплённой ведомостью выдачи.");
        }
        // Keep the five original statements and their dependency order in one
        // provider command, under the same caller-owned transaction.
        using var delete = new SqlCommand(
            "DELETE FROM dbo.procurement WHERE position_id IN " + StageRowPositionSet + "; " + CheckEmpty() +
            "DELETE FROM dbo.movements WHERE position_id IN " + StageRowPositionSet + "; " + CheckEmpty() +
            "DELETE FROM dbo.shipment_lines WHERE position_id IN " + StageRowPositionSet + "; " + CheckEmpty() +
            "DELETE FROM dbo.positions WHERE parent_id=@id; " +
            (proof is null ? "" : "IF @@ROWCOUNT<>@children THROW 51007,'Stage component membership changed',1; ") +
            "DELETE FROM dbo.positions WHERE id=@id", conn, tx);
        delete.Parameters.Add("@id", SqlDbType.BigInt).Value = rowId;
        if (proof is not null) delete.Parameters.Add("@children", SqlDbType.Int).Value = proof.Children;
        string CheckEmpty() => proof is null ? "" : "IF @@ROWCOUNT<>0 THROW 51007,'Unexpected stage auxiliary deletion',1; ";
        if (SqlDmlCount.Execute(delete) != 1)
            throw new DBConcurrencyException("Позиция этапа больше не существует.");
    }

    /// <summary>Пустые разделы этапа (созданные под этап) убираются — два прохода, как в Python.</summary>
    private static void DropEmptySystems(SqlConnection conn, SqlTransaction tx, long stageId)
    {
        for (var pass = 0; pass < 2; pass++)
            using (var delete = new SqlCommand(
                "DELETE sy FROM dbo.systems sy WHERE sy.contract_id=@stage AND sy.stage_sys_src IS NOT NULL " +
                "AND NOT EXISTS (SELECT 1 FROM dbo.positions p WHERE p.system_id=sy.id) " +
                "AND NOT EXISTS (SELECT 1 FROM dbo.systems sub WHERE sub.parent_id=sy.id)", conn, tx))
            {
                delete.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
                delete.ExecuteNonQuery();
            }
    }

    // Scoped deletion must not sweep unrelated empty sections. Only the
    // affected, still-empty, uncustomized derived section may be pruned.
    private static bool DropScopedEmptySystem(SqlConnection conn, SqlTransaction tx, long fullId,
        long stageId, long systemId)
    {
        using var cmd = new SqlCommand("""
            DELETE sy FROM dbo.systems sy JOIN dbo.systems src ON src.id=sy.stage_sys_src
            WHERE sy.id=@system AND sy.contract_id=@stage AND src.contract_id=@full
                AND sy.smr_amount IS NULL AND sy.source_num=N''
                AND sy.[order]=src.[order]
                AND CONVERT(varbinary(max),sy.name)=CONVERT(varbinary(max),src.name)
                AND CONVERT(varbinary(max),sy.heading)=CONVERT(varbinary(max),src.heading)
                AND NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.system_id=sy.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.systems s WHERE s.parent_id=sy.id OR s.stage_sys_src=sy.id)
            """, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
        var affected = SqlDmlCount.Execute(cmd);
        if (affected is < 0 or > 1)
            throw new DBConcurrencyException("Не подтверждён состав удаляемых разделов.");
        return affected == 1;
    }

    // ---------------------------------------------------------------- таблица и остаток

    /// <summary>Строка таблицы распределения (stages.table): строка полного КП и количества по этапам.</summary>
    public sealed record StageTableRow(long SystemId, string SystemName, long SrcId, string Name,
        string Unit, decimal Qty, decimal Price, decimal[] PerStage, decimal Rest)
    {
        public IReadOnlyList<string> StageFormulas { get; init; } = Array.Empty<string>();
    }

    /// <summary>Таблица «строка × этапы»: количества в каждом этапе и остаток (stages.table).</summary>
    public static (List<StageInfo> Stages, List<StageTableRow> Rows) StageTable(
        SqlConnection conn, long fullId, SqlTransaction? tx = null)
    {
        var stages = StagesOf(conn, fullId, rest: false, tx: tx);
        return (stages, ReadStageTableRows(conn, fullId, stages, tx));
    }

    /// <summary>Read-only distribution; caller verifies the revision before/after.</summary>
    public static (List<StageInfo> Stages, List<StageTableRow> Rows, StageInfo? Remaining) ReadStageDistribution(
        SqlConnection conn, long fullId) =>
        ReadStageDistribution(conn, fullId, CancellationToken.None);

    public static (List<StageInfo> Stages, List<StageTableRow> Rows, StageInfo? Remaining) ReadStageDistribution(
        SqlConnection conn, long fullId, CancellationToken token) =>
        ReadStageDistributionCore(conn, fullId, null, token);

    // Both protocols use the same allocation projection. The scoped caller
    // owns a read-only Snapshot across stages, allocations, totals and cursor.
    internal static (List<StageInfo> Stages, List<StageTableRow> Rows, StageInfo? Remaining) ReadStageDistributionCore(
        SqlConnection conn, long fullId, SqlTransaction? transaction, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (transaction?.IsolationLevel == IsolationLevel.Snapshot)
        {
            // Header, quantities and full KP roots share one read-only batch.
            // Legacy and writer transactions retain their established reads.
            var headers = new List<StageInfo>();
            var selected = new List<StageInfo>();
            var rows = ReadStageTableRows(conn, fullId, selected, transaction, token,
                requireCompleteMembership: true, snapshotHeaders: headers);
            return (selected, rows, headers.FirstOrDefault(stage => stage.Rest));
        }
        var all = ReadStagesOf(conn, fullId, true, transaction, token);
        if (transaction is not null && all.Count(stage => stage.Rest) > 1)
            throw new SqlWriteDependencyException("Неоднозначный документ остатка.");
        var stages = all.Where(stage => !stage.Rest).ToList();
        return (stages, ReadStageTableRows(conn, fullId, stages, transaction, token: token,
            requireCompleteMembership: transaction is not null), all.FirstOrDefault(stage => stage.Rest));
    }

    private static List<StageTableRow> ReadStageTableRows(SqlConnection conn, long fullId,
        List<StageInfo> stages, SqlTransaction? tx, CancellationToken token = default,
        bool requireCompleteMembership = false, List<StageInfo>? snapshotHeaders = null)
    {
        token.ThrowIfCancellationRequested();
        var maps = new List<Dictionary<long, decimal>>();
        var formulas = new Dictionary<long, Dictionary<long, string>>();
        void InitMaps()
        {
            foreach (var stage in stages)
            {
                maps.Add(new Dictionary<long, decimal>());
                formulas.Add(stage.Id, new Dictionary<long, string>());
            }
        }
        if (snapshotHeaders is null) InitMaps();
        const string allocationsSql =
            "SELECT sy.contract_id, p.stage_src, p.qty, p.formulas FROM dbo.positions p " +
            "JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id " +
            "WHERE c.stage_of=@full AND ISNULL(c.stage_rest,0)=0 " +
            "AND p.stage_src IS NOT NULL AND p.parent_id IS NULL AND p.out_of_kp=0 " +
            "ORDER BY sy.contract_id,p.id";
        const string rootsSql =
            "SELECT p.id, p.name, p.unit, p.qty, p.price, sy.id, sy.name " +
            "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@full AND p.parent_id IS NULL AND p.out_of_kp=0 " +
            "ORDER BY sy.[order], sy.id, p.[order], p.id";

        void ReadAllocations(IDataReader r)
        {
            var byId = stages.Select((stage, index) => (stage.Id, Index: index))
                .ToDictionary(x => x.Id, x => maps[x.Index]);
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var stageId = SqlInteger.ReadInt64(r, 0);
                if (!byId.TryGetValue(stageId, out var map))
                {
                    if (requireCompleteMembership)
                        throw new SqlWriteDependencyException("Позиция вне прочитанного состава этапов.");
                    continue;
                }
                var srcId = SqlInteger.ReadInt64(r, 1);
                var qty = r.IsDBNull(2) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(2), CultureInfo.InvariantCulture));
                // Multiple physical rows for one stage/source are ambiguous.
                // Do not publish a potentially different allocation from the write path.
                if (!map.TryAdd(srcId, qty))
                    throw new InvalidOperationException("Повторяющаяся исходная позиция в этапе. Проверьте распределение.");
                var formula = EstimateCellFormula.Read(r.IsDBNull(3) ? "" : r.GetString(3), "qty");
                if (formula.Length > 0) formulas[stageId][srcId] = formula;
            }
        }

        var rows = new List<StageTableRow>();
        void ReadRoots(IDataReader r)
        {
            var projection = new StageDistributionProjection(stages, maps, formulas);
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var srcId = SqlInteger.ReadInt64(r, 0);
                var qty = r.IsDBNull(3) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(3), CultureInfo.InvariantCulture));
                rows.Add(projection.Project(
                    SqlInteger.ReadInt64(r, 5),
                    r.IsDBNull(6) ? "" : r.GetString(6),
                    srcId,
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    r.IsDBNull(2) ? "" : r.GetString(2),
                    qty,
                    r.IsDBNull(4) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(4), CultureInfo.InvariantCulture))));
            }
        }

        void Read(string sql, Action<IDataReader> consume)
        {
            token.ThrowIfCancellationRequested();
            using var read = new SqlCommand(sql, conn, tx);
            read.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            if (snapshotHeaders is not null)
                read.Parameters.Add("@automatic", SqlDbType.NVarChar, 64).Value = RestAutomaticLockOwner;
            using var cancellation = SqlReadCancellation.Register(read, token);
            using var reader = SqlReadCancellation.ExecuteReader(read, token);
            consume(reader);
            token.ThrowIfCancellationRequested();
            if (reader.NextResult())
                throw new InvalidOperationException("Неоднозначный пакет распределения этапов.");
            token.ThrowIfCancellationRequested();
        }

        // A complete read-only distribution uses one batch, including
        // stage headers. Never merge these reads in mutation transactions.
        if (snapshotHeaders is not null)
        {
            Read(ScopedStageHeadersSql + ";\n" + allocationsSql + ";\n" + rootsSql, r =>
            {
                ReadStageHeaders(r, snapshotHeaders, token, scoped: true);
                if (snapshotHeaders.Count(stage => stage.Rest) > 1)
                    throw new SqlWriteDependencyException("Неоднозначный документ остатка.");
                stages.AddRange(snapshotHeaders.Where(stage => !stage.Rest));
                InitMaps();
                if (!r.NextResult())
                    throw new InvalidOperationException("Неполный пакет распределения этапов.");
                token.ThrowIfCancellationRequested();
                ReadAllocations(r);
                if (!r.NextResult())
                    throw new InvalidOperationException("Неполный пакет распределения этапов.");
                token.ThrowIfCancellationRequested();
                ReadRoots(r);
            });
        }
        else if (stages.Count > 0 && tx?.IsolationLevel == IsolationLevel.Snapshot)
        {
            Read(allocationsSql + ";\n" + rootsSql, r =>
            {
                ReadAllocations(r);
                token.ThrowIfCancellationRequested();
                if (!r.NextResult())
                    throw new InvalidOperationException("Неполный пакет распределения этапов.");
                token.ThrowIfCancellationRequested();
                ReadRoots(r);
            });
        }
        else
        {
            if (stages.Count > 0) Read(allocationsSql, ReadAllocations);
            Read(rootsSql, ReadRoots);
        }
        token.ThrowIfCancellationRequested();
        if (requireCompleteMembership)
        {
            var sourceIds = rows.Select(row => row.SrcId).ToHashSet();
            if (maps.Any(map => map.Keys.Any(id => !sourceIds.Contains(id))))
                throw new SqlWriteDependencyException("В этапе обнаружена позиция чужого полного КП.");
        }
        return rows;
    }

    /// <summary>«Остаток» как документ (stages.create_rest): создаётся при первом обращении,
    /// количества всегда «полное КП − этапы», строка заблокирована для ручного ввода.</summary>
    public static long CreateRest(string connectionString, long fullId, string expectedRevision,
        CellWriteBaseline? documentBaseline = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckStageRevision(conn, tx, fullId, expectedRevision, documentBaseline);
        RequireEditableFull(conn, tx, fullId);

        var restId = ApplyCreateRest(conn, tx, fullId);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
        return restId;
    }

    internal static long ApplyCreateRest(SqlConnection conn, SqlTransaction tx, long fullId,
        Guid? operation = null, IReadOnlyList<StageTableRow>? distribution = null,
        Func<long, bool>? afterFinalWrite = null)
    {
        var restId = RestDoc(conn, tx, fullId);
        if (restId is null)
        {
            var fullName = ContractName(conn, tx, fullId);
            restId = CreateStageCore(conn, tx, fullId, fullName, out _);
            var restName = fullName.Trim().Length > 0 ? $"{fullName.Trim()} — Остаток" : "Остаток";
            using (var update = new SqlCommand(
                "UPDATE dbo.contracts SET stage_rest=1, name=@name, locked=1, " +
                "locked_by=@by, locked_at=@at WHERE id=@id", conn, tx))
            {
                update.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = restName;
                update.Parameters.Add("@by", SqlDbType.NVarChar, 64).Value = RestAutomaticLockOwner;
                update.Parameters.Add("@at", SqlDbType.DateTime2).Value = DateTime.Now;
                update.Parameters.Add("@id", SqlDbType.BigInt).Value = restId.Value;
                if (SqlDmlCount.Execute(update) != 1)
                    throw new DBConcurrencyException("Не создан документ остатка.");
            }
            if (operation is Guid op)
            {
                using var log = new SqlCommand(
                    "INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
                    "VALUES(@ts,@user,N'contract',@id,N'create',@details,@id,NULL)", conn, tx);
                log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
                log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
                log.Parameters.Add("@id", SqlDbType.BigInt).Value = restId.Value;
                log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                    restName + SqlActLifecycleCommand.CreationMarker(op);
                if (SqlDmlCount.Execute(log) != 1)
                    throw new DBConcurrencyException("Создание остатка не записано в журнал.");
            }
        }
        else if (operation is not null)
            throw new SqlWriteDependencyException("Остаток уже создан. Обновите этапы.");
        SyncRestCore(conn, tx, fullId, restId.Value, verifyMoney: operation is not null, distribution: distribution,
            afterRestMoney: afterFinalWrite is null ? null : () => afterFinalWrite(restId.Value));
        return restId.Value;
    }

    /// <summary>Привести «Остаток» в соответствие (stages.sync_rest): количества = полное − этапы,
    /// имена/единицы/цены — как в полном КП. Возвращает число изменений.</summary>
    public static int SyncRest(string connectionString, long fullId, string expectedRevision,
        CellWriteBaseline? documentBaseline = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckStageRevision(conn, tx, fullId, expectedRevision, documentBaseline);
        RequireEditableFull(conn, tx, fullId);
        var restId = RestDoc(conn, tx, fullId);
        var changed = 0;
        if (restId is not null) changed = SyncRestCore(conn, tx, fullId, restId.Value);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
        return changed;
    }

    /// <summary>
    /// Same signed-document/ownership guard as SetStageQty, but also used by
    /// bulk actions ("Весь остаток", "Очистить"). A stale dialog must never
    /// overwrite a signed or another KP's stage.
    /// </summary>
    private static string? StageWriteProblem(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId) =>
        StageGuardProblem(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Quantity);

    // Stage mutations use the full KP, never the isolated stage, as their
    // comparison scope. Keep legacy callers strict and all live guards intact.
    private static CellWriteBaseline? RequireStageDocumentBaseline(SqlConnection conn, SqlTransaction tx,
        long fullId, string expectedRevision, string currentRevision, CellWriteBaseline? baseline)
    {
        if (baseline is not null && baseline.ContractId != fullId)
            throw new DBConcurrencyException("Исходный снимок относится к другому полному КП.");
        return SqlServerDatabase.RequireDocumentBaseline(conn, tx, baseline?.ContractId ?? 0,
            expectedRevision, currentRevision, baseline);
    }

    private static void CheckStageRevision(SqlConnection conn, SqlTransaction tx, long fullId,
        string expectedRevision, CellWriteBaseline? baseline)
    {
        if (baseline is null)
        {
            SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
            return;
        }
        var rev = SqlServerDatabase.LockRevision(conn, tx)
            ?? throw new DBConcurrencyException("Отсутствует meta.rev.");
        _ = RequireStageDocumentBaseline(conn, tx, fullId, expectedRevision, rev, baseline);
    }

    /// <summary>Resolve the start of a coherent read fence for a stage dialog.</summary>
    public static string CheckStageReadRevision(SqlConnection conn, long fullId,
        string expectedRevision, CellWriteBaseline? baseline)
    {
        var head = SqlServerDatabase.Revision(conn);
        if (string.IsNullOrWhiteSpace(head) || (baseline is not null && baseline.ContractId != fullId))
            throw new DBConcurrencyException("Этапы изменились. Обновите смету.");
        if (head != expectedRevision)
        {
            var current = baseline is null ? null :
                SqlServerDatabase.ReadCellWriteBaseline(conn, null, baseline.ContractId);
            if (baseline?.MatchesDocument(current) != true || SqlServerDatabase.Revision(conn) != head)
                throw new DBConcurrencyException("Изменилось распределение этого КП. Обновите смету.");
        }
        return head;
    }

    /// <summary>Весь остаток — в этап (stages.put_rest).</summary>
    public static (SqlServerDatabase.SaveResult Result, int Rows) PutRest(string connectionString,
        long fullId, long stageId, string expectedRevision, CellWriteBaseline? documentBaseline = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return (SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision), 0);
        CellWriteBaseline? documentBefore;
        try { documentBefore = RequireStageDocumentBaseline(conn, tx, fullId, expectedRevision, rev, documentBaseline); }
        catch (DBConcurrencyException ex) { return (SqlServerDatabase.SaveResult.Fail(ex.Message, rev), 0); }
        if (StageWriteProblem(conn, tx, fullId, stageId) is { } problem)
            return (SqlServerDatabase.SaveResult.Fail(problem, rev), 0);
        var n = PutRestCore(conn, tx, fullId, stageId);
        RefreshAllocationMoneyAndRest(conn, tx, fullId, [stageId], stageId);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, documentBefore?.ContractId ?? 0,
            expectedRevision, rev, updated, documentBefore);
        tx.Commit();
        return (receipt, n);
    }

    /// <summary>Очистить этап (stages.clear): все количества в ноль, деньги пересчитываются.</summary>
    public static SqlServerDatabase.SaveResult ClearStage(string connectionString, long fullId,
        long stageId, string expectedRevision, CellWriteBaseline? documentBaseline = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        CellWriteBaseline? documentBefore;
        try { documentBefore = RequireStageDocumentBaseline(conn, tx, fullId, expectedRevision, rev, documentBaseline); }
        catch (DBConcurrencyException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }
        if (StageWriteProblem(conn, tx, fullId, stageId) is { } problem)
            return SqlServerDatabase.SaveResult.Fail(problem, rev);
        var (_, rows) = StageTable(conn, fullId, tx);
        var existing = StageExistingRowReader.ReadStage(conn, tx, stageId);
        foreach (var row in rows)
        {
            if (existing.TryGetValue(row.SrcId, out var mine))
                SetQtyCore(conn, tx, stageId, fullId, row, 0m, mine.Id);
        }
        RefreshAllocationMoneyAndRest(conn, tx, fullId, [stageId], stageId);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, documentBefore?.ContractId ?? 0,
            expectedRevision, rev, updated, documentBefore);
        tx.Commit();
        return receipt;
    }

    /// <summary>Переименовать этап (stages.rename): «база — текст».</summary>
    public static void RenameStage(string connectionString, long fullId, long stageId,
        string text, string expectedRevision, CellWriteBaseline? documentBaseline = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckStageRevision(conn, tx, fullId, expectedRevision, documentBaseline);
        RenameStageCore(conn, tx, fullId, stageId, text);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
    }

    private static void RenameStageCore(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, string text)
    {
        RequireEditableStage(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Rename);
        WriteStageName(conn, tx, fullId, stageId,
            StageMutationPolicy.ComposeName(ContractName(conn, tx, fullId), text));
    }

    // Shared DML only: caller has checked the stage's editable state and
    // either legacy revision or the exact scoped original.
    internal static void WriteStageName(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, string stageName, string? expectedName = null)
    {
        using var update = new SqlCommand("", conn, tx);
        BindStageNameUpdate(update,fullId,stageId,stageName,expectedName);
        if (SqlDmlCount.Execute(update) != 1)
            throw new DBConcurrencyException(expectedName is null ? "Этап изменил принадлежность." :
                "Этап изменил принадлежность или исходное название.");
    }

    internal static void BindStageNameUpdate(SqlCommand update,long fullId,long stageId,string stageName,string? expectedName)
    {
        if (stageName.Length > 255)
            throw new ArgumentException("Название этапа слишком длинное.", nameof(stageName));
        if (expectedName is {Length: > 255})
            throw new ArgumentException("Исходное название этапа слишком длинное.", nameof(expectedName));
        update.CommandText = "UPDATE dbo.contracts SET name=@name WHERE id=@id AND stage_of=@full";
        if (expectedName is not null)
        {
            // SQL character equality pads trailing blanks and can ignore case.
            // Compare exact stored UTF-16 bytes and lengths with the scoped original.
            update.CommandText += " AND DATALENGTH(name)=DATALENGTH(@expectedName)" +
                " AND CONVERT(varbinary(max),name)=CONVERT(varbinary(max),@expectedName)";
            update.Parameters.Add("@expectedName",SqlDbType.NVarChar,255).Value=expectedName;
        }
        update.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = stageName;
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
        update.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
    }

    /// <summary>«Сумма по договору» этапа — для сверки; включает синхронизацию денег полного КП.</summary>
    public static void SetStageTarget(string connectionString, long stageId,
        decimal? sum, string expectedRevision, long? expectedFullId = null,
        CellWriteBaseline? documentBaseline = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckStageRevision(conn, tx, expectedFullId ?? (long?)documentBaseline?.ContractId ?? 0L,
            expectedRevision, documentBaseline);
        if (sum is < 0m || sum > NumberText.MaxNumber)
            throw new ArgumentOutOfRangeException(nameof(sum), "Недопустимая сумма договора.");
        var fullId = ParentForStage(conn, tx, stageId);
        if ((expectedFullId is long expected && expected != fullId) ||
            (documentBaseline is not null && documentBaseline.ContractId != fullId))
            throw new DBConcurrencyException("Этап не принадлежит выбранному полному КП.");
        SetStageTargetCore(conn, tx, fullId, stageId, sum);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
    }

    private static void SetStageTargetCore(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, decimal? sum)
    {
        RequireEditableStage(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Target);
        WriteStageTarget(conn, tx, fullId, stageId, sum);
        SyncParentMoney(conn, tx, fullId);
    }

    internal static void WriteStageTarget(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, decimal? sum)
    {
        using (var update = new SqlCommand(
            "UPDATE dbo.contracts SET stage_sum=@sum WHERE id=@id AND stage_of=@full", conn, tx))
        {
            update.Parameters.Add("@sum", SqlDbType.Float).Value =
                sum is null ? DBNull.Value : (object)(double)sum.Value;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            update.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            if (SqlDmlCount.Execute(update) != 1)
                throw new DBConcurrencyException("Этап изменил принадлежность.");
        }
    }

    /// <summary>Удалить этап: копия в корзину, защита и перечитывание денег полного КП
    /// (delete_contract + sync_parent_money).</summary>
    public static void DeleteStage(string connectionString, long stageId, string expectedRevision,
        long? expectedFullId = null, CellWriteBaseline? documentBaseline = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckStageRevision(conn, tx, expectedFullId ?? (long?)documentBaseline?.ContractId ?? 0L,
            expectedRevision, documentBaseline);
        var fullId = ParentForStage(conn, tx, stageId);
        if ((expectedFullId is long expected && expected != fullId) ||
            (documentBaseline is not null && documentBaseline.ContractId != fullId))
            throw new DBConcurrencyException("Этап не принадлежит выбранному полному КП.");
        DeleteStageCore(conn, tx, fullId, stageId);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
    }

    internal static long DeleteStageCore(SqlConnection conn, SqlTransaction tx, long fullId, long stageId,
        SqlServerTrash.StageDeletionProof? proof = null, Guid? operation = null, Action? afterRefresh = null, Action<long>? recordEmptyRest = null)
    {
        if (proof?.EmptyRestSource is not null)
        {
            SqlServerTrash.RequireLifecyclePair(conn, tx, true, SqlStageDeleteCommand.FixtureKind, SqlStageRestoreCommand.FixtureKind, default);
            if (tx.IsolationLevel != IsolationLevel.ReadCommitted || operation is not Guid || recordEmptyRest is null ||
                afterRefresh is not null || proof.Systems != 0 || proof.Positions != 0)
                throw new SqlWriteDependencyException("Изменился подтверждённый пустой остаток.");
        }
        else
            RequireEditableStage(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Delete);
        RequireStageLifecycleSafety(conn, tx, stageId, proof is not null ? fullId : null, checkDependents: true);
        var info = DescribeContract(conn, tx, stageId);
        var trashId = proof is null ? SqlServerTrash.KeepContract(conn, tx, stageId, allowStage: true) :
            SqlServerTrash.KeepStageContract(conn, tx, stageId, proof);
        LogDelete(conn, tx, stageId, $"{info.ObjectName}: {info.Title}" +
            (operation is Guid op ? $" | S1:{op:N}:trash:{trashId}" : ""));
        if (proof?.EmptyRestSource is { } expected)
        {
            // The trash INSERT and audit can fire triggers. Never cascade or
            // discard even one new row or an edited header after those writes.
            if (ReadEmptyRestProof(conn, tx, fullId, stageId, true, default).SourceDigest != expected ||
                SqlServerTrash.CaptureEmptyRestDeletionProof(conn, tx, stageId, expected) != proof)
                throw new SqlWriteDependencyException("Остаток изменён после записи корзины.");
        }
        else DeleteStageRows(conn, tx, stageId, proof);
        using (var delete = new SqlCommand("DELETE FROM dbo.contracts WHERE id=@id AND stage_of=@full", conn, tx))
        {
            delete.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            delete.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            if (SqlDmlCount.Execute(delete) != 1)
                throw new DBConcurrencyException("Этап изменил принадлежность.");
        }
        if (proof?.EmptyRestSource is not null) recordEmptyRest!(trashId);
        else RefreshStageGroup(conn, tx, fullId, verifyMoney: proof is not null, afterRefresh: afterRefresh);
        return trashId;
    }

    internal static void RefreshStageGroup(SqlConnection conn, SqlTransaction tx, long fullId, bool verifyMoney = false,
        IReadOnlyList<StageTableRow>? distribution = null, Action? afterRefresh = null)
    {
        if (RestDoc(conn, tx, fullId) is long restId)
        {
            if (verifyMoney)
            {
                SyncRestCore(conn, tx, fullId, restId, verifyMoney: true, distribution: distribution,
                    afterRestMoney: () =>
                    {
                        var wroteParent = SyncParentMoney(conn, tx, fullId) is not null;
                        afterRefresh?.Invoke();
                        return wroteParent || afterRefresh is not null;
                    });
                return;
            }
            SyncRestCore(conn, tx, fullId, restId, distribution: distribution);
        }
        SyncParentMoney(conn, tx, fullId);
        afterRefresh?.Invoke();
    }

    // All allocations and derived amounts/rest use the same caller transaction.
    private static void RefreshAllocationMoneyAndRest(SqlConnection conn, SqlTransaction tx,
        long fullId, IEnumerable<long> stageIds, long? excludedRestId = null, bool verify = false,
        List<StageMoneyRefresh>? allocationPlans = null, Func<bool>? afterFinalWrite = null)
    {
        // Verify the exact plans only after every stage and remainder write.
        // Later DML (including trigger side effects) must not invalidate an
        // earlier stage whose money has already been checked.
        List<StageMoneyRefresh>? deferred = verify ? allocationPlans ?? new() : null;
        RefreshMoneyForStages(conn, tx, fullId, stageIds, verify, deferred);
        var rest = RestDoc(conn, tx, fullId);
        if (rest is long restId && restId != excludedRestId)
            SyncRestCore(conn, tx, fullId, restId, verifyMoney: verify, afterRestMoney: afterFinalWrite, deferredMoney: deferred);
        else afterFinalWrite?.Invoke();
        if (deferred is not null)
            foreach (var chunk in deferred.Chunk(250))
                VerifyRefreshedStageMoney(conn, tx, fullId, chunk);
    }

    private static int SyncRestCore(SqlConnection conn, SqlTransaction tx, long fullId, long restId,
        bool verifyMoney = false, IReadOnlyList<StageTableRow>? distribution = null,
        Func<bool>? afterRestMoney = null, List<StageMoneyRefresh>? deferredMoney = null)
    {
        RequireRestNotUsedInActs(conn, tx, restId);
        var changed = 0;
        var rows = distribution ?? (verifyMoney
            ? ReadStageDistributionCore(conn, fullId, tx, default).Rows : StageTable(conn, fullId, tx).Rows);
        var sourceIds = rows.Select(row => row.SrcId).ToHashSet();
        RestComponentRefreshPlan? componentPlan = null;
        var restBySource = verifyMoney
            ? ReadRestRootsAndComponents(conn, tx, fullId, restId, rows, out componentPlan)
            : StageExistingRowReader.ReadStage(conn, tx, restId);
        Action<long, long>? recordCreated = componentPlan is null ? null : componentPlan.RecordCreated;
        var fieldSync = new List<(long Destination, long Source)>(250);
        var emptied = verifyMoney ? new HashSet<long>() : null;
        var createdRoots = verifyMoney ? new Dictionary<long, long>() : null;
        var removedRows = verifyMoney ? new HashSet<long>() : null;
        var removedSections = verifyMoney ? new List<long>() : null;
        foreach (var row in rows)
        {
            var want = StageAllocationCommandPolicy.ComputedRest(row.Rest);
            restBySource.TryGetValue(row.SrcId, out var existing);
            long? mine = existing?.Id;
            if (mine is null)
            {
                if (want > 0m)
                {
                    componentPlan?.Prepare(row.SrcId);
                    var stageSystemId = StageSystemFor(conn, tx, restId, fullId, row.SystemId);
                    var restParent = CopyStageRow(conn, tx, restId, stageSystemId, row.SrcId, (double)want, null);
                    createdRoots?.Add(row.SrcId, restParent);
                    SyncStageChildren(conn, tx, restId, row.SrcId, restParent, stageSystemId, row.Qty, want,
                        commitmentChecked: true, exactNativeQuantity: verifyMoney, onCreated: recordCreated);
                    changed++;
                }
            }
            else if (want <= (decimal)Eps)
            {
                // Python set_qty(..., 0) removes the old rest row, unless
                // it is protected by a KS/issue reference (then rollback).
                DropRestRow(mine.Value);
                changed++;
            }
            else if (verifyMoney
                ? !MatchesNativeStageChildQuantity(existing!.NativeQuantity, (double)want)
                : !StageAllocationCommandPolicy.MatchesQuantity(existing!.Quantity, want))
            {
                // In the scoped path even a hidden native quantity change
                // must pass the existing commitment guard before DML.
                if (verifyMoney)
                {
                    RequireStageUncommitted(conn, tx, mine.Value);
                    componentPlan!.Prepare(row.SrcId);
                    SetQtyCore(conn, tx, restId, fullId, row.SrcId, row.SystemId, row.Qty,
                        want, mine.Value, qtyFormula: null, inlineEdit: false,
                        scopedCommitmentChecked: true, exactNativeQuantity: true, onCreatedComponent: recordCreated);
                }
                else SetQtyCore(conn, tx, restId, fullId, row, want, mine.Value);
                changed++;
            }
            if (mine is long id && want > (decimal)Eps)
            {
                fieldSync.Add((id, row.SrcId));
                if (fieldSync.Count == 250)
                {
                    changed += SyncSameFields(conn, tx, fullId, restId, fieldSync);
                    fieldSync.Clear();
                }
            }
        }
        if (fieldSync.Count != 0)
            changed += SyncSameFields(conn, tx, fullId, restId, fieldSync);
        // Строки, удалённые из полного КП, уходят и из остатка.
        foreach (var (srcId, existing) in restBySource)
        {
            if (!sourceIds.Contains(srcId))
            {
                DropRestRow(existing.Id);
                changed++;
            }
        }
        if (emptied is not null)
        {
            foreach (var systemId in emptied.OrderBy(id => id))
                if (DropScopedEmptySystem(conn, tx, fullId, restId, systemId))
                    removedSections!.Add(systemId);
        }
        else if (changed > 0) DropEmptySystems(conn, tx, restId);
        if (verifyMoney)
        {
            var actual = StageExistingRowReader.ReadStage(conn, tx, restId);
            var expectedCount = 0;
            foreach (var row in rows)
            {
                var wanted = StageAllocationCommandPolicy.ComputedRest(row.Rest);
                // Preserve the established tiny-remainder behavior.
                var exists = restBySource.ContainsKey(row.SrcId) ? wanted > (decimal)Eps : wanted > 0m;
                if (!exists) continue;
                expectedCount++;
                var expectedId = restBySource.TryGetValue(row.SrcId, out var previous)
                    ? previous.Id : createdRoots!.GetValueOrDefault(row.SrcId);
                if (expectedId <= 0 || !actual.TryGetValue(row.SrcId, out var saved) ||
                    saved.Id != expectedId ||
                    !MatchesNativeStageChildQuantity(saved.NativeQuantity, (double)wanted))
                    throw new InvalidDataException("Не подтверждено количество остатка.");
            }
            if (actual.Count != expectedCount)
                throw new InvalidDataException("Не подтверждён состав остатка.");
            changed += RepairAndConfirmRestRefresh(conn, tx, fullId, restId, rows, actual, afterRestMoney, componentPlan!, deferredMoney);
            VerifyScopedRemovedAllocationRows(conn, tx, removedRows!);
            VerifyScopedRemovedAllocationSections(conn, tx, removedSections!);
        }
        else RefreshMoney(conn, tx, fullId, restId);
        return changed;

        void DropRestRow(long rowId)
        {
            var proof = verifyMoney ? RequireNoAllocationCascade(conn, tx, rowId, capturePhysicalIds: true) : null;
            if (proof is not null)
            {
                foreach (var id in proof.PhysicalIds!)
                    if (removedRows!.Count >= SqlWriteBinaryCodec.MaxItems || !removedRows.Add(id))
                        throw new SqlWriteDependencyException("Состав удаления остатка превышает допустимый пакет или неоднозначен.");
                emptied!.Add(proof.SystemId);
            }
            DropStageRow(conn, tx, rowId, proof);
        }
    }

    private static int SyncSameFields(SqlConnection conn, SqlTransaction tx, long fullId,
        long restId, IReadOnlyList<(long Destination, long Source)> pairs)
    {
        if (pairs.Count is < 1 or > 250) throw new ArgumentOutOfRangeException(nameof(pairs));
        using var update = new SqlCommand { Connection = conn, Transaction = tx };
        update.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        update.Parameters.Add("@rest", SqlDbType.BigInt).Value = restId;
        var values = new string[pairs.Count];
        for (var index = 0; index < pairs.Count; index++)
        {
            values[index] = $"(@dst{index},@src{index})";
            update.Parameters.Add($"@dst{index}", SqlDbType.BigInt).Value = pairs[index].Destination;
            update.Parameters.Add($"@src{index}", SqlDbType.BigInt).Value = pairs[index].Source;
        }
        // Keep the previous field comparison and NULL/zero semantics. Exact
        // source/destination pairs, both document memberships and row links
        // are verified before the set-based update; no inferred IDs.
        update.CommandText = "SET NOCOUNT ON; DECLARE @pairs TABLE(dst bigint PRIMARY KEY,src bigint NOT NULL UNIQUE); " +
            "INSERT @pairs(dst,src) VALUES " + string.Join(",", values) + ";" + $$"""
            IF (SELECT COUNT_BIG(*) FROM @pairs v JOIN dbo.positions dst ON dst.id=v.dst
                JOIN dbo.positions src ON src.id=v.src JOIN dbo.systems d ON d.id=dst.system_id
                JOIN dbo.systems s ON s.id=src.system_id
                WHERE d.contract_id=@rest AND s.contract_id=@full AND dst.stage_src=src.id
                  AND dst.parent_id IS NULL AND src.parent_id IS NULL
                  AND dst.out_of_kp=0 AND src.out_of_kp=0)<>(SELECT COUNT_BIG(*) FROM @pairs)
                THROW 51007,'Rest field scope changed',1;
            UPDATE dst SET dst.name=src.name, dst.unit=src.unit, dst.price=src.price,
                dst.purchase_price=src.purchase_price, dst.note=src.note, dst.work_price=src.work_price,
                dst.area_manual=src.area_manual, dst.num=src.num
            FROM @pairs v JOIN dbo.positions dst ON dst.id=v.dst JOIN dbo.positions src ON src.id=v.src
            WHERE {{RestFieldsDifferSql}};
            """;
        var affected = SqlDmlCount.Execute(update);
        if (affected > pairs.Count) throw new DBConcurrencyException("Не подтверждён состав обновления остатка.");
        return affected;
    }

    private static int PutRestCore(SqlConnection conn, SqlTransaction tx, long fullId, long stageId)
    {
        var n = 0;
        var (_, rows) = StageTable(conn, fullId, tx);
        var existing = StageExistingRowReader.ReadStage(conn, tx, stageId);
        foreach (var row in rows)
        {
            if (!StageAllocationCommandPolicy.HasTransferableRest(row.Rest)) continue;
            existing.TryGetValue(row.SrcId, out var mine);
            SetQtyCore(conn, tx, stageId, fullId, row, (mine?.Quantity ?? 0m) + row.Rest, mine?.Id);
            n++;
        }
        return n;
    }

    private static void SetQtyCore(SqlConnection conn, SqlTransaction tx, long stageId,
        long fullId, StageTableRow row, decimal qty, long? currentId) =>
        SetQtyCore(conn, tx, stageId, fullId, row.SrcId, row.SystemId,
            row.Qty, qty, currentId, qtyFormula: null, inlineEdit: false);

    // One caller-transaction allocation mutation for inline and bulk paths.
    // Preserve the original differences: inline removes quantities <= Eps
    // and prunes empty systems; bulk uses exact zero and no inline pruning.
    // The caller must prove admission, ownership and dependent effects.
    private static void SetQtyCore(SqlConnection conn, SqlTransaction tx, long stageId,
        long fullId, long sourceId, long sourceSystemId, decimal sourceQty,
        decimal qty, long? currentId, string? qtyFormula, bool inlineEdit, ScopedRemoval? removal = null,
        bool? scopedCommitmentChecked = null, bool exactNativeQuantity = false,
        Action<long, long>? onCreatedComponent = null, Action<long, long>? onCreatedRoot = null,
        Action<long, long, long>? onCreatedSection = null)
    {
        // The scoped caller has already compared the native original and
        // performed the commitment check if the root changes. A false proof
        // still lets SyncStageChildren check before a real component change.
        // Legacy callers retain the original quantity-tolerance rule.
        var commitmentChecked = scopedCommitmentChecked ?? false;
        if (scopedCommitmentChecked is null && currentId is long protectedRow)
            commitmentChecked = RequireUncommittedQuantity(conn, tx, protectedRow, qty);

        if (qty <= (inlineEdit ? (decimal)Eps : 0m))
        {
            if (currentId is long rowId)
            {
                DropStageRow(conn, tx, rowId, removal);
                if (inlineEdit)
                {
                    if (removal is not null) DropScopedEmptySystem(conn, tx, fullId, stageId, removal.SystemId);
                    else DropEmptySystems(conn, tx, stageId);
                }
            }
        }
        else if (currentId is null)
        {
            var stageSystemId = StageSystemFor(conn, tx, stageId, fullId, sourceSystemId, onCreated: onCreatedSection);
            currentId = CopyStageRow(conn, tx, stageId, stageSystemId, sourceId, (double)qty, null);
            onCreatedRoot?.Invoke(sourceId, currentId.Value);
            if (!string.IsNullOrEmpty(qtyFormula))
            {
                using var formula = new SqlCommand("UPDATE dbo.positions SET formulas=@f WHERE id=@id", conn, tx);
                formula.Parameters.Add("@f", SqlDbType.NVarChar, -1).Value = StageQtyFormulas(conn, tx, currentId.Value, qtyFormula);
                formula.Parameters.Add("@id", SqlDbType.BigInt).Value = currentId.Value;
                if (SqlDmlCount.Execute(formula) != 1)
                    throw new DBConcurrencyException("Не подтверждена формула этапа.");
            }
            SyncStageChildren(conn, tx, stageId, sourceId, currentId.Value,
                stageSystemId, sourceQty, qty, commitmentChecked: true, exactNativeQuantity: exactNativeQuantity,
                onCreated: onCreatedComponent);
        }
        else
        {
            WriteStageRootQuantity(conn, tx, currentId.Value, (double)qty,
                StageQtyFormulas(conn, tx, currentId.Value, qtyFormula));
            var parentSystem = StageSystemFor(conn, tx, stageId, fullId, sourceSystemId, onCreated: onCreatedSection);
            SyncStageChildren(conn, tx, stageId, sourceId, currentId.Value,
                parentSystem, sourceQty, qty, commitmentChecked, exactNativeQuantity, onCreatedComponent);
        }
    }

    private static void WriteStageRootQuantity(SqlConnection conn, SqlTransaction tx, long id, double? quantity, string? formulas)
    {
        using var update = new SqlCommand("UPDATE dbo.positions SET qty=@q, formulas=@formulas WHERE id=@id", conn, tx);
        update.Parameters.Add("@q", SqlDbType.Float).Value = (object?)quantity ?? DBNull.Value;
        if (formulas is null) update.Parameters.Add("@formulas", SqlDbType.NVarChar, -1).Value = DBNull.Value;
        else update.Parameters.AddWithValue("@formulas", formulas);
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        if (SqlDmlCount.Execute(update) != 1)
            throw new DBConcurrencyException("Позиция этапа изменилась.");
    }

    private static decimal CurrentQty(SqlConnection conn, SqlTransaction tx, long positionId)
    {
        using var cmd = new SqlCommand("SELECT qty FROM dbo.positions WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? 0m : Money.FromDouble(Convert.ToDouble(value, CultureInfo.InvariantCulture));
    }

    private static long? RestDoc(SqlConnection conn, SqlTransaction tx, long fullId)
    {
        using var cmd = new SqlCommand(
            "SELECT TOP(1) id FROM dbo.contracts WHERE stage_of=@id AND stage_rest=1", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = fullId;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static string ContractName(SqlConnection conn, SqlTransaction tx, long contractId)
    {
        using var cmd = new SqlCommand("SELECT name FROM dbo.contracts WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
    }

    private sealed record ContractDeleteInfo(string Title, string ObjectName);

    private static ContractDeleteInfo DescribeContract(SqlConnection conn, SqlTransaction tx, long contractId)
    {
        using var cmd = new SqlCommand(
            "SELECT c.kind,c.number,c.[date],c.name,o.name FROM dbo.contracts c " +
            "JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new ContractDeleteInfo("", "");
        string Text(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
        return new ContractDeleteInfo(
            Documents.ContractTitleText(Text(0), Text(1), Text(2), Text(3)), Text(4));
    }

    private static void LogDelete(SqlConnection conn, SqlTransaction tx, long contractId, string details)
    {
        using var cmd = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'contract',@id,N'delete',@details,@contract,NULL)", conn, tx);
        cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        if (SqlDmlCount.Execute(cmd) != 1)
            throw new DBConcurrencyException("Не подтверждён журнал удаления этапа.");
    }

    private static void DeleteStageRows(SqlConnection conn, SqlTransaction tx, long stageId,
        SqlServerTrash.StageDeletionProof? proof = null)
    {
        // Зависимые строки этапа: как в Python delete_sql_document_tree — строки актов
        // раньше позиций (FK NO ACTION), дети раньше родителей.
        using (var actLines = new SqlCommand(
            "DELETE al FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id WHERE a.contract_id=@id", conn, tx))
        {
            actLines.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            ExecuteDelete(actLines, 0);
        }
        foreach (var table in new[] { "procurement", "movements", "shipment_lines" })
            using (var delete = new SqlCommand(
                $"DELETE t FROM dbo.[{table}] AS t JOIN dbo.positions p ON p.id=t.position_id " +
                "JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@id", conn, tx))
            {
                delete.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
                ExecuteDelete(delete, 0);
            }
        using (var positions = new SqlCommand(
            "DELETE p FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@id", conn, tx))
        {
            positions.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            ExecuteDelete(positions, proof?.Positions ?? 0);
        }
        using (var systems = new SqlCommand(
            "DELETE FROM dbo.systems WHERE contract_id=@id", conn, tx))
        {
            systems.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            ExecuteDelete(systems, proof?.Systems ?? 0);
        }
        using (var actsHead = new SqlCommand(
            "DELETE FROM dbo.acts WHERE contract_id=@id", conn, tx))
        {
            actsHead.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            ExecuteDelete(actsHead, 0);
        }
        using (var smr = new SqlCommand(
            "DELETE FROM dbo.smr_costs WHERE contract_id=@id", conn, tx))
        {
            smr.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            ExecuteDelete(smr, 0);
        }
        using (var attachments = new SqlCommand(
            "DELETE FROM dbo.attachments WHERE contract_id=@id", conn, tx))
        {
            attachments.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            ExecuteDelete(attachments, 0);
        }
        using (var specs = new SqlCommand(
            "DELETE FROM dbo.spec_revisions WHERE contract_id=@id", conn, tx))
        {
            specs.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            ExecuteDelete(specs, 0);
        }

        void ExecuteDelete(SqlCommand command, int expected)
        {
            if (proof is null) command.ExecuteNonQuery();
            else if (SqlDmlCount.Execute(command) != expected)
                throw new DBConcurrencyException("Состав удаляемых строк этапа изменился.");
        }
    }

    // Common insertion/identity allocation for a normal stage and the
    // computed rest. The caller retains its permission, audit and finalization.
    private static long CreateStageCore(SqlConnection conn, SqlTransaction tx, long fullId,
        string fullName, out int nextNo)
    {
        using (var no = new SqlCommand(
            "SELECT COALESCE(MAX(stage_no),0)+1 FROM dbo.contracts WHERE stage_of=@id", conn, tx))
        {
            no.Parameters.Add("@id", SqlDbType.BigInt).Value = fullId;
            nextNo = SqlInteger.RequireInt32(no.ExecuteScalar());
        }
        fullName = fullName.Trim();
        var stageName = fullName.Length > 0 ? $"{fullName} — Этап {nextNo}" : $"Этап {nextNo}";
        using var insert = new SqlCommand(
            @"DECLARE @created TABLE(id bigint NOT NULL); INSERT dbo.contracts
              (object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,
               transport_amount,source_file,source_sheet,[order],created_at,
               company_id,base_contract_id,smr_mode,smr_percent,note,kp_phase,
               stage_rest,form,m2_mode,pnr_amount,transport_note,locked,locked_by,
               stage_of,stage_no)
              OUTPUT INSERTED.id INTO @created
              SELECT c.object_id,N'kp',@name,N'',c.number,c.[date],c.vat_rate,0,
                     0,N'',N'',
                     (SELECT COALESCE(MAX([order]),0)+1 FROM dbo.contracts WHERE object_id=c.object_id),
                     SYSDATETIME(),c.company_id,NULL,c.smr_mode,c.smr_percent,N'',c.kp_phase,
                     0,c.form,c.m2_mode,0,N'',0,N'',c.id,@no
              FROM dbo.contracts c WHERE c.id=@full; SELECT id FROM @created;", conn, tx);
        insert.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = stageName;
        insert.Parameters.Add("@no", SqlDbType.Int).Value = nextNo;
        insert.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        var created = SqlInteger.RequireInt64(insert.ExecuteScalar());
        SqlServerAgreements.AttachNewDocument(conn, tx, created);
        return created;
    }

    private static void Execute(SqlConnection conn, SqlTransaction tx, string sql, long id)
    {
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    private static long ObjectOfContract(SqlConnection conn, SqlTransaction tx, long contractId)
    {
        using var cmd = new SqlCommand("SELECT object_id FROM dbo.contracts WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        return SqlInteger.RequireInt64(cmd.ExecuteScalar() ?? 0L);
    }
}
