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

    internal readonly record struct MaterialsComponentInput(int Child, int Parent, IReadOnlyList<SqlWriteChange> Changes);

    // Every edit has its own admitted writer and exact native parent. The family is taken
    // from the two complete snapshots, not the visible rows or the edit selection.
    internal static ContractTotals? PreviewMaterialsComponentFamily(EstimateDocument estimate, CostMaterialsData materials,
        IEnumerable<MaterialsComponentInput> inputs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (materials.Locked || materials.TransportAmount != estimate.Totals.Transport || estimate.Locked ||
            estimate.MoneyFromStages || estimate.Totals.Kind != "kp" || estimate.Totals.Id != estimate.ContractId) return null;
        int? parent = null;
        var beforeQty = new Dictionary<int, decimal>();
        var edits = new List<EstimateEditPreview.Edit>();
        foreach (var (child, owner, changes) in inputs)
        {
            token.ThrowIfCancellationRequested();
            parent ??= owner;
            if (owner <= 0 || owner != parent || child <= 0 || child == owner || changes.Count != 2 || edits.Count >= 10_000) return null;
            var qty = changes.FirstOrDefault(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "qty"));
            if (qty is null || !changes.Any(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "formula_qty") &&
                c.Expected.Equals(c.Desired)) || qty.Expected.Equals(qty.Desired) ||
                !TryDecode(qty.Expected.Value, out var before) || !TryDecode(qty.Desired.Value, out var after) ||
                !beforeQty.TryAdd(child, before)) return null;
            edits.Add(new(child, "qty", after.ToString(CultureInfo.InvariantCulture)));
        }
        if (parent is not int parentId) return null;
        var family = new Dictionary<long, CostMaterialsPosition>();
        foreach (var p in materials.Positions)
        {
            token.ThrowIfCancellationRequested();
            if (p.Id != parentId && p.ParentId != parentId) continue;
            if (p.Id is <= 0 or > int.MaxValue || p.IsAreaSummary || p.Work ||
                (p.Id == parentId && p.ParentId is not null) || !family.TryAdd(p.Id, p)) return null;
        }
        if (!family.TryGetValue(parentId, out var root)) return null;
        foreach (var (child, before) in beforeQty)
            if (!family.TryGetValue(child, out var leaf) || leaf.ParentId != parentId || leaf.Qty != before) return null;
        foreach (var p in materials.Positions)
        {
            token.ThrowIfCancellationRequested();
            if (p.ParentId is long owner && owner != parentId && family.ContainsKey(owner) ||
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
            if (row.ParentPositionId is int owner && owner != parentId && family.ContainsKey(owner)) return null;
            if (!family.TryGetValue(row.Id, out var material))
            {
                if (row.ParentPositionId == parentId) return null;
                continue;
            }
            if (!seen.Add(row.Id) || material.SystemId != root.SystemId ||
                row.ParentPositionId != material.ParentId || row.IsSub != material.ParentId.HasValue ||
                row.IsAreaSummary || row.OutOfKp || row.SystemId != material.SystemId || row.Qty != material.Qty ||
                row.Price != material.Price || row.PurchasePrice != material.Plan ||
                row.Name != material.Name || row.Unit != material.Unit) return null;
        }
        if (seen.Count != family.Count) return null;
        var projected = EstimateEditPreview.TryComponentQuantities(estimate, edits, parentId, token);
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
