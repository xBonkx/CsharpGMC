using System.Globalization;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostSummary
{
    // Called only for complete, admitted Summary postimages over the same completed
    // checkpoint as the estimate. A display-only calculation, never receipt evidence.
    internal static ContractTotals? PreviewContract(EstimateDocument estimate, CostSummaryData source,
        IEnumerable<IReadOnlyList<SqlWriteChange>> operations, CancellationToken token, SqlWritePreparedCommand? rootWriter = null,
        IReadOnlyList<SqlWritePreparedCommand>? fifo = null, Action<EstimateDocument>? share = null,
        SqlEstimateIdentityCommand.ConfirmedTextNumberProjection? detachedTextOwner=null)
    {
        token.ThrowIfCancellationRequested();
        if (source.DocumentTotals != estimate.Totals || source.SmrContract != estimate.Totals.Smr ||
            source.RowRounding is { } rounding && (estimate.RowRounding!=rounding || source.RoundClientRows!=rounding.Effective)) return null;
        return PreviewContractInputs(estimate, operations, token, rootWriter: rootWriter, summary: source, fifo: fifo, share: share,detachedTextOwner:detachedTextOwner);
    }

    // Materials has no independent document-total field. Its caller has matched the
    // complete batch postimages to the original rows and both feed checkpoints.
    internal static ContractTotals? PreviewMaterialsContract(EstimateDocument estimate, CostMaterialsData materials,
        IEnumerable<IReadOnlyList<SqlWriteChange>> operations, CancellationToken token,
        (int Child, int Parent)? directComponent = null, SqlWritePreparedCommand? rootWriter = null,
        IReadOnlyList<SqlWritePreparedCommand>? fifo = null, Action<EstimateDocument>? share = null,
        SqlEstimateIdentityCommand.ConfirmedTextNumberProjection? detachedTextOwner=null)
    {
        token.ThrowIfCancellationRequested();
        if (materials.Locked || materials.TransportAmount != estimate.Totals.Transport ||
            !materials.MatchesRowRounding(estimate) || detachedTextOwner is not null && directComponent is not null) return null;
        return directComponent is { } pair
            ? PreviewMaterialsComponentFamily(estimate, materials,
                operations.Select(op => new MaterialsComponentInput(pair.Child, pair.Parent, op)), token, share: share)
            : PreviewContractInputs(estimate, operations, token, materials, rootWriter, fifo: fifo, share: share,detachedTextOwner:detachedTextOwner);
    }

    internal readonly record struct MaterialsComponentInput(int Child, int Parent, IReadOnlyList<SqlWriteChange> Changes,
        SqlWritePreparedCommand? Writer = null);

    // Display is allowed to use the exact numeric result of a prepared formula;
    // composing FIFO commands still requires two absent formula keys.
    internal static (int Child, int Parent)? MaterialComponentOwner(SqlPurchasePriceKeyCommand number)
    {
        if (number is not { Field: SqlPositionNumericField.Quantity, HasDisplayedGroup: false,
                RequiresOwnedFormulaCreationJournalProof: true, ComponentPositionIds: [var child] } ||
            child is <= 0 or > int.MaxValue || number.Intent.AtomicGroupId is not null ||
            number.Intent.Changes.Count != 2 || number.FixtureNonce is null) return null;
        var parent = number.Intent.Expectations.SingleOrDefault(e =>
            e.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "parent_id"))?.Expected.Value;
        return parent is long owner && owner is > 0 and <= int.MaxValue && owner != child &&
            number.Intent.Changes.Any(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "qty")) &&
            number.Intent.Changes.Any(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "formula_qty"))
            ? ((int)child, (int)owner) : null;
    }

    internal static (int Child, int Parent)? LiteralMaterialComponent(SqlPurchasePriceKeyCommand number) =>
        MaterialComponentOwner(number) is { } pair &&
        number.Intent.Changes.Any(c => c.Target.Field == "qty" && c.Expected.Value is null or double &&
            c.Desired.Value is double && !c.Expected.Equals(c.Desired)) && number.Intent.Changes.Any(c =>
            c.Target.Field == "formula_qty" && c.Expected.Value is null && c.Desired.Value is null) ? pair : null;

    internal static bool IndependentMaterialComponents(SqlWritePreparedCommand a, SqlWritePreparedCommand b) =>
        IndependentMaterialFamilies([a,b]);

    internal static SqlWriteChange? LiteralRootPrice(SqlWritePreparedCommand cmd) =>
        cmd.Adapter is SqlPurchasePriceKeyCommand price && ReferenceEquals(price.Intent,cmd.Intent) ? LiteralRootPrice(price) : null;

    // A choice of the first plan writer only, never admission for a future edit.
    // It belongs to the exact published rows and native original, not WPF containers.
    internal sealed record MaterialPlanLeaf(CostMaterialsPosition Leaf, CostMaterialsPosition Parent, SqlScopedNumericCell Cell)
    {
        internal bool IsCurrent(long planId, IReadOnlyDictionary<long, CostMaterialsPosition> rows,
            IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> numbers, int contract, Guid epoch) =>
            planId != Leaf.Id && planId != Parent.Id && Cell.ContractId == contract && Cell.Identity.ProtocolEpoch == epoch &&
            rows.TryGetValue(Leaf.Id, out var leaf) && leaf == Leaf && leaf.SameNativeSaleInputs(Leaf) &&
            rows.TryGetValue(Parent.Id, out var parent) && parent == Parent && parent.SameNativeSaleInputs(Parent) &&
            numbers.TryGetValue((Leaf.Id, "qty"), out var original) && ReferenceEquals(original, Cell);
    }

    internal static MaterialPlanLeaf? FindMaterialPlanLeaf(CostMaterialsData data,
        IReadOnlyDictionary<long, CostMaterialsPosition> roots, IReadOnlySet<long> parents,
        IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> numbers, int contract, Guid epoch,
        CancellationToken token)
    {
        if (data.Locked) return null;
        foreach (var leaf in data.Positions)
        {
            token.ThrowIfCancellationRequested();
            if (leaf is not { ParentId: long id, Work: false, IsAreaSummary: false } || parents.Contains(leaf.Id) ||
                !roots.TryGetValue(id, out var root) || root.SystemId != leaf.SystemId || root.ParentId is not null ||
                root.Work || root.IsAreaSummary || !numbers.TryGetValue((leaf.Id, "qty"), out var cell) ||
                cell.Identity is not { ComponentNumeric: true, StageSourceId: null } source ||
                cell.Field != SqlPositionNumericField.Quantity || cell.FormulaEvidence.Value is not null ||
                source.ContractId != contract || source.ProtocolEpoch != epoch || source.PositionId != leaf.Id ||
                source.ParentId != id || source.SystemId != root.SystemId || !TryDecode(cell.Value.Value, out var qty) ||
                qty != leaf.Qty || leaf.NativeReadValues is {} raw && !raw.MatchesSaleBefore("qty",cell.Value) ||
                (source.Name.Value as string ?? "") != leaf.Name ||
                (source.Unit.Value as string ?? "") != leaf.Unit) continue;
            return new(leaf, root, cell);
        }
        return null;
    }

    // Already in an unsigned, fully owned Materials KP editor. Formulas/clears/no-ops
    // remain standalone; the native guard on a literal plan is frozen before admission.
    internal static SqlPurchasePriceKeyCommand ProtectMaterialPlanOrigin(SqlPurchasePriceKeyCommand price, CostMaterialsData hierarchy) =>
        !hierarchy.Locked && price.IsDirectMaterialsPurchasePrice && LiteralRootPrice(price) is not null
            ? price.WithUnsignedComponentPlan() : price;

    private static SqlWriteChange? LiteralRootPrice(SqlPurchasePriceKeyCommand price)
    {
        if (!price.IsIndependentLiteralPrice || price.HasDisplayedGroup ||
            (!price.IsDirectMaterialsSalePrice && !price.IsDirectMaterialsPurchasePrice) ||
            price.Intent.AtomicGroupId is not null || price.Intent.Changes.Count != 2 || price.ComponentPositionIds.Length != 0) return null;
        var column = SqlPositionNumericPolicy.Column(price.Field);
        var value = price.Intent.Changes.SingleOrDefault(c => c.Target.Entity == SqlWriteEntity.Position && c.Target.Field == column);
        return value is not null && value.Target.Id is > 0 and <= int.MaxValue && value.Desired.Value is double &&
            !value.Expected.Equals(value.Desired) && price.Intent.Changes.Any(c => c.Target ==
                new SqlWriteTarget(SqlWriteEntity.Position,value.Target.Id,SqlPositionNumericPolicy.FormulaTarget(price.Field)) &&
                c.Expected.Value is null && c.Desired.Value is null) ? value : null;
    }

    internal static bool IndependentMaterialComponentPrice(SqlWritePreparedCommand component, SqlWritePreparedCommand root)
    {
        return component.Adapter is SqlPurchasePriceKeyCommand child && ReferenceEquals(component.Intent,child.Intent) &&
            LiteralMaterialComponent(child) is { } pair && LiteralRootPrice(root) is { } price &&
            price.Target.Id != pair.Child && price.Target.Id != pair.Parent && DisjointMaterialScopes([component,root]);
    }

    internal static bool MatchesRootPriceSnapshot(SqlWritePreparedCommand writer, CostMaterialsPosition source,
        CostMaterialsPosition? painted = null)
    {
        if (source is not { ParentId: null, Fact: null, NativeProcurementId: null, IsAreaSummary: false, Work: false } ||
            LiteralRootPrice(writer) is not { } price || price.Target.Id != source.Id ||
            !TryDecode(price.Expected.Value,out var before) || !TryDecode(price.Desired.Value,out var after) ||
            !MatchesMaterialIdentity(writer,source) ||
            source.NativeReadValues is {} raw && !raw.MatchesSaleBefore(price.Target.Field,price.Expected)) return false;
        // A missing plan and a real zero can have different coverage and margin.
        return price.Target.Field == "purchase_price"
            ? source.Plan == (price.Expected.Value is null ? (decimal?)null : before) && (painted is null || painted == (source with { Plan = after }))
            : source.Price == before && (painted is null || painted == (source with { Price = after }));
    }

    internal static bool IndependentMaterialComponentSale(SqlWritePreparedCommand component, SqlWritePreparedCommand sale) =>
        sale.Adapter is SqlPurchasePriceKeyCommand { IsDirectMaterialsSalePrice: true } && IndependentMaterialComponentPrice(component,sale);
    internal static bool MatchesRootSaleSnapshot(SqlWritePreparedCommand writer, CostMaterialsPosition source, CostMaterialsPosition? painted = null) =>
        writer.Adapter is SqlPurchasePriceKeyCommand { IsDirectMaterialsSalePrice: true } && MatchesRootPriceSnapshot(writer,source,painted);

    // Verify one owner per family and no exclusive/shared or exclusive/exclusive
    // intersection across the entire FIFO prefix in one pass over its native scopes.
    internal static bool IndependentMaterialFamilies(IReadOnlyList<SqlWritePreparedCommand> commands)
    {
        if (commands.Count is < 2 or > SqlWriteQueueMode.MaxPendingCommands) return false;
        var ids = new HashSet<int>();
        foreach (var cmd in commands)
            if (cmd.Adapter is not SqlPurchasePriceKeyCommand n || !ReferenceEquals(cmd.Intent, n.Intent) ||
                LiteralMaterialComponent(n) is not { } pair || !ids.Add(pair.Child) || !ids.Add(pair.Parent)) return false;
        return DisjointMaterialScopes(commands);
    }

    private static bool DisjointMaterialScopes(IReadOnlyList<SqlWritePreparedCommand> commands, SqlWriteExpectation? commonOwner = null,
        SqlPurchasePriceKeyCommand[][]? provenCohorts=null)
    {
        var first = commands[0];
        var contract = commonOwner ?? first.Intent.Expectations.FirstOrDefault(e => e.Target.Entity == SqlWriteEntity.Contract &&
            e.Target.Field == "locked" && e.Expected.Value is false);
        if (contract is null) return false;
        var operations = new HashSet<Guid>();
        var footprint = new Dictionary<string, SqlWriteLockMode>(StringComparer.Ordinal);
        var cohorts=provenCohorts?.SelectMany((cohort,i)=>cohort.Select(w=>(w.Intent.OperationId,i))).ToDictionary(p=>p.OperationId,p=>p.i);
        var combined=new Dictionary<int,Dictionary<string,SqlWriteLockMode>>();
        foreach (var cmd in commands)
        {
            if (!operations.Add(cmd.Intent.OperationId) || cmd.FixtureNonce != first.FixtureNonce ||
                cmd.Intent.ClientSessionId != first.Intent.ClientSessionId || cmd.Intent.ProtocolEpoch != first.Intent.ProtocolEpoch ||
                !cmd.Intent.Expectations.Contains(contract)) return false;
            if(cohorts is not null)
            {
                // The caller has proved an exact serial cohort. Union its real
                // scopes before checking them against every distinct cohort.
                if(!cohorts.TryGetValue(cmd.Intent.OperationId,out var owner))return false;
                if(!combined.TryGetValue(owner,out var scopes))combined.Add(owner,scopes=new(StringComparer.Ordinal));
                foreach(var request in cmd.DomainScope.Requests)
                    if(!scopes.TryAdd(request.Key.Resource,request.Mode) && request.Mode==SqlWriteLockMode.Exclusive)
                        scopes[request.Key.Resource]=request.Mode;
            }
            else if(!Independent(cmd.DomainScope.Requests.Select(r=>(r.Key.Resource,r.Mode))))return false;
        }
        return combined.Values.All(scopes=>Independent(scopes.Select(p=>(p.Key,p.Value))));
        bool Independent(IEnumerable<(string Resource,SqlWriteLockMode Mode)> requests)
        {
            foreach(var (resource,mode) in requests)
                if(!footprint.TryAdd(resource,mode) &&
                    (mode==SqlWriteLockMode.Exclusive || footprint[resource]==SqlWriteLockMode.Exclusive))return false;
            return true;
        }
    }

    internal static bool MatchesComponentSnapshot(SqlWritePreparedCommand cmd, CostMaterialsPosition source,
        CostMaterialsPosition? painted = null, bool standaloneFormula = false)
    {
        if (cmd.Adapter is not SqlPurchasePriceKeyCommand number || !ReferenceEquals(cmd.Intent, number.Intent) ||
            (standaloneFormula ? MaterialComponentOwner(number) : LiteralMaterialComponent(number)) is not { } pair || source.Id != pair.Child || source.ParentId != pair.Parent ||
            source.IsAreaSummary || source.Work) return false;
        var qty = cmd.Intent.Changes.Single(c => c.Target.Field == "qty");
        if (!TryDecode(qty.Expected.Value, out var before) || before != source.Qty || !TryDecode(qty.Desired.Value, out var after) ||
            source.NativeReadValues is {} raw && !raw.MatchesSaleBefore("qty",qty.Expected) ||
            painted is not null && painted != (source with { Qty = after })) return false;
        return MatchesMaterialIdentity(cmd, source);
    }

    internal static bool UnsignedMaterialOwner(SqlWritePreparedCommand cmd, int contractId) =>
        cmd.Intent.Expectations.Any(e => e.Target == new SqlWriteTarget(SqlWriteEntity.Contract, contractId, "locked") && e.Expected.Value is false);

    private static bool MatchesMaterialIdentity(SqlWritePreparedCommand cmd, CostMaterialsPosition source) =>
        MatchesCostIdentity(cmd, source.Id, source.ParentId, source.SystemId, source.Name, source.Unit);

    private static bool MatchesCostIdentity(SqlWritePreparedCommand cmd, long id, long? parent, long system, string name, string unit)
    {
        SqlWriteValue? Field(string field) => cmd.Intent.Expectations.SingleOrDefault(e =>
            e.Target == new SqlWriteTarget(SqlWriteEntity.Position, id, field))?.Expected;
        return Field("parent_id")?.MatchesNative(parent) == true && Field("system_id")?.MatchesNative(system) == true &&
            Field("name") is { } n && (n.Value as string ?? "") == name &&
            Field("unit") is { } u && (u.Value as string ?? "") == unit &&
            Field("stage_src") is { Value: null } && Field("out_of_kp") is { Value: false };
    }

    // A one/two-receipt prefix (including a partial failure) keeps its established
    // individual readback. Longer series bind the confirmed prefix to its actual FIFO owners.
    internal static long[]? MaterialComponentReceiptIds(IEnumerable<(ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)> receipts,
        IReadOnlyList<SqlWritePreparedCommand>? admitted)
    {
        static bool RootPrice(SqlWritePreparedCommand cmd) => cmd.Adapter is SqlPurchasePriceKeyCommand n &&
            (n.IsDirectMaterialsSalePrice || n.IsDirectMaterialsPurchasePrice);
        if (admitted is [var first, var second] && (RootPrice(first) || RootPrice(second)))
        {
            var priceFirst = RootPrice(first);
            var (component, price) = priceFirst ? (second,first) : (first,second);
            if (!IndependentMaterialComponentPrice(component,price)) return null;
            // The root already belongs to the ordinary full Snapshot. Add only the child
            // witness; the existing verifier still matches both complete receipts.
            var seen = new HashSet<Guid>();
            long? child = null;
            foreach (var (adapter, receipt) in receipts)
            {
                var cmd = ReferenceEquals(adapter, component.Adapter) ? component : ReferenceEquals(adapter, price.Adapter) ? price : null;
                if (cmd is null || !seen.Add(receipt.OperationId) || receipt.OperationId != cmd.Intent.OperationId ||
                    receipt.ClientSessionId != cmd.Intent.ClientSessionId || receipt.RequestFingerprint != cmd.Intent.RequestFingerprint) return null;
                if (ReferenceEquals(cmd, component)) child = cmd.Intent.Changes[0].Target.Id;
            }
            return child is long id && (!priceFirst || seen.Contains(price.Intent.OperationId)) ? [id] : null;
        }
        List<long> ids = [];
        var writers = new HashSet<ISqlWriteAdapter>(ReferenceEqualityComparer.Instance);
        foreach (var (adapter, receipt) in receipts)
        {
            if (ids.Count >= SqlWriteQueueMode.MaxPendingCommands || adapter is not SqlPurchasePriceKeyCommand number || LiteralMaterialComponent(number) is not { } pair ||
                receipt.OperationId != number.Intent.OperationId || receipt.ClientSessionId != number.Intent.ClientSessionId ||
                receipt.RequestFingerprint != number.Intent.RequestFingerprint || ids.Contains(pair.Child) || !writers.Add(number)) return null;
            ids.Add(pair.Child);
        }
        if (ids.Count >= 3 || admitted?.Count >= 3)
        {
            if (admitted is null || ids.Count > admitted.Count || admitted.Count > SqlWriteQueueMode.MaxPendingCommands) return null;
            var prefix = admitted.Take(ids.Count).ToArray();
            if ((prefix.Length >= 2 && !IndependentMaterialFamilies(prefix)) ||
                prefix.Any(cmd => !writers.Contains(cmd.Adapter))) return null;
        }
        return ids.Count > 0 ? ids.ToArray() : null;
    }

    // Every edit has its own admitted writer and exact native parent. The family is taken
    // from the two complete snapshots, not the visible rows or the edit selection.
    internal static ContractTotals? PreviewMaterialsComponentFamily(EstimateDocument estimate, CostMaterialsData materials,
        IEnumerable<MaterialsComponentInput> inputs, CancellationToken token, SqlWritePreparedCommand? rootPrice = null,
        Action<EstimateDocument>? share = null)
    {
        token.ThrowIfCancellationRequested();
        if (materials.Locked || materials.TransportAmount != estimate.Totals.Transport ||
            !materials.MatchesRowRounding(estimate) || estimate.Locked || estimate.MoneyFromStages || estimate.Totals.Kind != "kp" || estimate.Totals.Id != estimate.ContractId) return null;
        var parents = new HashSet<long>();
        var owners = new Dictionary<int, int>();
        var beforeQty = new Dictionary<int, (decimal Display, SqlWriteValue Native)>();
        var edits = new List<EstimateEditPreview.Edit>();
        var witnesses = new List<SqlWritePreparedCommand>(3);
        bool standaloneFormula = false;
        foreach (var (child, owner, changes, writer) in inputs)
        {
            token.ThrowIfCancellationRequested();
            parents.Add(owner);
            if (parents.Count > SqlWriteQueueMode.MaxPendingCommands || owner <= 0 || child <= 0 || child == owner || changes.Count != 2 ||
                edits.Count >= 10_000 || !owners.TryAdd(child, owner)) return null;
            var qty = changes.FirstOrDefault(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "qty"));
            var formula = changes.FirstOrDefault(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "formula_qty"));
            if (formula is null || qty is null || qty.Expected.Equals(qty.Desired) ||
                NativeMoneyEdit(qty, out var before) is not { } edit || !beforeQty.TryAdd(child, (before,qty.Expected))) return null;
            // A changed formula key is display-only for one command. Never parse its text
            // or compose it with a pending predecessor; use the frozen native quantity.
            bool changedFormula = !formula.Expected.Equals(formula.Desired);
            bool exactWriter = writer?.Adapter is SqlPurchasePriceKeyCommand number && ReferenceEquals(writer.Intent, number.Intent) &&
                ReferenceEquals(writer.Intent.Changes, changes) && (changedFormula ? MaterialComponentOwner(number) :
                    LiteralMaterialComponent(number)) == (child, owner);
            if (standaloneFormula || changedFormula && (edits.Count != 0 || rootPrice is not null || !exactWriter)) return null;
            standaloneFormula = changedFormula;
            if (exactWriter && witnesses.Count < SqlWriteQueueMode.MaxPendingCommands) witnesses.Add(writer!);
            edits.Add(edit);
        }
        if (parents.Count == 0 || parents.Count >= 3 && (edits.Count != parents.Count || witnesses.Count != edits.Count ||
            !IndependentMaterialFamilies(witnesses))) return null;
        EstimateEditPreview.Edit? saleEdit = null;
        int? priceId = null;
        if (rootPrice is not null)
        {
            if (edits.Count != 1 || witnesses.Count != 1 || !IndependentMaterialComponentPrice(witnesses[0],rootPrice) ||
                LiteralRootPrice(rootPrice) is not { } money || !TryDecode(money.Desired.Value,out _)) return null;
            priceId = (int)money.Target.Id;
            // Procurement affects Materials tiles, never contractual revenue. Check the
            // complete family and native plan below, but never turn it into a sale edit.
            if (money.Target.Field == "price") saleEdit = NativeMoneyEdit(money,out _);
            parents.Add(money.Target.Id);
        }
        if (ReadOrdinaryMaterialFamilies(estimate, materials, parents, token) is not { } family) return null;
        if (priceId is int priceRow && (family.Values.Any(p => p.ParentId == priceRow) ||
            !MatchesRootPriceSnapshot(rootPrice!,family[priceRow]))) return null;
        if (standaloneFormula || parents.Count >= 3 || rootPrice is not null)
            foreach (var writer in witnesses)
                if (!family.TryGetValue(writer.Intent.Changes[0].Target.Id, out var source) ||
                    !MatchesComponentSnapshot(writer, source, standaloneFormula: standaloneFormula) || !UnsignedMaterialOwner(writer, estimate.ContractId)) return null;
        foreach (var (child, before) in beforeQty)
            if (!family.TryGetValue(child, out var leaf) || leaf.ParentId != owners[child] || leaf.Qty != before.Display ||
                leaf.NativeReadValues is {} raw && !raw.MatchesSaleBefore("qty",before.Native)) return null;
        var projected = EstimateEditPreview.TryComponentQuantities(estimate, edits, owners, token, saleEdit);
        if (projected is null || saleEdit is null && projected.Totals != estimate.Totals) return null;
        share?.Invoke(projected);
        return saleEdit is null ? estimate.Totals : projected.Totals;
    }

    // The preview and its later Summary consumer must validate the exact same
    // unchanged parent and all direct siblings, not just edited child money.
    internal static Dictionary<long,CostMaterialsPosition>? ReadOrdinaryMaterialFamilies(EstimateDocument estimate,
        CostMaterialsData materials,HashSet<long> parents,CancellationToken token)
    {
        if (!materials.MatchesRowRounding(estimate)) return null;
        var family = new Dictionary<long,CostMaterialsPosition>();
        foreach(var p in materials.Positions)
        {
            token.ThrowIfCancellationRequested();
            if(!parents.Contains(p.Id) && !(p.ParentId is long owner && parents.Contains(owner)))continue;
            if(p.Id is <=0 or >int.MaxValue || p.IsAreaSummary || p.Work ||
                parents.Contains(p.Id) && p.ParentId is not null || !family.TryAdd(p.Id,p))return null;
        }
        if(parents.Any(parent=>!family.ContainsKey(parent)))return null;
        foreach(var p in materials.Positions)
        {
            token.ThrowIfCancellationRequested();
            if(p.ParentId is long owner && !parents.Contains(owner) && family.ContainsKey(owner) ||
                family.TryGetValue(p.Id,out var member) && !ReferenceEquals(member,p))return null;
        }
        return MatchesEstimateFamily(estimate,family,parents,token)?family:null;
    }

    private static bool MatchesEstimateFamily(EstimateDocument estimate, IReadOnlyDictionary<long, CostMaterialsPosition> family,
        HashSet<long> parents, CancellationToken token)
    {
        // All direct children, including untouched/folded siblings, must occur exactly
        // once on both sides. A different parent/system, nested row or missing member
        // makes even a numerically unchanged total unsuitable for publication.
        var seen = new HashSet<long>();
        foreach (var row in estimate.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.IsSystem) continue;
            if (row.ParentPositionId is int owner && !parents.Contains(owner) && family.ContainsKey(owner)) return false;
            if (!family.TryGetValue(row.Id, out var material))
            {
                if (row.ParentPositionId is int target && parents.Contains(target)) return false;
                continue;
            }
            if (!seen.Add(row.Id) || material.ParentId is long root && material.SystemId != family[root].SystemId ||
                row.ParentPositionId != material.ParentId || row.IsSub != material.ParentId.HasValue ||
                row.IsAreaSummary || row.OutOfKp || row.SystemId != material.SystemId || row.Qty != material.Qty ||
                row.Price != material.Price || row.PurchasePrice != material.Plan ||
                !Totals.NativeClientValues.CompatibleSale(row.NativeReadValues,material.NativeReadValues) ||
                row.Name != material.Name || row.Unit != material.Unit) return false;
        }
        return seen.Count == family.Count;
    }

    // A display witness, not write admission: an isolated root sale or the quantity
    // of an already-proved independent company row, plus that position's formula map.
    internal static string? IsolatedGraphMoneyField(SqlWritePreparedCommand? writer,
        IReadOnlyList<SqlWriteChange> changes, long id)
    {
        if (writer?.Adapter is not SqlFinancialGraphCommand graph || !ReferenceEquals(writer.Intent, graph.Intent) ||
            !ReferenceEquals(changes, writer.Intent.Changes) || changes.Count != 2 || graph.Original.Identity is not
                { Kind: "kp", Locked: false, StageOf: null, AgreementId: null, BaseContractId: null, Schema32Fixture: true }) return null;
        var (scalar, map) = (changes[0].Target, changes[1].Target);
        if (scalar.Field == "formulas") (scalar, map) = (map, scalar);
        if (scalar.Entity != SqlWriteEntity.Position || scalar.Id != id || map != new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas")) return null;
        return scalar.Field == "price" || scalar.Field == "qty" && graph.Original.Identity.CompanyId is > 0 &&
            graph.Original.IndependentCompanyQuantities?.Contains(id) == true ? scalar.Field : null;
    }

    // Display equivalence only: SQL can normalize an empty/indented formula object when
    // writing a literal. The writer, comparison at COMMIT and Undo keep the exact native map.
    internal static SqlWriteChange? ProjectGraphFormula(SqlWriteChange map, string field)
    {
        try
        {
            var old = SqlFormulaKeyEvidence.Read(map.Expected, field);
            var next = SqlFormulaKeyEvidence.Read(map.Desired, field);
            var patched = SqlFormulaKeyEvidence.Patch(map.Expected, field, old, next);
            if (!patched.Equals(map.Desired) && (map.Desired.Value is not string normalized ||
                !SqlServerDatabase.JsonEquivalent((string?)patched.Value, normalized))) return null;
            return new(new(SqlWriteEntity.Position, map.Target.Id, "formula_" + field), old, next);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return null; }
    }

    // The existing company cost-group lane may contain genuine independent
    // addressed scalars as well as native group writers. The immutable
    // prepared commands (not an invented receipt) own the display inputs.
    private static Dictionary<SqlWritePreparedCommand,SqlWriteChange>? MixedCompanyCostScalars(
        EstimateDocument estimate,IReadOnlyList<SqlWritePreparedCommand> fifo,bool materials)
    {
        if(fifo.Count is <2 or >SqlWriteQueueMode.MaxPendingCommands)return null;
        var groups=fifo.Where(w=>w.Adapter is SqlPurchasePriceKeyCommand).ToArray();
        if(groups.Length==0 || groups.Length==fifo.Count ||
            groups[0].Adapter is not SqlPurchasePriceKeyCommand {IndependentGroupOwner:{} owner} ||
            owner.ContractId!=estimate.ContractId || !SqlNoteWriteBaseline.IsIndependentNumericOwner(owner))return null;
        var ids=new HashSet<long>();
        foreach(var prepared in groups)
            if(prepared.Adapter is not SqlPurchasePriceKeyCommand
                {IsCompanyMaterialGroupSparseReadback:true,IsIndependentSummaryMaterialPriceGroup:true,IsCompanyEstimateMaterialGroup:false} group ||
                group.IndependentGroupOwner!=owner || !ReferenceEquals(prepared.Intent,group.Intent) ||
                group.PositionIds.Any(id=>!ids.Add(id)))return null;
        if(SqlPurchasePriceKeyCommand.IndependentSummaryGroupCohorts(groups.Select(w=>(SqlPurchasePriceKeyCommand)w.Adapter),
            includeOrderedMaterialPrices:true) is null)return null;
        var numbers=new Dictionary<SqlWritePreparedCommand,SqlWriteChange>();
        foreach(var prepared in fifo.Where(w=>w.Adapter is not SqlPurchasePriceKeyCommand))
        {
            if(prepared.Adapter is not SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} graph ||
                !ReferenceEquals(prepared.Intent,graph.Intent) || graph.Original.Identity!=owner || graph.Original.EstimateCells ||
                graph.Original.SummaryLink is not null || graph.Original.Graph.HasOtherContract ||
                graph.Intent.AtomicGroupId is not null ||
                graph.Intent.Changes.Where(c=>c.Target.Field!="formulas").ToArray() is not [var amount] ||
                amount.Target is not {Entity:SqlWriteEntity.Position,Id:>0 and <=int.MaxValue} ||
                !ids.Add(amount.Target.Id))return null;
            var field=amount.Target.Field;
            bool work=field is "work_cost" or "work_sell";
            if(!(field is "price" or "purchase_price" or "qty" || !materials && work) ||
                graph.Intent.Changes.Count!=(work?1:2) ||
                !TryDecode(amount.Expected.Value,out _) || !TryDecode(amount.Desired.Value,out _) ||
                !work && (graph.Intent.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,
                    amount.Target.Id,"formulas")) is not {} map || ProjectGraphFormula(map,field) is null) ||
                graph.Intent.Changes.Any(c=>!graph.Original.Graph.Cells.TryGetValue(c.Target,out var before) ||
                    !before.Equals(c.Expected) || !graph.ExpectedGraph.Cells.TryGetValue(c.Target,out var after) ||
                    !after.Equals(c.Desired)))return null;
            numbers.Add(prepared,amount);
        }
        return ids.Count<=SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers &&
            DisjointMaterialScopes(fifo,new(new(SqlWriteEntity.Contract,estimate.ContractId,"kind"),SqlWriteValue.From("kp")))
            ?numbers:null;
    }

    private static ContractTotals? PreviewContractInputs(EstimateDocument estimate,
        IEnumerable<IReadOnlyList<SqlWriteChange>> operations, CancellationToken token, CostMaterialsData? materials = null,
        SqlWritePreparedCommand? rootWriter = null, CostSummaryData? summary = null, IReadOnlyList<SqlWritePreparedCommand>? fifo = null, Action<EstimateDocument>? share = null,
        SqlEstimateIdentityCommand.ConfirmedTextNumberProjection? detachedTextOwner=null)
    {
        if (estimate.Totals.Kind != "kp" || estimate.Totals.Id != estimate.ContractId || estimate.Locked) return null;
        if(rootWriter?.Adapter is SqlFinancialGraphCommand {HasLinkedClientMoney:true} linked)
        {
            if(fifo is not null || detachedTextOwner is not null ||
                !ReferenceEquals(rootWriter.Intent,linked.Intent) ||
                operations.Take(2).ToArray() is not [var operation] || !ReferenceEquals(operation,rootWriter.Intent.Changes) ||
                linked.PreviewLinkedClientMoney(estimate,token,materials:materials,summary:summary) is not {} preview)return null;
            share?.Invoke(preview.Parent);
            return preview.Parent.Totals;
        }
        if(estimate.MoneyFromStages)return null;
        if(detachedTextOwner is not null && (fifo is not null || !ReferenceEquals(rootWriter,detachedTextOwner.Writer)))return null;
        var edits = new List<EstimateEditPreview.Edit>();
        var originals = new Dictionary<(int Id,string Field),(decimal Display,SqlWriteValue Native)>();
        // The FIFO is already admitted. Use its actual immutable commands, not WPF ordering or guessed inputs.
        // Literal-only operations retain their existing path; a formula cohort must prove every member.
        // The plan writer may legitimately lack a signature expectation: it cannot change contract money.
        // Match every writer to this KP; qty/sale separately require its explicit unsigned expectation below.
        var series = fifo is { Count: >= 2 and <= SqlWriteQueueMode.MaxPendingCommands } && fifo.All(w =>
            w.Adapter is SqlPurchasePriceKeyCommand n && ReferenceEquals(w.Intent,n.Intent) && n.ComponentPositionIds.Length == 0 &&
            !n.HasMaterialFactMarkupDependency && (n.Field == SqlPositionNumericField.Quantity || n.IsDirectMaterialsSalePrice ||
                n.IsDirectMaterialsPurchasePrice && (LiteralRootPrice(n) is not null || n.IsOrdinaryProtectedNumber))) &&
            fifo.Any(w => w.Intent.Changes.Any(c => c.Target.Field is ("formula_price" or "formula_qty" or "formula_purchase_price") && !c.Expected.Equals(c.Desired))) &&
            DisjointMaterialScopes(fifo, new(new(SqlWriteEntity.Contract,estimate.ContractId,"kind"),SqlWriteValue.From("kp")))
            ? fifo.ToDictionary<SqlWritePreparedCommand, IReadOnlyList<SqlWriteChange>, SqlWritePreparedCommand>(
                w => w.Intent.Changes, w => w, ReferenceEqualityComparer.Instance) : null;
        // The Summary group lane already owns disjoint complete selectors.
        // Its native keyed rates use the same parent calculator, not a second
        // grouped sale formula. Plan and planning work are not billable inputs.
        Dictionary<IReadOnlyList<SqlWriteChange>,SqlWritePreparedCommand>? groupSeries=null;
        Dictionary<SqlWritePreparedCommand,SqlWriteChange>? mixedCompanyNumbers=null;
        var mixedMaterials=materials is not null && fifo?.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentMaterialsLaneScalar:true})==true;
        if((summary is not null || materials is not null) && fifo is {Count:>=1 and <=SqlWriteQueueMode.MaxPendingCommands} && fifo.All(w=>
                w.Adapter is SqlPurchasePriceKeyCommand n && (n.IsIndependentSummaryNumericGroup ||
                    (mixedMaterials?n.IsIndependentMaterialsLaneScalar:n.IsIndependentSummaryLaneScalar)) && ReferenceEquals(w.Intent,n.Intent)) &&
            fifo.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryNumericGroup:true}) &&
            SqlPurchasePriceKeyCommand.IndependentSummaryGroupCohorts(fifo.Select(w=>(SqlPurchasePriceKeyCommand)w.Adapter),
                includeOrdinaryScalar:!mixedMaterials,includeOrderedMaterialPrices:true,includeMaterialsScalar:mixedMaterials) is {} cohorts &&
            DisjointMaterialScopes(fifo,new(new(SqlWriteEntity.Contract,estimate.ContractId,"kind"),SqlWriteValue.From("kp")),cohorts))
        {
            // Require exactly the actual FIFO inputs before constructing a
            // display-only net operation for each repeated native field.
            if(!operations.SequenceEqual(fifo.Select(w=>w.Intent.Changes),ReferenceEqualityComparer.Instance))return null;
            groupSeries=new(ReferenceEqualityComparer.Instance);
            var owners=fifo.ToDictionary(w=>w.Intent.OperationId);
            foreach(var cohort in cohorts)
            {
                var net=cohort.Length>1?SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges(cohort):null;
                if(cohort.Length>1 && net is null)return null;
                foreach(var field in cohort.GroupBy(w=>w.Field))
                {
                    var first=field.First();var owner=owners[first.Intent.OperationId];
                    var changes=first.Intent.Changes;
                    if(field.Skip(1).Any())
                    {
                        var column=SqlPositionNumericPolicy.Column(first.Field);
                        var formula=SqlPositionNumericPolicy.FormulaTarget(first.Field);
                        groupSeries.Add(net!.Where(c=>c.Target.Field==column || c.Target.Field==formula).ToArray(),owner);
                    }
                    else groupSeries.Add(changes,owner);
                }
            }
            operations=groupSeries.Keys;
        }
        else if((summary is not null || materials is not null) && fifo is not null &&
            fifo.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true}) &&
            fifo.Any(w=>w.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}))
        {
            if(MixedCompanyCostScalars(estimate,fifo,materials is not null) is not {} companyNumbers ||
                !operations.SequenceEqual(fifo.Select(w=>w.Intent.Changes),ReferenceEqualityComparer.Instance))return null;
            mixedCompanyNumbers=companyNumbers;
            groupSeries=fifo.ToDictionary<SqlWritePreparedCommand,IReadOnlyList<SqlWriteChange>,SqlWritePreparedCommand>(
                w=>w.Intent.Changes,w=>w,ReferenceEqualityComparer.Instance);
            operations=groupSeries.Keys;
        }
        var formulas = new Dictionary<long,(SqlWritePreparedCommand Writer, SqlWriteChange Key, string Field)>();
        SqlFinancialGraphCommand? graphMoney = null;
        int operationCount = 0;
        var plans = new Dictionary<long, decimal?>();
        foreach (var operation in operations)
        {
            operationCount++;
            if(detachedTextOwner is not null && (operationCount!=1 || !ReferenceEquals(operation,rootWriter!.Intent.Changes)))return null;
            var writer = rootWriter;
            if (series is not null && !series.TryGetValue(operation,out writer) ||
                groupSeries is not null && !groupSeries.TryGetValue(operation,out writer)) return null;
            var mixedNumber=writer is null?null:mixedCompanyNumbers?.GetValueOrDefault(writer);
            foreach (var c in operation)
            {
                token.ThrowIfCancellationRequested();
                // Every exact series member must prove its native scalar and key, even
                // when a changed formula evaluates to the old numeric value.
                if (c.Expected.Equals(c.Desired) && series is null && mixedNumber is null &&
                    !(groupSeries is not null && writer?.Adapter is SqlPurchasePriceKeyCommand
                        {IsIndependentSummaryMaterialPriceGroup:true,Field:SqlPositionNumericField.SalePrice} &&
                        c.Target.Field is "price" or "formula_price")) continue;
                if (c.Target.Entity != SqlWriteEntity.Position || c.Target.Id is <= 0 or > int.MaxValue) return null;
                if (c.Target.Field == "formulas")
                {
                    if(mixedNumber is {} own)
                    {
                        // This graph owns one independent physical row, not
                        // the legacy graph-family projection. Keep the same
                        // logical formula proof as the other cost inputs.
                        var mixedField=own.Target.Field;
                        if(mixedField is ("qty" or "price") &&
                            (ProjectGraphFormula(c,mixedField) is not {} mixedFormula ||
                             !formulas.TryAdd(c.Target.Id,(writer!,mixedFormula,mixedField))))return null;
                        continue; // plan is not a contractual input
                    }
                    if (series is not null || writer?.Adapter is not SqlFinancialGraphCommand graph ||
                        IsolatedGraphMoneyField(writer, operation, c.Target.Id) is not { } field ||
                        graph.Original.Identity.ContractId != estimate.ContractId ||
                        !graph.Original.Graph.Cells.TryGetValue(c.Target,out var map) || !map.Equals(c.Expected)) return null;
                    if (ProjectGraphFormula(c, field) is not {} formula || !formulas.TryAdd(c.Target.Id,(writer,formula,field))) return null;
                    graphMoney = graph; continue;
                }
                if(groupSeries is not null && c.Target.Field is ("formula_price" or "formula_purchase_price"))
                {
                    if(writer?.Adapter is not SqlPurchasePriceKeyCommand {IsIndependentSummaryMaterialPriceGroup:true} number ||
                        c.Target.Field!=SqlPositionNumericPolicy.FormulaTarget(number.Field))return null;
                    if(number.Field==SqlPositionNumericField.SalePrice &&
                        (!UnsignedMaterialOwner(writer,estimate.ContractId) || !formulas.TryAdd(c.Target.Id,(writer,c,"price"))))return null;
                    continue;
                }
                if (c.Target.Field is "formula_qty" or "formula_price" || series is not null && c.Target.Field == "formula_purchase_price")
                {
                    if (writer?.Adapter is not SqlPurchasePriceKeyCommand number ||
                        number.FixtureNonce is null || number.HasDisplayedGroup || number.Intent.AtomicGroupId is not null ||
                        !ReferenceEquals(number.Intent, writer.Intent) || !ReferenceEquals(operation, number.Intent.Changes) ||
                        number.Field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) ||
                        c.Target.Field != SqlPositionNumericPolicy.FormulaTarget(number.Field) || operation.Count != 2 ||
                        !operation.Any(v => v.Target == new SqlWriteTarget(SqlWriteEntity.Position,c.Target.Id,
                            SqlPositionNumericPolicy.Column(number.Field))) ||
                        (number.Field != SqlPositionNumericField.PurchasePrice && !UnsignedMaterialOwner(writer, estimate.ContractId)) ||
                        !formulas.TryAdd(c.Target.Id,(writer,c,SqlPositionNumericPolicy.Column(number.Field)))) return null;
                    continue; // use its writer's native scalar, never re-evaluate the formula text
                }
                if (series is not null && c.Target.Field == "purchase_price")
                {
                    // A plain plan changes purchase/margin, never the estimate's billable price.
                    if (writer?.Adapter is not SqlPurchasePriceKeyCommand { IsDirectMaterialsPurchasePrice:true,IsOrdinaryProtectedNumber:true } ||
                        !TryDecode(c.Expected.Value,out var plan) || !TryDecode(c.Desired.Value,out _) ||
                        !plans.TryAdd(c.Target.Id,c.Expected.Value is null ? null : plan)) return null;
                }
                if (c.Target.Field is "work_cost" or "work_sell" or "purchase_price") continue; // not contract work_price
                if (c.Target.Field is not ("qty" or "price") || NativeMoneyEdit(c, out var before) is not { } edit ||
                    !originals.TryAdd((edit.PositionId,edit.Field),(before,c.Expected))) return null;
                edits.Add(edit);
            }
        }
        if (edits.Count>10_000 || edits.Count==0 && detachedTextOwner is null || groupSeries is not null && operationCount!=groupSeries.Count ||
            groupSeries is null && formulas.Count > 0 && (series is null ? operationCount != 1 :
                operationCount != series.Count || formulas.Count != series.Count || edits.Count + plans.Count != series.Count)) return null;
        // A company quantity writer already proved no children in its immutable native original;
        // check both view snapshots in their existing row walks instead of rescanning that graph.
        bool graphFamily = graphMoney is not null && formulas.Values.Single().Field == "price";
        // Never reconstruct the document from filtered/merged Summary rows. Match each
        // edited native input in the complete estimate before reusing its calculator.
        var ids = originals.Keys.Select(key => (long)key.Id).Concat(plans.Keys).ToHashSet();
        if(mixedCompanyNumbers is not null)ids.UnionWith(mixedCompanyNumbers.Values.Select(c=>c.Target.Id));
        if(detachedTextOwner is not null)
        {
            if(formulas.Count!=1 || !formulas.ContainsKey(detachedTextOwner.Position))return null;
            ids.Add(detachedTextOwner.Position);
        }
        Dictionary<int, CostMaterialsPosition>? materialInputs = null;
        if (materials is not null)
        {
            materialInputs = new(ids.Count);
            foreach (var p in materials.Positions)
            {
                token.ThrowIfCancellationRequested();
                if (!graphFamily && p.ParentId is long parent && formulas.ContainsKey(parent)) return null;
                if (p.Id is > 0 and <= int.MaxValue && ids.Contains(p.Id) &&
                    (p.ParentId is not null || p.IsAreaSummary || p.Work || !materialInputs.TryAdd((int)p.Id, p))) return null;
            }
            if (materialInputs.Count != ids.Count) return null;
        }
        // Both views supply the same immutable ordinary-root inputs; only the source lookup differs.
        // Equal document totals alone do not prove the same rows (two edits can cancel).
        // Validate every affected Summary root, just as Materials does; reuse the indexed
        // row lookup. Formula/graph writers keep their additional leaf/identity checks.
        var summaryInputs = summary is not null ? SelectSummaryPreviewRows(summary,
            ids.Concat(formulas.Keys).Distinct().ToDictionary(id => id, id => formulas.GetValueOrDefault(id).Field),
            (r,field) => field is null || !r.Kids && (!r.Work || groupSeries is not null) && (graphMoney is null || field != "qty" || !r.Fact) ? r : null,token) : null;
        if (summary is not null && summaryInputs is null) return null;
        (long System,string Name,string Unit,decimal Qty,decimal Price)? Basis(long id, string field) =>
            materialInputs?.GetValueOrDefault((int)id) is {} m &&
                (graphMoney is null || field != "qty" || m is { Fact:null,NativeProcurementId:null }) ?
                (m.SystemId,m.Name,m.Unit,m.Qty,m.Price) : summaryInputs?.GetValueOrDefault(id) is {} r ?
                (r.SystemId,r.Name,r.Unit,r.Qty,r.UPrice) : null;
        if(mixedCompanyNumbers is not null)
            foreach(var (writer,amount) in mixedCompanyNumbers)
            {
                var id=amount.Target.Id;var field=amount.Target.Field;var graph=(SqlFinancialGraphCommand)writer.Adapter;
                var m=materialInputs?.GetValueOrDefault((int)id);var r=summaryInputs?.GetValueOrDefault(id);
                var raw=m?.NativeReadValues??r?.NativeReadValues;
                var costs=m?.NativeCostValues??r?.NativeCostValues;
                var procurement=m is not null?m.NativeProcurementId:r?.NativeProcurementId;
                SqlWriteValue? Expected(SqlWriteTarget target)=>writer.Intent.Expectations.SingleOrDefault(e=>e.Target==target)?.Expected;
                var fact=procurement is long pr?Expected(new(SqlWriteEntity.Procurement,pr,"cost_price")):SqlWriteValue.From(null);
                if(Basis(id,field) is not {} basis || !MatchesCostIdentity(writer,id,null,basis.System,basis.Name,basis.Unit) ||
                    r is {Kids:true} or {Work:true} || raw is not {} sale || costs is not {SupplierKnown:true} cost ||
                    Expected(new(SqlWriteEntity.Position,id,"financial_root_procurement_id"))?.MatchesNative(procurement)!=true ||
                    fact is null || !cost.MatchesBefore("cost_price",fact) ||
                    !SqlFinancialGraphCommand.TryGetSummarySaleClearEvidence(graph.Original,new(id,basis.System,basis.Name,basis.Unit),
                        out var nativePrice,out _) || !sale.MatchesSaleBefore("price",nativePrice) ||
                    !graph.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"qty"),out var qty) ||
                    !sale.MatchesSaleBefore("qty",qty) || !sale.MatchesSaleDisplay(basis.Qty,basis.Price) ||
                    !sale.MatchesSaleBefore(field,amount.Expected) || !cost.MatchesBefore(field,amount.Expected))return null;
            }
        if (graphMoney is not null)
        {
            var (id, nativeKey) = formulas.Single();
            if (Basis(id,nativeKey.Field) is not {} basis || !SqlFinancialGraphCommand.TryGetSummarySaleClearEvidence(graphMoney.Original,
                    new(id, basis.System, basis.Name, basis.Unit), out var price, out _) ||
                !TryDecode(price.Value, out var native) || native != basis.Price ||
                !graphMoney.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position, id, "qty"), out var qty) ||
                !TryDecode(qty.Value, out var nativeQty) || nativeQty != basis.Qty) return null;
            if (graphFamily && !MatchesGraphSaleChildren(graphMoney, id, estimate, materials, token)) return null;
        }
        bool rebasedText=false;
        foreach (var row in estimate.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.IsSystem) continue;
            if (!graphFamily && row.ParentPositionId is int parent && formulas.ContainsKey(parent)) return null;
            if (materialInputs?.TryGetValue(row.Id, out var item) == true &&
                (item.SystemId != row.SystemId || item.Name!=row.Name || item.Unit!=row.Unit ||
                    item.Qty != row.Qty || item.Price != row.Price ||
                    !Totals.NativeClientValues.CompatibleSale(item.NativeSaleValues,row.NativeSaleValues)) ||
                summaryInputs?.TryGetValue(row.Id, out var summaryRow) == true &&
                (summaryRow.SystemId != row.SystemId || summaryRow.Name!=row.Name || summaryRow.Unit!=row.Unit ||
                    summaryRow.Qty != row.Qty || summaryRow.UPrice != row.Price ||
                    !Totals.NativeClientValues.CompatibleSale(summaryRow.NativeReadValues,row.NativeReadValues))) return null;
            if (plans.Remove(row.Id,out var plan))
            {
                if (!Ordinary(row) || row.PurchasePrice != plan ||
                    (materialInputs is not null ? materialInputs.GetValueOrDefault(row.Id) is not
                        { Fact:null, NativeProcurementId:null } m || m.Plan != plan :
                    summaryInputs?.GetValueOrDefault(row.Id) is not
                        { ProcurementIdentityKnown:true, Fact:false, FactPrice:null, NativeProcurementId:null } r || r.Plan != plan)) return null;
            }
            if (formulas.TryGetValue(row.Id,out var formula))
            {
                if(Basis(row.Id,formula.Field)!=((long)row.SystemId,row.Name,row.Unit,row.Qty,row.Price))return null;
                var detached=row;
                if(detachedTextOwner is not null && row.Id==detachedTextOwner.Position)
                {
                    if(rebasedText || detachedTextOwner.Rebase(estimate,row) is not {} nextOwner)return null;
                    detached=nextOwner;rebasedText=true;
                    // Preserve the single canonical calculation, now with the
                    // exact confirmed text already reflected in that row.
                    edits.Insert(0,detachedTextOwner.TextEdit);
                }
                if(graphMoney is null && !MatchesCostIdentity(formula.Writer,detached.Id,null,detached.SystemId,detached.Name,detached.Unit))return null;
                try { if (!SqlFormulaKeyEvidence.Read(SqlWriteValue.From(row.Formulas), formula.Field).Equals(formula.Key.Expected)) return null; }
                catch (InvalidDataException) { return null; }
            }
            if (originals.Remove((row.Id,"qty"),out var qty) && (row.Qty!=qty.Display || !Ordinary(row) || !RawBefore("qty",qty.Native)) ||
                originals.Remove((row.Id,"price"),out var price) && (row.Price!=price.Display || !Ordinary(row) || !RawBefore("price",price.Native))) return null;

            bool RawBefore(string field,SqlWriteValue expected)
            {
                bool Matches(Totals.NativeClientValues? native)=>native is null || native.Value.MatchesSaleBefore(field,expected);
                return Matches(row.NativeReadValues) && Matches(materialInputs?.GetValueOrDefault(row.Id)?.NativeSaleValues) &&
                    Matches(summaryInputs?.GetValueOrDefault(row.Id)?.NativeReadValues);
            }
        }
        if (detachedTextOwner is not null && !rebasedText || originals.Count != 0 || plans.Count != 0 || EstimateEditPreview.TryCreate(estimate, [], edits, token: token) is not {} image) return null;
        share?.Invoke(image); // this validated calculation can also paint the warm КП; never a publication/receipt
        return image.Totals;

        static bool Ordinary(EstimateRow row) => !row.IsSub && row.ParentPositionId is null && !row.IsAreaSummary && !row.OutOfKp;
    }

    // Summary edits leaves only. Materials can edit a parent; all children (even
    // folded ones) must agree with the captured graph and the complete estimate.
    private static bool MatchesGraphSaleChildren(SqlFinancialGraphCommand graph, long root, EstimateDocument estimate,
        CostMaterialsData? materials, CancellationToken token)
    {
        var native = graph.Original.Graph.Cells;
        var children = new HashSet<long>();
        foreach (var cell in native)
        {
            token.ThrowIfCancellationRequested();
            if (cell.Key is { Entity: SqlWriteEntity.Position, Field: "parent_id" } && cell.Value.MatchesNative(root))
                children.Add(cell.Key.Id);
        }
        if (materials is null) return children.Count == 0 && !estimate.Rows.Any(r => !r.IsSystem && r.ParentPositionId == root);
        var family = new Dictionary<long, CostMaterialsPosition>();
        foreach (var p in materials.Positions)
        {
            token.ThrowIfCancellationRequested();
            if (p.ParentId is long owner && children.Contains(owner)) return false;
            if (p.Id != root && p.ParentId != root && !children.Contains(p.Id)) continue;
            if (p.Work || p.IsAreaSummary || p.Id == root && p.ParentId is not null ||
                p.Id != root && (p.ParentId != root || !children.Contains(p.Id)) || !family.TryAdd(p.Id,p)) return false;
            if (p.Id == root) continue;
            bool Is(string key, object? value) => native.TryGetValue(new(SqlWriteEntity.Position,p.Id,key), out var x) && x.MatchesNative(value);
            bool Amount(string key, decimal value) => native.TryGetValue(new(SqlWriteEntity.Position,p.Id,key), out var x) &&
                TryDecode(x.Value,out var v) && v == value &&
                (p.NativeReadValues is not {} raw || raw.MatchesSaleBefore(key,x));
            if (!Is("system_id",p.SystemId) || !Is("stage_src",null) || !Is("out_of_kp",false) || !Is("name",p.Name) ||
                !Is("unit",p.Unit) || !Amount("qty",p.Qty) || !Amount("price",p.Price)) return false;
        }
        if (family.Count != children.Count + 1 || !family.ContainsKey(root)) return false;
        if (children.Count != 0)
            foreach (var c in native)
            {
                token.ThrowIfCancellationRequested();
                if (c.Key is { Entity: SqlWriteEntity.Position, Field: "parent_id" } &&
                    c.Value.Value is long parent && children.Contains(parent)) return false;
            }
        return MatchesEstimateFamily(estimate, family, [root], token);
    }

    // Shared by Summary and both Materials projections: use the estimator's six-place native FLOAT,
    // not the editor text or the formatted unit price, for exact contract money.
    private static EstimateEditPreview.Edit? NativeMoneyEdit(SqlWriteChange c, out decimal before) =>
        TryDecode(c.Expected.Value, out before) && TryDecode(c.Desired.Value, out _)
            ? new((int)c.Target.Id, c.Target.Field, ""){NativeChange=c} : null;

    private static bool TryDecode(object? raw, out decimal value)
    {
        value = 0m;
        if (raw is null) return true;
        if (raw is not double number || !double.IsFinite(number) || number < 0 || number > (double)NumberText.MaxNumber)
            return false;
        value = Money.FromDouble(number); return true;
    }
}
