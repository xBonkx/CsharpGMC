using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// КС-2 (acts.py, базовое ядро без формул объёмов): создание/удаление актов,
/// количества закрытых позиций с защитой остатков (closed_by_acts), строки «вне
/// сметы», подпись акта. Формулы объёмов «К2» — отдельный блок.
/// </summary>
public static partial class SqlServerActs
{
    private const decimal Eps = 0.000001m;

    public sealed record ActInfo(long Id, string Number, DateTime Date,
        DateTime? PeriodFrom, DateTime? PeriodTo, bool Signed, int Lines, decimal Total,
        long ContractId = 0, string SourceName = "", decimal Ks3Net = 0m,
        decimal Vat = 0m, decimal Materials = 0m, decimal Smr = 0m,
        decimal Transport = 0m, decimal Pnr = 0m, decimal VatRate = 0m,
        bool VatOnTop = false, long GrossAdjustmentCents = 0,
        bool RowsExact = false, bool RoundRows = false,
        string DsNo = "", string DsDate = "",
        decimal DiscountPercent = 0m, bool DiscountOverride = false, long ManualTotalCents = -1,
        string SectionAmountsJson = "", bool SmrBySystem = false)
    {
        public string DsExtra { get; init; } = "";
        // Set only on a temporary selected-group report snapshot; the KS-2
        // number is never rewritten by this projection.
        public string? PreviewKs3Group { get; init; }
        public string? ExplicitKs3Group { get; init; }
        public DateTime? ExplicitKs3Date { get; init; }
        // Presentation only; never used to calculate individual act history.
        public string? Ks3OrderGroup { get; init; }
        public int? Ks3OrderIndex { get; init; }
    }

    /// <summary>
    /// Read-only per-position progress across acts of one document. Uses two
    /// SQL Server reads (positions and their act quantities) instead of a
    /// query per row. One top-level position appears exactly once.
    /// </summary>
    public sealed record ProgressRow(long PositionId, string SystemName, string Name,
        string Unit, decimal QuantityByKp, decimal Price, decimal Closed,
        decimal SignedClosed, decimal Issued, bool OutsideKp,
        IReadOnlyDictionary<long, decimal> PerAct)
    {
        public decimal Remaining => Math.Max(0m, QuantityByKp - Closed);
        public decimal RemainingAmount => decimal.Round(Remaining * Price, 2);
        public decimal ClosedAmount => decimal.Round(Closed * Price, 2);
        public bool FullyClosed => Remaining <= 0.000001m;
    }

    public static IReadOnlyList<ProgressRow> ProgressForContract(
        string connectionString, long contractId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        var source = new List<(long Id, string System, string Name, string Unit,
            decimal Qty, decimal Price, decimal Done, decimal Signed, decimal Issued, bool Outside)>();

        using (var command = new SqlCommand(
            "SELECT p.id, s.name, p.name, p.unit, p.qty, p.price, " +
            "ISNULL(done.qty,0), ISNULL(done.signed_qty,0), ISNULL(moves.issued,0), p.out_of_kp " +
            "FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
            "OUTER APPLY (SELECT SUM(al.qty) qty, " +
            "SUM(CASE WHEN a.signed=1 THEN al.qty ELSE 0 END) signed_qty " +
            "FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id " +
            "WHERE al.position_id=p.id AND a.contract_id=@id) done " +
            "OUTER APPLY (SELECT SUM(CASE WHEN m.kind=N'out' THEN m.qty " +
            "WHEN m.kind=N'back' THEN -m.qty ELSE 0 END) issued " +
            "FROM dbo.movements m WHERE m.position_id=p.id) moves " +
            "WHERE s.contract_id=@id AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0 " +
            "ORDER BY s.[order],s.id,p.[order],p.id", conn))
        {
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var r = command.ExecuteReader();
            decimal D(int i) => r.IsDBNull(i) ? 0m :
                Money.FromDouble(Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture));
            string S(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            while (r.Read())
                source.Add((
                    Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                    S(1), S(2), S(3), D(4), D(5), D(6), D(7), D(8),
                    !r.IsDBNull(9) && Convert.ToBoolean(r.GetValue(9), CultureInfo.InvariantCulture)));
        }

        var values = new Dictionary<long, Dictionary<long, decimal>>();
        using (var command = new SqlCommand(
            "SELECT al.position_id, al.act_id, SUM(al.qty) " +
            "FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id " +
            "WHERE a.contract_id=@id GROUP BY al.position_id, al.act_id", conn))
        {
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var r = command.ExecuteReader();
            while (r.Read())
            {
                var positionId = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                var actId = Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture);
                var qty = r.IsDBNull(2) ? 0m :
                    Money.FromDouble(Convert.ToDouble(r.GetValue(2), CultureInfo.InvariantCulture));
                if (!values.TryGetValue(positionId, out var dictionary))
                    values[positionId] = dictionary = new Dictionary<long, decimal>();
                dictionary[actId] = qty;
            }
        }

        return source.Select(r => new ProgressRow(
            r.Id, r.System, r.Name, r.Unit, r.Qty, r.Price, r.Done, r.Signed,
            r.Issued, r.Outside, values.GetValueOrDefault(r.Id)
                ?? new Dictionary<long, decimal>())).ToList();
    }

    public sealed record ActLineRow(long LineId, long PositionId, string Name, string Unit,
        decimal Qty, decimal Price, decimal WorkPrice, decimal QtyByKp, decimal ClosedByOthers,
        bool OutOfKp, bool Work);

    /// <summary>Строки акта + позиции сметы с остатками (для окна КС-2).</summary>
    public static (List<ActLineRow> Lines, List<ActLineRow> Available) ActRows(
        SqlConnection conn, long actId, long contractId)
    {
        var lines = new List<ActLineRow>();
        var closedByOthers = ClosedByActs(conn, contractId, actId);
        var actPositionIds = new HashSet<long>();
        using (var read = new SqlCommand(
            "SELECT al.id, al.position_id, p.name, p.unit, al.qty, al.price, al.work_price, p.qty, p.out_of_kp " +
            "FROM dbo.act_lines al JOIN dbo.positions p ON p.id=al.position_id " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE al.act_id=@id AND sy.contract_id=@contract " +
            "ORDER BY sy.[order],sy.id,p.[order],p.id", conn))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
            read.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var r = read.ExecuteReader();
            while (r.Read())
            {
                var positionId = Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture);
                actPositionIds.Add(positionId);
                var outOfKp = !r.IsDBNull(8) && Convert.ToBoolean(r.GetValue(8), CultureInfo.InvariantCulture);
                lines.Add(new ActLineRow(
                    Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                    positionId,
                    r.IsDBNull(2) ? "" : r.GetString(2),
                    r.IsDBNull(3) ? "" : r.GetString(3),
                    Money.FromDouble(Convert.ToDouble(r.GetValue(4), CultureInfo.InvariantCulture)),
                    r.IsDBNull(5) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(5), CultureInfo.InvariantCulture)),
                    r.IsDBNull(6) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(6), CultureInfo.InvariantCulture)),
                    r.IsDBNull(7) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(7), CultureInfo.InvariantCulture)),
                    closedByOthers.GetValueOrDefault(positionId),
                    outOfKp, EstimateStatistics.IsWorkName(r.IsDBNull(2) ? "" : r.GetString(2))));
            }
        }
        // Доступные позиции: верхние строки сметы (включая вне КП), ещё не в акте.
        var available = new List<ActLineRow>();
        using (var read = new SqlCommand(
            "SELECT p.id, p.name, p.unit, p.qty, p.price, p.work_price, p.out_of_kp " +
            "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@cid AND p.parent_id IS NULL " +
            "ORDER BY sy.[order], sy.id, p.[order], p.id", conn))
        {
            read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            using var r = read.ExecuteReader();
            while (r.Read())
            {
                var positionId = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                if (actPositionIds.Contains(positionId)) continue;
                var outOfKp = !r.IsDBNull(6) && Convert.ToBoolean(r.GetValue(6), CultureInfo.InvariantCulture);
                if (outOfKp) continue; // Python hides other acts' extra positions
                available.Add(new ActLineRow(
                    0, positionId,
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    r.IsDBNull(2) ? "" : r.GetString(2),
                    0m,
                    r.IsDBNull(4) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(4), CultureInfo.InvariantCulture)),
                    r.IsDBNull(5) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(5), CultureInfo.InvariantCulture)),
                    r.IsDBNull(3) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(3), CultureInfo.InvariantCulture)),
                    closedByOthers.GetValueOrDefault(positionId),
                    outOfKp, EstimateStatistics.IsWorkName(r.IsDBNull(1) ? "" : r.GetString(1))));
            }
        }
        return (lines, available);
    }

    internal const string ClosedByActsQuery =
        "SELECT al.position_id, al.qty FROM dbo.act_lines al " +
        "JOIN dbo.acts a ON a.id=al.act_id WHERE a.contract_id=@cid AND a.id != @exclude";

    /// <summary>Закрыто другими актами (acts.closed_by_acts): {позиция: Σ количеств}.</summary>
    public static Dictionary<long, decimal> ClosedByActs(SqlConnection conn, long contractId, long excludeActId,
        SqlTransaction? transaction = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(ClosedByActsQuery, conn, transaction);
        cmd.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@exclude", SqlDbType.BigInt).Value = excludeActId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadClosedQuantities(r, token);
    }

    private static Dictionary<long, decimal> ReadClosedQuantities(IDataReader r, CancellationToken token)
    {
        var map = new Dictionary<long, decimal>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var pid = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
            var qty = r.IsDBNull(1) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(1), CultureInfo.InvariantCulture));
            map[pid] = map.GetValueOrDefault(pid) + qty;
        }
        token.ThrowIfCancellationRequested();
        return map;
    }

    /// <summary>Новый акт (acts.create_act): номер следующий, период от прошлого акта или
    /// works_start объекта; ДС-реквизиты наследуются; журнал act/create.</summary>
    public static long Create(string connectionString, long contractId, string expectedRevision,
        KsCreationPeriod? period = null, CellWriteBaseline? documentBaseline = null,
        SqlServerKsContractScope.Scope? originalScope = null)
    {
        period?.Validate();
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        return CreateCore(conn, contractId, expectedRevision, SqlSchemaCompatibility.HasPreviewColumns(conn), period, documentBaseline, originalScope);
    }

    public static long CreateSchema31Test(string connectionString, long contractId, string expectedRevision)
    {
        using var conn = OpenSchema31WriteTest(connectionString);
        return CreateCore(conn, contractId, expectedRevision, true);
    }

    private static long CreateCore(SqlConnection conn, long contractId, string expectedRevision, bool schema31,
        KsCreationPeriod? period = null, CellWriteBaseline? documentBaseline = null,
        SqlServerKsContractScope.Scope? originalScope = null)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) throw new InvalidOperationException("Отсутствует meta.rev.");
        var conflict = CheckQuantityDocument(conn, tx, contractId, expectedRevision, rev, documentBaseline);
        if (conflict is not null) throw new InvalidOperationException(conflict.Error);
        if (originalScope is not null) RequireLifecycleScope(conn, tx, contractId, originalScope);
        else if (rev != expectedRevision)
            throw new InvalidOperationException("Нужно подтвердить исходный состав КС перед созданием.");

        var actId=ApplyCreate(conn,tx,contractId,schema31,period);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
        return actId;
    }

    // Shared creation logic: caller owns lifecycle admission, transaction and
    // receipt. An owned schema32 caller supplies the already reviewed legal list.
    internal static long ApplyCreate(SqlConnection conn,SqlTransaction tx,long contractId,bool schema31,
        KsCreationPeriod? period,SqlServerKsContractScope.Scope? reviewedScope=null,Guid? operation=null)
    {
        string objectName, kind, form;
        string worksStart = "";
        bool locked;
        using (var read = new SqlCommand(
            "SELECT CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END, c.kind, c.form, o.name, o.works_start " +
            "FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE c.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            read.Parameters.AddWithValue("@id", contractId);
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("Документ не найден.");
            locked = Convert.ToBoolean(r.GetValue(0), CultureInfo.InvariantCulture);
            kind = r.GetString(1);
            form = r.IsDBNull(2) ? "" : r.GetString(2);
            objectName = r.IsDBNull(3) ? "" : r.GetString(3);
            worksStart = r.IsDBNull(4) ? "" : r.GetString(4);
        }
        if (locked) throw new InvalidOperationException("Документ недоступен — новый акт нельзя создать.");

        // Number generation and copying previous native KS-2 details must
        // follow the original act numbers, not projected group names/order.
        static ActInfo Native(ActInfo a)=>a with { ExplicitKs3Group=null,ExplicitKs3Date=null,
            Ks3OrderGroup=null,Ks3OrderIndex=null };
        var acts = reviewedScope is null ? ActsOf(conn, contractId, tx) :
            reviewedScope.Acts.Where(a=>a.ContractId==contractId).Select(Native).ToList();
        IReadOnlyList<ActInfo> numberingActs = reviewedScope is null ? acts : reviewedScope.Acts.Select(Native).ToArray();
        if (reviewedScope is null && (kind is "main" or "dop"))
        {
            // Take all legal-agreement documents under the same SERIALIZABLE transaction;
            // another draft KS-2 can join the last unfinished KS-3 instead of
            // incorrectly starting an independent number sequence for the DS.
            var docs = new List<SqlServerKsContractScope.Document>();
            using (var read = new SqlCommand(
                "SELECT id,object_id,kind,number,name,base_contract_id " +
                "FROM dbo.contracts WHERE object_id=(SELECT object_id FROM dbo.contracts WHERE id=@id) " +
                "AND kind IN (N'main',N'dop')", conn, tx))
            {
                read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
                using var r = read.ExecuteReader();
                while (r.Read())
                {
                    string S(int i) => r.IsDBNull(i) ? "" :
                        Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
                    docs.Add(new SqlServerKsContractScope.Document(
                        Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                        Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture),
                        S(2),S(3),S(4),
                        r.IsDBNull(5) ? null : Convert.ToInt64(r.GetValue(5), CultureInfo.InvariantCulture),
                        "",0m,""));
                }
            }
            var agreementDocs = SqlServerKsContractScope.ResolveDocuments(contractId, docs);
            if (agreementDocs.Count>1)
            {
                var across = new List<ActInfo>();
                foreach (var doc in agreementDocs)
                    across.AddRange(doc.Id==contractId ? acts : ActsOf(conn, doc.Id, tx));
                numberingActs = across;
            }
        }
        var reserved = reviewedScope?.ExplicitGroups ?? SqlServerKsExplicitGroups.ForDocument(conn, tx, contractId);
        // Never create a legacy numbered act that would accidentally join an explicit group.
        var nextNumber = KsActNumbering.AvoidExplicitGroup(
            KsActNumbering.NextNumber(acts,numberingActs,numberingActs.Any(a=>a.ContractId!=contractId)),
            numberingActs,reserved);
        if(operation is not null && acts.Any(a=>a.Number==nextNumber))
            throw new SqlWriteDependencyException("Номер новой КС уже занят.");
        var previous = acts.LastOrDefault();
        DateTime today = DateTime.Today;
        DateTime? start = previous?.PeriodTo;
        if (start is null && DateTime.TryParseExact(worksStart, "d.M.yyyy",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            start = parsed;
        if (start is not null && start > today) start = today;

        long actId;
        using (var insert = new SqlCommand(
            "DECLARE @created table(id bigint NOT NULL); INSERT dbo.acts (contract_id,number,[date],period_from,period_to,signed,ds_no,ds_date,ds_extra," +
            "smr_amount,transport_amount,rows_exact,gross_adjustment_cents,note,smr_by_system,created_at" +
            (schema31 ? ",discount_percent,discount_override,manual_total_cents,section_amounts_json" : "") + ") " +
            "OUTPUT INSERTED.id INTO @created(id) " +
            "SELECT id,@number,@date,@from,@to" +
            ",0,N'',N'',N''," +
            "0,0,0,0,N'',0,SYSDATETIME()" + (schema31 ? ",discount_percent,CONVERT(bit,0),-1,N''" : "") +
            " FROM dbo.contracts WHERE id=@cid; SELECT id FROM @created;", conn, tx))
        {
            insert.Parameters.AddWithValue("@number", nextNumber);
            insert.Parameters.AddWithValue("@date", period?.Date.Date ?? today);
            insert.Parameters.AddWithValue("@from", period?.From.Date ?? start ?? today);
            insert.Parameters.AddWithValue("@to", period?.To.Date ?? (schema31 ? today : start ?? today));
            insert.Parameters.AddWithValue("@cid", contractId);
            using var created=insert.ExecuteReader();
            if(!created.Read()) throw new InvalidDataException("Создание КС-2 не подтверждено.");
            actId=SqlInteger.ReadInt64(created,0);
            if(actId<=0 || created.Read() || created.NextResult())
                throw new InvalidDataException("Неоднозначный ID созданной КС-2.");
        }
        if (form.Trim().Equals("r4", StringComparison.OrdinalIgnoreCase) &&
            objectName.Trim().ToLowerInvariant() is ("р4" or "p4" or "r4"))
            SqlServerKsExplicitGroups.MarkOptionalDeductionsAct(conn, tx, contractId, actId);
        if (previous is not null)
        {
            // Python copies DNS/DS header details from the previous KS-2 of this document.
            using var copy = new SqlCommand(
                "UPDATE a SET ds_no=ISNULL(prev.ds_no,N''),ds_date=prev.ds_date," +
                "ds_extra=ISNULL(prev.ds_extra,N'') " +
                "FROM dbo.acts a JOIN dbo.acts prev ON prev.id=@previous " +
                "WHERE a.id=@id AND a.contract_id=prev.contract_id", conn, tx);
            copy.Parameters.Add("@previous", SqlDbType.BigInt).Value=previous.Id;
            copy.Parameters.Add("@id", SqlDbType.BigInt).Value=actId;
            if(SqlDmlCount.Execute(copy)!=1)
                throw new InvalidDataException("Не подтверждено копирование реквизитов предыдущей КС.");
        }
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (@ts,@user,N'act',@id,N'create',@details,@contract)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", actId);
            log.Parameters.AddWithValue("@details",
                $"{objectName} / {Documents.ContractTitleText(kind, "", "", "")}: КС-2 № {nextNumber}"+
                (operation is Guid op ? SqlActLifecycleCommand.CreationMarker(op) : ""));
            log.Parameters.AddWithValue("@contract", contractId);
            if(SqlDmlCount.Execute(log)!=1)
                throw new InvalidDataException("Не подтверждён журнал создания КС-2.");
        }
        return actId;
    }

    /// <summary>Удалить акт (acts.delete_act): подписанный нельзя.</summary>
    public static SqlServerDatabase.SaveResult Delete(string connectionString, long actId,
        string expectedRevision, long? expectedContractId = null, bool removeFromDraftGroup = false,
        CellWriteBaseline? documentBaseline = null, SqlServerKsContractScope.Scope? originalScope = null)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        var conflict = CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline);
        if (conflict is not null) return conflict;
        // A deletion can remove an act from a saved group. Check the original
        // agreement evidence as well, not merely the act's source document.
        if (originalScope is not null)
        {
            if (expectedContractId != originalScope.SelectedDocumentId)
                return SqlServerDatabase.SaveResult.Fail("Исходный список КС относится к другому договору.", rev);
            try { RequireLifecycleScope(conn, tx, originalScope.SelectedDocumentId, originalScope); }
            catch (InvalidOperationException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }
        }
        else if (rev != expectedRevision)
            return SqlServerDatabase.SaveResult.Fail("Нужно подтвердить исходный состав КС-3 перед удалением.", rev);
        bool signed, locked;
        long contractId;
        string number;
        using (var read = new SqlCommand(
            "SELECT a.signed,CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END,a.contract_id,ISNULL(a.number,N'') " +
            "FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK) JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=a.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE a.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            read.Parameters.Add("@id",SqlDbType.BigInt).Value=actId;
            using var r=read.ExecuteReader();
            if (!r.Read()) return SqlServerDatabase.SaveResult.Fail("Акт не найден.", rev);
            signed=Convert.ToBoolean(r.GetValue(0),CultureInfo.InvariantCulture);
            locked=Convert.ToBoolean(r.GetValue(1),CultureInfo.InvariantCulture);
            contractId=Convert.ToInt64(r.GetValue(2),CultureInfo.InvariantCulture);
            number=r.GetString(3);
        }
        if (expectedContractId is long expected && expected != contractId)
            return SqlServerDatabase.SaveResult.Fail("Акт не принадлежит выбранному договору.", rev);
        if (signed || locked)
            return SqlServerDatabase.SaveResult.Fail("Подписанный акт или недоступный документ удалять нельзя.", rev);
        SqlServerKsExplicitGroups.DraftDeletionPlan? deletion = null;
        if (SqlServerKsExplicitGroups.ForDocument(conn, tx, contractId).Contains(actId))
        {
            if (!removeFromDraftGroup)
                return SqlServerDatabase.SaveResult.Fail("Акт входит в сохранённую КС-3. Требуется подтверждение удаления из группы.", rev);
            try { deletion = SqlServerKsExplicitGroups.PrepareDraftDeletion(conn, tx, contractId, actId); }
            catch (InvalidOperationException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }
        }
        if (!ActLinesMatchContract(conn, tx, actId, contractId))
            return SqlServerDatabase.SaveResult.Fail("В акте есть чужие, дочерние или повторяющиеся позиции. Изменение запрещено.", rev);

        ApplyDelete(conn,tx,actId,contractId,number,deletion);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated);
    }

    // Same deletion/cascade and journal for both writers. The owned path
    // supplies the exact reviewed line count; group and extra guards remain
    // in the caller, within this same transaction.
    internal static void ApplyDelete(SqlConnection conn,SqlTransaction tx,long actId,long contractId,
        string number,SqlServerKsExplicitGroups.DraftDeletionPlan? deletion=null,int? expectedLines=null,int rehearsalSchema=31)
    {
        // Legacy preserves audit ordering. Scoped exact witnesses were
        // captured before this method; run audit after deleting the act
        // so an audit trigger cannot alter an original just before deletion.
        if(expectedLines is null) LogDelete();
        var extras = new List<long>();
        using (var candidates = new SqlCommand(
            "SELECT DISTINCT al.position_id FROM dbo.act_lines al " +
            "JOIN dbo.positions p ON p.id=al.position_id " +
            "WHERE al.act_id=@id AND p.out_of_kp=1", conn, tx))
        {
            candidates.Parameters.Add("@id", SqlDbType.BigInt).Value=actId;
            using var reader=candidates.ExecuteReader();
            while(reader.Read()) extras.Add(Convert.ToInt64(reader.GetValue(0),CultureInfo.InvariantCulture));
        }
        using(var lines=new SqlCommand("DELETE FROM dbo.act_lines WHERE act_id=@id",conn,tx))
        {
            lines.Parameters.Add("@id",SqlDbType.BigInt).Value=actId;
            var count=SqlDmlCount.Execute(lines);
            if(expectedLines is int expected && count!=expected)
                throw new SqlWriteDependencyException("Состав удаляемой КС-2 изменился.");
        }
        foreach (var extra in extras) CleanupOrphanExtra(conn,tx,extra);
        using(var delete=new SqlCommand("DELETE FROM dbo.acts WHERE id=@id AND contract_id=@cid AND signed=0",conn,tx))
        {
            delete.Parameters.Add("@id",SqlDbType.BigInt).Value=actId;
            delete.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
            if(SqlDmlCount.Execute(delete)!=1)
                throw new SqlWriteDependencyException("Удаление КС-2 не подтверждено.");
        }
        if (deletion is not null)
            SqlServerKsExplicitGroups.PersistDraftDeletion(conn, tx, contractId, actId, deletion,rehearsalSchema,
                verifyAfter:expectedLines is null);
        if(expectedLines is not null) LogDelete();

        void LogDelete()
        {
            using (var log=new SqlCommand(
                "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
                "VALUES (@ts,@user,N'act',@id,N'delete',@details,@contract)",conn,tx))
            {
                log.Parameters.AddWithValue("@ts",DateTime.Now);
                log.Parameters.AddWithValue("@user",ChangeLog.CurrentUser);
                log.Parameters.AddWithValue("@id",actId);
                log.Parameters.AddWithValue("@details","КС-2 № "+number+": удаление черновика");
                log.Parameters.AddWithValue("@contract",contractId);
                if(SqlDmlCount.Execute(log)!=1)
                    throw new InvalidDataException("Не подтверждён журнал удаления КС-2.");
            }
        }
    }

    /// <summary>
    /// Количество позиции в акте (acts.set_qty/_write_qty): 0 — убрать строку; сверх
    /// остатка нельзя (вне КП можно — количество строки следует за суммой актов);
    /// подписанный акт нельзя; журнал act/line; СМР «по поз.» пересчитывается.
    /// </summary>
    public static SqlServerDatabase.SaveResult SetQty(string connectionString, long actId,
        long positionId, decimal qty, string expectedRevision)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (!string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Обнови КС.", rev);

        bool signed, contractLocked;
        long contractId;
        using (var read = new SqlCommand(
            "SELECT a.signed, a.contract_id, CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=a.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE a.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            read.Parameters.AddWithValue("@id", actId);
            using var r = read.ExecuteReader();
            if (!r.Read()) return SqlServerDatabase.SaveResult.Fail("Акт не найден.", rev);
            signed = Convert.ToBoolean(r.GetValue(0), CultureInfo.InvariantCulture);
            contractId = Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture);
            contractLocked = Convert.ToBoolean(r.GetValue(2), CultureInfo.InvariantCulture);
        }
        if (signed || contractLocked)
            return SqlServerDatabase.SaveResult.Fail("Подписанный акт или недоступный документ изменять нельзя.", rev);

        if (!ActLinesMatchContract(conn, tx, actId, contractId))
            return SqlServerDatabase.SaveResult.Fail("В акте есть чужие, дочерние или повторяющиеся позиции. Изменение запрещено.", rev);

        if (!PositionBelongsToContract(conn, tx, positionId, contractId))
            return SqlServerDatabase.SaveResult.Fail("Позиция не принадлежит этому договору.", rev);

        decimal qtyByKp = 0m;
        string name = "", unit = "";
        bool outOfKp;
        decimal actPrice = 0m, actWorkPrice = 0m;
        using (var read = new SqlCommand(
            "SELECT p.qty, p.name, p.unit, p.out_of_kp, p.price, p.work_price " +
            "FROM dbo.positions p WHERE p.id=@id", conn, tx))
        {
            read.Parameters.AddWithValue("@id", positionId);
            using var r = read.ExecuteReader();
            if (!r.Read()) return SqlServerDatabase.SaveResult.Fail("Позиция не найдена.", rev);
            qtyByKp = r.IsDBNull(0) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(0), CultureInfo.InvariantCulture));
            name = r.IsDBNull(1) ? "" : r.GetString(1);
            unit = r.IsDBNull(2) ? "" : r.GetString(2);
            outOfKp = !r.IsDBNull(3) && Convert.ToBoolean(r.GetValue(3), CultureInfo.InvariantCulture);
            actPrice = r.IsDBNull(4) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(4), CultureInfo.InvariantCulture));
            actWorkPrice = r.IsDBNull(5) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(5), CultureInfo.InvariantCulture));
        }

        var closedByOthers = ClosedByActs(conn, contractId, actId, tx).GetValueOrDefault(positionId);
        long? lineId = null;
        decimal lineQty = 0m;
        using (var read = new SqlCommand(
            "SELECT TOP(1) id, qty FROM dbo.act_lines WHERE act_id=@act AND position_id=@pos", conn, tx))
        {
            read.Parameters.AddWithValue("@act", actId);
            read.Parameters.AddWithValue("@pos", positionId);
            using var r = read.ExecuteReader();
            if (r.Read())
            {
                lineId = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                lineQty = r.IsDBNull(1) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(1), CultureInfo.InvariantCulture));
            }
        }
        if (qty < -Eps)
            return SqlServerDatabase.SaveResult.Fail("Количество не может быть отрицательным.", rev);
        if (!outOfKp && ActQuantityPolicy.ExceedsKp(qty, qtyByKp, closedByOthers, lineQty, Eps))
            return SqlServerDatabase.SaveResult.Fail(
                $"Сверх КП: доступно {ActQuantityPolicy.Remaining(qtyByKp, closedByOthers):0.######} ({name[..Math.Min(60, name.Length)]})", rev);

        var old = lineQty;
        if (qty <= Eps)
        {
            if (lineId is not null)
            {
                Execute(conn, tx, "DELETE FROM dbo.act_lines WHERE id=@id", lineId.Value);
                if (outOfKp)
                    CleanupOrphanExtra(conn, tx, positionId);
            }
        }
        else if (lineId is null)
        {
            using var insert = new SqlCommand(
                "INSERT dbo.act_lines (act_id,position_id,qty,qty_formula,price,work_price) " +
                "VALUES (@act,@pos,@qty,N'',@price,@workPrice)", conn, tx);
            insert.Parameters.AddWithValue("@act", actId);
            insert.Parameters.AddWithValue("@pos", positionId);
            insert.Parameters.AddWithValue("@qty", (double)qty);
            insert.Parameters.AddWithValue("@price", (double)actPrice);
            insert.Parameters.AddWithValue("@workPrice", (double)actWorkPrice);
            insert.ExecuteNonQuery();
            if (outOfKp)
                using (var upd = new SqlCommand(
                    "UPDATE dbo.positions SET qty=@q WHERE id=@id", conn, tx))
                {
                    upd.Parameters.AddWithValue("@q", (double)TotalLinesFor(conn, tx, positionId));
                    upd.Parameters.AddWithValue("@id", positionId);
                    upd.ExecuteNonQuery();
                }
        }
        else
        {
            using var update = new SqlCommand(
                "UPDATE dbo.act_lines SET qty=@q WHERE id=@id", conn, tx);
            update.Parameters.AddWithValue("@q", (double)qty);
            update.Parameters.AddWithValue("@id", lineId.Value);
            update.ExecuteNonQuery();
            if (outOfKp)
                using (var upd = new SqlCommand(
                    "UPDATE dbo.positions SET qty=@q WHERE id=@id", conn, tx))
                {
                    upd.Parameters.AddWithValue("@q", (double)TotalLinesFor(conn, tx, positionId));
                    upd.Parameters.AddWithValue("@id", positionId);
                    upd.ExecuteNonQuery();
                }
        }

        if (Math.Abs(old - qty) > Eps)
        {
            var actTitle = ActTitle(conn, tx, actId);
            using (var log = new SqlCommand(
                "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details) " +
                "VALUES (@ts,@user,N'act',@id,N'line',@details)", conn, tx))
            {
                log.Parameters.AddWithValue("@ts", DateTime.Now);
                log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
                log.Parameters.AddWithValue("@id", actId);
                log.Parameters.AddWithValue("@details",
                    $"{actTitle}: {name[..Math.Min(60, name.Length)]} {old:0.######} → {qty:0.######}");
                log.ExecuteNonQuery();
            }
        }
        SqlServerDatabase.SyncActWork(conn, tx, new[] { actId });
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated);
    }

    public sealed record ActQuantityEdit(long PositionId, decimal Qty, string Formula, bool AllowOver);
    public const int QuantityWriteBatchLimit = 16;

    /// <summary>
    /// Количество с формулой (acts.apply_quantities): строка с формулой «@…» плюс
    /// зависимые пересчёты строк с формулами; проверка остатков по каждой
    /// изменяемой строке (allowOver — подтверждённое «сверх КП», ks_view._confirm_over);
    /// всё в одной транзакции с meta.rev.
    /// </summary>
    public static SqlServerDatabase.SaveResult SetQtyWithFormula(string connectionString,
        long actId, long positionId, decimal qty, string formula, string expectedRevision,
        bool allowOver = false, long? expectedContractId = null,
        IReadOnlyList<ActQuantityEdit>? followingEdits = null, CellWriteBaseline? documentBaseline = null)
    {
        // Preserve the original FIFO semantics, including repeated positions
        // and each edit's individual overrun confirmation. The entire bounded
        // packet commits once or rolls back; never retry an uncertain commit.
        var following = followingEdits?.ToArray() ?? Array.Empty<ActQuantityEdit>();
        if (following.Length >= QuantityWriteBatchLimit ||
            (following.Length != 0 && !expectedContractId.HasValue) ||
            following.Any(edit => edit.PositionId <= 0 || edit.Qty < 0m))
            return SqlServerDatabase.SaveResult.Fail("Недопустимый пакет объёмов КС-2.", expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        var conflict = CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline);
        if (conflict is not null) return conflict;

        bool signed, contractLocked;
        long contractId;
        using (var read = new SqlCommand(
            "SELECT a.signed, a.contract_id, CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=a.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE a.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            read.Parameters.AddWithValue("@id", actId);
            using var r = read.ExecuteReader();
            if (!r.Read()) return SqlServerDatabase.SaveResult.Fail("Акт не найден.", rev);
            signed = Convert.ToBoolean(r.GetValue(0), CultureInfo.InvariantCulture);
            contractId = Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture);
            contractLocked = Convert.ToBoolean(r.GetValue(2), CultureInfo.InvariantCulture);
        }
        if (expectedContractId.HasValue && expectedContractId.Value != contractId)
            return SqlServerDatabase.SaveResult.Fail("Акт относится к другому договору.", rev);
        if (signed || contractLocked)
            return SqlServerDatabase.SaveResult.Fail("Подписанный акт или недоступный документ изменять нельзя.", rev);

        if (!ActLinesMatchContract(conn, tx, actId, contractId))
            return SqlServerDatabase.SaveResult.Fail("В акте есть чужие, дочерние или повторяющиеся позиции. Изменение запрещено.", rev);

        if (!PositionBelongsToContract(conn, tx, positionId, contractId))
            return SqlServerDatabase.SaveResult.Fail("Позиция не принадлежит этому договору.", rev);
        ApplyWithFormula(conn, tx, actId, contractId, positionId, qty, formula, allowOver,
            syncWork: following.Length == 0);
        foreach (var edit in following)
        {
            if (!PositionBelongsToContract(conn, tx, edit.PositionId, contractId))
                throw new InvalidOperationException("Позиция пакета не принадлежит этому договору.");
            ApplyWithFormula(conn, tx, actId, contractId, edit.PositionId, edit.Qty, edit.Formula,
                edit.AllowOver, syncWork: false);
        }
        if (following.Length != 0)
            SqlServerDatabase.SyncActWork(conn, tx, new[] { actId });
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = QuantityDocumentReceipt(conn, tx, contractId, updated, documentBaseline);
        tx.Commit();
        return receipt;
    }

    /// <summary>
    /// Save several direct quantities in ONE transaction and bump revision only
    /// after every row and dependent formula passes validation. Failure rolls back
    /// the whole batch, unlike a series of separate SetQty calls from the UI.
    /// Outside-KP positions are never inserted by automatic FillRemaining.
    /// </summary>
    public static SqlServerDatabase.SaveResult SetQuantitiesBatch(
        string connectionString, long actId,
        IReadOnlyList<(long PositionId, decimal Qty)> changes, string expectedRevision,
        long? expectedContractId = null, CellWriteBaseline? documentBaseline = null) =>
        SaveQuantityBatchCore(connectionString, actId, changes, expectedRevision, expectedContractId, null, documentBaseline);

    /// <summary>Null SMR means calculated by positions, not a manual amount.</summary>
    public sealed record ActBatchCharges(decimal? Smr, decimal Transport, decimal Pnr);

    public static SqlServerDatabase.SaveResult SetQuantitiesAndChargesBatch(
        string connectionString, long contractId, long actId,
        IReadOnlyList<(long PositionId, decimal Qty)> changes, ActBatchCharges charges,
        string expectedRevision, CellWriteBaseline? documentBaseline = null)
    {
        if (contractId <= 0 || actId <= 0 || charges is null ||
            !ActCommandPolicy.ValidCharges(charges.Smr, charges.Transport, charges.Pnr))
            return SqlServerDatabase.SaveResult.Fail("Недопустимые реквизиты или суммы КС-2.", expectedRevision);
        return SaveQuantityBatchCore(connectionString, actId, changes, expectedRevision, contractId, charges, documentBaseline);
    }

    private static SqlServerDatabase.SaveResult SaveQuantityBatchCore(
        string connectionString, long actId,
        IReadOnlyList<(long PositionId, decimal Qty)> changes, string expectedRevision,
        long? expectedContractId, ActBatchCharges? charges, CellWriteBaseline? documentBaseline)
    {
        if (ActCommandPolicy.BatchInputError(changes, charges is not null) is { } inputError)
            return SqlServerDatabase.SaveResult.Fail(inputError, expectedRevision);
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null)
            return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        var conflict = CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline);
        if (conflict is not null) return conflict;

        long contractId;
        string smrMode;
        var readSections = charges is not null && SqlSchemaCompatibility.HasPreviewColumns(conn);
        var manualSections = false;
        using (var command = new SqlCommand(
            "SELECT a.contract_id,a.signed,CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END,ISNULL(c.smr_mode,N'')" +
            (readSections ? ",a.section_amounts_json" : "") + " FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=a.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE a.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            command.Parameters.AddWithValue("@id", actId);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return SqlServerDatabase.SaveResult.Fail("Акт не найден.", rev);
            contractId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            smrMode = reader.GetString(3);
            manualSections = readSections && !reader.IsDBNull(4) && !string.IsNullOrEmpty(reader.GetString(4));
            if (expectedContractId is long expected && contractId != expected)
                return SqlServerDatabase.SaveResult.Fail("Акт относится к другому договору.", rev);
            if (Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture) ||
                Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture))
                return SqlServerDatabase.SaveResult.Fail("Подписанный акт или недоступный документ изменять нельзя.", rev);
        }

        if (!ActLinesMatchContract(conn, tx, actId, contractId))
            return SqlServerDatabase.SaveResult.Fail("В акте есть чужие, дочерние или повторяющиеся позиции. Изменение запрещено.", rev);

        if (charges is not null && !ActCommandPolicy.ChargesMatchMode(smrMode, charges.Smr))
            return SqlServerDatabase.SaveResult.Fail("Режим расчёта СМР изменился. Обновите КС.", rev);

        if (manualSections)
            return SqlServerDatabase.SaveResult.Fail("Сначала отредактируйте ручную разбивку СМР/транспорта по разделам; пакет не меняет её автоматически.",rev);
        try
        {
            // Ordinary unique quantities without any stored formula or extra
            // are independent. The optimized path proves that before writing.
            // Formula/extra/unknown shapes retain the existing FIFO behavior.
            if (!TryApplyPlainQuantityBatch(conn, tx, actId, contractId, changes))
            {
                foreach (var (positionId, qty) in changes)
                {
                    if (!PositionBelongsToContract(conn, tx, positionId, contractId))
                        throw new InvalidOperationException($"Позиция {positionId} не относится к договору акта.");
                    ApplyWithFormula(conn, tx, actId, contractId, positionId, qty,
                        "");
                }
            }
        }
        catch (QuantityOverrunException ex)
        {
            tx.Rollback();
            return SqlServerDatabase.SaveResult.Fail(ex.Message, rev);
        }

        if (charges is not null)
        {
            // Keep the header, section settings and calculated positional SMR intact.
            // A failure here rolls back quantities and their dependent formula changes.
            using var update = new SqlCommand(
                "UPDATE dbo.acts SET smr_amount=CASE WHEN @smr IS NULL THEN smr_amount ELSE @smr END," +
                "transport_amount=@tr,pnr_amount=@pnr WHERE id=@id AND contract_id=@cid AND signed=0", conn, tx);
            update.Parameters.Add("@smr", SqlDbType.Float).Value = charges.Smr is decimal smr
                ? (object)(double)smr : DBNull.Value;
            update.Parameters.Add("@tr", SqlDbType.Float).Value = (double)charges.Transport;
            update.Parameters.Add("@pnr", SqlDbType.Float).Value = (double)charges.Pnr;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
            update.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            if (SqlDmlCount.Execute(update) != 1)
                throw new DBConcurrencyException("Не удалось сохранить суммы акта.");
        }

        LogQuantityBatch(conn, tx, actId, contractId, changes.Count, charges);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = QuantityDocumentReceipt(conn, tx, contractId, updated, documentBaseline);
        tx.Commit();
        return receipt;
    }

    internal static void LogQuantityBatch(SqlConnection conn, SqlTransaction tx,
        long actId, long contractId, int count, ActBatchCharges? charges = null)
    {
        using (var log = new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (SYSDATETIME(),@user,N'act',@id,N'edit',@details,@cid)", conn, tx))
        {
            log.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
            log.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = charges is null
                ? $"Пакет объёмов: {count} строк"
                : $"Пакет объёмов и сумм: {count} строк; СМР={charges.Smr?.ToString("0.00", CultureInfo.InvariantCulture) ?? "по позициям"}; транспорт={charges.Transport:0.00}; ПНР={charges.Pnr:0.00}";
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Не удалось записать журнал объёмов акта.");
        }
    }

    /// <summary>
    /// Применить правку с формулой внутри открытой транзакции (acts.apply_quantities):
    /// строка редактирования + зависимые пересчёты строк с формулами (act_qty.calculate),
    /// проверка остатков по каждой строке (вне КП — свободно), запись, журнал act/line,
    /// СМР «по поз.» пересчитывается. Откат по исключению делает вызывающий.
    /// </summary>
    private sealed class QuantityOverrunException(string message) : InvalidOperationException(message) { }

    // Called after the existing global revision lock, before any mutation.
    // The global lock still serializes writes; an unrelated document's
    // revision change is not by itself a conflict in this document.
    private static void RequireLifecycleScope(SqlConnection conn, SqlTransaction tx,
        long contractId, SqlServerKsContractScope.Scope original)
    {
        if (string.IsNullOrWhiteSpace(original.Revision) || !original.Documents.Any(d => d.Id == contractId))
            throw new InvalidOperationException("Исходный список КС не содержит выбранный договор.");
        var current = SqlServerKsContractScope.Read(conn, original.SelectedDocumentId, transaction: tx);
        var ownership = SqlServerKsContractScope.ReadLegalOwnership(conn, current, transaction: tx);
        if (ownership is not null) KsLegalScopePolicy.RequireOverview(current, ownership);
        if (!SqlServerKsContractScope.MatchesGroupWrite(original, current))
            throw new InvalidOperationException("Изменился состав КС этого договора. Обновите список.");
    }

    private static SqlServerDatabase.SaveResult? CheckQuantityDocument(SqlConnection conn, SqlTransaction tx,
        long? expectedContractId, string expectedRevision, string currentRevision, CellWriteBaseline? baseline)
    {
        if (baseline is null)
            return currentRevision == expectedRevision ? null :
                SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Обновите КС.", currentRevision);
        if (expectedContractId != baseline.ContractId)
            return SqlServerDatabase.SaveResult.Fail("Исходный снимок относится к другому договору.", currentRevision);
        var now = SqlServerDatabase.ReadCellWriteBaseline(conn, tx, baseline.ContractId);
        return baseline.MatchesDocument(now) ? null :
            SqlServerDatabase.SaveResult.Fail("Изменились данные именно этого договора. Обновите КС перед записью.", currentRevision);
    }

    private static SqlServerDatabase.SaveResult QuantityDocumentReceipt(SqlConnection conn, SqlTransaction tx,
        long contractId, string revision, CellWriteBaseline? baseline)
    {
        if (baseline is null) return new SqlServerDatabase.SaveResult(true, null, revision);
        if (baseline.ContractId != contractId) throw new InvalidOperationException("Снимок другого договора.");
        var after = SqlServerDatabase.ReadCellWriteBaseline(conn, tx, baseline.ContractId)
            ?? throw new InvalidOperationException("Не прочитан подтверждённый снимок договора.");
        return new SqlServerDatabase.SaveResult(true, null, revision) { CellBaseline = after };
    }

    private static void ApplyWithFormula(SqlConnection conn, SqlTransaction tx, long actId,
        long contractId, long positionId, decimal qty, string formula,
        bool allowOver = false, bool syncWork = true)
    {
        var lines = new Dictionary<long, (string QtyFormula, decimal Qty)>();
        var sources = new HashSet<long>();
        Dictionary<long, decimal> closedByOthers;
        using (var read = new SqlCommand("""
            SELECT position_id, ISNULL(qty_formula,N''), qty FROM dbo.act_lines WHERE act_id=@id;
            SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0;
            SELECT al.position_id,al.qty FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
            WHERE a.contract_id=@cid AND a.id!=@id;
            """, conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
            read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            using var reader = read.ExecuteReader();
            while (reader.Read())
                lines[SqlInteger.ReadInt64(reader, 0)] = (
                    reader.GetString(1),
                    reader.IsDBNull(2) ? 0m : Money.FromDouble(Convert.ToDouble(reader.GetValue(2), CultureInfo.InvariantCulture)));
            if (!reader.NextResult()) throw new InvalidDataException("Нет состава сметы для формулы.");
            while (reader.Read()) sources.Add(SqlInteger.ReadInt64(reader, 0));
            if (!reader.NextResult()) throw new InvalidDataException("Нет объёмов других актов.");
            // Preserve the per-line decimal sum in ClosedByActs. Read it
            // below in the shared helper, on this result set, not in SQL FLOAT.
            closedByOthers = ReadClosedQuantities(reader, CancellationToken.None);
        }

        var pending = ActCommandPolicy.PlanFormulaUpdates(lines, sources, positionId, qty, formula);
        foreach (var (pid, newQty, rowFormula, fromEdit) in pending)
        {
            if (!PositionBelongsToContract(conn, tx, pid, contractId))
                throw new InvalidOperationException($"Позиция {pid} из формулы не относится к договору.");
            decimal qtyByKp = 0m;
            bool outOfKp;
            string positionName;
            decimal? newPrice = null, newWorkPrice = null;
            using (var read = new SqlCommand(
                "SELECT qty, out_of_kp, ISNULL(name,N''),price,work_price FROM dbo.positions WHERE id=@id", conn, tx))
            {
                read.Parameters.AddWithValue("@id", pid);
                using var r = read.ExecuteReader();
                if (!r.Read()) throw new InvalidOperationException("Позиция формулы отсутствует в базе.");
                qtyByKp = r.IsDBNull(0) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(0), CultureInfo.InvariantCulture));
                outOfKp = !r.IsDBNull(1) && Convert.ToBoolean(r.GetValue(1), CultureInfo.InvariantCulture);
                positionName = r.GetString(2);
                if (fromEdit || lines.ContainsKey(pid))
                {
                    newPrice = r.IsDBNull(3) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(3), CultureInfo.InvariantCulture));
                    newWorkPrice = r.IsDBNull(4) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(4), CultureInfo.InvariantCulture));
                }
            }
            var closedOthers = closedByOthers.GetValueOrDefault(pid);
            var oldQty = lines.TryGetValue(pid, out var line) ? line.Qty : 0m;
            if (newQty < -Eps)
                throw new InvalidOperationException("Количество не может быть отрицательным.");
            if (!allowOver && !outOfKp && ActQuantityPolicy.ExceedsKp(newQty, qtyByKp, closedOthers, oldQty, Eps))
                throw new QuantityOverrunException(
                    $"Сверх КП: доступно {ActQuantityPolicy.Remaining(qtyByKp, closedOthers):0.######}, " +
                    $"требуется {newQty:0.######}.\nПозиция: {positionName}" +
                    (fromEdit ? "" : "\nПревышение возникло при пересчёте связанной формулы."));

            var hasLine = lines.ContainsKey(pid);
            if (newQty <= Eps)
            {
                if (hasLine)
                {
                    Execute(conn, tx, "DELETE FROM dbo.act_lines WHERE position_id=@id AND act_id=" + actId, pid);
                    if (outOfKp)
                        CleanupOrphanExtra(conn, tx, pid);
                }
            }
            else if (!hasLine)
            {
                using (var insert = new SqlCommand(
                    "INSERT dbo.act_lines (act_id,position_id,qty,qty_formula,price,work_price) " +
                    "VALUES (@act,@pos,@qty,@formula,@price,@workPrice)", conn, tx))
                {
                    insert.Parameters.AddWithValue("@act", actId);
                    insert.Parameters.AddWithValue("@pos", pid);
                    insert.Parameters.AddWithValue("@qty", (double)newQty);
                    insert.Parameters.AddWithValue("@formula", rowFormula ?? "");
                    insert.Parameters.AddWithValue("@price", (double)(newPrice ?? 0m));
                    insert.Parameters.AddWithValue("@workPrice", (double)(newWorkPrice ?? 0m));
                    insert.ExecuteNonQuery();
                }
            }
            else
            {
                UpdateActLineQuantityCore(conn,tx,actId,pid,newQty,rowFormula??"");
            }
            if (outOfKp && newQty > Eps)
                UpdateExtraQuantityTotalCore(conn,tx,pid);
        }
        if (syncWork) SqlServerDatabase.SyncActWork(conn, tx, new[] { actId });
    }

    // The scoped graph has already checked exact originals and remaining KP.
    // Reuse ordinary quantity/cleanup/aggregate DML without a second graph
    // calculation, transaction or positional-SMR synchronization per row.
    internal static void ApplyExistingFormulaLineCore(SqlConnection conn,SqlTransaction tx,long actId,
        long lineId,long positionId,decimal qty,string formula,bool outOfKp,double? restoredPrivateAggregate=null)
    {
        if(restoredPrivateAggregate is double native &&
            (!outOfKp || qty<=Eps || native!=(double)qty))
            throw new SqlWriteDependencyException("Нативный агрегат частной доппозиции не подтверждён.");
        if(qty<=Eps)
        {
            DeleteActLineCore(conn,tx,actId,positionId,lineId);
            if(outOfKp) CleanupOrphanExtra(conn,tx,positionId);
        }
        else
        {
            UpdateActLineQuantityCore(conn,tx,actId,positionId,qty,formula);
            if(outOfKp) UpdateExtraQuantityTotalCore(conn,tx,positionId,restoredPrivateAggregate);
        }
    }

    private static void UpdateActLineQuantityCore(SqlConnection conn,SqlTransaction tx,
        long actId,long positionId,decimal qty,string formula)
    {
        using var update=new SqlCommand(
            "UPDATE dbo.act_lines SET qty=@q,qty_formula=@formula WHERE act_id=@act AND position_id=@pos",conn,tx);
        update.Parameters.Add("@q",SqlDbType.Float).Value=(double)qty;
        update.Parameters.Add("@formula",SqlDbType.NVarChar,-1).Value=formula;
        update.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        update.Parameters.Add("@pos",SqlDbType.BigInt).Value=positionId;
        if(SqlDmlCount.Execute(update)!=1) throw new DBConcurrencyException("Объём строки КС не подтверждён.");
    }

    private static void UpdateExtraQuantityTotalCore(SqlConnection conn,SqlTransaction tx,long positionId,
        double? restoredPrivateAggregate=null)
    {
        // The inverse of a native private Add value can restore the original
        // unrounded aggregate, but only with its sole exact act line present.
        // Normal edits still use the legacy rounded SUM.
        var sql="UPDATE dbo.positions SET qty=@q WHERE id=@id AND out_of_kp=1";
        if(restoredPrivateAggregate.HasValue)
            sql+=" AND (SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE position_id=@id)=1"+
                " AND EXISTS(SELECT 1 FROM dbo.act_lines WHERE position_id=@id AND qty=@q)";
        using var update=new SqlCommand(sql,conn,tx);
        update.Parameters.Add("@q",SqlDbType.Float).Value=restoredPrivateAggregate??(double)TotalLinesFor(conn,tx,positionId);
        update.Parameters.Add("@id",SqlDbType.BigInt).Value=positionId;
        if(SqlDmlCount.Execute(update)!=1) throw new DBConcurrencyException("Общий объём доппозиции не подтверждён.");
    }

    private static long? lineId1(SqlConnection conn, SqlTransaction tx, long actId, long positionId)
    {
        using var cmd = new SqlCommand(
            "SELECT TOP(1) id FROM dbo.act_lines WHERE act_id=@act AND position_id=@pos", conn, tx);
        cmd.Parameters.AddWithValue("@act", actId);
        cmd.Parameters.AddWithValue("@pos", positionId);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Reject legacy or corrupted cross-document, child or duplicate act lines
    /// before a mutation can recalculate quantities or delete shared extras.
    /// The caller already holds the serializable revision transaction.
    /// </summary>
    internal static bool ActLinesMatchContract(SqlConnection conn, SqlTransaction tx,
        long actId, long contractId, CancellationToken token = default)
    {
        using var command = new SqlCommand(
            "SELECT CASE WHEN " + InvalidActLinesPredicate + " THEN 0 ELSE 1 END", conn, tx);
        command.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
        command.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
        using var cancellation = SqlReadCancellation.Register(command, token);
        return SqlInteger.RequireInt32(SqlReadCancellation.Scalar(command, token)) == 1;
    }

    // Shared by the ordinary act writers and the scoped original read.
    // @act and @cid must be the exact requested act and owning contract.
    internal const string InvalidActLinesPredicate =
        "EXISTS (SELECT 1 FROM dbo.act_lines al " +
        "LEFT JOIN dbo.positions p ON p.id=al.position_id " +
        "LEFT JOIN dbo.systems sy ON sy.id=p.system_id " +
        "WHERE al.act_id=@act AND (p.id IS NULL OR sy.id IS NULL OR " +
        "sy.contract_id IS NULL OR sy.contract_id<>@cid OR p.parent_id IS NOT NULL)) " +
        "OR EXISTS (SELECT 1 FROM dbo.act_lines WHERE act_id=@act " +
        "GROUP BY position_id HAVING COUNT_BIG(*)>1)";

    /// <summary>Prevent cross-contract act lines when callers supply an arbitrary position ID.</summary>
    private static bool PositionBelongsToContract(SqlConnection conn, SqlTransaction tx,
        long positionId, long contractId)
    {
        using var command = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
            "WHERE p.id=@pid AND s.contract_id=@cid AND p.parent_id IS NULL", conn, tx);
        command.Parameters.AddWithValue("@pid", positionId);
        command.Parameters.AddWithValue("@cid", contractId);
        return SqlInteger.RequireInt64(command.ExecuteScalar()) == 1L;
    }

    public sealed record Ks3Report(decimal Period, decimal Year, decimal Start, decimal Vat,
        decimal Total, IReadOnlyList<(string Title, decimal Net)> Previous, bool GrossCumulative = false);

    /// <summary>
    /// Цифры КС-3 (acts.ks3_figures): без НДС — за период, за год и с начала работ
    /// (по актам документа до текущего включительно), НДС и сумма периода.
    /// Импортированный остаток (ks3_opening marker) учитывается по историческому
    /// ключу; при неоднозначной юридической принадлежности расчёт блокируется.
    /// </summary>
    public static Ks3Report Ks3Figures(string connectionString, long actId, CancellationToken token = default)
    {
        using var conn = SqlReadCancellation.Open(connectionString, token);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var before = SqlWriteClientAdmission.ReadLegacyRevision(conn, token);
            long contractId;
            using (var command = new SqlCommand(
                "SELECT contract_id FROM dbo.acts WHERE id=@id", conn))
            {
                command.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
                var result = SqlReadCancellation.Scalar(command, token);
                if (result is null || result is DBNull)
                    throw new InvalidOperationException("Акт не найден.");
                contractId = Convert.ToInt64(result, CultureInfo.InvariantCulture);
            }
            var scope = SqlServerKsContractScope.Read(conn, contractId, token: token);
            var report = KsGroupReport.CalculateSingle(scope, actId);
            var ownership = SqlServerKsContractScope.ReadLegalOwnership(conn, scope, token);
            if (!string.IsNullOrWhiteSpace(before) && before == SqlWriteClientAdmission.ReadLegacyRevision(conn, token))
            {
                if (ownership is not null)
                    KsLegalScopePolicy.RequireReport(scope, report, ownership, groupReport: false);
                return new Ks3Report(report.PeriodNet, report.YearNet, report.SinceStartNet,
                    report.PeriodVat, report.PeriodGross,
                    report.Previous.Select(x => ($"КС-2 № {x.Key} от {x.Date:dd.MM.yyyy}", x.Net)).ToList(),
                    report.GrossCumulative);
            }
        }
        throw new InvalidOperationException("КС изменились во время расчёта КС-3. Повторите обновление.");
    }

    /// <summary>Use the same full gross totals as the contract KS list.</summary>
    public static Ks3Report CalculateKs3ReportFromActs(
        IReadOnlyList<ActInfo> source, long actId)
    {
        var acts = source.OrderBy(a => a.Date).ThenBy(a => a.Id).ToList();
        var current = acts.FirstOrDefault(a => a.Id == actId)
            ?? throw new InvalidOperationException("Акт не найден.");
        return CalculateKs3Report(
            acts.Select(a => (a.Id, a.Number, a.Date, a.Total)).ToArray(), actId, current.VatRate);
    }

    /// <summary>
    /// Testable pure KS-3 figures: selected period, year-to-date, and inception
    /// totals with the VAT amount extracted from gross values.
    /// </summary>
    public static Ks3Report CalculateKs3Report(
        IReadOnlyList<(long Id, string Number, DateTime Date, decimal Total)> acts,
        long actId, decimal vatRate)
    {
        var result = Ks3GrossCalculation.Calculate(acts, actId, vatRate);
        return new Ks3Report(result.Period, result.Year, result.Start, result.Vat,
            result.Total, result.Previous);
    }

    /// <summary>Подпись акта (ks_view): подписанный акт блокируется от правок.</summary>
    public static SqlServerDatabase.SaveResult ToggleSigned(string connectionString, long actId,
        bool signed, string expectedRevision, long? expectedContractId = null,
        CellWriteBaseline? documentBaseline = null)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        return ToggleSignedCore(conn,actId,signed,expectedRevision,SqlSchemaCompatibility.HasPreviewColumns(conn), expectedContractId, documentBaseline);
    }

    public static SqlServerDatabase.SaveResult ToggleSignedSchema31Test(string connectionString, long actId,
        bool signed, string expectedRevision)
    {
        using var conn = OpenSchema31WriteTest(connectionString);
        return ToggleSignedCore(conn,actId,signed,expectedRevision,true);
    }

    private static SqlServerDatabase.SaveResult ToggleSignedCore(SqlConnection conn,long actId,
        bool signed,string expectedRevision,bool schema31, long? expectedContractId = null,
        CellWriteBaseline? documentBaseline = null)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        var conflict = CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline);
        if (conflict is not null) return conflict;

        long contractId;
        bool oldSigned, locked;
        string number;
        using (var read = new SqlCommand(
            "SELECT a.contract_id,a.signed,CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END,ISNULL(a.number,N'') " +
            "FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK) JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=a.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE a.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
            using var r = read.ExecuteReader();
            if (!r.Read()) return SqlServerDatabase.SaveResult.Fail("Акт не найден.", rev);
            contractId = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
            oldSigned = Convert.ToBoolean(r.GetValue(1), CultureInfo.InvariantCulture);
            locked = Convert.ToBoolean(r.GetValue(2), CultureInfo.InvariantCulture);
            number = r.GetString(3);
        }
        if (expectedContractId is long expected && expected != contractId)
            return SqlServerDatabase.SaveResult.Fail("Акт не принадлежит выбранному договору.", rev);
        if (oldSigned == signed)
            return QuantityDocumentReceipt(conn, tx, contractId, rev, documentBaseline); // no revision bump
        if (locked)
            return SqlServerDatabase.SaveResult.Fail("Договор заблокирован; изменять подпись КС нельзя.", rev);

        if (!ActLinesMatchContract(conn, tx, actId, contractId))
            return SqlServerDatabase.SaveResult.Fail("В акте есть чужие, дочерние или повторяющиеся позиции. Изменение запрещено.", rev);

        if (ApplySignature(conn,tx,actId,contractId,number,oldSigned,signed,schema31) is { } error)
            return SqlServerDatabase.SaveResult.Fail(error,rev);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = QuantityDocumentReceipt(conn, tx, contractId, updated, documentBaseline);
        tx.Commit();
        return receipt;
    }

    // Shared business DML. Caller owns the transaction, exact identity,
    // legal/line guards and confirmed original state; no revision or commit.
    internal static string? ApplySignature(SqlConnection conn,SqlTransaction tx,long actId,long contractId,
        string number,bool oldSigned,bool signed,bool schema31,bool verifyNativeAudit=false)
    {
        using (var update = new SqlCommand(
            "UPDATE dbo.acts SET signed=@signed" +
            (schema31 && !signed
                ? ",discount_percent=CASE WHEN discount_override=0 AND manual_total_cents<0 " +
                  "THEN (SELECT discount_percent FROM dbo.contracts WHERE id=@contract) ELSE discount_percent END"
                : "") +
            " WHERE id=@id AND contract_id=@contract AND signed=@wasSigned", conn, tx))
        {
            update.Parameters.Add("@signed", SqlDbType.Bit).Value = signed;
            update.Parameters.Add("@wasSigned", SqlDbType.Bit).Value = oldSigned;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
            update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            if (SqlDmlCount.Execute(update) != 1)
                return "Акт изменился; перечитайте данные.";
        }
        // The legacy call keeps its existing DML count. Scoped acknowledgement
        // also proves the same audit row still exists after the INSERT triggers.
        const string auditInsert = "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) ";
        const string auditValues = "VALUES (@ts,@user,N'act',@id,@action,@details,@contract);";
        var auditSql = verifyNativeAudit
            ? "DECLARE @inserted table(id bigint NOT NULL,ts datetime2 NOT NULL,object_id bigint NULL); " +
              auditInsert + "OUTPUT INSERTED.id,INSERTED.ts,INSERTED.object_id INTO @inserted " +
              auditValues + """
              SELECT CONVERT(bit,CASE WHEN EXISTS(
                  SELECT 1 FROM dbo.change_log l WHERE l.id=i.id AND i.id>0 AND l.ts=i.ts
                    AND l.contract_id=@contract AND l.entity_id=@id
                    AND (l.object_id=i.object_id OR (l.object_id IS NULL AND i.object_id IS NULL))
                    AND DATALENGTH(l.entity)=DATALENGTH(N'act')
                    AND CONVERT(varbinary(max),l.entity)=CONVERT(varbinary(max),N'act')
                    AND DATALENGTH(l.[user])=DATALENGTH(@user)
                    AND CONVERT(varbinary(max),l.[user])=CONVERT(varbinary(max),@user)
                    AND DATALENGTH(l.action)=DATALENGTH(@action)
                    AND CONVERT(varbinary(max),l.action)=CONVERT(varbinary(max),@action)
                    AND DATALENGTH(l.details)=DATALENGTH(@details)
                    AND CONVERT(varbinary(max),l.details)=CONVERT(varbinary(max),@details)
              ) THEN 1 ELSE 0 END) AS confirmed_native_audit FROM @inserted i;
              """
            : auditInsert + auditValues;
        using (var log = new SqlCommand(auditSql, conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", actId);
            log.Parameters.AddWithValue("@action", signed ? "sign" : "unsign");
            log.Parameters.AddWithValue("@details",
                $"КС-2 № {number}: " + (signed ? "Отмечен как подписанный" : "Снята отметка «Подписан»"));
            log.Parameters.AddWithValue("@contract", contractId);
            if (!verifyNativeAudit)
            {
                if (SqlDmlCount.Execute(log) != 1)
                    throw new InvalidDataException("Запись журнала подписи КС-2 не подтверждена.");
            }
            else
            {
                using var reader = log.ExecuteReader();
                if (reader.FieldCount!=1 || reader.GetName(0)!="confirmed_native_audit" ||
                    reader.GetFieldType(0)!=typeof(bool) ||
                    !reader.Read() || !reader.GetBoolean(0) || reader.Read() || reader.NextResult())
                    throw new InvalidDataException("Запись журнала подписи КС-2 изменилась после записи.");
            }
        }
        return null;
    }

    /// <summary>
    /// Строка «вне сметы» (acts.add_extra_line): позиция вне КП + строка акта одним
    /// пакетом. Раздел должен принадлежать договору акта; имя/единица обязательны,
    /// количество &gt; 0, цена ≥ 0. Журнал position/create и act/line; СМР пересчитывается.
    /// Возвращает id новой позиции.
    /// </summary>
    public static long AddExtraLine(string connectionString, long actId, long systemId,
        string name, string unit, decimal qty, decimal price, string expectedRevision, long? expectedContractId = null,
        CellWriteBaseline? documentBaseline = null)
    {
        name = (name ?? "").Trim();
        unit = (unit ?? "").Trim();
        if (name.Length == 0) throw new InvalidOperationException("Впишите наименование позиции");
        if (unit.Length == 0) throw new InvalidOperationException("Впишите единицу измерения");
        if (qty <= Eps) throw new InvalidOperationException("Количество должно быть больше нуля");
        if (price < 0) throw new InvalidOperationException("Цена не может быть отрицательной");

        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) throw new InvalidOperationException("Отсутствует meta.rev.");
        var conflict = CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline);
        if (conflict is not null) throw new DBConcurrencyException(conflict.Error);

        var positionId = AddExtraLineCore(conn, tx, actId, systemId, name, unit, qty, price, expectedContractId);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
        return positionId;
    }

    internal static long AddExtraLineCore(SqlConnection conn, SqlTransaction tx, long actId, long systemId,
        string name, string unit, decimal qty, decimal price, long? expectedContractId,
        Guid? operation = null)
    {
        long contractId;
        string actNumber = "", objectName = "";
        bool signed, contractLocked;
        using (var read = new SqlCommand(
            "SELECT a.contract_id, a.number, a.signed, o.name, CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END " +
            "FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK) JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=a.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE a.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            read.Parameters.AddWithValue("@id", actId);
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("Акт не найден или относится к архиву/остатку.");
            contractId = SqlInteger.ReadInt64(r, 0);
            actNumber = r.GetString(1);
            signed = SqlFlag.Read(r, 2);
            objectName = r.IsDBNull(3) ? "" : r.GetString(3);
            contractLocked = SqlFlag.Read(r, 4);
        }
        if (signed || contractLocked)
            throw new InvalidOperationException("Подписанный акт или недоступный документ изменять нельзя.");
        if (expectedContractId is long expected && expected != contractId)
            throw new InvalidOperationException("Акт относится к другому договору.");
        if (!ActLinesMatchContract(conn, tx, actId, contractId))
            throw new InvalidOperationException("В акте есть чужие, дочерние или повторяющиеся позиции. Изменение запрещено.");

        using (var check = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.systems WHERE id=@sid AND contract_id=@cid", conn, tx))
        {
            check.Parameters.AddWithValue("@sid", systemId);
            check.Parameters.AddWithValue("@cid", contractId);
            if (SqlInteger.RequireInt64(check.ExecuteScalar()) != 1)
                throw new InvalidOperationException("Выберите систему этого договора");
        }

        long positionId;
        using (var insert = new SqlCommand(
            "DECLARE @created TABLE(id bigint NOT NULL); INSERT dbo.positions (system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price," +
            "purchase_price,note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual," +
            "work_price,cost_note,cost_color,work_sell,work_cost) OUTPUT INSERTED.id INTO @created " +
            "VALUES (@sys,NULL,NULL,N'',N'',@name,@unit,@qty,@price,NULL,N'',N'',NULL," +
            "(SELECT ISNULL(MAX([order]),-1)+1 FROM dbo.positions WHERE system_id=@sys)," +
            "1,N'',NULL,NULL,NULL,N'',N'',NULL,NULL); SELECT id FROM @created;", conn, tx))
        {
            insert.Parameters.AddWithValue("@sys", systemId);
            insert.Parameters.AddWithValue("@name", name);
            insert.Parameters.AddWithValue("@unit", unit);
            insert.Parameters.AddWithValue("@qty", (double)qty);
            insert.Parameters.AddWithValue("@price", (double)price);
            positionId = SqlInteger.RequireInt64(insert.ExecuteScalar());
        }
        using (var line = new SqlCommand(
            "INSERT dbo.act_lines (act_id,position_id,qty,qty_formula,price,work_price) " +
            "VALUES (@act,@pos,@qty,N'',@price,0)", conn, tx))
        {
            line.Parameters.AddWithValue("@act", actId);
            line.Parameters.AddWithValue("@pos", positionId);
            line.Parameters.AddWithValue("@qty", (double)qty);
            line.Parameters.AddWithValue("@price", (double)price);
            if (SqlDmlCount.Execute(line) != 1)
                throw new DBConcurrencyException("Не подтверждена новая строка КС.");
        }
        SqlServerDatabase.SyncActWork(conn, tx, new[] { actId });

        var actTitle = $"КС-2 № {actNumber}";
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (@ts,@user,N'position',@id,N'create',@details,@contract)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", positionId);
            log.Parameters.AddWithValue("@details", $"Вне сметы: {name[..Math.Min(80, name.Length)]}" +
                (operation is Guid op ? SqlActLifecycleCommand.CreationMarker(op) : ""));
            log.Parameters.AddWithValue("@contract", contractId);
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Не подтверждён журнал доппозиции.");
        }
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (@ts,@user,N'act',@id,N'line',@details,@contract)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", actId);
            log.Parameters.AddWithValue("@details",
                $"{actTitle}: вне сметы {name[..Math.Min(60, name.Length)]} {qty:0.######} × {price:0.######}");
            log.Parameters.AddWithValue("@contract", contractId);
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Не подтверждён журнал доппозиции.");
        }
        return positionId;
    }

    // ---------------------------------------------------------------- внутреннее

    private static decimal TotalLinesFor(SqlConnection conn, SqlTransaction tx, long positionId)
    {
        using var cmd = new SqlCommand(
            "SELECT COALESCE(SUM(qty),0) FROM dbo.act_lines WHERE position_id=@id", conn, tx);
        cmd.Parameters.AddWithValue("@id", positionId);
        return Money.FromDouble(Convert.ToDouble(cmd.ExecuteScalar() ?? 0d, CultureInfo.InvariantCulture));
    }

    private static string ActTitle(SqlConnection conn, SqlTransaction tx, long actId)
    {
        using var cmd = new SqlCommand("SELECT number FROM dbo.acts WHERE id=@id", conn, tx);
        cmd.Parameters.AddWithValue("@id", actId);
        var number = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
        return $"КС-2 № {number}";
    }

    private static void Execute(SqlConnection conn, SqlTransaction tx, string sql, long id)
    {
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    private static void RequirePilotWrite(string connectionString)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
    }
}
