using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Fail-closed equipment-control import. Unlike legacy ImportPlan it never matches
/// by name alone, overwrites manual values, or creates movements/estimate positions.
/// </summary>
public static partial class SqlServerProcurement
{
    public sealed record SheetRow(
        long? PositionId, string System, string Name, string Unit, decimal Quantity,
        string Supplier, string Stage, string OrderRef, string InvoiceRef,
        decimal? CostPrice, DateTime? DueDate, string Replacement, string Note)
    {
        public int SourceRow { get; init; }
    }

    public sealed record SheetCandidate(
        long Id, string System, string Name, string Unit, decimal Quantity, bool Linked,
        long? SupplierId, string Supplier, string Stage, string OrderRef, string InvoiceRef,
        decimal? CostPrice, DateTime? DueDate, string Replacement, string Note)
    {
        // Only the owned snapshot needs this exact collateral value to
        // distinguish an already-correct source from a legacy shop transition.
        internal string? NativeSource { get; init; }
    }

    public sealed record SheetDecision(int RowNumber, long? PositionId, string State, string Reason)
    {
        // RowNumber is also the compact offset used by the existing DML.
        // Never use workbook offsets to address the parsed rows.
        public int WorkbookRow(IReadOnlyList<SheetRow> rows)
        {
            var index = RowNumber - 2;
            return index >= 0 && index < rows.Count && rows[index].SourceRow > 0
                ? rows[index].SourceRow : RowNumber;
        }
    }
    public sealed record SheetPreview(string Revision, IReadOnlyList<SheetDecision> Decisions)
    {
        public int Ready => Decisions.Count(x => x.State == "READY");
        public int Blocked => Decisions.Count(x => x.State == "BLOCKED");
        public int Unchanged => Decisions.Count(x => x.State == "UNCHANGED");
    }

    private static string SheetNorm(string? value) =>
        string.Join(' ', (value ?? "").Replace('ё', 'е').Replace('Ё', 'Е')
            .Replace('\u00a0', ' ').Trim().ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static (string System, string Name, string Unit, decimal Qty) SheetKey(
        string system, string name, string unit, decimal qty) =>
        (SheetNorm(system), SheetNorm(name), SheetNorm(unit).TrimEnd('.'), qty);

    // Keep exact existing spelling, whitespace and case when normalized values agree.
    public static string FillSheetText(string existing, string proposed) =>
        string.IsNullOrWhiteSpace(existing) ? proposed.Trim() : existing;

    private static string SheetStage(string existing, string proposed) =>
        FillSheetText(existing, string.IsNullOrWhiteSpace(proposed) ? "" : NormalizeStage(proposed));

    private static string SheetSource(string stage, string supplier) =>
        stage is "shop_queued" or "shop_work" ||
        (!string.IsNullOrWhiteSpace(supplier) && supplier.Trim().StartsWith("цех", StringComparison.OrdinalIgnoreCase))
            ? "shop" : "buy";

    private static bool SheetConflicts(string proposed, string existing) =>
        !string.IsNullOrWhiteSpace(proposed) && !string.IsNullOrWhiteSpace(existing) &&
        SheetNorm(proposed) != SheetNorm(existing);

    /// <summary>
    /// Explicit position ID resolves collisions. Otherwise system, name, unit and
    /// quantity must point to EXACTLY one position. Duplicated input is blocked.
    /// Existing non-empty manual values cannot be replaced.
    /// </summary>
    public static IReadOnlyList<SheetDecision> PlanSheet(
        IReadOnlyList<SheetRow> rows, IReadOnlyList<SheetCandidate> candidates, bool contractLocked)
    {
        var byId = candidates.ToDictionary(x => x.Id);
        // Explicit IDs never fall back to a composite key. Build that index
        // only for a sheet that actually contains a row without an ID.
        var byKey = rows.Any(r => r.PositionId is null)
            ? candidates.GroupBy(x => SheetKey(x.System, x.Name, x.Unit, x.Quantity))
                .ToDictionary(g => g.Key, g => g.ToArray())
            : null;
        var result = new List<SheetDecision>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            SheetDecision Block(string reason, long? id = null) => new(i + 2, id, "BLOCKED", reason);
            if (contractLocked) { result.Add(Block("Договор заблокирован.")); continue; }
            if (string.IsNullOrWhiteSpace(row.System) || string.IsNullOrWhiteSpace(row.Name) ||
                string.IsNullOrWhiteSpace(row.Unit) || row.Quantity < 0m ||
                decimal.Round(row.Quantity, 6) != row.Quantity)
            {
                result.Add(Block("Нужны система, наименование, единица и корректное количество."));
                continue;
            }
            if (row.CostPrice is < 0m or > 1_000_000_000m ||
                row.CostPrice is decimal cp && decimal.Round(cp, 2) != cp)
            {
                result.Add(Block("Цена закупки должна быть неотрицательной, с точностью до копейки."));
                continue;
            }
            if (row.Supplier.Length > 255 || row.OrderRef.Length > 128 ||
                row.InvoiceRef.Length > 128 || row.Replacement.Length > 1000 ||
                row.Note.Length > 4000)
            {
                result.Add(Block("Слишком длинное значение в импортируемой строке."));
                continue;
            }
            var key = SheetKey(row.System, row.Name, row.Unit, row.Quantity);
            SheetCandidate? candidate = null;
            if (row.PositionId is long explicitId)
            {
                if (explicitId <= 0 || !byId.TryGetValue(explicitId, out candidate) ||
                    SheetKey(candidate.System, candidate.Name, candidate.Unit, candidate.Quantity) != key)
                {
                    result.Add(Block("ID не найден в договоре или реквизиты позиции отличаются.", explicitId));
                    continue;
                }
            }
            else if (byKey is null || !byKey.TryGetValue(key, out var matches) || matches.Length == 0)
            {
                result.Add(Block("Строка не найдена; автоматическое добавление вне КП запрещено."));
                continue;
            }
            else if (matches.Length != 1)
            {
                result.Add(Block("Неоднозначное совпадение; укажите ID позиции."));
                continue;
            }
            else candidate = matches[0];

            var existing = candidate!;
            if (EstimateStatistics.IsWorkName(existing.Name))
            {
                result.Add(Block("Работы не относятся к закупаемым материалам.", existing.Id));
                continue;
            }
            if (existing.Linked)
            {
                result.Add(Block("Есть КС, движение или ведомость; импорт в эту строку запрещён.", existing.Id));
                continue;
            }
            string stage;
            try { stage = string.IsNullOrWhiteSpace(row.Stage) ? "" : NormalizeStage(row.Stage); }
            catch (ArgumentException)
            {
                result.Add(Block("Неизвестный закупочный статус.", existing.Id));
                continue;
            }
            string? conflict = null;
            if (SheetConflicts(row.Supplier, existing.Supplier)) conflict = "Поставщик уже задан вручную.";
            else if (SheetConflicts(stage, existing.Stage)) conflict = "Статус уже задан.";
            else if (SheetConflicts(row.OrderRef, existing.OrderRef)) conflict = "Номер заявки уже задан.";
            else if (SheetConflicts(row.InvoiceRef, existing.InvoiceRef)) conflict = "Номер счёта уже задан.";
            else if (row.CostPrice is decimal cost && existing.CostPrice is decimal old &&
                cost != old) conflict = "Закупочная цена уже задана; перезапись запрещена.";
            else if (row.DueDate is DateTime due && existing.DueDate is DateTime oldDue &&
                due.Date != oldDue.Date) conflict = "Срок поставки уже задан.";
            else if (SheetConflicts(row.Replacement, existing.Replacement)) conflict = "Замена уже задана.";
            else if (SheetConflicts(row.Note, existing.Note)) conflict = "Примечание уже задано.";
            if (conflict is not null)
            {
                result.Add(Block(conflict, existing.Id));
                continue;
            }
            var changes = (row.Supplier.Trim().Length > 0 && existing.Supplier.Trim().Length == 0) ||
                (stage.Length > 0 && existing.Stage.Length == 0) ||
                (row.OrderRef.Trim().Length > 0 && existing.OrderRef.Trim().Length == 0) ||
                (row.InvoiceRef.Trim().Length > 0 && existing.InvoiceRef.Trim().Length == 0) ||
                (row.CostPrice is not null && existing.CostPrice is null) ||
                (row.DueDate is not null && existing.DueDate is null) ||
                (row.Replacement.Trim().Length > 0 && existing.Replacement.Trim().Length == 0) ||
                (row.Note.Trim().Length > 0 && existing.Note.Trim().Length == 0);
            result.Add(new SheetDecision(i + 2, existing.Id,
                changes ? "READY" : "UNCHANGED", changes ? "Можно заполнить пустые поля." : "Данных для изменения нет."));
        }
        var duplicateIds = result.Where(x => x.PositionId.HasValue)
            .GroupBy(x => x.PositionId!.Value)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return result.Select(x => x.PositionId is long id && duplicateIds.Contains(id)
            ? x with { State = "BLOCKED", Reason = "Дублирование позиции в импортируемом листе." }
            : x).ToArray();
    }

    // The preview and atomic invoice writer must agree on every relation that
    // removes a position from the allowed set. Writes protect the searched
    // position ranges until their transaction commits.
    private static string SheetLinkedSql(bool protectUntilCommit)
    {
        var hint=protectUntilCommit ? " WITH (HOLDLOCK)" : "";
        return "EXISTS(SELECT 1 FROM dbo.act_lines al"+hint+" WHERE al.position_id=p.id) "+
            "OR EXISTS(SELECT 1 FROM dbo.movements m"+hint+" WHERE m.position_id=p.id) "+
            "OR EXISTS(SELECT 1 FROM dbo.shipment_lines sl"+hint+" WHERE sl.position_id=p.id)";
    }

    private static (bool Locked, List<SheetCandidate> Candidates) SheetSnapshot(
        SqlConnection conn, SqlTransaction? tx, int contractId, int? rowLimit = null,
        bool ownedSnapshot = false, CancellationToken token = default, IReadOnlyList<long>? invoiceTargets = null,
        bool requireExactTargets = false, SqlFeedProjectionBudget? budget = null)
    {
        token.ThrowIfCancellationRequested();
        if (ownedSnapshot != (budget is not null))
            throw new InvalidOperationException("Owned sheet reads require one shared projection budget.");
        bool locked;
        using (var contract = new SqlCommand(
            "SELECT c.locked FROM dbo.contracts c" + (tx is null || ownedSnapshot ? "" : " WITH (UPDLOCK,HOLDLOCK)") +
            " JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id " +
            "AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            contract.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            var flag = SqlReadCancellation.Scalar(contract,token);
            if (flag is null || flag is DBNull)
                throw new InvalidOperationException("Договор не найден.");
            locked = SqlFlag.Require(flag);
        }
        var result = new List<SheetCandidate>();
        if(invoiceTargets is not null && (!ownedSnapshot || invoiceTargets.Count is <1 or >MaxOwnedSheetInvoiceRows))
            throw new SqlWriteDependencyException("Недопустимый ограниченный набор счетов.");
        // A bounded read transport is not a business write batch. Every chunk
        // uses the same caller transaction, and no partial candidate set escapes.
        void ReadCandidates(IReadOnlyList<long>? batch)
        {
            string[] targetParameters = batch is null ? [] : Enumerable.Range(0,batch.Count)
                .Select(i => "@invoiceTarget"+i.ToString(CultureInfo.InvariantCulture)).ToArray();
            using (var cmd = new SqlCommand(
                (rowLimit.HasValue ? "SELECT TOP (@rowLimit) " : "SELECT ") + "p.id,sy.name,p.name,p.unit,p.qty,pr.supplier_id,ISNULL(sup.name,N'')," +
                "ISNULL(pr.stage,N''),ISNULL(pr.order_ref,N''),ISNULL(pr.invoice_ref,N'')," +
                "COALESCE(pr.cost_price,p.purchase_price),pr.due_date,ISNULL(pr.replacement,N''),ISNULL(pr.note,N'')," +
                "CASE WHEN "+SheetLinkedSql(protectUntilCommit:false)+" THEN 1 ELSE 0 END AS linked " +
                (ownedSnapshot ? ",pr.source " : "") +
                "FROM dbo.positions p" + (tx is null || ownedSnapshot ? "" : " WITH (UPDLOCK,HOLDLOCK)") +
                " JOIN dbo.systems sy ON sy.id=p.system_id " +
                "LEFT JOIN dbo.procurement pr ON pr.position_id=p.id " +
                "LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id " +
                "WHERE sy.contract_id=@contract" +
                (targetParameters.Length==0 ? "" : " AND p.id IN ("+string.Join(",",targetParameters)+")") +
                " ORDER BY sy.[order],sy.id,p.[order],p.id", conn, tx))
            {
                if (rowLimit is int max) cmd.Parameters.Add("@rowLimit", SqlDbType.Int).Value =
                    batch is null ? max : Math.Min(max, batch.Count + 1);
                for(var i=0;i<targetParameters.Length;i++)
                    cmd.Parameters.Add(targetParameters[i],SqlDbType.BigInt).Value=batch![i];
                cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
                using var r = SqlReadCancellation.ExecuteReader(cmd,token);
                while (r.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (budget is not null)
                    {
                        // Charge every projected text column before materializing
                        // the candidate; the same budget covers all read chunks.
                        budget.Charge(r, 1); budget.Charge(r, 2); budget.Charge(r, 3);
                        budget.Charge(r, 6); budget.Charge(r, 7); budget.Charge(r, 8);
                        budget.Charge(r, 9); budget.Charge(r, 12); budget.Charge(r, 13);
                        budget.Charge(r, 15); // owned-only native source
                    }
                    result.Add(new SheetCandidate(
                        SqlInteger.ReadInt64(r, 0),
                        r.GetString(1), r.GetString(2), r.GetString(3),
                        decimal.Round(Convert.ToDecimal(r.GetValue(4), CultureInfo.InvariantCulture), 6),
                        SqlFlag.Read(r, 14),
                        r.IsDBNull(5) ? null : SqlInteger.ReadInt64(r, 5),
                        r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9),
                        r.IsDBNull(10) ? null : Convert.ToDecimal(r.GetValue(10), CultureInfo.InvariantCulture),
                        r.IsDBNull(11) ? null : r.GetDateTime(11),
                        r.GetString(12), r.GetString(13))
                    {
                        NativeSource = ownedSnapshot && !r.IsDBNull(15) ? r.GetString(15) : null
                    });
                }
            }
        }
        if (invoiceTargets is null) ReadCandidates(null);
        else
        {
            foreach (var batch in invoiceTargets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
            {
                token.ThrowIfCancellationRequested();
                var before = result.Count;
                ReadCandidates(batch);
                var received = result.Count - before;
                if (received > batch.Length || (requireExactTargets && received != batch.Length))
                    throw new SqlWriteDependencyException("Изменился исходный состав счетов импорта.");
            }
        }
        return (locked, result);
    }


    // These are preview witnesses, not a journal admission token.
    internal const int MaxOwnedSheetRows = 2500;
    internal const int MaxOwnedSheetCandidates = 10000;
    internal const int MaxOwnedSheetSupplierNames = 64;
    internal sealed record OwnedSheetPlan(int ContractId, SqlWriteFeedCursor Cursor,
        IReadOnlyList<SheetRow> Rows, IReadOnlyList<SheetDecision> Decisions,
        IReadOnlyList<SheetCandidate> Targets, IReadOnlyList<(string Name, long Id)> Suppliers,
        string NativeTargetProof);

    internal static Task<OwnedSheetPlan> PreviewOwnedSheetAsync(string cs, string nonce, int contractId,
        IReadOnlyList<SheetRow> rows, SqlWriteFeedCursor displayed, CancellationToken token)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        if (rows.Count is < 1 or > MaxOwnedSheetRows) throw new ArgumentOutOfRangeException(nameof(rows));
        var input = Array.AsReadOnly(rows.ToArray());
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            return CaptureOwnedSheetPlan(conn, tx, contractId, cursor, input, ct);
        }, token);
    }

    // A fully explicit sheet does not need unrelated contract rows. A mixed
    // or composite sheet still needs the complete candidate set to prove uniqueness.
    // Deduplicate only the read keys: the planner must still reject repeated input rows.
    internal static long[]? ExplicitSheetPreviewIds(IReadOnlyList<SheetRow> rows)
    {
        if (rows.Count is < 1 or > MaxOwnedSheetRows || rows.Any(r => r.PositionId is not > 0))
            return null;
        return rows.Select(r => r.PositionId!.Value).Distinct().OrderBy(id => id).ToArray();
    }

    internal static SqlFeedProjectionBudget CreateOwnedSheetTextBudget(IReadOnlyList<SheetRow> rows,
        CancellationToken token = default)
    {
        if (rows.Count is < 1 or > MaxOwnedSheetRows)
            throw new SqlWriteDependencyException("Недопустимый состав строк импорта.");
        var budget = new SqlFeedProjectionBudget();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            budget.Charge(row.System.Length); budget.Charge(row.Name.Length); budget.Charge(row.Unit.Length);
            budget.Charge(row.Supplier.Length); budget.Charge(row.Stage.Length); budget.Charge(row.OrderRef.Length);
            budget.Charge(row.InvoiceRef.Length); budget.Charge(row.Replacement.Length); budget.Charge(row.Note.Length);
        }
        return budget;
    }

    private static OwnedSheetPlan CaptureOwnedSheetPlan(SqlConnection conn, SqlTransaction tx, int contractId,
        SqlWriteFeedCursor cursor, IReadOnlyList<SheetRow> rows, CancellationToken token,
        IReadOnlySet<long>? expectedInvoiceTargets = null, IReadOnlySet<long>? requiredLegacyFillParity = null)
    {
        token.ThrowIfCancellationRequested();
        var budget = CreateOwnedSheetTextBudget(rows, token);
        // Explicit sheets keep the bounded ID read. For a composite key the
        // previously resolved ID alone cannot prove uniqueness: rerun the
        // original full bounded matcher under the existing contract State fence.
        var targetsForRead=ExplicitSheetPreviewIds(rows);
        if(expectedInvoiceTargets is not null && targetsForRead is not null)
            targetsForRead=RequireInvoiceCandidateIds(rows,expectedInvoiceTargets);
        var limit=targetsForRead is null ? MaxOwnedSheetCandidates + 1 : targetsForRead.Length + 1;
        var snapshot = SheetSnapshot(conn, tx, contractId, limit, ownedSnapshot: true, token:token,
            invoiceTargets:targetsForRead, requireExactTargets:expectedInvoiceTargets is not null && targetsForRead is not null, budget:budget);
        if(expectedInvoiceTargets is not null && targetsForRead is not null &&
            (snapshot.Candidates.Count!=expectedInvoiceTargets.Count ||
                !expectedInvoiceTargets.SetEquals(snapshot.Candidates.Select(c=>c.Id))))
            throw new SqlWriteDependencyException("Изменился исходный состав счетов импорта.");
        if (snapshot.Candidates.Count > MaxOwnedSheetCandidates)
            throw new SqlWriteDependencyException("Слишком много позиций для атомарного предпросмотра импорта.");
        var decisions = PlanSheet(rows, snapshot.Candidates, snapshot.Locked);
        var ids = decisions.Where(d => d.PositionId.HasValue)
            .Select(d => d.PositionId!.Value).ToHashSet();
        // Revalidation may not retarget a unique match or accept a blocked
        // row. RequireSameInvoiceSheet also checks the exact READY/UNCHANGED
        // decision of each reviewed row before any DML.
        if(expectedInvoiceTargets is not null &&
            (!expectedInvoiceTargets.SetEquals(ids) || decisions.Any(d=>d.State is not ("READY" or "UNCHANGED"))))
            throw new SqlWriteDependencyException("Изменился исходный состав счетов импорта.");
        var targets = snapshot.Candidates.Where(c => ids.Contains(c.Id)).OrderBy(c => c.Id).ToArray();
        // A blocked sheet is diagnostic only. Its rejected explicit IDs
        // may not exist in this contract, so never include them in a SQL
        // native proof or resolve suppliers for a non-writable plan.
        if (decisions.Any(d => d.State == "BLOCKED"))
            return new OwnedSheetPlan(contractId, cursor, rows, Array.AsReadOnly(decisions.ToArray()),
                Array.AsReadOnly(targets), [], "");
        var byId = targets.ToDictionary(c => c.Id);
        var names = decisions.Where(d => d.State == "READY" && d.PositionId is long id &&
                string.IsNullOrWhiteSpace(byId[id].Supplier))
            .Select(d => rows[d.RowNumber - 2].Supplier.Trim())
            .Where(n => n.Length != 0).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        if (names.Length > MaxOwnedSheetSupplierNames)
            throw new SqlWriteDependencyException("Слишком много поставщиков для одной операции импорта.");
        var suppliers = new List<(string Name, long Id)>(names.Length);
        // Preserve the server's supplier-name collation, but use one SQL
        // trip and reject every absent/ambiguous name in the whole plan.
        if (names.Length!=0)
        {
            if (names.Any(name=>name.Length>255))
                throw new SqlWriteDependencyException("Имя поставщика превышает допустимую длину.");
            var keys=Enumerable.Range(0,names.Length).Select(i=>i.ToString(CultureInfo.InvariantCulture)).ToArray();
            var values=string.Join(",",keys.Select(key=>"("+key+",@name"+key+")"));
            using var cmd=new SqlCommand("SELECT req.n,found.id FROM (VALUES "+values+") AS req(n,name) "+
                "OUTER APPLY (SELECT TOP (2) s.id FROM dbo.suppliers s WHERE s.name=req.name ORDER BY s.id) AS found "+
                "ORDER BY req.n,found.id;",conn,tx);
            for(var i=0;i<keys.Length;i++)
                cmd.Parameters.Add("@name"+keys[i],SqlDbType.NVarChar,255).Value=names[i];
            var found=new long?[names.Length];
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var ordinal=reader.GetInt32(0);
                if(ordinal<0 || ordinal>=names.Length || reader.IsDBNull(1))
                    throw new SqlWriteDependencyException("Поставщик не найден. Добавьте его до импорта.");
                if(found[ordinal].HasValue)
                    throw new SqlWriteDependencyException("Имя поставщика неоднозначно.");
                found[ordinal]=SqlInteger.ReadInt64(reader,1);
            }
            if(reader.NextResult() || found.Any(id=>id is not >0))
                throw new SqlWriteDependencyException("Не подтверждён состав поставщиков.");
            for(var i=0;i<names.Length;i++) suppliers.Add((names[i],found[i]!.Value));
        }
        token.ThrowIfCancellationRequested();
        return new OwnedSheetPlan(contractId, cursor, rows, Array.AsReadOnly(decisions.ToArray()),
            Array.AsReadOnly(targets), suppliers.AsReadOnly(),
            ReadOwnedSheetNativeProof(conn, tx, contractId, ids, token, requiredLegacyFillParity:requiredLegacyFillParity));
    }

    // Shared owned preview and invoice preservation proof. Hash exact
    // values, including the nullable name behind the existing supplier FK.
    private static string ReadOwnedSheetNativeProof(SqlConnection conn, SqlTransaction tx,
        int contractId, IReadOnlySet<long> ids, CancellationToken token, bool preserveOthersOnly = false,
        IReadOnlySet<long>? invoiceWrites = null, SqlProcurementField field = SqlProcurementField.InvoiceRef,
        IReadOnlySet<long>? requiredLegacyFillParity = null, IReadOnlySet<long>? pairedInvoiceWrites = null)
    {
        if (ids.Count == 0) return "";
        if (ids.Count > MaxOwnedSheetRows || ids.Any(id => id <= 0))
            throw new SqlWriteDependencyException("Недопустимый состав строк импорта.");
        // Exact native positive integers only; no external text in SQL.
        static string IdList(IEnumerable<long> keys) => string.Join(",",keys.OrderBy(id=>id)
            .Select(id=>id.ToString(CultureInfo.InvariantCulture)));
        static string Mask(IReadOnlySet<long> keys) => "CASE WHEN p.id IN ("+IdList(keys)+") THEN NULL ELSE pr.";
        var idList = IdList(ids);
        // Mask only the actual DML targets. Unchanged workbook rows keep
        // their exact invoice and audit metadata in the same native hash.
        if(invoiceWrites is not null && (!preserveOthersOnly || invoiceWrites.Count==0 ||
            !invoiceWrites.IsSubsetOf(ids)) || pairedInvoiceWrites is not null &&
            (invoiceWrites is null || field!=SqlProcurementField.OrderRef || pairedInvoiceWrites.Count==0 ||
                !pairedInvoiceWrites.IsSubsetOf(ids)))
            throw new SqlWriteDependencyException("Недопустимый состав изменений счетов.");
        if(field is not (SqlProcurementField.InvoiceRef or SqlProcurementField.DueDate or SqlProcurementField.Note or
            SqlProcurementField.Replacement or SqlProcurementField.FactCost or SqlProcurementField.OrderRef or SqlProcurementField.Stage or SqlProcurementField.Supplier) ||
            requiredLegacyFillParity is not null && (requiredLegacyFillParity.Count==0 || !requiredLegacyFillParity.IsSubsetOf(ids)))
            throw new SqlWriteDependencyException("Недопустимый состав проверяемых полей импорта.");
        var stage = preserveOthersOnly && field==SqlProcurementField.Stage ? "NULL AS stage" : "pr.stage";
        var skipSupplier=preserveOthersOnly && field==SqlProcurementField.Supplier;
        var supplier = skipSupplier ? "NULL AS supplier_id,NULL AS supplier_name" : "pr.supplier_id,sup.name AS supplier_name";
        var source = preserveOthersOnly && field is (SqlProcurementField.Stage or SqlProcurementField.Supplier) ? "NULL AS source" : "pr.source";
        var order = preserveOthersOnly && field==SqlProcurementField.OrderRef ? "NULL AS order_ref" : "pr.order_ref";
        var invoice = preserveOthersOnly && (field==SqlProcurementField.InvoiceRef || pairedInvoiceWrites?.Count==ids.Count)
            ? "NULL AS invoice_ref" : "pr.invoice_ref";
        if(pairedInvoiceWrites is not null && pairedInvoiceWrites.Count!=ids.Count)
            invoice=Mask(pairedInvoiceWrites)+"invoice_ref END AS invoice_ref";
        var due = preserveOthersOnly && field==SqlProcurementField.DueDate ? "NULL AS due_date" : "pr.due_date";
        var cost = preserveOthersOnly && field==SqlProcurementField.FactCost ?
            "CAST(NULL AS binary(8)) AS cost_price" : "CONVERT(binary(8),pr.cost_price) AS cost_price";
        // Preserve the exact UTF-16 bytes of every unchanged note in a
        // note-only import. JSON escaping does not define the native proof.
        var note = field!=SqlProcurementField.Note ? "pr.note" : preserveOthersOnly
            ? "CAST(NULL AS varbinary(max)) AS note_native" : "CONVERT(varbinary(max),pr.note) AS note_native";
        var replacement = field!=SqlProcurementField.Replacement ? "pr.replacement" : preserveOthersOnly
            ? "CAST(NULL AS varbinary(max)) AS replacement_native" : "CONVERT(varbinary(max),pr.replacement) AS replacement_native";
        var modified = preserveOthersOnly
            ? "NULL AS updated_at,NULL AS updated_by" : "pr.updated_at,pr.updated_by";
        if(invoiceWrites is not null && invoiceWrites.Count!=ids.Count)
        {
            var written=IdList(invoiceWrites);
            var mask=Mask(invoiceWrites);
            if(field==SqlProcurementField.Stage)
            {
                stage=mask+"stage END AS stage";
                source=mask+"source END AS source";
            }
            else if(field==SqlProcurementField.Supplier)
            {
                supplier=mask+"supplier_id END AS supplier_id,CASE WHEN p.id IN ("+written+") THEN NULL ELSE sup.name END AS supplier_name";
                source=mask+"source END AS source";
            }
            else if(field==SqlProcurementField.OrderRef) order=mask+"order_ref END AS order_ref";
            else if(field==SqlProcurementField.InvoiceRef) invoice=mask+"invoice_ref END AS invoice_ref";
            else if(field==SqlProcurementField.DueDate) due=mask+"due_date END AS due_date";
            else if(field==SqlProcurementField.FactCost) cost="CASE WHEN p.id IN ("+written+") THEN NULL ELSE CONVERT(binary(8),pr.cost_price) END AS cost_price";
            else if(field==SqlProcurementField.Replacement) replacement="CASE WHEN p.id IN ("+written+") THEN NULL ELSE CONVERT(varbinary(max),pr.replacement) END AS replacement_native";
            else note="CASE WHEN p.id IN ("+written+") THEN NULL ELSE CONVERT(varbinary(max),pr.note) END AS note_native";
        }
        // Either write legitimately changes row audit metadata, but never
        // mask the other reference outside its own write set.
        var metadataIds=pairedInvoiceWrites is null ? invoiceWrites : invoiceWrites!.Concat(pairedInvoiceWrites).ToHashSet();
        if(metadataIds is not null && metadataIds.Count!=ids.Count)
        {
            var mask=Mask(metadataIds);
            modified=mask+"updated_at END AS updated_at,"+mask+"updated_by END AS updated_by";
        }
        // The legacy model COALESCEs purchase_price and converts nullable
        // text to empty. A narrow single-field fill is parity only when that DML would
        // not fill either native collateral value on any selected row.
        var parity = requiredLegacyFillParity is null ? "" :
            " AND (p.id NOT IN (" + string.Join(",",requiredLegacyFillParity.OrderBy(id=>id).Select(id=>
                id.ToString(CultureInfo.InvariantCulture))) + ") OR (proof.id IS NOT NULL " +
            "AND (proof.cost_price IS NOT NULL OR p.purchase_price IS NULL) " +
            "AND proof.stage IS NOT NULL AND proof.order_ref IS NOT NULL AND proof.invoice_ref IS NOT NULL " +
            "AND proof.replacement IS NOT NULL AND proof.note IS NOT NULL))";
        using var cmd = new SqlCommand("""
            SELECT COUNT_BIG(*),HASHBYTES('SHA2_256',CONVERT(varbinary(max),(
                SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,sy.name AS system_name,
                    p.name,p.unit,CONVERT(binary(8),p.qty) AS qty,
                    CONVERT(binary(8),p.purchase_price) AS purchase_price,
                    pr.id AS procurement_id,pr.position_id,
            """ + supplier + "," + stage + "," + order + "," + invoice + "," + cost + "," + due + "," + replacement + "," + note + "," + source + "," + """

                    pr.paid_date,pr.responsible,pr.direct_to_site,pr.buy_name,
            """ + modified + " " + """

                FROM dbo.positions p
            """ + " JOIN dbo.systems sy ON sy.id=p.system_id LEFT JOIN dbo.procurement pr" +
            " ON pr.position_id=p.id LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id" +
            " WHERE sy.contract_id=@id AND p.id IN (" + idList + ")" + """
                ORDER BY p.id FOR JSON PATH, INCLUDE_NULL_VALUES
            )))
            FROM dbo.positions p
            """ + " JOIN dbo.systems sy ON sy.id=p.system_id" +
            (requiredLegacyFillParity is null ? "" : " LEFT JOIN dbo.procurement proof ON proof.position_id=p.id") +
            " WHERE sy.contract_id=@id AND p.id IN (" + idList + ")" + parity +
            (preserveOthersOnly ? " AND NOT ("+SheetLinkedSql(protectUntilCommit:true)+")" : ""),conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var data=SqlReadCancellation.ExecuteReader(cmd,token);
        if (!data.Read() || SqlInteger.ReadInt64(data,0)!=ids.Count ||
            data.GetValue(1) is not byte[] { Length:32 } hash || data.Read() || data.NextResult())
            throw new SqlWriteDependencyException("Изменился исходный состав импорта.");
        return Convert.ToHexString(hash);
    }

    public static SheetPreview PreviewSheet(string connectionString, int contractId,
        IReadOnlyList<SheetRow> rows)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        var revision = SqlServerDatabase.Revision(conn);
        var snapshot = SheetSnapshot(conn, null, contractId);
        if (string.IsNullOrEmpty(revision) || SqlServerDatabase.Revision(conn) != revision)
            throw new InvalidOperationException("Данные изменились при чтении контрольной ведомости. Повторите предпросмотр.");
        return new SheetPreview(revision, PlanSheet(rows, snapshot.Candidates, snapshot.Locked));
    }

    /// <summary>Serializable revalidation; no blind retry after an ambiguous COMMIT.</summary>
    public static SqlServerDatabase.SaveResult ApplySheet(string connectionString, int contractId,
        IReadOnlyList<SheetRow> rows, string expectedRevision)
    {
        if (rows.Count is 0 or > MaxOwnedSheetRows)
            return SqlServerDatabase.SaveResult.Fail("Допускается 1–2500 строк за одну операцию.", expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        if (!conn.Database.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Фактическая SQL база не является изолированной пилотной.");
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null || !string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return SqlServerDatabase.SaveResult.Fail("Ревизия SQL изменилась. Повторите preview.", rev ?? "");
        var snapshot = SheetSnapshot(conn, tx, contractId);
        var decisions = PlanSheet(rows, snapshot.Candidates, snapshot.Locked);
        var blocked = decisions.Where(x => x.State == "BLOCKED").Take(3).ToArray();
        if (blocked.Length > 0)
            return SqlServerDatabase.SaveResult.Fail(
                "Импорт отменён целиком: " +
                string.Join("; ", blocked.Select(x => $"строка {x.WorkbookRow(rows)}: {x.Reason}")), rev);
        var changed = ApplyReviewedSheetCore(conn, tx, contractId, rows, snapshot.Candidates, decisions);
        var next = changed == 0 ? rev : SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, next);
    }

    // Caller owns the transaction and the concurrency admission. The reviewed
    // rows, candidate set and decisions must have been validated together in
    // that transaction; do not invoke this core with an old UI preview.
    // Keep supplier resolution, native cost fallback and audit in the same
    // ordered bounded batch as before. No revision, journal or COMMIT here.
    private static int ApplyReviewedSheetCore(SqlConnection conn, SqlTransaction tx, int contractId,
        IReadOnlyList<SheetRow> rows, IReadOnlyList<SheetCandidate> candidates,
        IReadOnlyList<SheetDecision> decisions)
    {
        var byId = candidates.ToDictionary(x => x.Id);
        var pending = new List<SqlBatchCommand>(128);
        void FlushWrites()
        {
            if (pending.Count == 0) return;
            if (SqlDmlCount.ExecuteBatch(conn, tx, pending).Any(count => count != 1))
                throw new DBConcurrencyException("Не удалось заполнить закупочную строку и аудит; импорт отменён.");
            pending.Clear();
        }
        foreach (var decision in decisions.Where(x => x.State == "READY"))
        {
            var row = rows[decision.RowNumber - 2];
            var current = byId[decision.PositionId!.Value];
            // Resolve/create the supplier immediately before this row's mutation, inside
            // the same ordered batch command. A duplicate exact name fails the scalar
            // subquery and rolls back the whole import instead of choosing an arbitrary ID.
            var resolveSupplier = string.IsNullOrWhiteSpace(current.Supplier) && !string.IsNullOrWhiteSpace(row.Supplier);
            var supplierSql = "DECLARE @sheet_supplier bigint=@supplier; " + (resolveSupplier ?
                "SET @sheet_supplier=(SELECT id FROM dbo.suppliers WITH (UPDLOCK,HOLDLOCK) WHERE name=@supplier_name); " +
                "IF @sheet_supplier IS NULL BEGIN INSERT dbo.suppliers(name) VALUES(@supplier_name); " +
                "SET @sheet_supplier=CONVERT(bigint,SCOPE_IDENTITY()); END; " : "");
            var stage = SheetStage(current.Stage, row.Stage);
            var source = SheetSource(stage, row.Supplier);
            var sql = supplierSql + @"IF EXISTS(SELECT 1 FROM dbo.procurement WITH (UPDLOCK,HOLDLOCK) WHERE position_id=@id)
                UPDATE dbo.procurement SET supplier_id=@sheet_supplier,stage=@stage,order_ref=@order,
                    invoice_ref=@invoice,cost_price=COALESCE(cost_price,(SELECT purchase_price FROM dbo.positions WHERE id=@id),@cost),due_date=@due,replacement=@replacement,
                    note=@note,source=CASE WHEN @source=N'shop' THEN N'shop' ELSE source END,
                    updated_at=SYSDATETIME(),updated_by=@user WHERE position_id=@id
                ELSE
                INSERT dbo.procurement(position_id,supplier_id,stage,order_ref,invoice_ref,cost_price,
                    due_date,replacement,note,direct_to_site,source,responsible,buy_name,updated_at,updated_by)
                VALUES(@id,@sheet_supplier,@stage,@order,@invoice,
                    COALESCE((SELECT purchase_price FROM dbo.positions WHERE id=@id),@cost),@due,@replacement,@note,0,
                    @source,N'',(SELECT name FROM dbo.positions WHERE id=@id),SYSDATETIME(),@user)";
            var update = new SqlBatchCommand(sql);
            {
                update.Parameters.Add("@id", SqlDbType.BigInt).Value = current.Id;
                update.Parameters.Add("@supplier", SqlDbType.BigInt).Value = current.SupplierId is null ? DBNull.Value : current.SupplierId.Value;
                if (resolveSupplier) update.Parameters.Add("@supplier_name", SqlDbType.NVarChar, 255).Value = row.Supplier.Trim();
                update.Parameters.Add("@stage", SqlDbType.NVarChar, 40).Value = stage;
                update.Parameters.Add("@order", SqlDbType.NVarChar, 128).Value = FillSheetText(current.OrderRef, row.OrderRef);
                update.Parameters.Add("@invoice", SqlDbType.NVarChar, 128).Value = FillSheetText(current.InvoiceRef, row.InvoiceRef);
                update.Parameters.Add("@cost", SqlDbType.Float).Value =
                    row.CostPrice is decimal price ? (object)(double)price : DBNull.Value;
                update.Parameters.Add("@due", SqlDbType.DateTime2).Value = (current.DueDate ?? row.DueDate) is DateTime value ? (object)value.Date : DBNull.Value;
                update.Parameters.Add("@replacement", SqlDbType.NVarChar, -1).Value = FillSheetText(current.Replacement, row.Replacement);
                update.Parameters.Add("@note", SqlDbType.NVarChar, -1).Value = FillSheetText(current.Note, row.Note);
                update.Parameters.Add("@source", SqlDbType.NVarChar, 32).Value = source;
                update.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
                pending.Add(update);
            }
            var log = new SqlBatchCommand(
                "INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id) " +
                "VALUES(SYSDATETIME(),@user,N'procurement',@id,N'update',@details,@contract)");
            log.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = current.Id;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                "Безопасный импорт контрольной ведомости: " + current.Name;
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            pending.Add(log);
            if (pending.Count >= 128) FlushWrites();
        }
        FlushWrites();
        return decisions.Count(x => x.State == "READY");
    }
}
