using System.Data.Common;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Итоги документа: материалы, СМР, сумма без НДС, итого, НДС.</summary>
public sealed record ContractTotals(
    int Id,
    string Kind,
    string Form,
    decimal VatRate,
    decimal Materials,
    decimal Smr,
    decimal Net,
    decimal Total,
    decimal Vat,
    int Positions,
    decimal Transport = 0m,
    decimal Pnr = 0m,
    decimal DiscountPercent = 0m,
    decimal DiscountAmount = 0m);

/// <summary>Реквизиты договора для итогов, уже прочитанные батчем загрузки сметы.</summary>
public readonly record struct TotalsContract(int Id, string Kind, string Form,
    decimal VatRate, string SmrMode, decimal SmrAmount, decimal SmrPercent,
    decimal Transport, decimal Pnr, decimal DiscountPercent = 0m);

public readonly record struct TotalsSystem(int Id, decimal SmrAmount);

public readonly record struct TotalsPosition(int SystemId, decimal Qty, decimal Price,
    decimal WorkPrice, bool OutOfKp, bool IsChild);

/// <summary>
/// Расчёт итогов документа — порт Contract.material_sum / smr / net / total / vat.
/// Читает базу напрямую (одним проходом), считает в decimal.
/// </summary>
public static partial class Totals
{
    private sealed class ContractRow
    {
        public int Id;
        public string Kind = "";
        public string Form = "";
        public decimal VatRate;
        public string SmrMode = "";
        public decimal SmrAmount;
        public decimal SmrPercent;
        public decimal Transport;
        public decimal Pnr;
        public decimal DiscountPercent;
    }

    private readonly record struct PositionRow(decimal Qty, decimal Price, decimal WorkPrice, bool OutOfKp);

    public static IReadOnlyList<ContractTotals> ReadAll(DbConnection conn) =>
        conn is Microsoft.Data.SqlClient.SqlConnection
            ? ReadSqlBatch(conn, null, out _)
            : Calculate(TagRules.Load(conn), ReadContracts(conn), ReadSystems(conn),
                ReadPositions(conn), ReadPositionCounts(conn));

    /// <summary>Selected documents only; caller owns a revision fence or a validated snapshot across batches.</summary>
    public static IReadOnlyList<ContractTotals> ReadSelected(
        Microsoft.Data.SqlClient.SqlConnection conn, IEnumerable<int> contractIds,
        CancellationToken token = default,
        Microsoft.Data.SqlClient.SqlTransaction? transaction = null, int? rehearsalSchema = null)
    {
        token.ThrowIfCancellationRequested();
        var ids = contractIds.Distinct().OrderBy(id => id).ToArray();
        if (ids.Any(id => id <= 0))
            throw new ArgumentOutOfRangeException(nameof(contractIds));
        if (ids.Length == 0) return Array.Empty<ContractTotals>();
        var result = new List<ContractTotals>(ids.Length);
        TagRules? snapshotRules = null;
        var reuseRules = transaction?.IsolationLevel == System.Data.IsolationLevel.Snapshot;
        foreach (var batch in ids.Chunk(ContractReadScope.BatchSize))
        {
            token.ThrowIfCancellationRequested();
            result.AddRange(ReadSqlBatch(conn, new ContractReadScope(batch), out var rules, token: token,
                transaction: transaction, rehearsalSchema: rehearsalSchema, knownSnapshotRules: snapshotRules));
            if (reuseRules) snapshotRules = rules;
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal static IReadOnlyList<ContractTotals> ReadSqlBatch(DbConnection conn,
        ContractReadScope? scope, out TagRules rules, int? rehearsalSchema = null,
        CancellationToken token = default, DbTransaction? transaction = null, ClientCapture? clientCapture = null,
        TagRules? knownSnapshotRules = null, Action<int,object?,object?>? observedTerms = null,Action<TotalsContract>? observedContract=null)
    {
        token.ThrowIfCancellationRequested();
        if (transaction is not null && (!ReferenceEquals(transaction.Connection, conn) || rehearsalSchema is null))
            throw new InvalidOperationException("Transaction-bound totals require an explicitly validated schema.");
        // Only a prior read in this same read-only Snapshot may supply rules.
        // READ COMMITTED (including RCSI) and legacy fences keep their own SELECT.
        if (knownSnapshotRules is not null && transaction?.IsolationLevel != System.Data.IsolationLevel.Snapshot)
            throw new InvalidOperationException("Reused tag rules require the same Snapshot transaction.");
        var schema31 = rehearsalSchema is int version ? version >= 29 : SqlSchemaCompatibility.HasPreviewColumns(conn);
        using var cmd = conn.CreateCommand();
        if (transaction is not null) cmd.Transaction = transaction;
        cmd.CommandText = SqlBatchText(scope is null ? null : scope.Predicate, schema31,
            clientCapture is not null, knownSnapshotRules);
        scope?.Bind(cmd);
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadSqlResultSets(r, out rules, schema31, token, clientCapture, knownSnapshotRules,observedTerms,observedContract);
    }

    // Ordinary S-01 Totals can append this same canonical, single-document
    // batch to its cost read. Both execute in one validated Snapshot.
    internal static readonly string OwnedContractBatchSql = SqlBatchText(column => column + "=@id", true, false);

    internal const string OwnedTagsSql = "SELECT [key], rules FROM tags;";
    private static string TagsSql(TagRules? knownSnapshotRules) => knownSnapshotRules is null ? OwnedTagsSql : "";
    private const string ContractTermsColumns = "id, kind, form, vat_rate, smr_mode, smr_amount, smr_percent, transport_amount, pnr_amount";
    internal const string OwnedContractTermsColumns = ContractTermsColumns + ", discount_percent";
    private static string ContractTermsSql(string where, bool schema31) =>
        "SELECT " + (schema31 ? OwnedContractTermsColumns : ContractTermsColumns) + " FROM contracts" + where + " ORDER BY id;";

    internal static readonly string OwnedContractTermsSql = TagsSql(null) + ContractTermsSql(" WHERE id=@id", true);

    internal static TotalsContract? ReadOwnedContractTerms(DbDataReader reader, Action<int,object?,object?>? observedTerms = null)
    {
        if (ReadContractRows(reader, schema31: true,observedTerms:observedTerms) is not [var h]) return null;
        return OwnedTerms(h);
    }

    private static TotalsContract OwnedTerms(ContractRow h) => new(h.Id, h.Kind, h.Form, h.VatRate, h.SmrMode,
        h.SmrAmount, h.SmrPercent, h.Transport, h.Pnr, h.DiscountPercent);

    // A display header is dbo.contracts; the canonical terms use unqualified contracts.
    // Append this shape only to a single-owner row, and consume it before moving to tags.
    internal const string OpeningTermsColumns = OwnedContractTermsColumns +
        ", CONVERT(bit,CASE WHEN OBJECT_ID(N'contracts')=OBJECT_ID(N'dbo.contracts') THEN 1 ELSE 0 END)";

    internal static TotalsContract? ReadOpeningTerms(DbDataReader reader, int contract, int start)
    {
        if (reader.FieldCount != start + 11) throw new InvalidDataException("Неверный состав реквизитов итогов.");
        var terms = SqlFlag.Read(reader, start + 10) ? OwnedTerms(ReadContractRow(reader, true, start)) : (TotalsContract?)null;
        if (reader.Read()) throw new SqlWriteDependencyException("Неоднозначные реквизиты итогов.");
        return terms is { } own && own.Id == contract ? own : null;
    }

    internal static decimal ReadClientAmount(DbDataReader reader, int ordinal) => Dec(reader, ordinal);

    private static string SqlBatchText(Func<string, string>? predicate, bool schema31,
        bool includeClientId, TagRules? knownSnapshotRules = null)
    {
        string Where(string column) => predicate is null ? "" : " WHERE " + predicate(column);
        string And(string column) => predicate is null ? "" : " AND " + predicate(column);
        return TagsSql(knownSnapshotRules) + ContractTermsSql(Where("id"), schema31) +
            "SELECT id, contract_id, smr_amount FROM systems" + Where("contract_id") + " ORDER BY id;" +
            "SELECT p.system_id,p.qty,p.price,p.work_price" + (includeClientId ? ",p.id" : "") + " FROM positions p " +
            "JOIN systems sy ON sy.id=p.system_id WHERE p.parent_id IS NULL " +
            "AND (p.out_of_kp=0 OR p.out_of_kp IS NULL)" +
            And("sy.contract_id") + " ORDER BY p.system_id,p.[order],p.id;" +
            "SELECT sy.contract_id,COUNT(*) FROM systems sy JOIN positions p ON p.system_id=sy.id" +
            Where("sy.contract_id") + " GROUP BY sy.contract_id;";
    }

    internal static IReadOnlyList<ContractTotals> ReadSqlResultSets(DbDataReader r, out TagRules rules,
        bool schema31, CancellationToken token, ClientCapture? clientCapture = null, TagRules? knownSnapshotRules = null,
        Action<int,object?,object?>? observedTerms = null,Action<TotalsContract>? observedContract=null)
    {
        token.ThrowIfCancellationRequested();
        void Next()
        {
            token.ThrowIfCancellationRequested();
            var hasNext = r.NextResult();
            token.ThrowIfCancellationRequested();
            if (!hasNext) throw new InvalidOperationException("Неполный пакет итогов SQL Server.");
        }
        rules = knownSnapshotRules ?? TagRules.Read(r);
        if (knownSnapshotRules is null) Next();
        var contracts = ReadContractRows(r, schema31,observedTerms,observedContract);
        if (clientCapture is not null && contracts.Count != 1)
            throw new InvalidOperationException("Exact client capture requires one contract.");
        Next();
        var systems = ReadSystemRows(r);
        Next();
        var sums = ReadSqlSums(r, rules, contracts, systems, token, clientCapture);
        Next();
        var counts = ReadCountRows(r);
        token.ThrowIfCancellationRequested();
        return FinishSqlSums(rules, contracts, systems, sums, counts, clientCapture);
    }

    /// <summary>
    /// Calculate one contract without scanning every contract/system/position
    /// in the database. Identical decimal formula to ReadAll.
    /// </summary>
    public static ContractTotals? ReadOne(Microsoft.Data.SqlClient.SqlConnection conn, int contractId,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (contractId <= 0) return null;
        return ReadOneWithRules(conn, contractId, token).Totals;
    }

    // Both values are from the same five-result batch. The caller owns the
    // revision fence and may reuse them only for the same document/revision.
    public static (ContractTotals? Totals, TagRules Rules) ReadOneWithRules(
        Microsoft.Data.SqlClient.SqlConnection conn, int contractId, CancellationToken token = default,
        Microsoft.Data.SqlClient.SqlTransaction? transaction = null, int? rehearsalSchema = null) =>
        ReadOneWithRules(conn,contractId,token,transaction,rehearsalSchema,null);

    internal static (ContractTotals? Totals, TagRules Rules) ReadOneWithRules(
        Microsoft.Data.SqlClient.SqlConnection conn, int contractId, CancellationToken token,
        Microsoft.Data.SqlClient.SqlTransaction? transaction, int? rehearsalSchema, Action<int,object?,object?>? observedTerms,Action<TotalsContract>? observedContract=null)
    {
        token.ThrowIfCancellationRequested();
        if (contractId <= 0) return (null, new TagRules());
        var totals = ReadSqlBatch(conn, new ContractReadScope(new[] { contractId }), out var rules,
            rehearsalSchema: rehearsalSchema, token: token, transaction: transaction,observedTerms:observedTerms,observedContract:observedContract).SingleOrDefault();
        return (totals, rules);
    }

    public static ContractTotals? ReadOne(DbConnection conn, int contractId) => ReadOne(conn,contractId,null,null);

    internal static ContractTotals? ReadOne(DbConnection conn,int contractId,Action<int,object?,object?>? observedTerms,Action<TotalsContract>? observedContract)
    {
        if (contractId <= 0) return null;
        if (conn is Microsoft.Data.SqlClient.SqlConnection)
            return ReadSqlBatch(conn,new ContractReadScope(new[] {contractId}),out _,observedTerms:observedTerms,observedContract:observedContract).SingleOrDefault();
        var contracts = ReadContracts(conn, contractId,observedTerms,observedContract);
        if (contracts.Count == 0) return null;
        return Calculate(TagRules.Load(conn), contracts,
            ReadSystems(conn, contractId), ReadPositions(conn, contractId),
            ReadPositionCounts(conn, contractId)).Single();
    }

    /// <summary>
    /// Итоги по уже прочитанным системам/позициям сметы: без повторного чтения
    /// systems/positions/счётчика. Числа совпадают с ReadOne.
    /// </summary>
    public static ContractTotals CalculateOne(TagRules tags, TotalsContract contract,
        IReadOnlyList<TotalsSystem> systems, IReadOnlyList<TotalsPosition> positions,
        int positionCount) =>
        CalculateOneFromRows(tags, contract, systems, positions,
            static p => p.SystemId, static p => !p.IsChild && !p.OutOfKp,
            static p => p, positionCount);

    // Keep references to existing estimate rows instead of first creating a
    // full TotalsPosition array and then copying every top row into another list.
    // Preserve the supplied system order and the original order within a system.
    internal static ContractTotals CalculateOneFromRows<TPosition>(TagRules tags,
        TotalsContract contract, IEnumerable<TotalsSystem> systems,
        IReadOnlyList<TPosition> positions, Func<TPosition, int> systemId,
        Func<TPosition, bool> included, Func<TPosition, TotalsPosition> project,
        int positionCount, CancellationToken token = default, Dictionary<int, decimal>? systemMaterials = null,
        Func<int, List<TPosition>?>? ownedCandidates = null, ClientCapture? clientCapture = null,
        Func<TPosition, long>? captureId = null, Func<TPosition,NativeClientValues?>? captureNative = null,
        Action<TPosition, decimal>? materialReady = null)
    {
        token.ThrowIfCancellationRequested();
        if (clientCapture is not null && captureId is null) throw new ArgumentNullException(nameof(captureId));
        var contractRow = new ContractRow
        {
            Id = contract.Id,
            Kind = contract.Kind,
            Form = contract.Form,
            VatRate = contract.VatRate,
            SmrMode = contract.SmrMode,
            SmrAmount = contract.SmrAmount,
            SmrPercent = contract.SmrPercent,
            Transport = contract.Transport,
            Pnr = contract.Pnr,
            DiscountPercent = contract.DiscountPercent,
        };
        // A private estimate opening already grouped this exact source while assembling
        // its hierarchy. Consume its original-order root candidates before any display sort.
        // Borrowed sources still build the canonical filtered index here.
        var bySystem = ownedCandidates;
        if (bySystem is null)
        {
            var positionsMap = new Dictionary<int, List<TPosition>>();
            foreach (var p in positions)
            {
                token.ThrowIfCancellationRequested();
                if (!included(p)) continue;
                var id = systemId(p);
                if (!positionsMap.TryGetValue(id, out var list))
                    positionsMap[id] = list = new List<TPosition>();
                list.Add(p);
            }
            bySystem = id => positionsMap.GetValueOrDefault(id);
        }

        var roundRows = tags.Has(contract.Form, "round_rows");
        decimal materials = 0m, workSum = 0m, systemsSmr = 0m;
        foreach (var sys in systems)
        {
            token.ThrowIfCancellationRequested();
            systemsSmr += sys.SmrAmount;
            if (bySystem(sys.Id) is not { } list) continue;
            decimal systemSum = 0m;
            var hasIncluded = false;
            foreach (var row in list)
            {
                token.ThrowIfCancellationRequested();
                if (ownedCandidates is not null && !included(row)) continue;
                hasIncluded = true;
                var p = project(row);
                var (material, work) = AccumulatePosition(ref systemSum, ref workSum, p.Qty, p.Price, p.WorkPrice, roundRows);
                materialReady?.Invoke(row, material);
                if (clientCapture is not null)
                    clientCapture.Add(new(captureId!(row), sys.Id, p.Qty, p.Price, p.WorkPrice)
                        { Native=captureNative?.Invoke(row) }, material, work);
            }
            if (!hasIncluded) continue; // all roots outside KP: no subtotal entry, as before
            if (systemMaterials is not null) systemMaterials[sys.Id] = systemSum;
            materials += systemSum;
        }
        token.ThrowIfCancellationRequested();
        var vatTop = tags.Has(contract.Form, "vat_top");
        var canonical = FinishContract(contractRow, vatTop, materials, workSum, systemsSmr, positionCount);
        clientCapture?.Finish(contract, roundRows, vatTop, systemsSmr, positionCount, materials, workSum, canonical);
        return canonical;
    }

    private static (decimal Material, decimal Work) AccumulatePosition(ref decimal systemSum, ref decimal workSum,
        decimal qty, decimal price, decimal workPrice, bool roundRows)
    {
        var (material, work) = PositionContribution(qty, price, workPrice, roundRows);
        systemSum += material;
        workSum += work;
        return (material, work);
    }

    private static (decimal Material, decimal Work) PositionContribution(decimal qty, decimal price,
        decimal workPrice, bool roundRows)
    {
        var amount = qty * price;
        return (roundRows ? Money.Round2(amount) : amount, qty * workPrice);
    }

    private static IReadOnlyList<ContractTotals> Calculate(TagRules tags,
        IReadOnlyList<ContractRow> contracts,
        IReadOnlyDictionary<int, List<SystemRow>> systems,
        IReadOnlyDictionary<int, List<PositionRow>> positions,
        IReadOnlyDictionary<int, int> counts)
    {
        var result = new List<ContractTotals>(contracts.Count);
        foreach (var c in contracts)
        {
            var roundRows = tags.Has(c.Form, "round_rows");
            decimal materials = 0m;
            decimal workSum = 0m;
            decimal systemsSmr = 0m;
            var positionCount = counts.GetValueOrDefault(c.Id);

            foreach (var sys in systems.GetValueOrDefault(c.Id) ?? new List<SystemRow>())
            {
                systemsSmr += sys.SmrAmount;
                var rows = positions.GetValueOrDefault(sys.Id) ?? new List<PositionRow>();
                decimal systemSum = 0m;
                foreach (var p in rows)
                {
                    if (p.OutOfKp) continue;
                    AccumulatePosition(ref systemSum, ref workSum, p.Qty, p.Price, p.WorkPrice, roundRows);
                }
                materials += systemSum;
            }

            result.Add(FinishContract(c, tags.Has(c.Form, "vat_top"),
                materials, workSum, systemsSmr, positionCount));
        }
        return result;
    }

    private static ContractTotals FinishContract(ContractRow c, bool vatTop,
        decimal materials, decimal workSum, decimal systemsSmr, int positionCount)
    {
        materials = Money.Round2(materials);
        var smr = SmrForMode(c.SmrMode, materials, workSum, systemsSmr, c.SmrAmount, c.SmrPercent);

        return FinishClientArticles(c.Id, c.Kind, c.Form, c.VatRate, materials, smr, c.Transport, c.Pnr,
            positionCount, c.DiscountPercent, vatTop);
    }

    // Stage money verification also uses this exact contract SMR rule. The
    // independent stage-to-parent contribution policy retains its own rounding.
    internal static decimal SmrForMode(string mode, decimal materials, decimal workSum,
        decimal systemsSmr, decimal storedSmr, decimal percent) => mode switch
    {
        "percent" => PercentSmr(materials, percent),
        "systems" => Money.Round2(systemsSmr),
        "pos" => Money.Round2(workSum),
        _ => storedSmr,
    };

    internal static decimal PercentSmr(decimal materials, decimal percent) => Money.Round2(materials * percent / 100m);

    // Only the two direct client articles changed. Materials and SMR already
    // came from the complete canonical document, not from formatted grid rows.
    internal static ContractTotals WithClientArticles(ContractTotals basis, bool vatTop, decimal transport, decimal pnr) =>
        FinishClientArticles(basis.Id, basis.Kind, basis.Form, basis.VatRate, basis.Materials, basis.Smr,
            transport, pnr, basis.Positions, basis.DiscountPercent, vatTop);

    private static ContractTotals FinishClientArticles(int id, string kind, string form, decimal rate,
        decimal materials, decimal smr, decimal transport, decimal pnr, int positionCount, decimal discount, bool vatTop)
    {
        var net = materials + smr + transport + pnr;
        var beforeDiscount = vatTop ? Money.Round2(net + Money.Round2(net * rate / 100m)) : net;
        var total = DiscountPolicy.Payable(beforeDiscount, discount);
        var vat = vatTop ? Money.Round2(net * rate / 100m) : Money.VatIncluded(total, rate);
        return new ContractTotals(id, kind, form, rate, materials, smr, net, total, vat, positionCount,
            transport, pnr, discount, DiscountPolicy.Amount(beforeDiscount, discount));
    }

    private readonly record struct SystemRow(int Id, decimal SmrAmount);

    /// <summary>Publicly testable read-query shapes; all scoped queries bind @id.</summary>
    public static (string Contracts, string Systems, string Positions, string Counts)
        ScopedQueries()
        => (
            "SELECT id, kind, form, vat_rate, smr_mode, smr_amount, smr_percent, transport_amount, pnr_amount FROM contracts WHERE id=@id",
            "SELECT id, contract_id, smr_amount FROM systems WHERE contract_id=@id ORDER BY id",
            "SELECT p.system_id, p.qty, p.price, p.work_price, p.out_of_kp FROM positions p JOIN systems sy ON sy.id=p.system_id WHERE p.parent_id IS NULL AND sy.contract_id=@id ORDER BY p.system_id, p.\"order\", p.id",
            "SELECT sy.contract_id, COUNT(*) FROM systems sy JOIN positions p ON p.system_id=sy.id WHERE sy.contract_id=@id GROUP BY sy.contract_id"
        );

    private static void BindContract(DbCommand cmd, int? contractId)
    {
        if (!contractId.HasValue) return;
        var param = cmd.CreateParameter();
        param.ParameterName = "@id";
        param.Value = contractId.Value;
        cmd.Parameters.Add(param);
    }

    private static List<ContractRow> ReadContracts(DbConnection conn, int? contractId = null,Action<int,object?,object?>? observedTerms=null,Action<TotalsContract>? observedContract=null)
    {
        using var cmd = conn.CreateCommand();
        var schema31 = SqlSchemaCompatibility.HasPreviewColumns(conn);
        cmd.CommandText =
            "SELECT id, kind, form, vat_rate, smr_mode, smr_amount, smr_percent, transport_amount, pnr_amount" +
            (schema31 ? ", discount_percent " : " ") +
            (contractId.HasValue ? "FROM contracts WHERE id=@id" : "FROM contracts ORDER BY id");
        BindContract(cmd, contractId);
        using var r = cmd.ExecuteReader();
        return ReadContractRows(r, schema31,observedTerms,observedContract);
    }

    private static List<ContractRow> ReadContractRows(DbDataReader r, bool schema31, Action<int,object?,object?>? observedTerms = null,Action<TotalsContract>? observedContract=null)
    {
        var list = new List<ContractRow>();
        while (r.Read())
        {
            list.Add(ReadContractRow(r, schema31, 0));
            observedTerms?.Invoke(list[^1].Id,r.GetValue(3),schema31 ? r.GetValue(9) : null);
            observedContract?.Invoke(OwnedTerms(list[^1]));
        }
        return list;
    }

    private static ContractRow ReadContractRow(DbDataReader r, bool schema31, int start) => new()
    {
        Id = SqlInteger.ReadInt32(r,start), Kind = Str(r,start+1), Form = Str(r,start+2),
        VatRate = Dec(r,start+3), SmrMode = Str(r,start+4), SmrAmount = Dec(r,start+5),
        SmrPercent = Dec(r,start+6), Transport = Dec(r,start+7), Pnr = Dec(r,start+8),
        DiscountPercent = schema31 ? DiscountPolicy.ReadPercent(r,start+9) : 0m
    };

    private static Dictionary<int, List<SystemRow>> ReadSystems(DbConnection conn, int? contractId = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = contractId.HasValue
            ? ScopedQueries().Systems
            : "SELECT id, contract_id, smr_amount FROM systems ORDER BY id";
        BindContract(cmd, contractId);
        using var r = cmd.ExecuteReader();
        return ReadSystemRows(r);
    }

    private static Dictionary<int, List<SystemRow>> ReadSystemRows(DbDataReader r)
    {
        var map = new Dictionary<int, List<SystemRow>>();
        while (r.Read())
        {
            var loadedContractId = SqlInteger.ReadInt32(r, 1);
            if (!map.TryGetValue(loadedContractId, out var list))
                map[loadedContractId] = list = new List<SystemRow>();
            list.Add(new SystemRow(SqlInteger.ReadInt32(r, 0), Dec(r, 2)));
        }
        return map;
    }

    private static Dictionary<int, List<PositionRow>> ReadPositions(DbConnection conn, int? contractId = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = contractId.HasValue
            ? ScopedQueries().Positions
            : "SELECT system_id, qty, price, work_price, out_of_kp FROM positions " +
              "WHERE parent_id IS NULL ORDER BY system_id, \"order\", id";
        BindContract(cmd, contractId);
        using var r = cmd.ExecuteReader();
        return ReadPositionRows(r);
    }

    private static Dictionary<int, List<PositionRow>> ReadPositionRows(DbDataReader r)
    {
        var map = new Dictionary<int, List<PositionRow>>();
        while (r.Read())
        {
            var systemId = SqlInteger.ReadInt32(r, 0);
            if (!map.TryGetValue(systemId, out var list))
                map[systemId] = list = new List<PositionRow>();
            list.Add(new PositionRow(Dec(r, 1), Dec(r, 2), Dec(r, 3), !r.IsDBNull(4) && Convert.ToBoolean(r.GetValue(4))));
        }
        return map;
    }

    /// <summary>Сколько позиций (включая подпозиции) в каждом документе — как all_positions() в Python.</summary>
    private static Dictionary<int, int> ReadPositionCounts(DbConnection conn, int? contractId = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = contractId.HasValue
            ? ScopedQueries().Counts
            : "SELECT sy.contract_id, COUNT(*) FROM systems sy " +
              "JOIN positions p ON p.system_id = sy.id GROUP BY sy.contract_id";
        BindContract(cmd, contractId);
        using var r = cmd.ExecuteReader();
        return ReadCountRows(r);
    }

    private static Dictionary<int, int> ReadCountRows(DbDataReader r)
    {
        var map = new Dictionary<int, int>();
        while (r.Read()) map[SqlInteger.ReadInt32(r, 0)] = SqlInteger.ReadInt32(r, 1);
        return map;
    }

    private static string Str(DbDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetString(i);
    private static decimal Dec(DbDataReader r, int i) => r.IsDBNull(i) ? 0m : Dec(r.GetValue(i));
    private static decimal Dec(object? raw) => raw is null or DBNull ? 0m : Money.FromDouble(Convert.ToDouble(raw));
}
