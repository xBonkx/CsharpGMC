using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostSummary
{
    // One network command, five ordered result sets. Keep the SELECT
    // projections and row order identical to the separate reads.
    private const string SummarySystemsFrom = " FROM dbo.systems WHERE contract_id=@id ORDER BY [order],id";
    private const string SummarySystemsSql = "SELECT id,name,parent_id" + SummarySystemsFrom;

    private const string SummaryPositionPrefix =
        "SELECT p.id, p.system_id, p.name, p.unit, p.qty, p.price, p.purchase_price, " +
        "p.work_cost, p.work_sell, p.out_of_kp, p.parent_id, " +
        "pr.cost_price, sup.name, ";
    private const string SummaryPositionTail = ", p.cost_color, p.cost_note";
    private const string SummaryPositionColumns = SummaryPositionPrefix + "c.smr_mode" + SummaryPositionTail;
    private const string SummaryPositionFromSql =
        " FROM dbo.positions p " +
        "JOIN dbo.systems sy ON sy.id=p.system_id " +
        "JOIN dbo.contracts c ON c.id=sy.contract_id " +
        "LEFT JOIN dbo.procurement pr ON pr.position_id=p.id " +
        "LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id " +
        "WHERE sy.contract_id=@id AND p.parent_id IS NULL " +
        "AND ISNULL(p.out_of_kp,0)=0";
    private const string SummaryPositionsSelectSql = SummaryPositionColumns + SummaryPositionFromSql;
    private const string FinancialPositionsSelectSql = SummaryPositionColumns + ", pr.id, pr.supplier_id" + SummaryPositionFromSql;
    // Extra columns only in the owned supplier read. The existing joins,
    // command count, result sets, ordering and public/legacy shape stay intact.
    private const string SupplierEvidenceColumns =
        ", pr.id, pr.supplier_id, pr.source, c.object_id, c.form, p.catalog_item_id, " +
        "CASE WHEN c.kind=N'kp' AND c.locked=0 AND p.stage_src IS NULL THEN 1 ELSE 0 END";
    private const string SupplierPositionsSelectSql = SummaryPositionColumns + SupplierEvidenceColumns + SummaryPositionFromSql;
    private const string SummaryPositionsOrderSql = " ORDER BY sy.[order], sy.id, p.[order], p.id";
    private const string SummaryPositionsSql = SummaryPositionsSelectSql + SummaryPositionsOrderSql;

    private const string SummaryComponentPrefix = "SELECT p.parent_id, p.system_id, p.qty, ";
    private const string SummaryComponentTail = ", p.purchase_price, p.out_of_kp, pr.cost_price " +
        "FROM dbo.positions p " +
        "JOIN dbo.systems sy ON sy.id=p.system_id " +
        "JOIN dbo.contracts c ON c.id=sy.contract_id " +
        "LEFT JOIN dbo.procurement pr ON pr.position_id=p.id " +
        "WHERE sy.contract_id=@id " +
        "AND (p.parent_id IS NOT NULL OR ISNULL(p.out_of_kp,0)=1)";
    private const string SummaryComponentsSelectSql = SummaryComponentPrefix + "p.price" + SummaryComponentTail;
    // Already joined procurement, same physical row order and projection
    // batch. Native readback also needs child IDs and supplier/procurement identity.
    private static readonly string NativeSummaryComponentsSelectSql = SummaryComponentPrefix + "p.id" +
        SummaryComponentTail.Replace("pr.cost_price ", "pr.cost_price, pr.id, pr.supplier_id ",StringComparison.Ordinal);
    private const string SummaryComponentsOrderSql = " ORDER BY p.[order], p.id";
    private const string SummaryComponentsSql = SummaryComponentsSelectSql + SummaryComponentsOrderSql;

    private const string SummaryExpensesSql =
        "SELECT ISNULL(SUM(amount),0) FROM dbo.smr_costs WHERE contract_id=@id";

    private const string SummaryArticleColumns =
        "transport_amount, transport_cost, pnr_cost, pnr_amount, consumables_cost, other_cost, reserve_cost";
    private const string SummaryArticlesFrom = " FROM dbo.contracts WHERE id=@id";
    private const string SummaryTransportSql = "SELECT " + SummaryArticleColumns + SummaryArticlesFrom;
    private const string OpeningArticlesAndTermsSql =
        "SELECT " + SummaryArticleColumns + ", " + Totals.OpeningTermsColumns + SummaryArticlesFrom;

    internal static (decimal TransportSell, decimal? TransportCost, decimal? PnrCost, decimal PnrSell,
        decimal? Consumables, decimal? Other, decimal? Reserve) ReadSummaryArticles(IDataRecord row)
    {
        decimal? Article(int i) => row.IsDBNull(i) ? null :
            Money.FromDouble(Convert.ToDouble(row.GetValue(i), CultureInfo.InvariantCulture));
        return (Article(0) ?? 0m, Article(1), Article(2), Article(3) ?? 0m, Article(4), Article(5), Article(6));
    }

    private const string CostSummaryReadBatchSql =
        SummarySystemsSql + ";" + SummaryPositionsSql + ";" +
        SummaryComponentsSql + ";" + SummaryExpensesSql + ";" + SummaryTransportSql + ";";

    private static readonly string FinancialSummaryReadBatchSql =
        SummarySystemsSql + ";" + FinancialPositionsSelectSql + SummaryPositionsOrderSql + ";" +
        NativeSummaryComponentsSelectSql + SummaryComponentsOrderSql + ";" + SummaryExpensesSql + ";" + SummaryTransportSql + ";";

    private static readonly string SupplierSummaryReadBatchSql =
        SummarySystemsSql + ";" + SupplierPositionsSelectSql + SummaryPositionsOrderSql + ";" +
        NativeSummaryComponentsSelectSql + SummaryComponentsOrderSql + ";" + SummaryExpensesSql + ";" + SummaryTransportSql + ";";

    // Two unused display slots carry the original work price and physical component ID.
    // Supplier ordinals (including the plain shape's ABSENCE of procurement identity)
    // are unchanged. Only the complete owned opening uses these projections.
    private const string SummaryLiteralSaleNoAreaSql=", CAST(CASE WHEN p.area_manual IS NULL AND (p.extra_json IS NULL OR " +
        "DATALENGTH(p.extra_json)=0 OR (DATALENGTH(p.extra_json)=DATALENGTH(N'{}') AND p.extra_json COLLATE Latin1_General_100_BIN2=N'{}')) " +
        "THEN 1 ELSE 0 END AS bit) AS literal_sale_no_area";

    internal static string OpeningSummaryBatch(bool suppliers, bool procurement, bool totalsMetadata = false, bool saleOperands = false) =>
        "SELECT id,name,parent_id,smr_amount" + SummarySystemsFrom + ";" +
        SummaryPositionPrefix + "p.work_price" + SummaryPositionTail +
        (suppliers ? SupplierEvidenceColumns : procurement ? ", pr.id" : "") +
        (saleOperands && (suppliers || procurement) ? SummaryLiteralSaleNoAreaSql : "") +
        SummaryPositionFromSql + SummaryPositionsOrderSql + ";" +
        (procurement || suppliers ? NativeSummaryComponentsSelectSql : SummaryComponentPrefix + "p.id" + SummaryComponentTail) +
        SummaryComponentsOrderSql + ";" +
        SummaryExpensesSql + ";" + (totalsMetadata ? SqlServerCostTotals.OpeningMetadataAndTermsSql : OpeningArticlesAndTermsSql) +
        ";" + Totals.OwnedTagsSql;

    // Negative only. The ordinary sale opening SQL requires the exact native
    // SMR mode 'sum'. A complete native parent on this very completed feed
    // floor can disprove that condition without executing its empty header
    // SELECT. Never infer eligibility, suppress a diagnostic or carry a mode
    // hint across a changed floor, owner or adapter set.
    internal static bool CanOmitOrdinarySaleOpening(SqlFinancialGraphOriginal.UnchangedSummarySource? source,
        string nonce,int contract,SqlFeedSnapshot.OwnedProjectionCheckpoint current) =>
        Environment.GetEnvironmentVariable("GMC_S01_DIAGNOSTIC_CASE_ID")!="ordinary_sale_opening" && source is not null &&
        SqlFinancialGraphOriginal.MatchesWarmNativeSummary(source,nonce,contract,current) &&
        source.Original.Identity is {Kind:"kp",CompanyId:null,AgreementId:null,BaseContractId:null,StageOf:null,
            Locked:false,AnnexNumber:""} && source.Original.Graph is {HasOtherContract:false,HasLinkedWarmTerms:false} graph &&
        graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,contract,"smr_mode"),out var nativeMode) &&
        nativeMode.Value is "pos" or "percent" or "systems";

    // Display and original share native FLOAT values, not the rounded/conflated display.
    // No eligibility is implied: a separate query must confirm every original in the same Snapshot.
    internal readonly record struct NativeRoot(double? Qty, double? Sale, double? Plan, double? WorkCost, double? WorkSell, bool NoArea = false)
    {
        internal bool TryLiteralSale(out double qty, out double price)
        {
            qty = Qty.GetValueOrDefault(); price = Sale.GetValueOrDefault();
            return NoArea && Qty.HasValue && Sale.HasValue;
        }

        internal double? Value(SqlPositionNumericField field) => field switch
        {
            SqlPositionNumericField.Quantity => Qty, SqlPositionNumericField.SalePrice => Sale,
            SqlPositionNumericField.PurchasePrice => Plan, SqlPositionNumericField.WorkCost => WorkCost,
            SqlPositionNumericField.WorkSell => WorkSell, _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
    }
    // The target belongs only to the caller's active Summary read, never to a published snapshot.
    // Validate all supplier rows before appending. Cost or sell SQL NULL is still native evidence.
    internal static void AppendSupplierWorkNumbers(IDictionary<(long,string),SqlScopedNumericCell> staged,
        IReadOnlyList<SqlPurchasePriceOriginal> native,long contract,Guid epoch,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (native.Count == 0) return;
        if (native.Count > 2 * SqlNoteWriteBaseline.MaxRefreshPositions)
            throw new SqlWriteDependencyException("Summary supplier numeric budget exceeded.");
        var additions = new Dictionary<(long,string),SqlScopedNumericCell>(native.Count);
        foreach (var row in native)
        {
            token.ThrowIfCancellationRequested();
            if (!row.Identity.Schema32Fixture || row.ContractId != contract || row.ProtocolEpoch != epoch ||
                row.Field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell))
                throw new SqlWriteDependencyException("Summary supplier numeric owner or epoch changed.");
            var key = (row.PositionId, SqlPositionNumericPolicy.Column(row.Field));
            if (staged.ContainsKey(key) || !additions.TryAdd(key,SqlScopedNumericCell.From(row)))
                throw new SqlWriteDependencyException("Duplicate Summary supplier numeric original.");
        }
        token.ThrowIfCancellationRequested();
        foreach (var (key,cell) in additions) staged.Add(key,cell);
    }

    // The reviewed company missing-work JSON packet carries up to 1024
    // exact *positions*, each with both scalar originals. The unrelated
    // supplier opener above retains its 256-position limit. Validate the
    // whole returned packet before adding any of its pairs to the private
    // snapshot map; ineligible requested positions may be absent, not half
    // present, and no new owner/field/selector acquires write authority.
    internal static void AppendCompanyMissingWorkNumbers(IDictionary<(long,string),SqlScopedNumericCell> staged,
        IReadOnlyList<SqlPurchasePriceOriginal> native,IReadOnlyList<(long ContractId,long PositionId)> targets,
        SqlSectionIdentity owner,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!SqlNoteWriteBaseline.IsIndependentNumericOwner(owner)||targets.Count is <1 or >SqlPlainPositionRead.EstimatePaletteLargePacket||
            native.Count>2*targets.Count||targets.Any(t=>t.ContractId!=owner.ContractId||t.PositionId<=0)||
            targets.Select(t=>t.PositionId).Distinct().Count()!=targets.Count)
            throw new SqlWriteDependencyException("Exact company missing-work packet required.");
        var requested=targets.Select(t=>t.PositionId).ToHashSet();
        var additions=new Dictionary<(long,string),SqlScopedNumericCell>(native.Count);
        var identities=new Dictionary<long,(SqlNoteWriteBaseline Identity,int Fields)>();
        foreach(var row in native)
        {
            token.ThrowIfCancellationRequested();
            if(!requested.Contains(row.PositionId)||row.ContractId!=owner.ContractId||row.ProtocolEpoch!=owner.ProtocolEpoch||
                row.Identity.NumericOwner!=owner||row.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false}||
                row.Identity.ObjectId!=owner.ObjectId||row.Field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell)||
                row.Formulas.Value is not null)
                throw new SqlWriteDependencyException("Company missing-work packet owner or field changed.");
            var key=(row.PositionId,SqlPositionNumericPolicy.Column(row.Field));
            if(staged.ContainsKey(key)||!additions.TryAdd(key,SqlScopedNumericCell.From(row)))
                throw new SqlWriteDependencyException("Duplicate company missing-work original.");
            int bit=row.Field==SqlPositionNumericField.WorkCost?1:2;
            if(identities.TryGetValue(row.PositionId,out var prior))
            {
                if((prior.Fields&bit)!=0||!SqlPlainPositionRead.SameIdentity(prior.Identity,row.Identity))
                    throw new SqlWriteDependencyException("Company missing-work pair identity changed.");
                identities[row.PositionId]=(prior.Identity,prior.Fields|bit);
            }
            else identities.Add(row.PositionId,(row.Identity,bit));
        }
        if(identities.Values.Any(p=>p.Fields!=3))throw new SqlWriteDependencyException("Incomplete company missing-work pair.");
        token.ThrowIfCancellationRequested();
        foreach(var (key,cell) in additions)staged.Add(key,cell);
    }
    internal readonly record struct SupplierWorkInput(long ProcurementId,double? Cost,double? Sell,double? Fact=null);

    internal sealed class PlainProbeExclusions
    {
        private SqlTransaction? _tx;
        private int _contract;
        private Dictionary<long, NativeRoot>? _roots;
        private Dictionary<long,SupplierWorkInput>? _supplierWork, _supplierFactWork;
        private bool _supplierWorkInvalid;

        internal void Begin(SqlTransaction tx, int contract)
        {
            if (_tx is not null) throw new InvalidOperationException("Summary raw source cannot be rebound.");
            _tx = tx; _contract = contract;
        }

        internal void Capture(long id, object? qty, object? sale, object? plan, object? workCost, object? workSell, bool noArea = false)
        {
            if (_tx is null || (_roots?.Count ?? 0) >= EstimateDragPlan.MaxPositions ||
                qty is not (null or double) || sale is not (null or double) || plan is not (null or double) ||
                workCost is not (null or double) || workSell is not (null or double)) return;
            (_roots ??= []).Add(id, new((double?)qty, (double?)sale, (double?)plan, (double?)workCost, (double?)workSell, noArea));
        }

        internal void CaptureSupplierWork(long position,long procurement,object? cost,object? sell,object? fact)
        {
            if (_tx is null || _supplierWorkInvalid || procurement<=0 ||
                cost is not (null or double) || sell is not (null or double) || fact is not (null or double)) return;
            // Keep the original no-fact budget. Optional fact rows never
            // displace its native operands, even when they precede them.
            var raw=fact is null ? (_supplierWork??=[]) : (_supplierFactWork??=[]);
            var other=fact is null ? _supplierFactWork : _supplierWork;
            if(raw.Count>=SqlNoteWriteBaseline.MaxRefreshPositions) return;
            if(other?.ContainsKey(position)==true || !raw.TryAdd(position,new(procurement,(double?)cost,(double?)sell,(double?)fact)))
            { _supplierWork=null; _supplierFactWork=null; _supplierWorkInvalid=true; }
        }

        internal IReadOnlyDictionary<long,SupplierWorkInput>? ForSupplierWork(SqlConnection conn,SqlTransaction tx,int contract,
            IReadOnlyList<(long ContractId,long PositionId)> targets,IReadOnlyDictionary<long,SummarySupplierWitness> suppliers,int noFactCount)
        {
            return ReferenceEquals(tx,_tx) && ReferenceEquals(tx.Connection,conn) && tx.IsolationLevel==IsolationLevel.Snapshot &&
                contract==_contract && !_supplierWorkInvalid
                ? SelectSupplierInputs(contract,targets,suppliers,noFactCount,_supplierWork,_supplierFactWork) : null;
        }

        internal static IReadOnlyDictionary<long,SupplierWorkInput>? SelectSupplierInputs(int contract,
            IReadOnlyList<(long ContractId,long PositionId)> targets,IReadOnlyDictionary<long,SummarySupplierWitness> suppliers,int noFactCount,
            IReadOnlyDictionary<long,SupplierWorkInput>? noFact,IReadOnlyDictionary<long,SupplierWorkInput>? fact)
        {
            if(targets.Count is <1 or >SqlNoteWriteBaseline.MaxRefreshPositions || noFactCount<0 || noFactCount>targets.Count) return null;
            var raw=new Dictionary<long,SupplierWorkInput>(targets.Count);
            for(var i=0;i<targets.Count;i++)
            {
                var target=targets[i];
                if(target.ContractId!=contract || target.PositionId<=0 ||
                    !suppliers.TryGetValue(target.PositionId,out var source) || source.SupplierId is not >0 ||
                    i<noFactCount && source.NativeInvoiceFact.HasValue) return null;
                var values=source.NativeInvoiceFact.HasValue ? fact : noFact;
                if(values is null || !values.TryGetValue(target.PositionId,out var input) ||
                    input.ProcurementId<=0 || source.ProcurementId!=input.ProcurementId || !SqlWriteValue.From(input.Fact).MatchesNative(source.NativeInvoiceFact) ||
                    !raw.TryAdd(target.PositionId,input)) return null;
            }
            return raw;
        }

        internal IReadOnlyDictionary<long, NativeRoot>? For(SqlConnection conn, SqlTransaction tx, int contract, long[] ids) =>
            ReferenceEquals(tx, _tx) && ReferenceEquals(tx.Connection, conn) && tx.IsolationLevel == IsolationLevel.Snapshot &&
            contract == _contract && _roots is { } rows && Covers(rows, ids) ? rows : null;

        internal bool TrySaleRoot(SqlConnection conn, SqlTransaction tx, int contract, long id, out NativeRoot root)
        {
            root = default;
            return ReferenceEquals(tx,_tx) && ReferenceEquals(tx.Connection,conn) && tx.IsolationLevel==IsolationLevel.Snapshot &&
                contract==_contract && _ids?.Contains(id)!=true && _roots?.TryGetValue(id,out root)==true;
        }

        internal static bool Covers(IReadOnlyDictionary<long, NativeRoot> raw, long[] ids) =>
            ids.Length is > SqlNoteWriteBaseline.MaxRefreshPositions and <= EstimateDragPlan.MaxPositions &&
            Array.TrueForAll(ids, raw.ContainsKey);

        private HashSet<long>? _ids;
        // The native joined PK disproves NOT EXISTS procurement even when cost_price is NULL.
        // Keep every candidate ID for validation and limits; only Remaining() may skip the probe.
        internal static long ObserveCandidate(CostSummaryRow row, PlainProbeExclusions? plainProbe)
        {
            if (!row.Fact && row.ProcurementIdentityKnown && row.NativeProcurementId is > 0) plainProbe?.Exclude(row.Id);
            return row.Id;
        }

        internal void Exclude(long id)
        {
            if (id > 0 && (_ids is null || _ids.Count < EstimateDragPlan.MaxPositions))
                (_ids ??= []).Add(id);
        }

        internal long[] Remaining(long[] candidates, string? documentKind) =>
            // The canonical plain-owner predicate requires c.kind=N'kp'.
            documentKind is "main" or "dop" ? [] :
            _ids is { Count: > 0 } excluded ? Array.FindAll(candidates, id => !excluded.Contains(id)) : candidates;
    }

    // Summary and Totals can request the same opening client proof, but a
    // single physical Snapshot may finish only one owner-bound capture.
    internal static Totals.ClientCapture? OpeningCapture(Totals.ClientCapture? summary, Totals.ClientCapture? totals)
    {
        if (summary is not null && totals is not null)
            throw new InvalidOperationException("Opening Summary requires one client capture.");
        return summary ?? totals;
    }

    internal sealed class OpeningClientInputs
    {
        private readonly Dictionary<int, decimal> _systems = new();
        private Dictionary<long, (decimal WorkPrice,Totals.NativeClientValues? Native)>? _inputs;
        private long? _lastComponent;
        private int _componentCount;
        private bool _incomplete;

        internal void System(int id, decimal smr)
        {
            if (!_systems.TryAdd(id, smr)) _incomplete = true;
        }

        internal void Root(CostSummaryRow row, decimal workPrice, Totals.NativeClientValues? native=null)
        {
            if (!_systems.ContainsKey(checked((int)row.SystemId))) _incomplete = true;
            if (workPrice != 0m || native.HasValue) (_inputs ??= new()).Add(row.Id, (workPrice,native));
        }

        internal void Component(long? id)
        {
            if (id is null) { _incomplete = true; return; }
            // ORDER BY p.[order],p.id: even for several procurement matches all
            // occurrences of one physical position are contiguous. Costs still
            // consume every joined row; COUNT(*) in canonical Totals does not.
            if (_lastComponent != id) _componentCount = checked(_componentCount + 1);
            _lastComponent = id;
        }

        internal ContractTotals? Finish(int contract, TotalsContract? header, TagRules rules,
            IReadOnlyList<CostSummaryRow> roots, CancellationToken token, Totals.ClientCapture? capture = null)
        {
            token.ThrowIfCancellationRequested();
            if (_incomplete || header is not { } terms || terms.Id != contract) return null;
            Func<CostSummaryRow, bool> included = static _ => true;
            Func<int, List<CostSummaryRow>?>? candidates = null;
            if (_systems.Count == 1 && roots is List<CostSummaryRow> band)
            {
                // One section: the reader's actual list is already the canonical band.
                // Keep membership in the canonical traversal; never lend it to a different
                // section or cache it across openings. Other shapes retain normal indexing.
                var system = _systems.Keys.First();
                candidates = id => id == system ? band : null;
                included = row => checked((int)row.SystemId) == system;
            }
            // Canonical Totals order is system ID, then native position order/ID.
            // Summary groups by display section order, but each section's rows already
            // have exactly the latter ordering. Never use planning UWsell as work_price.
            return Totals.CalculateOneFromRows(rules, terms,
                _systems.OrderBy(p => p.Key).Select(p => new TotalsSystem(p.Key, p.Value)),
                roots, static r => checked((int)r.SystemId), included,
                r => new TotalsPosition(checked((int)r.SystemId), r.Qty, r.UPrice,
                    _inputs?.GetValueOrDefault(r.Id).WorkPrice ?? 0m, false, false),
                checked(roots.Count + _componentCount), token, ownedCandidates: candidates,
                clientCapture: terms.Kind == "kp" && roots.Count <= SqlFeedSnapshot.MaxLargeRows ? capture : null,
                captureId: static r => r.Id, captureNative: r => _inputs?.GetValueOrDefault(r.Id).Native);
        }
    }

    // The full opening and an exact own supplier regroup use the SAME complete
    // old/new candidate selection, including the global no-fact-first budget.
    internal static ((long ContractId,long PositionId)[] Keys,(long ContractId,long PositionId)[] FactKeys) SummarySupplierWorkTargets(
        CostSummaryData summary,IReadOnlyDictionary<long,SummarySupplierWitness>? suppliers,int contract,bool locked,IReadOnlySet<string> enabledKinds)
    {
        (long ContractId,long PositionId)[] keys=[],factKeys=[];
        if (!locked && suppliers is { Count: > 0 } && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind))
        {
            var groups = summary.Rows.Where(row => !string.IsNullOrEmpty(row.Supplier))
                .GroupBy(row => row.Supplier, StringComparer.Ordinal)
                .Where(group => group.Count() <= SqlPurchasePriceWriteCommand.MaxPositions &&
                    group.All(row => !row.Kids && suppliers.TryGetValue(row.Id, out var witness) &&
                        !witness.IsProcurementAbsent && witness.SupplierId is > 0 &&
                        witness.NativeInvoiceFact.HasValue == row.Fact))
                .ToArray();
            const int limit = SqlNoteWriteBaseline.MaxRefreshPositions;
            keys = groups.Where(group => group.All(row => !row.Fact))
                .SelectMany(group => group.Select(row => (ContractId: (long)contract, PositionId: row.Id)))
                .Take(limit + 1).ToArray();
            if (keys.Length <= limit)
            {
                // Optional fact-bearing groups cannot consume the old supplier
                // capture budget. Either their full set fits or omit that route.
                var remaining = SqlNoteWriteBaseline.MaxRefreshPositions - keys.Length;
                factKeys = groups.Where(group => group.Any(row => row.Fact))
                    .SelectMany(group => group.Select(row => (ContractId: (long)contract, PositionId: row.Id)))
                    .Take(remaining + 1).ToArray();
                if (factKeys.Length > remaining) factKeys = [];
            }
            else keys=[];
        }
        return (keys,factKeys);
    }

    // A sparse supplier regroup is stricter than a cold opening's optional
    // admission. If even one requested native work pair was omitted (including
    // a budget-truncated fact suffix), fall back to the full opening, rather
    // than publishing a partial regenerated capability map.
    internal static bool CompleteSummarySupplierWorkPairs(IReadOnlySet<long> expected,
        IEnumerable<(long PositionId,SqlPositionNumericField Field)> native)
    {
        var seen=new HashSet<(long,SqlPositionNumericField)>();
        foreach(var cell in native)
            if(!expected.Contains(cell.PositionId) || cell.Field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) ||
                !seen.Add(cell))return false;
        return seen.Count==2*expected.Count;
    }

    internal sealed record SummarySupplierWitness(long ProcurementId, long? SupplierId, string Source,
        string? SupplierName, long SystemId, long ObjectId, string? PositionName, string? Unit, string? Form, long? CatalogId)
    {
        internal double? NativeInvoiceFact { get; init; }

        internal bool IsProcurementAbsent => ProcurementId == 0;

        // Both existing-supplier ACK and procurement-presence ACK must bind
        // the retained native fact (including SQL NULL vs real zero) to the
        // exact reader-owned row. Supplier display text alone is never proof.
        internal bool MatchesPublishedRow(CostSummaryRow row) =>
            row is {ProcurementIdentityKnown:true,Work:false,Kids:false,NativeComponents:{Complete:true,Count:0},
                NativeSaleValues:not null,NativeCostValues:{SupplierKnown:true} raw} &&
            row.SystemId==SystemId && row.Name==(PositionName??"") && row.Unit==(Unit??"") &&
            row.NativeProcurementId==(IsProcurementAbsent?null:ProcurementId) &&
            raw.SupplierId==SupplierId && row.Supplier==(SupplierName??"") &&
            row.Fact==NativeInvoiceFact.HasValue && row.FactPrice.HasValue==NativeInvoiceFact.HasValue &&
            raw.MatchesBefore("cost_price",SqlWriteValue.From(NativeInvoiceFact));

        internal bool MatchesAbsence(SqlMaterialSupplierAbsence current, Guid epoch, long contract, long position) =>
            IsProcurementAbsent && current.ProtocolEpoch == epoch && current.ContractId == contract &&
            current.PositionId == position && current.ParentId is null && !current.Locked &&
            current.SystemId == SystemId && current.ObjectId == ObjectId &&
            string.Equals(current.Name, PositionName, StringComparison.Ordinal) &&
            string.Equals(current.Unit, Unit, StringComparison.Ordinal) &&
            string.Equals(current.OrdinaryRootForm, Form, StringComparison.Ordinal) &&
            Form is "" or "kp";

        internal bool Matches(SqlProcurementFieldOriginal current, Guid epoch, long contract, long position) =>
            MatchesRoot(current,epoch,contract,position) && current.Field == SqlProcurementField.Supplier &&
            MatchesProcurement(current.ProcurementId, current.Value, current.Companion, current.SupplierName);

        // Fact and supplier commands share the exact physical root coordinates,
        // but the fact owns only its native FLOAT/NULL, not the directory or source.
        internal bool MatchesFact(SqlProcurementFieldOriginal current,Guid epoch,long contract,long position) =>
            !IsProcurementAbsent && ProcurementId==current.ProcurementId && MatchesRoot(current,epoch,contract,position) &&
            SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(current) && !current.DocumentLocked &&
            current.LegalOutOfKp!=true && current.Value.Equals(SqlWriteValue.From(NativeInvoiceFact));

        private bool MatchesRoot(SqlProcurementFieldOriginal current,Guid epoch,long contract,long position) =>
            current.ProtocolEpoch == epoch && current.ContractId == contract && current.PositionId == position &&
            current.NativeParentId is null && current.LegalOwner is null && current.Identity.ParentId is null &&
            current.Identity.SystemId == SystemId && current.Identity.ObjectId == ObjectId &&
            current.Identity.Name.Equals(SqlWriteValue.From(PositionName)) &&
            current.Identity.Unit.Equals(SqlWriteValue.From(Unit)) &&
            current.Identity.Form.Equals(SqlWriteValue.From(Form)) &&
            current.Identity.CatalogId.Equals(SqlWriteValue.From(CatalogId));

        internal bool MatchesProcurement(long id, SqlWriteValue supplier, SqlWriteValue? source, string? name) =>
            !IsProcurementAbsent && ProcurementId == id && supplier.Equals(SqlWriteValue.From(SupplierId)) &&
            source is not null && source.Equals(SqlWriteValue.From(Source)) &&
            string.Equals(SupplierName, name, StringComparison.Ordinal);
    }

    // Existing positive procurement witnesses are shared by the workbook
    // and supplier editors. Their native text budget is independent of the
    // smaller optional absence/group evidence and its unchanged writer limits.
    internal static bool CaptureExistingSupplierWitness(IDataRecord reader,CostSummaryRow row,
        Dictionary<long,SummarySupplierWitness> witnesses,SqlFeedProjectionBudget budget)
    {
        if (row.Work || reader.IsDBNull(16) || reader.IsDBNull(18) || reader.GetInt32(22)!=1) return true;
        var procurement=SqlInteger.ReadInt64(reader,16);
        long? supplier=reader.IsDBNull(17)?null:SqlInteger.ReadInt64(reader,17);
        if (procurement<=0 || supplier is <=0 || (supplier is null)!=reader.IsDBNull(12)) return true;
        try
        {
            if(witnesses.Count>=EstimateDragPlan.MaxPositions)
                throw new SqlWriteDependencyException("Supplier workbook root budget exceeded.");
            // Charge the exact native strings before a retained witness is constructed.
            budget.Charge(reader,2);budget.Charge(reader,3);budget.Charge(reader,12);
            budget.Charge(reader,18);budget.Charge(reader,20);
        }
        catch(SqlWriteDependencyException)
        {
            witnesses.Clear();return false; // never publish just the retained prefix
        }
        string? Exact(int i)=>reader.IsDBNull(i)?null:reader.GetString(i);
        witnesses.Add(row.Id,new(procurement,supplier,reader.GetString(18),Exact(12),row.SystemId,
            SqlInteger.ReadInt64(reader,19),Exact(2),Exact(3),Exact(20),reader.IsDBNull(21)?null:SqlInteger.ReadInt64(reader,21))
            {NativeInvoiceFact=reader.IsDBNull(11)?null:reader.GetDouble(11)});
        return true;
    }

    // Optional bounded, per-ID evidence, NOT the membership of a document or
    // a system. A missing key says "not captured", never "no procurement".
    // Retain already-proven roots when a large opening exhausts the budget.
    // The full root and component scans still run independently of this cap.
    internal static void CaptureSupplierAbsence(IDataRecord r,CostSummaryRow row,
        Dictionary<long,SummarySupplierWitness> absences)
    {
        if (absences.Count >= SqlFeedSnapshot.MaxLargeRows || row.Work || r.GetInt32(22)!=1 ||
            !r.IsDBNull(16) || !r.IsDBNull(17) || !r.IsDBNull(18) || !r.IsDBNull(12) ||
            r.IsDBNull(2) || r.IsDBNull(3) || r.IsDBNull(20) || r.GetString(20) is not ("" or "kp")) return;
        absences.Add(row.Id,new(0,null,"",null,row.SystemId,SqlInteger.ReadInt64(r,19),
            r.GetString(2),r.GetString(3),r.GetString(20),r.IsDBNull(21)?null:SqlInteger.ReadInt64(r,21)));
    }

    // Always consume every component, including hidden/unpriced/outside-KP.
    // Its parent's exact absence evidence must not survive the full scan.
    internal static void RemoveSupplierWitnessForComponent(IDataRecord component,
        Dictionary<long,SummarySupplierWitness> witnesses,Dictionary<long,SummarySupplierWitness>? supplierAbsences)
    {
        if (component.IsDBNull(0)) return;
        var parent=SqlInteger.ReadInt64(component,0);
        witnesses.Remove(parent);
        supplierAbsences?.Remove(parent);
    }

    internal static CostSummaryRow MapSummaryPosition(IDataRecord r, PlainProbeExclusions? plainProbe = null, bool saleOperands = false, int supplierIdOrdinal = -1)
    {
        string Text(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
        object? Raw(int i) => r.IsDBNull(i) ? null : r.GetValue(i);
        var name = Text(2);
        var id = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
        var qty = Raw(4); var sale = Raw(5); var rawPlan = Raw(6);
        var rawWorkCost = Raw(7); var workSell = Raw(8); var rawFact=Raw(11);
        var row=MapNativeSummaryPosition(id,Convert.ToInt64(r.GetValue(1),CultureInfo.InvariantCulture),name,Text(3),
            qty,sale,rawPlan,rawWorkCost,workSell,rawFact,Text(12),Text(14),Text(15),r.FieldCount>16,
            r.FieldCount>16 && !r.IsDBNull(16) ? SqlInteger.ReadInt64(r,16) : null,
            supplierIdOrdinal>=0,supplierIdOrdinal>=0 && !r.IsDBNull(supplierIdOrdinal) ? SqlInteger.ReadInt64(r,supplierIdOrdinal) : null);
        if (plainProbe is not null)
        {
            if(r.FieldCount <= 16 || r.IsDBNull(16))
            {
                if(!row.Fact) plainProbe.Capture(id, qty, sale, rawPlan, rawWorkCost, workSell, saleOperands && r.GetBoolean(r.FieldCount-1));
            }
            else if (!r.IsDBNull(12))
                plainProbe.CaptureSupplierWork(id,SqlInteger.ReadInt64(r,16),rawWorkCost,workSell,rawFact);
        }
        return row;
    }

    // Both the full Summary reader and a strict literal mixed ACK supply the
    // identical native values here. FinalizeRow remains the single amount rule.
    internal static CostSummaryRow MapNativeSummaryPosition(long id,long system,string name,string unit,
        object? qty,object? sale,object? rawPlan,object? rawWorkCost,object? workSell,object? rawFact,
        string supplier,string color,string note,bool procurementKnown,long? procurement,bool supplierKnown=false,long? supplierId=null)
    {
        static decimal? Dec(object? raw) => raw is null or DBNull ? null : Money.FromDouble(Convert.ToDouble(raw, CultureInfo.InvariantCulture));
        var plan=Dec(rawPlan); var fact=Dec(rawFact);
        var workCost=Dec(rawWorkCost);
        return new CostSummaryRow(id,system,name,unit,Dec(qty) ?? 0m,supplier,
            0m,0m,0m,0m,false,false,false,false,EffectiveUnitCost(fact,plan),Dec(sale) ?? 0m,workCost,Dec(workSell),
            fact.HasValue,plan,false,EstimateStatistics.IsWorkName(name),color,note,fact)
        {
            MarkupCostOverride=NativeMarkupCostOverride(rawWorkCost,workCost),
            ProcurementIdentityKnown=procurementKnown,NativeProcurementId=procurement
        }.CaptureNativeSaleInputs(qty,sale).CaptureNativeCostInputs(rawPlan,rawWorkCost,workSell,rawFact,
            supplierKnown || procurementKnown && procurement is null,supplierId);
    }

    // Reader-private totals: no row clone per component and no entry for roots without
    // a priced component. A zero subtotal is present (Kids=true), unlike a missing one.
    internal sealed class SummaryComponentCosts(bool captureNative=false)
    {
        // Same practical component budget as the existing selected native
        // readback. Larger/ambiguous native sets keep display calculation but
        // cannot be accepted as a targeted financial refresh.
        internal const int MaxNativeComponents=100_000;
        private readonly record struct NativeComponent(long Id,long Parent,long System,long? Procurement,long? Supplier,
            long Qty,long Plan,long Fact,SqlWriteValue Outside);
        private Dictionary<long, decimal>? _costs;
        private Dictionary<long,List<NativeComponent>>? _native;
        private HashSet<long>? _seen;
        private bool _complete=true;

        internal void Add(long parent, decimal qty, decimal cost)
        {
            _costs ??= new();
            _costs[parent] = decimal.Round(_costs.GetValueOrDefault(parent) + qty * cost, 2);
        }

        // Observe every actual child of a displayed root in SQL order, even
        // when outside KP or unpriced and therefore absent from its subtotal.
        internal void ObserveNative(IDataRecord r,long parent)
        {
            if(!captureNative || !_complete) return;
            try
            {
                if(r.FieldCount!=9 || parent<=0 || SqlInteger.ReadInt64(r,0)!=parent ||
                    !Totals.NativeClientValues.Bits(r.GetValue(2),out var qty) ||
                    !Totals.NativeClientValues.Bits(r.GetValue(4),out var plan) ||
                    !Totals.NativeClientValues.Bits(r.GetValue(6),out var fact)) { Invalidate();return; }
                var id=SqlInteger.ReadInt64(r,3);
                var system=SqlInteger.ReadInt64(r,1);
                long? procurement=r.IsDBNull(7)?null:SqlInteger.ReadInt64(r,7);
                long? supplier=r.IsDBNull(8)?null:SqlInteger.ReadInt64(r,8);
                _seen??=new();
                if(id<=0 || system<=0 || procurement is <=0 || supplier is <=0 ||
                    procurement is null && (supplier is not null || !r.IsDBNull(6)) ||
                    _seen.Count==MaxNativeComponents || !_seen.Add(id)) { Invalidate();return; }
                _native??=new();
                if(!_native.TryGetValue(parent,out var children)) _native.Add(parent,children=[]);
                children.Add(new(id,parent,system,procurement,supplier,qty,plan,fact,
                    SqlWriteValue.From(r.IsDBNull(5)?null:r.GetValue(5))));
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or OverflowException or InvalidCastException)
            { Invalidate(); }
        }

        private void Invalidate() { _complete=false;_native=null;_seen=null; }

        internal NativeSummaryComponents? NativeFor(long root,CancellationToken token=default)
        {
            if(!captureNative) return null;
            if(!_complete) return NativeSummaryComponents.Unavailable;
            if(_native is null || !_native.TryGetValue(root,out var children)) return NativeSummaryComponents.Empty;
            return new NativeSummaryComponents(true,children.Count,SqlWriteFingerprint.ComputeEvidence(writer=>
            {
                writer.Write(children.Count);
                foreach(var child in children)
                {
                    token.ThrowIfCancellationRequested();
                    writer.Write(child.Id);writer.Write(child.Parent);writer.Write(child.System);
                    writer.Write(child.Procurement.HasValue);if(child.Procurement is long procurement) writer.Write(procurement);
                    writer.Write(child.Supplier.HasValue);if(child.Supplier is long supplier) writer.Write(supplier);
                    writer.Write(child.Qty);writer.Write(child.Plan);writer.Write(child.Fact);
                    SqlWriteBinaryCodec.Scalar(writer,child.Outside);
                }
            }));
        }

        internal decimal? For(long id) =>
            _costs is not null && _costs.TryGetValue(id, out var value) ? value : null;
    }

    // Section bounds refer exclusively to this private finalized list and its exact
    // opening snapshot. A filtered/reordered list or a record copy cannot inherit them.
    internal sealed class OpeningRows : System.Collections.ObjectModel.ReadOnlyCollection<CostSummaryRow>
    {
        private readonly Dictionary<long, (int Start, int Count)> _bounds;
        private WeakReference<CostSummaryData>? _owner;
        internal OpeningRows(List<CostSummaryRow> rows, Dictionary<long, (int, int)> bounds)
            : base(rows) => _bounds = bounds;

        internal bool IsOwner(CostSummaryData data) =>
            _owner is { } source && source.TryGetTarget(out var owner) && ReferenceEquals(owner, data);
        internal (int Start, int Count) For(long system) => _bounds.GetValueOrDefault(system);

        internal CostSummaryData Attach(CostSummaryData data)
        {
            if (_owner is not null || !ReferenceEquals(Items, data.Rows)) return data;
            var opening = data with { Rows = this };
            _owner = new(opening); // a preview borrowing rows must not retain an obsolete owner
            return opening;
        }
    }

    internal static OpeningRows? FinalizePrivateSummaryRows(
        List<CostSummaryRow> rows, CancellationToken token, SummaryComponentCosts? components = null,
        bool openingBounds = false, bool roundClientRows = false)
    {
        token.ThrowIfCancellationRequested();
        var bounds = openingBounds ? new Dictionary<long, (int, int)>() : null;
        var start = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            rows[i] = FinalizeRow(row, components?.For(row.Id), roundClientRows)
                .CaptureNativeComponents(components?.NativeFor(row.Id,token));
            if (bounds is not null && (i + 1 == rows.Count || rows[i + 1].SystemId != row.SystemId))
            {
                if (!bounds.TryAdd(row.SystemId, (start, i - start + 1))) bounds = null;
                start = i + 1;
            }
        }
        return bounds is null ? null : new OpeningRows(rows, bounds);
    }

    public static CostSummaryData Summary(SqlConnection conn, int contractId) =>
        Summary(conn, contractId, out _, out _);

    /// <summary>Cancellable read-only summary on a guarded SQL connection.</summary>
    public static CostSummaryData Summary(SqlConnection conn, int contractId, CancellationToken token) =>
        Summary(conn, contractId, out _, out _, token);

    internal static CostSummaryData Summary(SqlConnection conn, int contractId,
        out ContractTotals? documentTotals, out TagRules rules, CancellationToken token = default,
        SqlTransaction? transaction = null, int? rehearsalSchema = null,
        Dictionary<long, long>? financialProcurements = null, Totals.ClientCapture? clientCapture = null,
        Dictionary<long, SummarySupplierWitness>? supplierWitnesses = null, bool includeSupplierAbsences = false,
        SqlServerCostTotals.DisplayMetadataCapture? totalsMetadata = null, bool includeProcurementIdentity = false,
        bool openingSummary = false, PlainProbeExclusions? plainProbe = null, SqlOrdinarySaleOpening? openingSales=null)
    {
        token.ThrowIfCancellationRequested();
        using var readTiming = StartupTrace.Measure("cost_summary_sql_and_mapping");
        if (plainProbe is not null && !openingSummary)
            throw new InvalidOperationException("Plain probe filtering requires an owned Summary opening.");
        if ((supplierWitnesses is not null || includeProcurementIdentity) && (rehearsalSchema != 32 || transaction is null))
            throw new InvalidOperationException("Supplier evidence requires an owned Summary Snapshot.");
        if (totalsMetadata is not null && (!openingSummary || totalsMetadata.Value is not null))
            throw new InvalidOperationException("Totals display metadata requires its own capture in an owned Summary Snapshot.");
        if (openingSummary && (transaction is null || rehearsalSchema != 32 || contractId <= 0))
            throw new InvalidOperationException("Combined Summary opening requires an owned display Snapshot.");
        if (openingSummary || supplierWitnesses is not null || totalsMetadata is not null || includeProcurementIdentity)
            SqlFeedSnapshot.RequireSnapshot(conn, transaction!);
        var openingCapture = openingSummary ? OpeningCapture(clientCapture, totalsMetadata?.Client) : null;
        plainProbe?.Begin(transaction!, contractId);
        var batch = supplierWitnesses is not null ? SupplierSummaryReadBatchSql :
            financialProcurements is null && !includeProcurementIdentity ? CostSummaryReadBatchSql : FinancialSummaryReadBatchSql;
        var client = openingSummary ? new OpeningClientInputs() : null;
        // Append one native bit AFTER all established ordinals, only in the owned
        // opening which explicitly requested pr.id and already captures the raw FLOAT pair.
        var saleOperands = openingSummary && plainProbe is not null && includeProcurementIdentity;
        using var command = new SqlCommand(openingSummary ? OpeningSummaryBatch(supplierWitnesses is not null,
            financialProcurements is not null || includeProcurementIdentity, totalsMetadata is not null, saleOperands) : batch, conn);
        if(openingSales is not null)command.CommandText=openingSales.Prefix("@id")+command.CommandText;
        var supplierBudgetExceeded = false;
        var supplierBudget = supplierWitnesses is null ? null : new SqlFeedProjectionBudget();
        // A large set of missing rows must not revoke previously admitted
        // existing-row edits. Budget the opt-in additional evidence separately.
        var supplierAbsences = supplierWitnesses is not null && includeSupplierAbsences
            ? new Dictionary<long, SummarySupplierWitness>() : null;
        if (transaction is not null) command.Transaction = transaction;
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        using var cancellation = SqlReadCancellation.Register(command, token);
        using var r = (SqlDataReader)SqlReadCancellation.ExecuteReader(command, token);
        openingSales?.ReadHeader(r,token);

        void Next()
        {
            token.ThrowIfCancellationRequested();
            var hasNext = r.NextResult();
            token.ThrowIfCancellationRequested();
            if (!hasNext)
                throw new InvalidOperationException("Неполный пакет себестоимости SQL Server.");
        }

        var systems = new List<(long Id, string Label, bool IsSub)>();
        var systemParents = new Dictionary<long, long>();
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                var isSub = !r.IsDBNull(2);
                client?.System(checked((int)id), Totals.ReadClientAmount(r, 3));
                systems.Add((id, r.IsDBNull(1) ? "" : r.GetString(1), isSub));
                if (isSub) systemParents[id] = Convert.ToInt64(r.GetValue(2), CultureInfo.InvariantCulture);
            }
            Next();
        }

        var rows = new List<CostSummaryRow>();
        // Preserve the unique root set without a second scan or a slot per child.
        var rootIds = new HashSet<long>();
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                // Full financial and already admitted supplier-opening shapes carry
                // pr.supplier_id at the same ordinal. Legacy and procurement-only
                // openings deliberately do not invent an unavailable identity.
                var supplierOrdinal = supplierWitnesses is not null || !openingSummary &&
                    (financialProcurements is not null || includeProcurementIdentity) ? 17 : -1;
                var row = MapSummaryPosition(r, plainProbe, saleOperands, supplierOrdinal);
                PlainProbeExclusions.ObserveCandidate(row, plainProbe);
                if (financialProcurements is not null && !r.IsDBNull(16))
                {
                    var id = SqlInteger.ReadInt64(r, 16);
                    if (id <= 0 || !financialProcurements.TryAdd(id, row.Id))
                        throw new SqlWriteDependencyException("Ambiguous financial procurement identity.");
                }
                if (supplierWitnesses is not null && !supplierBudgetExceeded)
                    supplierBudgetExceeded=!CaptureExistingSupplierWitness(r,row,supplierWitnesses,supplierBudget!);
                if (supplierAbsences is not null)
                    CaptureSupplierAbsence(r,row,supplierAbsences);
                if (!rootIds.Add(row.Id)) throw new ArgumentException($"Повторяющийся ID строки Сводной: {row.Id}.");
                client?.Root(row, Totals.ReadClientAmount(r, 13), openingCapture is not null && rows.Count < SqlFeedSnapshot.MaxLargeRows
                    ? Totals.NativeClientValues.Read(r.GetValue(4),r.GetValue(5),r.GetValue(13)) : null);
                rows.Add(row);
            }
        }

        // Комплектующие: их закуп прибавляется к своей строке; вне КП — в «Куплено вне КП».
        // The root lookup avoids a second full pass and O(positions × components) scans.
        decimal outCost = 0m;
        var components = new SummaryComponentCosts(financialProcurements is not null || includeProcurementIdentity || supplierWitnesses is not null);
        var planComponents = new List<CostSummaryData.Component>();
        Next();
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                client?.Component(r.IsDBNull(3) ? null : SqlInteger.ReadInt64(r, 3));
                var isOutOfKp = !r.IsDBNull(5) && Convert.ToBoolean(r.GetValue(5), CultureInfo.InvariantCulture);
                if (!r.IsDBNull(0))
                {
                    var parent=SqlInteger.ReadInt64(r,0);
                    if(rootIds.Contains(parent)) components.ObserveNative(r,parent);
                }
                if (openingSummary && r.FieldCount > 7 && !isOutOfKp && !r.IsDBNull(0))
                    planComponents.Add(new(SqlInteger.ReadInt64(r, 3), SqlInteger.ReadInt64(r, 0),
                        SqlInteger.ReadInt64(r, 1), r.IsDBNull(7) ? null : SqlInteger.ReadInt64(r, 7), !r.IsDBNull(6)));
                // Even a component without money (or one marked outside KP)
                // keeps its root out of the first independent supplier route.
                if (supplierWitnesses is not null)
                    RemoveSupplierWitnessForComponent(r,supplierWitnesses,supplierAbsences);
                var cost = CostOf(r, 6, 4);
                var qty = r.IsDBNull(2) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(2), CultureInfo.InvariantCulture));
                // A priced in-KP child already marks its root as Kids. An outside or
                // unpriced child does not, but still violates NOT EXISTS ch.parent_id=p.id.
                if (plainProbe is not null && (isOutOfKp || cost is null) && !r.IsDBNull(0))
                {
                    var parent = SqlInteger.ReadInt64(r, 0);
                    if (rootIds.Contains(parent)) plainProbe.Exclude(parent);
                }
                if (isOutOfKp)
                {
                    if (cost is not null) outCost += qty * cost.Value;
                    continue;
                }
                if (cost is null) continue;
                if (r.IsDBNull(0)) continue;
                var parentId = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                if (rootIds.Contains(parentId)) components.Add(parentId, qty, cost.Value);
            }
        }

        if (supplierAbsences is not null)
            foreach (var missing in supplierAbsences) supplierWitnesses!.Add(missing.Key, missing.Value);

        var extra = new List<(string, decimal, decimal, string)>();
        using var smrTiming = StartupTrace.Measure("cost_smr_expense_projection");
        decimal other = 0m;
        Next();
        {
            if (r.Read())
                other = Money.FromDouble(Convert.ToDouble(r.GetValue(0), CultureInfo.InvariantCulture));
        }
        if (other != 0m) extra.Add(("Прочие затраты на монтаж", other, 0m, "works"));
        if (outCost != 0m) extra.Add(("Куплено вне КП", decimal.Round(outCost, 2), 0m, "mat"));

        smrTiming?.Dispose();
        using var transportTiming = StartupTrace.Measure("cost_transport_projection");
        var notes = new List<string>();
        TotalsContract? header = null;
        Next();
        decimal? pnrCost = null, transportCost = null, consumables = null, otherCost = null, reserve = null;
        decimal pnrSell = 0m, transportSell = 0m;
        if (r.Read())
        {
            if (totalsMetadata is null)
            {
                (transportSell, transportCost, pnrCost, pnrSell, consumables, otherCost, reserve) = ReadSummaryArticles(r);
                if (client is not null) header = Totals.ReadOpeningTerms(r, contractId, 7);
            }
            else
            {
                var (metadata, terms) = SqlServerCostTotals.ReadOpeningHeader(r, contractId, token);
                header = terms;
                (transportSell, transportCost, pnrCost, pnrSell, consumables, otherCost, reserve) =
                    (metadata.TransportAmount ?? 0m, metadata.TransportCost, metadata.PnrCost,
                    metadata.PnrAmount ?? 0m, metadata.Consumables, metadata.Other, metadata.Reserve);
                totalsMetadata.Value = metadata;
            }
        }
        CostArticleProjection.Append(extra, notes, pnrCost, pnrSell, transportCost, transportSell,
            consumables, otherCost, reserve);

        transportTiming?.Dispose();
        // СМР документа — из проверенного Totals (Contract.stats()["smr"] эталона).
        // The owned Totals batch already has the contract inputs on this reader.
        // Consume them before Close; no second command and no MARS required.
        if (client is not null)
        {
            Next();
            rules = TagRules.Read(r);
            documentTotals = null;
        }
        else { documentTotals = null; rules = new TagRules(); }
        token.ThrowIfCancellationRequested();
        r.Close();
        readTiming?.Dispose();
        token.ThrowIfCancellationRequested();
        // This list has not been published or shared. Replace its entries by
        // index, retaining the public pure projection for borrowed collections.
        // Consume and close the reader before the CPU-only finalization.
        if (client is not null)
        {
            using var elapsed = StartupTrace.Measure("cost_summary_contract_totals");
            documentTotals = client.Finish(contractId, header, rules, rows, token, openingCapture);
        }
        bool openingHasBounds = openingSummary && documentTotals is not null;
        token.ThrowIfCancellationRequested();
        if ((!openingSummary || documentTotals is null) && contractId > 0)
        {
            using var elapsed = StartupTrace.Measure("cost_summary_contract_totals");
            // The owned opening already decoded Totals.OwnedTagsSql in this transaction,
            // even when its header or row coverage could not prove the client totals.
            var openingRules = openingSummary ? rules : null;
            documentTotals = Totals.ReadSqlBatch(conn, new ContractReadScope(new[] { contractId }), out rules,
                rehearsalSchema: rehearsalSchema, token: token, transaction: transaction, clientCapture: clientCapture,
                knownSnapshotRules: openingRules).SingleOrDefault();
        }
        token.ThrowIfCancellationRequested();
        var rowRounding = transaction is not null && rehearsalSchema == 32 && (openingSummary || clientCapture is not null)
            ? ClientRowRounding(contractId, documentTotals, rules) : null;
        var roundClientRows = rowRounding?.Effective == true;
        OpeningRows? openingBounds;
        using (StartupTrace.Measure("cost_summary_financial_projection"))
            openingBounds = FinalizePrivateSummaryRows(rows, token, components, openingHasBounds, roundClientRows);
        var data = new CostSummaryData(openingBounds is null ? systems : systems.AsReadOnly(),
            rows, openingBounds is null ? extra : extra.AsReadOnly(), openingBounds is null ? notes : notes.AsReadOnly(), documentTotals?.Smr ?? 0m)
        {
            PlanComponents = planComponents.AsReadOnly(),
            SystemParents = openingBounds is null ? systemParents :
                new System.Collections.ObjectModel.ReadOnlyDictionary<long, long>(systemParents),
            Origin = CostSummaryOrigin.From(conn, contractId), DocumentTotals = documentTotals, RoundClientRows = roundClientRows, RowRounding = rowRounding
        };
        data=openingBounds?.Attach(data) ?? data;
        if(transaction is not null)openingSales?.Bind(transaction,contractId,data,token);
        return data;
    }
}
