using System.Globalization;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostSummary
{
    // Called only for complete, admitted Summary postimages over the same completed
    // checkpoint as the estimate. A display-only calculation, never receipt evidence.
    internal static ContractTotals? PreviewContract(EstimateDocument estimate, CostSummaryData source,
        IEnumerable<IReadOnlyList<SqlWriteChange>> operations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source.DocumentTotals != estimate.Totals || source.SmrContract != estimate.Totals.Smr) return null;
        return PreviewContractInputs(estimate, operations, token);
    }

    // Materials has no independent document-total field. Its caller has matched the
    // complete batch postimages to the original rows and both feed checkpoints.
    internal static ContractTotals? PreviewMaterialsContract(EstimateDocument estimate, CostMaterialsData materials,
        IEnumerable<IReadOnlyList<SqlWriteChange>> operations, CancellationToken token,
        (int Child, int Parent)? directComponent = null)
    {
        token.ThrowIfCancellationRequested();
        if (materials.Locked || materials.TransportAmount != estimate.Totals.Transport) return null;
        return directComponent is { } pair
            ? PreviewMaterialsComponentFamily(estimate, materials,
                operations.Select(op => new MaterialsComponentInput(pair.Child, pair.Parent, op)), token)
            : PreviewContractInputs(estimate, operations, token, materials);
    }

    internal readonly record struct MaterialsComponentInput(int Child, int Parent, IReadOnlyList<SqlWriteChange> Changes,
        SqlWritePreparedCommand? Writer = null);

    // Display/FIFO eligibility only. The native writer, scope and receipt remain unchanged.
    internal static (int Child, int Parent)? LiteralMaterialComponent(SqlPurchasePriceKeyCommand number)
    {
        if (number is not { Field: SqlPositionNumericField.Quantity, HasDisplayedGroup: false,
                RequiresOwnedFormulaCreationJournalProof: true, ComponentPositionIds: [var child] } ||
            child is <= 0 or > int.MaxValue || number.Intent.AtomicGroupId is not null ||
            number.Intent.Changes.Count != 2 || number.FixtureNonce is null) return null;
        var parent = number.Intent.Expectations.SingleOrDefault(e =>
            e.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "parent_id"))?.Expected.Value;
        if (parent is not long owner || owner is <= 0 or > int.MaxValue || owner == child ||
            !number.Intent.Changes.Any(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "qty") &&
                c.Expected.Value is null or double && c.Desired.Value is double && !c.Expected.Equals(c.Desired)) ||
            !number.Intent.Changes.Any(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "formula_qty") &&
                c.Expected.Value is null && c.Desired.Value is null)) return null;
        return ((int)child, (int)owner);
    }

    internal static bool IndependentMaterialComponents(SqlWritePreparedCommand a, SqlWritePreparedCommand b)
    {
        if (a.Adapter is not SqlPurchasePriceKeyCommand first || b.Adapter is not SqlPurchasePriceKeyCommand next ||
            !ReferenceEquals(a.Intent, first.Intent) || !ReferenceEquals(b.Intent, next.Intent) ||
            LiteralMaterialComponent(first) is not { } x || LiteralMaterialComponent(next) is not { } y ||
            x.Child == y.Child || x.Parent == y.Parent || x.Child == y.Parent || x.Parent == y.Child ||
            a.FixtureNonce != b.FixtureNonce || a.Intent.ClientSessionId != b.Intent.ClientSessionId ||
            a.Intent.ProtocolEpoch != b.Intent.ProtocolEpoch || a.Intent.OperationId == b.Intent.OperationId) return false;
        // The two parents are different but the contract/system may be shared for reading.
        // Include physical formula-map locks as well as native scalar/structural dependencies.
        if (!a.Intent.Expectations.Any(e => e.Target.Entity == SqlWriteEntity.Contract && e.Target.Field == "locked" &&
            e.Expected.Value is false && b.Intent.Expectations.Contains(e))) return false;
        // Both immutable scope plans are already normalized in ordinal resource order.
        var left = a.DomainScope.Requests; var right = b.DomainScope.Requests;
        for (int i = 0, j = 0; i < left.Count && j < right.Count;)
        {
            var c = string.CompareOrdinal(left[i].Key.Resource, right[j].Key.Resource);
            if (c == 0 && (left[i].Mode == SqlWriteLockMode.Exclusive || right[j].Mode == SqlWriteLockMode.Exclusive)) return false;
            if (c <= 0) i++;
            if (c >= 0) j++;
        }
        return true;
    }

    // Only three different, fully witnessed operations. This is not a general batch admission.
    internal static bool IndependentMaterialTrio(SqlWritePreparedCommand a, SqlWritePreparedCommand b, SqlWritePreparedCommand c) =>
        IndependentMaterialComponents(a, b) && IndependentMaterialComponents(a, c) && IndependentMaterialComponents(b, c);

    internal static bool MatchesComponentSnapshot(SqlWritePreparedCommand cmd, CostMaterialsPosition source,
        CostMaterialsPosition? painted = null)
    {
        if (cmd.Adapter is not SqlPurchasePriceKeyCommand number || !ReferenceEquals(cmd.Intent, number.Intent) ||
            LiteralMaterialComponent(number) is not { } pair || source.Id != pair.Child || source.ParentId != pair.Parent ||
            source.IsAreaSummary || source.Work) return false;
        var qty = cmd.Intent.Changes.Single(c => c.Target.Field == "qty");
        if (!TryDecode(qty.Expected.Value, out var before) || before != source.Qty || !TryDecode(qty.Desired.Value, out var after) ||
            painted is not null && painted != (source with { Qty = after })) return false;
        SqlWriteValue? Field(string field) => cmd.Intent.Expectations.SingleOrDefault(e =>
            e.Target == new SqlWriteTarget(SqlWriteEntity.Position, source.Id, field))?.Expected;
        return Field("system_id")?.MatchesNative(source.SystemId) == true &&
            Field("name") is { } name && (name.Value as string ?? "") == source.Name &&
            Field("unit") is { } unit && (unit.Value as string ?? "") == source.Unit &&
            Field("stage_src") is { Value: null } && Field("out_of_kp") is { Value: false };
    }

    // A one/two-receipt prefix (including a partial failure) keeps its established
    // individual readback. A complete trio must bind back to its actual FIFO owners.
    internal static long[]? MaterialComponentReceiptIds(IEnumerable<(ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)> receipts,
        IReadOnlyList<SqlWritePreparedCommand>? admitted)
    {
        List<long> ids = [];
        List<SqlPurchasePriceKeyCommand> writers = [];
        foreach (var (adapter, receipt) in receipts)
        {
            if (ids.Count >= 3 || adapter is not SqlPurchasePriceKeyCommand number || LiteralMaterialComponent(number) is not { } pair ||
                receipt.OperationId != number.Intent.OperationId || receipt.ClientSessionId != number.Intent.ClientSessionId ||
                receipt.RequestFingerprint != number.Intent.RequestFingerprint || ids.Contains(pair.Child)) return null;
            ids.Add(pair.Child);
            writers.Add(number);
        }
        if (ids.Count == 3 && (admitted is not [var a, var b, var c] || !IndependentMaterialTrio(a,b,c) ||
            !admitted.All(cmd => writers.Any(w => ReferenceEquals(w, cmd.Adapter))))) return null;
        return ids.Count > 0 ? ids.ToArray() : null;
    }

    // Every edit has its own admitted writer and exact native parent. The family is taken
    // from the two complete snapshots, not the visible rows or the edit selection.
    internal static ContractTotals? PreviewMaterialsComponentFamily(EstimateDocument estimate, CostMaterialsData materials,
        IEnumerable<MaterialsComponentInput> inputs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (materials.Locked || materials.TransportAmount != estimate.Totals.Transport || estimate.Locked ||
            estimate.MoneyFromStages || estimate.Totals.Kind != "kp" || estimate.Totals.Id != estimate.ContractId) return null;
        var parents = new HashSet<long>();
        var owners = new Dictionary<int, int>();
        var beforeQty = new Dictionary<int, decimal>();
        var edits = new List<EstimateEditPreview.Edit>();
        var witnesses = new List<SqlWritePreparedCommand>(3);
        foreach (var (child, owner, changes, writer) in inputs)
        {
            token.ThrowIfCancellationRequested();
            parents.Add(owner);
            if (parents.Count > 3 || owner <= 0 || child <= 0 || child == owner || changes.Count != 2 ||
                edits.Count >= 10_000 || !owners.TryAdd(child, owner)) return null;
            var qty = changes.FirstOrDefault(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "qty"));
            if (qty is null || !changes.Any(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "formula_qty") &&
                c.Expected.Equals(c.Desired)) || qty.Expected.Equals(qty.Desired) ||
                !TryDecode(qty.Expected.Value, out var before) || !TryDecode(qty.Desired.Value, out var after) ||
                !beforeQty.TryAdd(child, before)) return null;
            if (witnesses.Count < 3 && writer?.Adapter is SqlPurchasePriceKeyCommand number &&
                ReferenceEquals(writer.Intent.Changes, changes) && LiteralMaterialComponent(number) == (child, owner))
                witnesses.Add(writer);
            edits.Add(new(child, "qty", after.ToString(CultureInfo.InvariantCulture)));
        }
        if (parents.Count == 0 || parents.Count == 3 && (edits.Count != 3 || witnesses.Count != 3 ||
            !IndependentMaterialTrio(witnesses[0], witnesses[1], witnesses[2]))) return null;
        var family = new Dictionary<long, CostMaterialsPosition>();
        foreach (var p in materials.Positions)
        {
            token.ThrowIfCancellationRequested();
            if (!parents.Contains(p.Id) && !(p.ParentId is long owner && parents.Contains(owner))) continue;
            if (p.Id is <= 0 or > int.MaxValue || p.IsAreaSummary || p.Work ||
                (parents.Contains(p.Id) && p.ParentId is not null) || !family.TryAdd(p.Id, p)) return null;
        }
        if (parents.Any(parent => !family.ContainsKey(parent))) return null;
        if (parents.Count == 3)
            foreach (var writer in witnesses)
                if (!family.TryGetValue(writer.Intent.Changes[0].Target.Id, out var source) ||
                    !MatchesComponentSnapshot(writer, source) || !writer.Intent.Expectations.Any(e => e.Target ==
                        new SqlWriteTarget(SqlWriteEntity.Contract, estimate.ContractId, "locked") && e.Expected.Value is false)) return null;
        foreach (var (child, before) in beforeQty)
            if (!family.TryGetValue(child, out var leaf) || leaf.ParentId != owners[child] || leaf.Qty != before) return null;
        foreach (var p in materials.Positions)
        {
            token.ThrowIfCancellationRequested();
            if (p.ParentId is long owner && !parents.Contains(owner) && family.ContainsKey(owner) ||
                family.TryGetValue(p.Id, out var member) && !ReferenceEquals(member, p)) return null;
        }

        // All direct children, including untouched/folded siblings, must occur exactly
        // once on both sides. A different parent/system, nested row or missing member
        // makes even a numerically unchanged total unsuitable for publication.
        var seen = new HashSet<long>();
        foreach (var row in estimate.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.IsSystem) continue;
            if (row.ParentPositionId is int owner && !parents.Contains(owner) && family.ContainsKey(owner)) return null;
            if (!family.TryGetValue(row.Id, out var material))
            {
                if (row.ParentPositionId is int target && parents.Contains(target)) return null;
                continue;
            }
            if (!seen.Add(row.Id) || material.ParentId is long root && material.SystemId != family[root].SystemId ||
                row.ParentPositionId != material.ParentId || row.IsSub != material.ParentId.HasValue ||
                row.IsAreaSummary || row.OutOfKp || row.SystemId != material.SystemId || row.Qty != material.Qty ||
                row.Price != material.Price || row.PurchasePrice != material.Plan ||
                row.Name != material.Name || row.Unit != material.Unit) return null;
        }
        if (seen.Count != family.Count) return null;
        var projected = EstimateEditPreview.TryComponentQuantities(estimate, edits, owners, token);
        return projected?.Totals == estimate.Totals ? estimate.Totals : null;
    }

    private static ContractTotals? PreviewContractInputs(EstimateDocument estimate,
        IEnumerable<IReadOnlyList<SqlWriteChange>> operations, CancellationToken token, CostMaterialsData? materials = null)
    {
        if (estimate.Totals.Kind != "kp" || estimate.Totals.Id != estimate.ContractId ||
            estimate.Locked || estimate.MoneyFromStages) return null;
        var edits = new List<EstimateEditPreview.Edit>();
        var originals = new Dictionary<(int Id, string Field), decimal>();
        foreach (var operation in operations)
            foreach (var c in operation)
            {
                token.ThrowIfCancellationRequested();
                if (c.Expected.Equals(c.Desired)) continue;
                if (c.Target.Entity != SqlWriteEntity.Position || c.Target.Id is <= 0 or > int.MaxValue) return null;
                if (c.Target.Field is "work_cost" or "work_sell" or "purchase_price") continue; // not contract work_price
                if (c.Target.Field is not ("qty" or "price") || c.Expected.Value is not (null or double) ||
                    c.Desired.Value is not (null or double)) return null;
                var id = (int)c.Target.Id;
                // Both the estimate and canonical SQL totals readers decode FLOAT to six places.
                if (!TryDecode(c.Expected.Value, out var before) || !TryDecode(c.Desired.Value, out var after) ||
                    !originals.TryAdd((id, c.Target.Field), before)) return null;
                edits.Add(new(id, c.Target.Field, after.ToString(CultureInfo.InvariantCulture)));
            }
        if (edits.Count is 0 or > 10_000) return null;
        // Never reconstruct the document from filtered/merged Summary rows. Match each
        // edited native input in the complete estimate before reusing its calculator.
        Dictionary<int, CostMaterialsPosition>? materialInputs = null;
        if (materials is not null)
        {
            var ids = originals.Keys.Select(key => key.Id).ToHashSet();
            materialInputs = new(ids.Count);
            foreach (var p in materials.Positions)
            {
                token.ThrowIfCancellationRequested();
                if (p.Id is > 0 and <= int.MaxValue && ids.Contains((int)p.Id) &&
                    (p.ParentId is not null || p.IsAreaSummary || p.Work || !materialInputs.TryAdd((int)p.Id, p))) return null;
            }
            if (materialInputs.Count != ids.Count) return null;
        }
        foreach (var row in estimate.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.IsSystem) continue;
            if (materialInputs?.TryGetValue(row.Id, out var item) == true &&
                (item.SystemId != row.SystemId || item.Qty != row.Qty || item.Price != row.Price)) return null;
            if (originals.Remove((row.Id, "qty"), out var qty) && (row.Qty != qty || !Ordinary(row)) ||
                originals.Remove((row.Id, "price"), out var price) && (row.Price != price || !Ordinary(row))) return null;
        }
        return originals.Count == 0 ? EstimateEditPreview.TryCreate(estimate, [], edits, token: token)?.Totals : null;

        static bool Ordinary(EstimateRow row) => !row.IsSub && row.ParentPositionId is null && !row.IsAreaSummary && !row.OutOfKp;
    }

    private static bool TryDecode(object? raw, out decimal value)
    {
        value = 0m;
        if (raw is null) return true;
        if (raw is not double number || !double.IsFinite(number) || number < 0 || number > (double)NumberText.MaxNumber)
            return false;
        value = Money.FromDouble(number); return true;
    }
}
