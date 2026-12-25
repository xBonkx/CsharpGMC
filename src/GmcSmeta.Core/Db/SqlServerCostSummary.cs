using System.Data;
using System.Globalization;
using System.Xml.Linq;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Reader-only raw planning and invoice scalars: the same SQL FLOAT/NULL
// bit representation and row-reference owner as the existing client pair.
internal readonly record struct NativeCostInputs(long Plan,long WorkCost,long WorkSell,long Fact,bool SupplierKnown,long? SupplierId)
{
    internal static NativeCostInputs? Read(object? plan,object? cost,object? sell,object? fact,bool supplierKnown,long? supplierId) =>
        Totals.NativeClientValues.Bits(plan,out var p) && Totals.NativeClientValues.Bits(cost,out var c) &&
        Totals.NativeClientValues.Bits(sell,out var s) && Totals.NativeClientValues.Bits(fact,out var f)
            ? new(p,c,s,f,supplierKnown,supplierKnown?supplierId:null) : null;
    internal bool MatchesBefore(string field,SqlWriteValue native) => field is not ("purchase_price" or "work_cost" or "work_sell" or "cost_price") ||
        Totals.NativeClientValues.Bits(native.Value,out var bits) && bits==(field switch
        { "purchase_price"=>Plan,"work_cost"=>WorkCost,"work_sell"=>WorkSell,_=>Fact });
    internal bool UnchangedOutside(NativeCostInputs after,SqlPositionFeedFields fields) =>
        ((fields & SqlPositionFeedFields.PurchasePrice)!=0 || Plan==after.Plan) &&
        ((fields & SqlPositionFeedFields.WorkCost)!=0 || WorkCost==after.WorkCost) &&
        ((fields & SqlPositionFeedFields.WorkSell)!=0 || WorkSell==after.WorkSell) &&
        ((fields & SqlPositionFeedFields.FactCost)!=0 || Fact==after.Fact) &&
        SupplierKnown==after.SupplierKnown && (!SupplierKnown || (fields & SqlPositionFeedFields.Supplier)!=0 || SupplierId==after.SupplierId);
}

// Reader-owned ordered child membership and native cost operands. An
// explicitly empty native set is distinct from a legacy/unavailable projection.
internal readonly record struct NativeSummaryComponents(bool Complete,int Count,string Digest)
{
    internal static readonly NativeSummaryComponents Empty=new(true,0,"");
    internal static readonly NativeSummaryComponents Unavailable=new(false,0,"");
}

/// <summary>Строка «Сводной» себестоимости — одна верхняя строка КП
/// (cost_summary_view.row_rec): закуп компонентов сложен в свою строку.</summary>
public sealed record CostSummaryRow(
    long Id, long SystemId, string Name, string Unit, decimal Qty, string Supplier,
    decimal MCost, decimal MSell, decimal WCost, decimal WSell,
    bool NoCost, bool NoPrice, bool NowCost, bool NowSell,
    decimal? UCost, decimal UPrice, decimal? UWcost, decimal? UWsell,
    bool Fact, decimal? Plan, bool Kids, bool Work, string CostColor = "", string CostNote = "",
    decimal? FactPrice = null)
{
    private NativeRowOperands<CostSummaryRow,NativeSummaryComponents> _nativeComponents;
    internal NativeSummaryComponents? NativeComponents=>_nativeComponents.For(this);
    internal CostSummaryRow CaptureNativeComponents(NativeSummaryComponents? proof)
    {
        if(!_nativeComponents.Captured && proof is {} native) _nativeComponents=new(this,native);
        return this;
    }

    private NativeRowOperands<CostSummaryRow,NativeCostInputs> _nativeCosts;
    internal NativeCostInputs? NativeCostValues=>_nativeCosts.For(this);
    internal CostSummaryRow CaptureNativeCostInputs(object? plan,object? cost,object? sell,object? fact,bool supplierKnown,long? supplierId)
    {
        if(!_nativeCosts.Captured && NativeCostInputs.Read(plan,cost,sell,fact,supplierKnown,supplierId) is {} native) _nativeCosts=new(this,native);
        return this;
    }

    private NativeSaleOperands<CostSummaryRow> _native;
    // Physical WORK rows still carry exact read-side bits. The ordinary
    // independent sale proof stays a separate eligibility gate.
    internal Totals.NativeClientValues? NativeReadValues=>_native.For(this);
    internal Totals.NativeClientValues? NativeSaleValues=>!Work ? NativeReadValues : null;
    internal bool SameNativeSaleInputs(CostSummaryRow other)=>NativeSaleValues==other.NativeSaleValues;
    internal bool SameNativeInputs(CostSummaryRow other)=>NativeReadValues==other.NativeReadValues && NativeCostValues==other.NativeCostValues &&
        NativeComponents==other.NativeComponents;
    internal CostSummaryRow CaptureNativeSaleInputs(object? qty,object? price)
    {
        if(!_native.Captured)_native=NativeSaleOperands<CostSummaryRow>.Capture(this,qty,price);
        return this;
    }
    internal bool MatchesNativeNumber(string field,SqlWriteValue value) =>
        (NativeReadValues is not {} native || native.MatchesSaleBefore(field,value)) &&
        (NativeCostValues is not {} costs || costs.MatchesBefore(field,value));
    internal CostSummaryRow? ConfirmSaleReadback(CostSummaryRow original,
        Totals.NativeClientValues before,Totals.NativeClientValues after,bool confirmedEmptyComponents=false)
    {
        if(Id!=original.Id || SystemId!=original.SystemId || Work || original.Work || Kids || original.Kids || NativeSaleValues is not null ||
            original.NativeComponents is { Complete:false } or { Count:>0 } ||
            original._native.AfterConfirmed(original,this,before,after,Qty,UPrice) is not {} native) return null;
        _native=native;
        // Only a separate strict native root read proves current child absence.
        // The addressed purchase route itself can also contain unpriced children.
        if(confirmedEmptyComponents) CaptureNativeComponents(NativeSummaryComponents.Empty);
        return this;
    }
    internal CostSummaryRow RetainNativeSaleInputs(CostSummaryRow original)
    {
        // Only the reader's finalizer changes the calculated attributes, never
        // these actual native operands. A detached 'with' row cannot attest.
        if(Id==original.Id && SystemId==original.SystemId && Qty==original.Qty && UPrice==original.UPrice && Work==original.Work)
            _native=original._native.Rebind(original,this);
        if(Id==original.Id && SystemId==original.SystemId && Kids==original.Kids && ComponentCost==original.ComponentCost)
            _nativeComponents=original._nativeComponents.Rebind(original,this);
        if(Id==original.Id && SystemId==original.SystemId && Work==original.Work && Plan==original.Plan &&
            FactPrice==original.FactPrice && UWcost==original.UWcost && UWsell==original.UWsell && Supplier==original.Supplier &&
            NativeProcurementId==original.NativeProcurementId && ProcurementIdentityKnown==original.ProcurementIdentityKnown)
            _nativeCosts=original._nativeCosts.Rebind(original,this);
        return this;
    }

    internal bool ProcurementIdentityKnown { get; init; }
    internal long? NativeProcurementId { get; init; }

    /// <summary>Exact component subtotal before adding the parent unit cost.</summary>
    public decimal ComponentCost { get; init; }

    // The projected cost is limited to six decimals. Near a rounding
    // boundary, markup must instead use the writer's unrounded input.
    internal decimal? MarkupCostOverride { get; init; }

    /// <summary>Маржа материалов: розница − закуп (включая «Монтаж …» в закупе).</summary>
    public decimal MatMargin => decimal.Round(MSell - MCost, 2);

    /// <summary>Маржа работ: розница работ − закуп работ.</summary>
    public decimal WorkMargin => decimal.Round(WSell - WCost, 2);

    /// <summary>Итог закупа: материалы + работы.</summary>
    public decimal TotalCost => decimal.Round(MCost + WCost, 2);

    /// <summary>Итог розницы: материалы + работы.</summary>
    public decimal TotalSell => decimal.Round(MSell + WSell, 2);

    /// <summary>Итоговая маржа.</summary>
    public decimal TotalMargin => decimal.Round(TotalSell - TotalCost, 2);

    /// <summary>СМР: наценка, % — маржа работ к их закупу.</summary>
    public decimal? MarkupPct => WCost == 0m ? null
        : decimal.Round((WSell - WCost) / WCost * 100m, 1);
}

/// <summary>Данные «Сводной» документа (cost_summary_view.summary).</summary>
public sealed record CostSummaryData(
    IReadOnlyList<(long Id, string Label, bool IsSub)> Systems,
    IReadOnlyList<CostSummaryRow> Rows,
    IReadOnlyList<(string Name, decimal Cost, decimal Sell, string Kind)> Extra,
    IReadOnlyList<string> Notes,
    decimal SmrContract)
{
    // Read-only provenance prevents costs from a different estimate being reused
    // under the same global SQL revision. Synthetic projections have no origin.
    internal sealed record Component(long Id, long Parent, long System, long? Procurement, bool Fact);
    internal IReadOnlyList<Component> PlanComponents { get; init; } = [];
    internal CostSummaryOrigin? Origin { get; init; }
    // Already read from systems.parent_id; metadata only, no additional SQL or writes.
    public IReadOnlyDictionary<long, long> SystemParents { get; init; } = new Dictionary<long, long>();
    public ContractTotals? DocumentTotals { get; init; }
    // Proven by the full reader for this KP, inherited by its detached previews.
    internal bool RoundClientRows { get; init; }
    internal TagRules.RoundRowsDecision? RowRounding { get; init; }
    public CostSummaryAmounts Amounts => CostSummaryAmounts.Calculate(this);
    public decimal TotalCost => Amounts.TotalCost;
    public decimal TotalSell => Amounts.DocumentSell;
}

/// <summary>Результат переноса СМР; Changed=false означает штатный отказ без записи и без новой ревизии.</summary>
public sealed record CostSummarySmrTransferOutcome(
    bool Changed, int Systems, decimal Total, string Revision, string Message)
{
    public SqlServerDatabase.SaveResult? WriteReceipt { get; init; }
}

/// <summary>
/// Себестоимость документа — перенос cost_summary_view.summary: по каждой верхней
/// строке закуп материалов (факт из закупок, иначе plan) + закуп комплектующих,
/// розница, цены работ, флаги «без закупа/цены», поставщик из закупки; «вне КП»
/// уходит в «Куплено вне КП», прочие затраты на монтаж — из smr_costs.
/// </summary>
public static partial class SqlServerCostSummary
{
    public static CostSummaryData Summary(string connectionString, int contractId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return Summary(conn, contractId);
    }

    /// <summary>
    /// Finish material/work financial rows without mutating the source collection.
    /// Incoming MCost may already include component procurement costs; that amount
    /// must be kept exactly once alongside the parent's unit procurement cost.
    /// SQL Server reads only top-level positions into this projection.
    /// </summary>
    /// <summary>Use actual procurement price when present, otherwise the planned price.</summary>
    public static decimal? EffectiveUnitCost(decimal? actual, decimal? planned) =>
        actual ?? planned;

    // Exactly the raw work-cost operand already used by the reader's markup.
    // Do not infer it from the rounded planning column after an accepted edit.
    private static decimal? NativeMarkupCostOverride(object? raw,decimal? displayed)
    {
        var native=raw is null or DBNull ? null : (decimal?)Convert.ToDecimal(raw,CultureInfo.InvariantCulture);
        return native==displayed ? null : native;
    }

    public static IReadOnlyList<CostSummaryRow> FinalizeRows(IEnumerable<CostSummaryRow> source)
    {
        return source.Select(row => FinalizeRow(row)).ToList();
    }

    internal static TagRules.RoundRowsDecision? ClientRowRounding(int contractId, ContractTotals? terms, TagRules rules) =>
        contractId > 0 && terms is { Kind: "kp" } && terms.Id == contractId ? rules.RowRounding(terms.Form) : null;

    // Late, display-only evidence. Keep it separate from record equality and never
    // attach a native proof to a projected 'with' row or an earlier first-paint image.
    internal static OrdinarySalePublication<CostSummaryRow>? BindOrdinarySalePublication(
        CostSummaryData data,string nonce,SqlWriteFeedCursor cursor,
        Func<CostSummaryRow,(object? Qty,object? Price,OrdinarySaleEvidence? Proof)> capture,CancellationToken token=default)
    {
        if (cursor.IsPartial || cursor.ProtocolEpoch==Guid.Empty || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            data.RoundClientRows || data.Rows.Count is 0 or > EstimateDragPlan.MaxPositions ||
            data.Origin is not { ContractId:>0, Server.Length:>0, Database.Length:>0 } origin ||
            data.DocumentTotals is not { Kind:"kp", Form.Length:>0, VatRate:0m, Vat:0m, DiscountPercent:0m, DiscountAmount:0m } terms ||
            terms.Id!=origin.ContractId) return null;
        List<(CostSummaryRow,OrdinarySaleEvidence)>? result=null;
        foreach (var row in data.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (row is not { Id:>0, SystemId:>0, Work:false, Kids:false, Fact:false, ProcurementIdentityKnown:true,
                NativeProcurementId:null, FactPrice:null, ComponentCost:0m, Supplier.Length:0 } ||
                string.IsNullOrWhiteSpace(row.Name) || EstimateStatistics.IsWorkName(row.Name)) continue;
            var (q,p,e)=capture(row);
            if (e is null || q is not double qty || p is not double price ||
                !e.MatchesRaw(origin.ContractId,row.SystemId,row.Id,q,p) ||
                Money.FromDouble(qty)!=row.Qty || Money.FromDouble(price)!=row.UPrice) continue;
            (result??=[]).Add((row,e));
        }
        return result is null ? null : new(data,cursor,result);
    }

    internal static OrdinarySalePublication<CostSummaryRow>? CaptureOrdinarySales(SqlConnection conn,SqlTransaction tx,int contract,
        string nonce,SqlWriteFeedCursor cursor,CostSummaryData data,TagRules rules,PlainProbeExclusions roots,
        SqlFinancialGraphOriginal financial,CancellationToken token)
    {
        if (!CostSummaryOrigin.Matches(data,conn,contract) || financial.Identity.ContractId!=contract ||
            data.DocumentTotals?.Form!=financial.Identity.Form || financial.FixtureNonce!=nonce ||
            financial.Identity.ProtocolEpoch!=cursor.ProtocolEpoch || rules.Has(financial.Identity.Form,"vat_top") ||
            data.RowRounding is not { Explicit:false } || data.RowRounding!=rules.RowRounding(financial.Identity.Form) ||
            SqlLinkedFinancialGraph.OrdinarySaleSource(tx,financial) is not { } source) return null;
        return BindOrdinarySalePublication(data,nonce,cursor,row =>
        {
            if (!roots.TrySaleRoot(conn,tx,contract,row.Id,out var raw) || !raw.TryLiteralSale(out var qty, out var price))
                return default;
            return (qty,price,source.Capture(tx,row.SystemId,row.Id,qty,price));
        },token);
    }

    internal static CostSummaryRow FinalizeRow(CostSummaryRow row, decimal? componentSubtotal = null, bool roundClientRows = false)
    {
        const MidpointRounding midpoint = MidpointRounding.ToEven;
        return (row with
        {
            // Include the raw parent product before rounding the combined procurement subtotal.
            MCost = decimal.Round((componentSubtotal ?? row.MCost) + (row.UCost is { } cu ? row.Qty * cu : 0m), 2, midpoint),
            ComponentCost = componentSubtotal ?? row.ComponentCost,
            Kids = componentSubtotal.HasValue || row.Kids,
            MSell = SummaryRowSale(row,roundClientRows),
            WCost = row.UWcost is { } wc ? Money.Amount(row.Qty, wc, midpoint) : 0m,
            WSell = row.UWsell is { } ws ? Money.Amount(row.Qty, ws, midpoint) : 0m,
            NoCost = row.UCost is null && row.Qty * row.UPrice != 0m,
            NoPrice = row.UPrice == 0m,
            NowCost = row.UWcost is null,
            NowSell = row.UWsell is null,
        }).RetainNativeSaleInputs(row);
    }

    private static decimal SummaryRowSale(CostSummaryRow row,bool roundClientRows) =>
        roundClientRows && !row.Work ? Money.Amount(row.Qty,row.UPrice) :
            Money.Amount(row.Qty,row.UPrice,MidpointRounding.ToEven);

    private static decimal? CostOf(SqlDataReader r, int factIndex, int planIndex)
    {
        if (!r.IsDBNull(factIndex))
            return Money.FromDouble(Convert.ToDouble(r.GetValue(factIndex), CultureInfo.InvariantCulture));
        if (!r.IsDBNull(planIndex))
            return Money.FromDouble(Convert.ToDouble(r.GetValue(planIndex), CultureInfo.InvariantCulture));
        return null;
    }

    /// <summary>
    /// Правка ячейки сводной (cost_summary_view.save_cell): закуп за единицу,
    /// цена/количество клиента и текстовые поля идут через SaveCell (формулы,
    /// каталог, история, акты); работы (work_cost/work_sell) пишутся напрямую,
    /// как в эталоне, но с meta.rev. Поле transport_cost — реквизит договора.
    /// </summary>
    public static SqlServerDatabase.SaveResult SaveSummaryCell(string connectionString,
        int contractId, long positionId, string field, string input, string expectedRevision,
        CellWriteBaseline? documentBaseline = null)
    {
        switch (field)
        {
            case "work_cost" or "work_sell":
                return SaveSummaryCells(connectionString, contractId, new[] { (positionId, input) }, field, expectedRevision,
                    documentBaseline: documentBaseline);
            case "transport_cost":
            {
                var value = input.Trim().Length == 0
                    ? (decimal?)null
                    : NumberText.Parse(input) ?? throw new InvalidOperationException("Недопустимое число: " + input);
                RequirePilotWrite(connectionString);
                using var conn = SqlServerDatabase.Open(connectionString);
                using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
                var rev = SqlServerDatabase.LockRevision(conn, tx);
                if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
                CellWriteBaseline? documentBefore;
                try { documentBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId, expectedRevision, rev, documentBaseline); }
                catch (DBConcurrencyException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }
                if (!SummaryDocumentWritable(conn, tx, contractId, "transport_cost"))
                    return SqlServerDatabase.SaveResult.Fail("Документ архивирован, является остатком или недоступен.", rev);
                using (var update = new SqlCommand(
                    "UPDATE dbo.contracts SET transport_cost=@v, transport_note=N'' WHERE id=@id", conn, tx))
                {
                    update.Parameters.Add("@v", SqlDbType.Float).Value =
                        value is null ? DBNull.Value : (object)(double)value.Value;
                    update.Parameters.AddWithValue("@id", contractId);
                    if (SqlDmlCount.Execute(update) != 1)
                        return SqlServerDatabase.SaveResult.Fail("Договор не найден.", rev);
                }
                using (var log = new SqlCommand(
                    "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
                    "VALUES (@ts,@user,N'contract',@id,N'update',@details,@contract,NULL)", conn, tx))
                {
                    log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
                    log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
                    log.Parameters.AddWithValue("@id", contractId);
                    log.Parameters.AddWithValue("@details",
                        $"transport_cost: «{value?.ToString(CultureInfo.InvariantCulture) ?? ""}»");
                    log.Parameters.AddWithValue("@contract", contractId);
                    log.ExecuteNonQuery();
                }
                var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
                var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, contractId, expectedRevision, rev, updated, documentBefore);
                tx.Commit();
                return receipt;
            }
            case "name" or "unit" or "qty" or "price" or "purchase_price":
                return SaveSummaryCells(connectionString, contractId, new[] { (positionId, input) }, field, expectedRevision,
                    documentBaseline: documentBaseline);
            default:
                return SqlServerDatabase.SaveResult.Fail("Эта колонка не редактируется в сводной.", expectedRevision);
        }
    }

    // Planning amounts are not estimate quantity/selling-price fields.
    // Preserve signed values, empty SQL NULL and expression evaluation without
    // storing formula text. Both legacy and scoped writes use this parser.
    internal static string? ValidatePlanningInput(string? input, out string trimmed, out decimal? value)
    {
        trimmed = (input ?? "").Trim();
        value = trimmed.Length == 0 ? null : NumberText.Parse(trimmed);
        return trimmed.Length > 0 && value is null ? "Недопустимое число: " + trimmed : null;
    }

    /// <summary>All selected cost cells commit together, or none do.
    /// <paramref name="currentDocument"/> is the full document image the caller read at
    /// <paramref name="currentDocumentRevision"/> under the revision fence. While the locked
    /// revision is still that one nothing was committed since that read (every writer holds
    /// meta.rev until COMMIT and changes it inside the same transaction), so the image equals a
    /// read under the writer lock and the whole-document read inside the lock is skipped.</summary>
    public static SqlServerDatabase.SaveResult SaveSummaryCells(string connectionString,
        int contractId, IReadOnlyList<(long PositionId, string Input)> edits, string field,
        string expectedRevision, CellWriteBaseline? purchaseBaseline = null,
        CellWriteBaseline? documentBaseline = null, bool afterIsolatedConflict = false,
        bool preservePurchaseGrouping = false, CellWriteBaseline? currentDocument = null,
        string? currentDocumentRevision = null)
    {
        RequirePilotWrite(connectionString);
        if ((afterIsolatedConflict || preservePurchaseGrouping) && (purchaseBaseline is null || field != "purchase_price"))
            return SqlServerDatabase.SaveResult.Fail("Нет исходных данных для продолжения закупа.", expectedRevision);
        if (purchaseBaseline is not null && (field != "purchase_price" || purchaseBaseline.ContractId != contractId || documentBaseline is not null))
            return SqlServerDatabase.SaveResult.Fail("Исходный снимок закупа не соответствует операции.", expectedRevision);
        if (contractId <= 0 || edits is null || edits.Count == 0 || edits.Count > 10000 ||
            edits.Any(e => e.PositionId <= 0) ||
            edits.Select(e => e.PositionId).Distinct().Count() != edits.Count)
            return SqlServerDatabase.SaveResult.Fail("Недопустимые позиции себестоимости.", expectedRevision);
        if (field is not ("name" or "unit" or "qty" or "price" or "purchase_price" or "work_cost" or "work_sell"))
            return SqlServerDatabase.SaveResult.Fail("Поле себестоимости не поддерживается.", expectedRevision);
        if (field == "qty" && edits.Count != 1)
            return SqlServerDatabase.SaveResult.Fail("Количество можно изменить только у одной позиции.", expectedRevision);

        var prepared = new List<(long Id, string Input, bool Numeric, string Trimmed, decimal? Value)>();
        foreach (var edit in edits)
        {
            if (field is "work_cost" or "work_sell")
            {
                var error = ValidatePlanningInput(edit.Input, out var trimmed, out var value);
                if (error is not null) return SqlServerDatabase.SaveResult.Fail(error, expectedRevision);
                prepared.Add((edit.PositionId, edit.Input, true, trimmed, value));
            }
            else
            {
                var error = SqlServerDatabase.ValidateCellInput(field, edit.Input,
                    out var numeric, out var trimmed, out var value);
                if (error is not null) return SqlServerDatabase.SaveResult.Fail(error, expectedRevision);
                prepared.Add((edit.PositionId, edit.Input, numeric, trimmed, value));
            }
        }
        using var conn = SqlServerDatabase.Open(connectionString);
        using var revisionTrace = SqlRevisionTrace.Begin("cost_summary_cells");
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        revisionTrace?.LockRequested();
        var revision = SqlServerDatabase.LockRevision(conn, tx);
        revisionTrace?.LockReturned();
        if (string.IsNullOrEmpty(revision))
            return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        var merged = revision != expectedRevision;
        if (merged && purchaseBaseline is null && documentBaseline is null)
            return SqlServerDatabase.SaveResult.Fail("Данные изменены другим сотрудником. Обнови себестоимость.", revision);
        if (!SummaryDocumentWritable(conn, tx, contractId, field))
            return SqlServerDatabase.SaveResult.Fail("Документ подписан, архивирован, является остатком или недоступен.", revision);
        CellWriteBaseline? before = null, fenced = null;
        // The caller's image replaces the locked read only where a read was made before.
        if (purchaseBaseline is not null || documentBaseline is not null)
            fenced = SqlServerDatabase.FreshImage(currentDocument, currentDocumentRevision, contractId, revision);
        // A single selling-price cell has the same dependency rules as SaveCell.
        // Keep the original queued snapshot; a colleague's purchase price must
        // neither reject this cell nor become its new expected value.
        var priceBaseline = field == "price" && edits.Count == 1 ? documentBaseline : null;
        if (documentBaseline is not null)
        {
            if (priceBaseline is not null)
            {
                var conflict = SqlServerDatabase.CheckCellBaseline(conn, tx, priceBaseline,
                    edits[0].PositionId, contractId, field, edits[0].Input, revision, out before, current: fenced);
                if (conflict is not null) return conflict;
            }
            else
            {
                try { before = SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId, expectedRevision, revision, documentBaseline, current: fenced); }
                catch (DBConcurrencyException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, revision); }
            }
        }
        if (purchaseBaseline is not null)
        {
            // Without a fenced image the document is read under the writer lock, as before.
            before ??= fenced ?? SqlServerDatabase.ReadCellWriteBaseline(conn, tx, contractId);
            if (before is null) return SqlServerDatabase.SaveResult.Fail("Документ удалён.", revision);
            var conflict = purchaseBaseline.PurchaseConflict(before, edits, out var isolated,
                preserveGrouping: preservePurchaseGrouping);
            // All target memberships and dependencies were checked in the
            // locked snapshot; table metadata is shared by the entire group.
            if (isolated)
                isolated = SqlServerDatabase.QueueCellScopeIsIndependent(conn, tx, before,
                    edits[0].PositionId, field);
            if (conflict is not null)
                return SqlServerDatabase.SaveResult.Fail(conflict, revision) with { IsolatedCellConflict = isolated };
            if (afterIsolatedConflict && (!purchaseBaseline.CanContinuePurchaseQueue(before, edits) ||
                !SqlServerDatabase.QueueCellScopeIsIndependent(conn, tx, before, edits[0].PositionId, field)))
                return SqlServerDatabase.SaveResult.Fail("Состав или зависимости закупа требуют сверки.", revision);
        }
        revisionTrace?.Checkpoint("scope_and_baseline");
        var changed = false;
        var linkedPriceSources = new List<long>();
        foreach (var edit in prepared)
        {
            if (field is "work_cost" or "work_sell")
            {
                // Work cost/sell are internal per-position planning values in the Python
                // reference. Keep the existing direct-write semantics, now in one transaction.
                if (!WriteSummaryWorkCore(conn, tx, contractId, edit.Id, field, edit.Trimmed, edit.Value))
                    return SqlServerDatabase.SaveResult.Fail("Позиция не принадлежит этому договору.", revision);
                changed = true;
            }
            else
            {
                var result = SqlServerDatabase.SaveCellCore(conn, tx, edit.Id, contractId, field,
                    edit.Input, edit.Numeric, edit.Trimmed, edit.Value, revision, out var rowChanged,
                    linkedPriceSources);
                if (!result.Saved) return result;
                changed |= rowChanged;
            }
        }
        revisionTrace?.Checkpoint("cell_updates");
        SqlServerStages.RefreshLinkedPrices(conn, tx, contractId, linkedPriceSources);
        var committedRevision = changed ? SqlServerDatabase.BumpPositionRevision(conn, tx) : revision;
        revisionTrace?.Checkpoint("linked_prices_and_revision");
        if (before is null)
        {
            tx.Commit();
            revisionTrace?.CommitConfirmed();
            revisionTrace?.Checkpoint("commit_ack");
            return new SqlServerDatabase.SaveResult(true, null, committedRevision);
        }
        // A single client-price edit uses SaveCellCore and the same linked-price
        // refresh as SaveCell. Reuse its audited leaf receipt; any dependency,
        // unexpected row or schema side effect falls back to the full snapshot.
        var after = !changed ? before : field == "purchase_price"
            ? SqlServerDatabase.ReadPurchaseReceiptBaseline(conn, tx, before, edits.Select(e => e.PositionId).ToHashSet())
            : field == "price" && edits.Count == 1
                ? SqlServerDatabase.ReadCellReceiptBaseline(conn, tx, before, edits[0].PositionId, field)
                : SqlServerDatabase.ReadCellWriteBaseline(conn, tx, contractId);
        if (after is null) return SqlServerDatabase.SaveResult.Fail("Не подтверждён снимок закупа.", revision);
        revisionTrace?.Checkpoint("receipt_read");
        var originalBaseline = purchaseBaseline ?? priceBaseline;
        var advanced = originalBaseline is null || originalBaseline.MatchesDocument(before)
            ? after : originalBaseline.Advance(after, edits.Select(e => e.PositionId).ToHashSet(), field);
        var receipt = new SqlServerDatabase.SaveResult(true, null, committedRevision)
        {
            CellBefore = before.Snapshot, CellAfter = after.Snapshot,
            CellBaseline = advanced, CommittedDocumentBaseline = after, MergedConcurrentChanges = merged
        };
        revisionTrace?.Checkpoint("receipt_projection");
        tx.Commit();
        revisionTrace?.CommitConfirmed();
        revisionTrace?.Checkpoint("commit_ack");
        return receipt;
    }

    internal static bool WriteSummaryWorkCore(SqlConnection conn, SqlTransaction tx, int contractId,
        long positionId, string field, string input, decimal? value)
    {
        if (field is not ("work_cost" or "work_sell")) throw new ArgumentOutOfRangeException(nameof(field));
        using var update = new SqlCommand(
            $"UPDATE p SET [{field}]=@v FROM dbo.positions p " +
            "JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.id=@id AND sy.contract_id=@contract " +
            "AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0",
            conn, tx);
        update.Parameters.Add("@v", SqlDbType.Float).Value =
            value is null ? DBNull.Value : (object)(double)value.Value;
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
        update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        if (SqlDmlCount.Execute(update) != 1)
            return false;
        using var log = new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'position',@id,N'update',@details,@contract,NULL)", conn, tx);
        log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        log.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
        log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
            $"Себестоимость: {field} = {input}";
        log.ExecuteNonQuery();
        return true;
    }

    // Keep the legacy Summary work scalar and per-row business audit, but do
    // both as a single set-based write regardless of the procurement composition.
    internal static void ClearSummaryWorkCore(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<long> changed, string field)
    {
        if (field is not ("work_cost" or "work_sell")) throw new ArgumentOutOfRangeException(nameof(field));
        using var command = new SqlCommand($"""
            DECLARE @selected TABLE(id bigint PRIMARY KEY);
            INSERT @selected SELECT ids.n.value('@id','bigint') FROM @positions.nodes('/p/i') AS ids(n);
            DECLARE @applied TABLE(id bigint PRIMARY KEY);
            UPDATE p SET [{field}]=NULL OUTPUT INSERTED.id INTO @applied
              FROM dbo.positions p JOIN @selected selected ON selected.id=p.id
              JOIN dbo.systems sy ON sy.id=p.system_id
              WHERE sy.contract_id=@contract AND p.parent_id IS NULL AND p.stage_src IS NULL
                AND p.out_of_kp=0 AND p.[{field}] IS NOT NULL;
            IF (SELECT COUNT(*) FROM @applied)=(SELECT COUNT(*) FROM @selected)
                INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id)
                SELECT @ts,@operator,N'position',id,N'update',@details,@contract,NULL FROM @applied;
            SELECT COUNT(*) FROM @applied;
            """, conn, tx);
        command.Parameters.Add("@positions", SqlDbType.Xml).Value = new XElement("p",
            changed.Select(id => new XElement("i", new XAttribute("id", id))))
            .ToString(SaveOptions.DisableFormatting);
        command.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        command.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        command.Parameters.Add("@operator", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        command.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = $"Себестоимость: {field} = ";
        if (SqlInteger.RequireInt32(command.ExecuteScalar()) != changed.Count)
            throw new SqlWriteDependencyException("Изменился состав или значение выбранных цен СМР.");
    }

    internal static bool SummaryDocumentWritable(SqlConnection conn, SqlTransaction tx, int contractId, string field)
    {
        using var guard = new SqlCommand(
            "SELECT c.locked FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE c.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0 AND NOT " +
            SqlServerWorkspace.KpArchiveExistsForContractSql, conn, tx);
        guard.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        var result = guard.ExecuteScalar();
        return result is not null and not DBNull &&
            SummaryCommandPolicy.CanWriteField(field, Convert.ToBoolean(result, CultureInfo.InvariantCulture));
    }

    private static void RequirePilotWrite(string connectionString)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
    }

    /// <summary>
    /// Наценка на СМР (cost_summary_view._apply_markup): для верхних строк с закупом работ
    /// розница = round(закуп × (1 + pct/100), 2); строки без закупа пропускаются; журнал
    /// contract/update «СМР по позициям, наценка X% (N строк)». Возвращает (изменено, пропущено).
    /// </summary>
    public static (int Changed, int Skipped) ApplySmrMarkup(string connectionString, int contractId,
        IReadOnlyList<long> positionIds, decimal percent, string expectedRevision)
    {
        var result = ApplySmrMarkupWithRevision(connectionString, contractId, positionIds, percent, expectedRevision);
        return (result.Changed, result.Skipped);
    }

    public static (int Changed, int Skipped, string Revision) ApplySmrMarkupWithRevision(
        string connectionString, int contractId, IReadOnlyList<long> positionIds, decimal percent, string expectedRevision)
    {
        var result = ApplySmrMarkupWithRevision(connectionString, contractId, positionIds, percent, expectedRevision, null);
        return (result.Changed, result.Skipped, result.Revision);
    }

    public static SqlServerCostOperations.BatchResult ApplySmrMarkupWithRevision(
        string connectionString, int contractId, IReadOnlyList<long> positionIds, decimal percent,
        string expectedRevision, CellWriteBaseline? documentBaseline)
    {
        WorkPriceBatchPolicy.ValidateSelection(contractId, positionIds, 0m);
        if (percent < -100m || percent > 10000m)
            throw new ArgumentOutOfRangeException(nameof(percent), "Наценка должна быть от −100 до 10000 %.");
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) throw new InvalidOperationException("Отсутствует meta.rev.");
        var documentBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId,
            expectedRevision, rev, documentBaseline);

        using (var guard = new SqlCommand(
            "SELECT TOP(1) 1 FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id AND c.locked=0 AND o.archived=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            guard.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            if (guard.ExecuteScalar() is null)
                throw new InvalidOperationException("Документ подписан, архивирован или не найден.");
        }
        var touchedActs = new HashSet<long>();
        var changed = 0;
        var skipped = 0;
        var ids = positionIds.ToList();
        for (var offset = 0; offset < ids.Count; offset += 500)
        {
            var chunk = ids.Skip(offset).Take(500).ToList();
            var placeholders = new List<string>();
            using var read = new SqlCommand { Connection = conn, Transaction = tx };
            for (var i = 0; i < chunk.Count; i++)
            {
                var param = "@p" + i.ToString(CultureInfo.InvariantCulture);
                placeholders.Add(param);
                read.Parameters.Add(param, SqlDbType.BigInt).Value = chunk[i];
            }
            read.CommandText =
                "SELECT p.id, p.work_cost, p.work_sell, sy.contract_id FROM dbo.positions p " +
                "JOIN dbo.systems sy WITH (UPDLOCK,HOLDLOCK) ON sy.id=p.system_id " +
                "WHERE p.id IN (" + string.Join(", ", placeholders) + ") " +
                "AND p.parent_id IS NULL AND p.out_of_kp=0 AND sy.contract_id=@cid";
            read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            // SQL Client does not allow updates while a reader is open without MARS.
            // Materialize each <=500-position batch before touching the rows.
            var candidates = new List<(long Id, decimal Cost, decimal? Sell)>();
            using (var r = read.ExecuteReader())
            {
                while (r.Read())
                    candidates.Add((
                        SqlInteger.ReadInt64(r, 0),
                        r.IsDBNull(1) ? 0m : Convert.ToDecimal(r.GetValue(1), CultureInfo.InvariantCulture),
                        r.IsDBNull(2) ? null : Convert.ToDecimal(r.GetValue(2), CultureInfo.InvariantCulture)));
            }
            if (candidates.Count != chunk.Count)
                throw new DBConcurrencyException("Выделение содержит отсутствующие или чужие позиции. Наценка отменена.");
            var updates = new List<(long Id, decimal Amount)>(candidates.Count);
            foreach (var item in candidates)
            {
                if (item.Cost == 0m) { skipped++; continue; }
                var newSell = SqlServerCostOperations.PriceFromMarkup(item.Cost, percent);
                if (newSell < 0m || newSell > GmcSmeta.Core.NumberText.MaxNumber)
                    throw new ArgumentOutOfRangeException(nameof(percent), "Цена СМР вне допустимого диапазона.");
                if (item.Sell == newSell) continue;
                updates.Add((item.Id, newSell));
            }
            if (updates.Count == 0) continue;
            ApplySmrMarkupBatch(conn, tx, contractId, updates);
            touchedActs.UnionWith(SqlServerDatabase.TouchedUnsignedActs(conn, tx,
                updates.Select(item => item.Id).ToArray(), contractId));
            changed += updates.Count;
        }
        SqlServerDatabase.SyncActWork(conn, tx, touchedActs);
        WriteSmrMarkupAudit(conn, tx, contractId, changed, percent);
        var committedRevision = changed > 0 ? SqlServerDatabase.BumpPositionRevision(conn, tx) : rev;
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, contractId, expectedRevision, rev, committedRevision, documentBefore);
        tx.Commit();
        return new SqlServerCostOperations.BatchResult(changed, skipped, committedRevision) { WriteReceipt = receipt };
    }

    internal static void WriteSmrMarkupAudit(SqlConnection conn, SqlTransaction tx, int contractId, int changed, decimal percent)
    {
        if (changed <= 0) return;
            using (var log = new SqlCommand(
                "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
                "VALUES (@ts,@user,N'contract',@id,N'update',@details,@contract,NULL)", conn, tx))
            {
                log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
                log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
                log.Parameters.AddWithValue("@id", contractId);
                log.Parameters.AddWithValue("@details",
                    $"СМР по позициям, наценка {percent.ToString("0.##", CultureInfo.InvariantCulture)}% ({changed} строк)");
                log.Parameters.AddWithValue("@contract", contractId);
                log.ExecuteNonQuery();
            }
    }

    // Explicit, already validated rows, all in the caller's original transaction.
    // The SQL-native float values are still calculated by the existing callers;
    // never replace Python-compatible rounding with SQL arithmetic.
    internal static void ApplySmrMarkupBatch(SqlConnection conn, SqlTransaction tx,
        int contractId, IReadOnlyList<(long Id, decimal Amount)> rows)
    {
        if (rows.Count is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(rows));
        using var update = new SqlCommand { Connection = conn, Transaction = tx };
        update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        var values = new string[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            var suffix = i.ToString(CultureInfo.InvariantCulture);
            var id = "@id" + suffix;
            var amount = "@v" + suffix;
            update.Parameters.Add(id, SqlDbType.BigInt).Value = rows[i].Id;
            update.Parameters.Add(amount, SqlDbType.Float).Value = (double)rows[i].Amount;
            values[i] = "(" + id + "," + amount + ")";
        }
        var source = " JOIN (VALUES " + string.Join(",", values) + ") AS v(id,amount)";
        update.CommandText = "UPDATE p SET work_sell=v.amount FROM dbo.positions p" + source +
            " ON v.id=p.id JOIN dbo.systems sy ON sy.id=p.system_id" +
            " WHERE sy.contract_id=@contract AND p.parent_id IS NULL AND p.out_of_kp=0";
        if (SqlDmlCount.Execute(update) != rows.Count)
            throw new DBConcurrencyException("Не все строки СМР принадлежат договору или доступны. Операция отменена.");
    }

    /// <summary>
    /// «СМР в смету по системам…» (cost_summary_view._transfer_smr): розница СМР
    /// по позициям каждой системы заменяет smr_amount, режим СМР → «systems»;
    /// заблокировано при замке и при расчёте по этапам. Возвращает (систем, сумма).
    /// </summary>
    public static (int Systems, decimal Total) TransferSmrToSystems(
        string connectionString, int contractId, string expectedRevision)
    {
        var result = TransferSmrToSystemsWithRevision(connectionString, contractId, expectedRevision);
        return (result.Systems, result.Total);
    }

    /// <summary>
    /// Compatibility wrapper: older callers keep the original exception contract for no-op cases.
    /// The WPF route uses TransferSmrToSystemsWithOutcome to show Python-equivalent status messages.
    /// </summary>
    public static (int Systems, decimal Total, string Revision) TransferSmrToSystemsWithRevision(
        string connectionString, int contractId, string expectedRevision)
    {
        var result = TransferSmrToSystemsWithOutcome(connectionString, contractId, expectedRevision);
        if (!result.Changed) throw new InvalidOperationException(result.Message);
        return (result.Systems, result.Total, result.Revision);
    }

    public static CostSummarySmrTransferOutcome TransferSmrToSystemsWithOutcome(
        string connectionString, int contractId, string expectedRevision, CellWriteBaseline? documentBaseline = null)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) throw new InvalidOperationException("Отсутствует meta.rev.");
        var documentBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId,
            expectedRevision, rev, documentBaseline);

        CostSummarySmrTransferOutcome NoChange(string message) =>
            new(false, 0, 0m, rev, message)
            {
                WriteReceipt = new SqlServerDatabase.SaveResult(true, null, rev)
                {
                    CellBefore = documentBefore?.Snapshot, CellAfter = documentBefore?.Snapshot,
                    CellBaseline = documentBefore, CommittedDocumentBaseline = documentBefore,
                    MergedConcurrentChanges = expectedRevision != rev
                }
            };

        bool locked; int? stageOf; string smrMode;
        using (var read = new SqlCommand(
            "SELECT c.locked, c.stage_of, c.smr_mode FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id WHERE c.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("Документ не найден.");
            locked = SqlFlag.Read(r, 0);
            stageOf = r.IsDBNull(1) ? null : SqlInteger.ReadInt32(r, 1);
            smrMode = r.IsDBNull(2) ? "sum" : r.GetString(2);
        }
        if (locked)
            return NoChange("СМР сметы заблокирован или рассчитывается по этапам");

        bool fromStages;
        using (var stages = new SqlCommand(
            "SELECT TOP(1) 1 FROM dbo.contracts WHERE stage_of=@id AND stage_sum IS NOT NULL " +
            "AND ISNULL(stage_rest,0)=0", conn, tx))
        {
            stages.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            fromStages = stages.ExecuteScalar() is not null;
        }
        if (stageOf is null && fromStages)
            return NoChange("СМР сметы заблокирован или рассчитывается по этапам");

        var amounts = SqlSystemSmrTransfer.Read(conn, tx, contractId);
        if (amounts.Count == 0)
            return NoChange("В «Сводной» нет рассчитанных цен СМР для переноса");

        // Preserve the legacy no-op comparison (including its NULL sentinel).
        if (smrMode == "systems" && amounts.All(SqlSystemSmrTransfer.LegacyUnchanged))
            return NoChange("Суммы СМР в смете уже совпадают со «Сводной»");

        _ = SqlSystemSmrTransfer.Apply(conn, tx, contractId, amounts.Select(a =>
            new SqlSystemSmrTransfer.Change(a.Id, a.Original, SqlWriteValue.From((double)a.Amount))).ToArray(),
            retainReceipt: false);
        using (var mode = new SqlCommand(
            "UPDATE dbo.contracts SET smr_mode=N'systems' WHERE id=@id", conn, tx))
        {
            mode.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            if (SqlDmlCount.Execute(mode) != 1)
                throw new DBConcurrencyException("Документ изменился при переносе СМР.");
        }
        var total = decimal.Round(amounts.Sum(a => a.Amount), 2);
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'contract',@id,N'update',@details,@contract,NULL)", conn, tx))
        {
            log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
            log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            log.Parameters.AddWithValue("@id", contractId);
            log.Parameters.AddWithValue("@details",
                $"СМР из «Сводной» по системам ({amounts.Count}): {Money.Format(total)} ₽");
            log.Parameters.AddWithValue("@contract", contractId);
            log.ExecuteNonQuery();
        }
        var committedRevision = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, contractId, expectedRevision, rev, committedRevision, documentBefore);
        tx.Commit();
        return new(true, amounts.Count, total, committedRevision,
            $"СМР перенесены в смету: {amounts.Count} систем.") { WriteReceipt = receipt };
    }

    /// <summary>
    /// Поставщик строки сводной (procurement.set_proc, supplier=: строка закупки
    /// создаётся при отсутствии; журнал procurement/update; источник «закуп»).
    /// </summary>
    public static void SetSupplier(string connectionString, int contractId, long positionId,
        string supplierName, string expectedRevision) =>
        _ = SetSupplierWithRevision(connectionString, contractId, positionId, supplierName, expectedRevision);

    public static string SetSupplierWithRevision(string connectionString, int contractId, long positionId,
        string supplierName, string expectedRevision)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
        if (!SummaryDocumentWritable(conn, tx, contractId, "supplier"))
            throw new InvalidOperationException("Документ архивирован, является расчётным остатком или не найден.");
        using (var scope = new SqlCommand(
            "SELECT TOP(1) 1 FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE p.id=@id AND sy.contract_id=@contract AND p.parent_id IS NULL " +
            "AND ISNULL(p.out_of_kp,0)=0", conn, tx))
        {
            scope.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
            scope.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            if (scope.ExecuteScalar() is null)
                throw new InvalidOperationException("Позиция не принадлежит договору или недоступна.");
        }
        long? supplierId = null;
        supplierName = supplierName.Trim();
        if (supplierName.Length > 255) throw new ArgumentException("Слишком длинное имя поставщика.");
        if (supplierName.Length != 0)
        using (var find = new SqlCommand(
            "SELECT TOP(1) id FROM dbo.suppliers WITH (UPDLOCK,HOLDLOCK) WHERE name=@name", conn, tx))
        {
            find.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = supplierName;
            var value = find.ExecuteScalar();
            if (value is not null and not DBNull) supplierId = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        if (supplierId is null && supplierName.Trim().Length > 0)
        {
            using var create = new SqlCommand(
                "INSERT dbo.suppliers (name, note) OUTPUT INSERTED.id VALUES (@name, N'')", conn, tx);
            create.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = supplierName;
            supplierId = SqlInteger.RequireInt64(create.ExecuteScalar());
        }

        long? procurementId = null;
        var unchanged = false;
        using (var find = new SqlCommand(
            "SELECT id, supplier_id FROM dbo.procurement WHERE position_id=@id", conn, tx))
        {
            find.Parameters.AddWithValue("@id", positionId);
            using var r = find.ExecuteReader();
            if (r.Read())
            {
                procurementId = SqlInteger.ReadInt64(r, 0);
                var currentSupplier = r.IsDBNull(1) ? (long?)null : SqlInteger.ReadInt64(r, 1);
                unchanged = currentSupplier == supplierId;
                if (r.Read()) throw new DBConcurrencyException("Дублирующиеся строки закупки; изменение отменено.");
            }
        }
        if (unchanged)
        {
            tx.Commit(); // reader disposed before COMMIT
            return expectedRevision;
        }
        if (procurementId is null)
        {
            using var create = new SqlCommand(
                "INSERT dbo.procurement (position_id,supplier_id,source,stage,order_ref,invoice_ref," +
                "responsible,replacement,direct_to_site,note,buy_name,updated_at,updated_by) " +
                "SELECT id,@supplier,N'buy',N'plan',N'',N'',N'',N'',0,N'',name,SYSDATETIME(),@user " +
                "FROM dbo.positions WHERE id=@id", conn, tx);
            create.Parameters.AddWithValue("@supplier", supplierId is null ? DBNull.Value : supplierId.Value);
            create.Parameters.AddWithValue("@id", positionId);
            create.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            create.ExecuteNonQuery();
        }
        else
        {
            using var update = new SqlCommand(
                "UPDATE dbo.procurement SET supplier_id=@supplier, updated_at=SYSDATETIME(), " +
                "updated_by=@user WHERE id=@id", conn, tx);
            update.Parameters.AddWithValue("@supplier", supplierId is null ? DBNull.Value : supplierId.Value);
            update.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            update.Parameters.AddWithValue("@id", procurementId.Value);
            update.ExecuteNonQuery();
        }
        LogSupplierAssignment(conn, tx, positionId, supplierName);
        var committedRevision = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return committedRevision;
    }

    internal static void LogSupplierAssignments(SqlConnection conn, SqlTransaction tx, long[] positions, string supplierName) =>
        LogSupplierAssignmentChanges(conn, tx, positions.Select(id => (id, supplierName)).ToArray());

    internal static void LogSupplierAssignmentChanges(SqlConnection conn, SqlTransaction tx,
        (long Position, string SupplierName)[] changes)
    {
        if (changes.Length is < 1 or > SqlProcurementFieldCommand.MaxPositions)
            throw new ArgumentOutOfRangeException(nameof(changes));
        var values = string.Join(",", Enumerable.Range(0, changes.Length).Select(i => $"(@position{i},@details{i})"));
        using var log = new SqlCommand("""
            INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details)
            SELECT @ts,@user,N'procurement',selected.id,N'update',selected.details FROM (VALUES
            """ + " " + values + ") AS selected(id,details);", conn, tx);
        for (var i = 0; i < changes.Length; i++)
        {
            log.Parameters.Add($"@position{i}", SqlDbType.BigInt).Value = changes[i].Position;
            log.Parameters.Add($"@details{i}", SqlDbType.NVarChar, -1).Value = $"поставщик → {changes[i].SupplierName.Trim()}";
        }
        log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = ChangeLog.CurrentUser;
        log.ExecuteNonQuery();
    }

    internal static void LogSupplierAssignment(SqlConnection conn, SqlTransaction tx, long positionId, string supplierName) =>
        LogSupplierAssignments(conn, tx, [positionId], supplierName);
}
