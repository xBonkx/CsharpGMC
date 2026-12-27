using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostSummary
{
    // These writers touch one top-level cost row and its procurement entry.
    // Customer price, quantity, name, unit, transport, group and structure
    // writes can affect stages/areas/other rows and keep the full readback.
    public static bool SupportsCostRowDelta(string field) =>
        field is "supplier" or "purchase_price" or "work_cost" or "work_sell";

    public static bool CanPatchCostRow(CostSummaryRow previous, CostSummaryRow observed, string field)
    {
        if (field == "supplier") return CanPatchPlanningRow(previous, observed, SqlPositionFeedFields.Supplier);
        return SupportsCostRowDelta(field) && CanPatchPlanningRow(previous, observed, SqlPositionFeedProjection.GroupFor(field));
    }

    internal static IReadOnlyList<CostSummaryRow> OwnFinancialRows(IReadOnlyList<CostSummaryRow> rows,
        CancellationToken token) => CostRowPreview.OwnIndexedSnapshot(rows, PreviewRowId, token);

    // Only independent planning and existing procurement columns are allowed in the
    // complete financial view. Normalize their display effects together,
    // preserving every other observed field (including component subtotal).
    internal static bool CanPatchPlanningRow(CostSummaryRow previous, CostSummaryRow observed,
        SqlPositionFeedFields fields,(long? Before,long? After)? procurementTransition=null)
    {
        if(procurementTransition is {} transition && ((fields & SqlPositionFeedFields.Supplier)==0 ||
            !previous.ProcurementIdentityKnown || !observed.ProcurementIdentityKnown ||
            previous.NativeProcurementId!=transition.Before || observed.NativeProcurementId!=transition.After ||
            transition.Before==transition.After || transition.Before.HasValue==transition.After.HasValue ||
            transition.Before is <=0 || transition.After is <=0 || previous.Fact || observed.Fact ||
            previous.FactPrice is not null || observed.FactPrice is not null || previous.Work || observed.Work ||
            previous.NativeComponents!=NativeSummaryComponents.Empty || observed.NativeComponents!=NativeSummaryComponents.Empty ||
            previous.NativeReadValues is null || observed.NativeReadValues is null ||
            previous.NativeCostValues is not {SupplierKnown:true} || observed.NativeCostValues is not {SupplierKnown:true}))return false;
        if (fields == 0 || (fields & ~(SqlNoteFeedView.FinancialProjectionFields | SqlNoteFeedView.FinancialClientFields)) != 0) return false;
        // A rounded-equal row can have a different native qty/price. Reuse
        // the same operand-mask proof as the exact client basis; a missing
        // witness on only one side or an unaddressed bit change requires a
        // full read. Two legacy/synthetic rows retain their display contract.
        var priorNative=previous.NativeReadValues;
        var currentNative=observed.NativeReadValues;
        if(priorNative is {} old ? currentNative is not {} current || !old.UnchangedOutside(current,fields) :
            currentNative.HasValue)return false;
        // Component membership/order and all native cost operands are
        // outside every supported root field mask, not just their subtotal.
        var priorComponents=previous.NativeComponents;
        var currentComponents=observed.NativeComponents;
        if(priorComponents!=currentComponents || priorComponents is { Complete:false }) return false;
        var priorCosts=previous.NativeCostValues;
        var currentCosts=observed.NativeCostValues;
        if(priorCosts is {} oldCosts ? currentCosts is not {} newCosts || !oldCosts.UnchangedOutside(newCosts,fields) :
            currentCosts.HasValue)return false;
        var purchase = (fields & SqlPositionFeedFields.PurchasePrice) != 0;
        var fact = (fields & SqlPositionFeedFields.FactCost) != 0;
        var supplier = (fields & SqlPositionFeedFields.Supplier) != 0;
        // A selected native procurement can change its addressed supplier ID.
        // The same native ID cannot explain a new catalog label, nor may an
        // existing procurement borrow a missing supplier identity witness.
        if (supplier && previous.ProcurementIdentityKnown && priorCosts is {} oldSupplier && currentCosts is {} newSupplier &&
            (!oldSupplier.SupplierKnown || !newSupplier.SupplierKnown ||
             oldSupplier.SupplierId==newSupplier.SupplierId && previous.Supplier!=observed.Supplier)) return false;
        var workCost = (fields & SqlPositionFeedFields.WorkCost) != 0;
        var workSell = (fields & SqlPositionFeedFields.WorkSell) != 0;
        var qty = (fields & SqlPositionFeedFields.Quantity) != 0;
        var price = (fields & SqlPositionFeedFields.SalePrice) != 0;
        // One immutable copy for the union of allowed effects, not one per field.
        var normalized = observed with
        {
            Plan = purchase ? previous.Plan : observed.Plan,
            UCost = purchase || fact ? previous.UCost : observed.UCost,
            MCost = purchase || fact || qty ? previous.MCost : observed.MCost,
            NoCost = purchase || fact || qty || price ? previous.NoCost : observed.NoCost,
            FactPrice = fact ? previous.FactPrice : observed.FactPrice,
            Fact = fact ? previous.Fact : observed.Fact,
            Supplier = supplier ? previous.Supplier : observed.Supplier,
            NativeProcurementId=procurementTransition is null ? observed.NativeProcurementId : previous.NativeProcurementId,
            UWcost = workCost ? previous.UWcost : observed.UWcost,
            WCost = workCost || qty ? previous.WCost : observed.WCost,
            NowCost = workCost ? previous.NowCost : observed.NowCost,
            MarkupCostOverride = workCost ? previous.MarkupCostOverride : observed.MarkupCostOverride,
            UWsell = workSell ? previous.UWsell : observed.UWsell,
            WSell = workSell || qty ? previous.WSell : observed.WSell,
            NowSell = workSell ? previous.NowSell : observed.NowSell,
            Qty = qty ? previous.Qty : observed.Qty,
            MSell = qty || price ? previous.MSell : observed.MSell,
            UPrice = price ? previous.UPrice : observed.UPrice,
            NoPrice = price ? previous.NoPrice : observed.NoPrice
        };
        // work_price is used by authoritative contract Totals, not this row's
        // planning work_sell or work_cost. No extra row effect is permitted.
        return normalized == previous;
    }

    // Shared exact selected preimage for addressed Summary lanes. Use the
    // existing immutable ID index when available, otherwise one full scan.
    // Never let a duplicate or missing physical source authorize a patch.
    internal static IReadOnlyDictionary<long,CostSummaryRow>? SelectUniqueSummaryRows(CostSummaryData data,
        IReadOnlySet<long> ids,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rows=new Dictionary<long,CostSummaryRow>(ids.Count);
        foreach(var row in CostRowPreview.IndexedCandidatesOrAll(data.Rows,ids,PreviewRowId))
        {
            token.ThrowIfCancellationRequested();
            if(ids.Contains(row.Id) && !rows.TryAdd(row.Id,row))return null;
        }
        return rows.Count==ids.Count?rows:null;
    }

    // The existing planning readback owns actual selected SQL rows, not a
    // display clone. A work receipt can change exactly one native operand;
    // missing raw cost or component proof is not equivalent to a zero value.
    internal static bool MatchesNativeSummaryWork(CostSummaryRow row,SqlWriteAppliedChange change,bool before,bool allowWorkNamed=false) =>
        change.Target.Entity==SqlWriteEntity.Position && change.Target.Id==row.Id &&
        change.Target.Field is ("work_cost" or "work_sell") &&
        (allowWorkNamed || !row.Work) &&
        row is {ProcurementIdentityKnown:true,Kids:false,NativeComponents:{Complete:true,Count:0},
            NativeCostValues:{SupplierKnown:true} native,NativeReadValues:not null} &&
        native.MatchesBefore(change.Target.Field,before?change.Before:change.After);

    internal static CostSummaryData? TryPatchPlanningRows(CostSummaryData baseline,
        IReadOnlyDictionary<long, SqlPositionFeedFields> fields, IReadOnlyList<CostSummaryRow> observed,
        out int missingCostDelta, CancellationToken token = default,
        IReadOnlyDictionary<long,(long? Before,long? After)>? procurementTransitions=null)
    {
        token.ThrowIfCancellationRequested();
        missingCostDelta = 0;
        if(procurementTransitions is not null && procurementTransitions.Keys.Any(id=>!fields.ContainsKey(id)))return null;
        if (fields.Count != observed.Count || fields.Count > SqlNoteWriteBaseline.MaxRefreshPositions)
            return null;
        if (fields.Count == 0) return baseline;
        var byId = new Dictionary<long, CostSummaryRow>(observed.Count);
        foreach (var row in observed)
        {
            token.ThrowIfCancellationRequested();
            if (!fields.ContainsKey(row.Id) || !byId.TryAdd(row.Id, row)) return null;
        }
        var targets = fields.Keys.ToHashSet();
        var valid = true;
        var delta = 0;
        var next = MapSummaryPreview(baseline, targets, previous =>
        {
            token.ThrowIfCancellationRequested();
            // The private dictionary is also the outstanding membership proof.
            // Removing once detects repeated baseline IDs without a second set.
            (long? Before,long? After)? transition=null;
            if(procurementTransitions is not null && procurementTransitions.TryGetValue(previous.Id,out var change))transition=change;
            if (!byId.Remove(previous.Id, out var row) || !CanPatchPlanningRow(previous, row, fields[previous.Id],transition))
            {
                valid = false;
                return previous;
            }
            delta += (row.NoCost ? 1 : 0) - (previous.NoCost ? 1 : 0);
            // The common row buffer already understands native evidence.
            // Do not discard an addressed raw change before it sees the row.
            return row == previous && row.SameNativeInputs(previous) ? previous : row;
        });
        if (!valid || byId.Count != 0) return null;
        missingCostDelta = delta;
        return next;
    }

    /// <summary>Caller supplies the pre-write confirmed summary and the exact
    /// successful receipt revision. Any unexpected field, identity, missing row
    /// or revision requires full readback, never a guessed local monetary patch.</summary>
    public static CostSummaryData? ReadChangedCostRow(SqlConnection conn, int contractId, CostSummaryData baseline,
        long positionId, string field, string committedRevision, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (contractId <= 0 || positionId <= 0 || !SupportsCostRowDelta(field) ||
            string.IsNullOrWhiteSpace(committedRevision) ||
            !CostSummaryOrigin.Matches(baseline, conn, contractId)) return null;
        if (!CostRowPreview.TryGetUniqueById(baseline.Rows, positionId, PreviewRowId, out var previous, token) ||
            previous is null) return null;
        string Revision() => SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult();
        if (Revision() != committedRevision) return null;
        using var timing = StartupTrace.Measure("cost_targeted_row_readback");
        var observed = ReadSelectedCostRowsCore(conn, null, contractId, [positionId], token)?.Single();
        if (observed is null || Revision() != committedRevision || !CanPatchCostRow(previous, observed, field)) return null;
        token.ThrowIfCancellationRequested();
        // Preserve the same immutable row buffer and direct predecessor proof
        // used by previews. Do not copy all rows before SQL validation.
        return MapSummaryPreview(baseline, new HashSet<long> { positionId }, _ => observed);
    }

    /// <summary>Selected top-level cost rows and their component costs in one
    /// caller-owned Snapshot. No document totals or publication permission.
    /// Missing/ambiguous targets fail as a whole; request order is preserved.</summary>
    public static IReadOnlyList<CostSummaryRow> ReadSelectedCostRows(SqlConnection conn, SqlTransaction tx,
        long contractId, IEnumerable<long> positionIds, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var ids = ValidateCostRowSelection(contractId, positionIds);
        return ReadSelectedCostRowsCore(conn, tx, contractId, ids, token) ??
            throw new SqlWriteDependencyException("Selected financial row is missing, ambiguous or exceeds the component budget.");
    }

    public static Task<IReadOnlyList<CostSummaryRow>> ReadSelectedCostRowsAsync(string connectionString,
        long contractId, IEnumerable<long> positionIds, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var ids = ValidateCostRowSelection(contractId, positionIds);
        return SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) =>
            ReadSelectedCostRowsCore(conn, tx, contractId, ids, ct) ??
                throw new SqlWriteDependencyException("Selected financial row is missing, ambiguous or exceeds the component budget."), token);
    }

    internal static long[] ValidateCostRowSelection(long contractId, IEnumerable<long> positionIds)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        ArgumentNullException.ThrowIfNull(positionIds);
        var ids = positionIds.Take(SqlNoteWriteBaseline.MaxRefreshPositions + 1).ToArray();
        if (ids.Length is < 1 or > SqlNoteWriteBaseline.MaxRefreshPositions ||
            ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("One to 256 distinct top-level cost positions required.", nameof(positionIds));
        return ids;
    }

    // Work and existing-procurement receipts already proved native leaf preimages.
    // Re-prove every physical child absent in this Snapshot, even outside KP.
    private const string ChildlessRootTail=" AND NOT EXISTS " +
        "(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)" + SummaryPositionsOrderSql + ";";
    internal const string SingleWorkLeafSql=FinancialPositionsSelectSql + " AND p.id=@position0 AND pr.id IS NULL" + ChildlessRootTail;

    internal static bool IsSingleWorkLeaf(CostSummaryRow prior,long id) =>
        prior.Id==id && prior is {Work:false,Kids:false,Fact:false,ProcurementIdentityKnown:true,
            NativeProcurementId:null,NativeSaleValues:not null,NativeCostValues:{SupplierKnown:true,SupplierId:null}} &&
        prior.NativeComponents==NativeSummaryComponents.Empty;

    internal static IReadOnlyList<CostSummaryRow> ReadFinancialRootRows(SqlConnection conn, SqlTransaction tx,
        SqlNoteFeedView view, IEnumerable<long> positionIds, CancellationToken token,
        Dictionary<long, Totals.ClientRow>? clientRows = null, bool roundClientRows = false,PlainProbeExclusions? saleProbe=null,
        Dictionary<long,SummarySupplierWitness>? supplierWitnesses=null,CostSummaryRow? singleWorkLeaf=null,bool existingProcurementLeaves=false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var ids = ValidateCostRowSelection(view.ContractId, positionIds);
        if (view.FinancialRows is null || existingProcurementLeaves && view.FinancialRows.Count!=ids.Length ||
            ids.Any(id => !view.FinancialRows.Contains(id)))
            throw new SqlWriteDependencyException("Financial root membership changed.");
        if (clientRows is not null && (!view.FinancialClientAmounts || view.FinancialProcurementsByRow is null || clientRows.Count != 0))
            throw new ArgumentException("Fresh client evidence requires exact client projection.", nameof(clientRows));
        if((supplierWitnesses is not null || existingProcurementLeaves) &&
            (supplierWitnesses is {Count:>0} || clientRows is not null || saleProbe is not null ||
             view.FinancialProcurementsByRow is not {} procurements || procurements.Count!=ids.Length ||
             ids.Any(id=>!procurements.TryGetValue(id,out var key) || key<=0)))
            throw new ArgumentException("Exact positive selected procurement roots required.");
        if(saleProbe is not null)
        {
            if(view.FinancialProcurementsByRow is null || clientRows is not null)throw new ArgumentException("Exact selected native sale projection required.");
            saleProbe.Begin(tx,checked((int)view.ContractId));
        }
        if(singleWorkLeaf is not null && (ids.Length!=1 || !IsSingleWorkLeaf(singleWorkLeaf,ids[0]) ||
            view.FinancialProcurementsByRow is not {Count:0} || clientRows is not null || saleProbe is not null || supplierWitnesses is not null))
            throw new SqlWriteDependencyException("Ordinary native work leaf required.");
        return ReadSelectedCostRowsCore(conn, tx, view.ContractId, ids, token, view.FinancialProcurementsByRow, clientRows, roundClientRows,saleProbe,supplierWitnesses,singleWorkLeaf is not null || existingProcurementLeaves) ??
            throw new SqlWriteDependencyException("Financial row or procurement identity changed.");
    }

    // Same root mapper, component rounding and finalizer as the full Summary.
    // Both result sets are scoped by the same typed IDs; no per-row SQL loop.
    // Legacy caller keeps its pre/post revision fence; new caller owns Snapshot.
    private static IReadOnlyList<CostSummaryRow>? ReadSelectedCostRowsCore(SqlConnection conn, SqlTransaction? tx,
        long contractId, long[] ids, CancellationToken token,
        IReadOnlyDictionary<long, long>? procurementsByRow = null,
        Dictionary<long, Totals.ClientRow>? clientRows = null, bool roundClientRows = false,PlainProbeExclusions? saleProbe=null,
        Dictionary<long,SummarySupplierWitness>? supplierWitnesses=null,bool leavesOnly=false)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        var parameters = new string[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            parameters[i] = "@position" + i.ToString(CultureInfo.InvariantCulture);
            cmd.Parameters.Add(parameters[i], SqlDbType.BigInt).Value = ids[i];
        }
        var selection = "(" + string.Join(",", parameters) + ")";
        var rootSql = supplierWitnesses is not null ? SupplierPositionsSelectSql : clientRows is not null ? SummaryPositionColumns + ", pr.id, p.work_price, pr.supplier_id" + SummaryPositionFromSql :
            procurementsByRow is null ? SummaryPositionsSelectSql : saleProbe is not null ?
                SummaryPositionColumns+", pr.id, pr.supplier_id"+SummaryLiteralSaleNoAreaSql+SummaryPositionFromSql : FinancialPositionsSelectSql;
        var selectedRootSql=rootSql+" AND p.id IN "+selection;
        // Keep every procurement join visible to the original ID/duplicate checks.
        // A newly attached child removes a selected root, invalidating the entire packet.
        cmd.CommandText = leavesOnly ? (procurementsByRow!.Count==0 ? SingleWorkLeafSql : selectedRootSql+ChildlessRootTail) :
            selectedRootSql + SummaryPositionsOrderSql + ";" +
            (procurementsByRow is null ? SummaryComponentsSelectSql : NativeSummaryComponentsSelectSql) +
            " AND p.parent_id IN " + selection + SummaryComponentsOrderSql + ";";
        var rows = new Dictionary<long, CostSummaryRow>(ids.Length);
        var expected = ids.ToHashSet();
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        // The new scoped Snapshot reader also obeys the existing text budget.
        // Leave the legacy single-row readback's accepted text domain unchanged.
        var budget = tx is null ? null : new SqlFeedProjectionBudget();
        var selectedSuppliers=supplierWitnesses is null?null:new Dictionary<long,SummarySupplierWitness>(ids.Length);
        var supplierBudget=selectedSuppliers is null?null:new SqlFeedProjectionBudget();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (budget is not null)
            {
                budget.Charge(reader, 2);
                budget.Charge(reader, 3);
                budget.Charge(reader, 12);
                budget.Charge(reader, 14);
                budget.Charge(reader, 15);
            }
            var row = MapSummaryPosition(reader,saleProbe,saleOperands:saleProbe is not null,
                supplierIdOrdinal: clientRows is not null ? 18 : procurementsByRow is not null ? 17 : -1);
            PlainProbeExclusions.ObserveCandidate(row,saleProbe);
            if (!expected.Contains(row.Id) || !rows.TryAdd(row.Id, row)) return null;
            if(selectedSuppliers is not null && !CaptureExistingSupplierWitness(reader,row,selectedSuppliers,supplierBudget!))return null;
            if (procurementsByRow is not null)
            {
                var hasExpected = procurementsByRow.TryGetValue(row.Id, out var procurementId);
                if (hasExpected != !reader.IsDBNull(16) ||
                    hasExpected && SqlInteger.ReadInt64(reader, 16) != procurementId)
                    return null;
            }
            if (clientRows is not null)
            {
                var workPrice = reader.IsDBNull(17) ? 0m :
                    Money.FromDouble(Convert.ToDouble(reader.GetValue(17), CultureInfo.InvariantCulture));
                if (!clientRows.TryAdd(row.Id, new Totals.ClientRow(row.Id, checked((int)row.SystemId),
                    row.Qty, row.UPrice, workPrice)
                    { Native=Totals.NativeClientValues.Read(reader.GetValue(4),reader.GetValue(5),reader.GetValue(17)) })) return null;
            }
        }
        if (rows.Count != ids.Length || (!leavesOnly && !reader.NextResult())) return null;
        var components = 0;
        var componentCosts = new SummaryComponentCosts(procurementsByRow is not null);
        while (!leavesOnly && reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (++components > SummaryComponentCosts.MaxNativeComponents || reader.IsDBNull(0)) return null;
            var parentId = SqlInteger.ReadInt64(reader, 0);
            if (!rows.ContainsKey(parentId)) return null;
            componentCosts.ObserveNative(reader,parentId);
            if (!reader.IsDBNull(5) && Convert.ToBoolean(reader.GetValue(5), CultureInfo.InvariantCulture))
                continue; // global outside-estimate extra does not belong to this root
            var cost = CostOf(reader, 6, 4);
            if (cost is null) continue;
            var qty = reader.IsDBNull(2) ? 0m :
                Money.FromDouble(Convert.ToDouble(reader.GetValue(2), CultureInfo.InvariantCulture));
            componentCosts.Add(parentId, qty, cost.Value);
        }
        if (reader.NextResult()) return null;
        token.ThrowIfCancellationRequested();
        var result=Array.AsReadOnly(ids.Select(id => FinalizeRow(rows[id], componentCosts.For(id), roundClientRows)
            .CaptureNativeComponents(componentCosts.NativeFor(id,token))).ToArray());
        if(selectedSuppliers is not null)
        {
            if(selectedSuppliers.Count!=ids.Length || result.Any(row=>!selectedSuppliers.TryGetValue(row.Id,out var witness) ||
                !witness.MatchesPublishedRow(row)))return null;
            foreach(var pair in selectedSuppliers)supplierWitnesses!.Add(pair.Key,pair.Value);
        }
        return result;
    }
    // A native invoice-fact receipt already proved the reviewed material
    // supplier eligibility on this same selected physical root and Snapshot:
    // the fact reader uses the supplier template with the derived branch
    // removed. Keep that owner/lock/role proof distinct from this packet's
    // full retained directory+source witness. The former Supplier reader's
    // exact identity/text budget is still charged across ALL selected roots.
    internal static bool MatchesSelectedSummaryFactSupplier(SummarySupplierWitness expected,SummarySupplierWitness observed,
        CostSummaryRow row,SqlProcurementFieldOriginal actual,SqlSectionIdentity owner,SqlFeedProjectionBudget budget)
    {
        if(owner is not {Schema32Fixture:true,Kind:"kp",Locked:false,CompanyId:null,StageOf:null,AgreementId:null,BaseContractId:null} ||
            owner.ProtocolEpoch!=actual.ProtocolEpoch || owner.ContractId!=actual.ContractId || owner.ObjectId!=actual.Identity.ObjectId ||
            !actual.Identity.Form.MatchesNative(owner.Form) || expected!=observed || observed.SupplierId is <=0 ||
            (observed.SupplierId is null)!=(observed.SupplierName is null) || observed.Source is null ||
            !SqlWriteValue.From(expected.NativeInvoiceFact).Equals(SqlWriteValue.From(observed.NativeInvoiceFact)) ||
            !observed.MatchesFact(actual,owner.ProtocolEpoch,owner.ContractId,row.Id) || !observed.MatchesPublishedRow(row))return false;
        budget.ChargeIdentity(actual.Identity);
        budget.Charge(observed.Source.Length);
        if(observed.SupplierName is not null)budget.Charge(observed.SupplierName.Length);
        if(actual.DocumentLockedBy is not null)budget.Charge(actual.DocumentLockedBy.Length);
        return true;
    }
}
