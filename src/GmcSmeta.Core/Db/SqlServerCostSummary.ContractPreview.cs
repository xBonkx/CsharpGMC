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
            ? PreviewComponent(estimate, materials, pair.Child, pair.Parent, operations, token)
            : PreviewContractInputs(estimate, operations, token, materials);
    }

    private static ContractTotals? PreviewComponent(EstimateDocument estimate, CostMaterialsData materials,
        int child, int parent, IEnumerable<IReadOnlyList<SqlWriteChange>> operations, CancellationToken token)
    {
        if (estimate.Totals.Kind != "kp" || estimate.Totals.Id != estimate.ContractId || child <= 0 ||
            parent <= 0 || child == parent || estimate.Locked || estimate.MoneyFromStages ||
            operations.Take(2).ToArray() is not [var operation] || operation.Count != 2) return null;
        // The owned component writer emits exactly the logical quantity and its own formula key.
        // No guessed side effects or other members of an active burst. Formula replacements wait.
        var quantity = operation.FirstOrDefault(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "qty"));
        if (quantity is null || !operation.Any(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, child, "formula_qty") &&
            c.Expected.Equals(c.Desired)) || quantity.Expected.Equals(quantity.Desired) ||
            !TryDecode(quantity.Expected.Value, out var before) || !TryDecode(quantity.Desired.Value, out var after)) return null;

        // Both readers must agree on this exact simple family, including invisible children.
        // Never mistake an area, a moved row, a nested or an extra child for the proven pair.
        CostMaterialsPosition? leaf = null, root = null;
        foreach (var p in materials.Positions)
        {
            token.ThrowIfCancellationRequested();
            if (p.ParentId == child || p.ParentId == parent && p.Id != child) return null;
            if (p.Id == parent) { if (root is not null) return null; root = p; }
            if (p.Id == child) { if (leaf is not null) return null; leaf = p; }
        }
        if (root is not { ParentId: null, IsAreaSummary: false, Work: false } ||
            leaf is not { IsAreaSummary: false, Work: false } || leaf.ParentId != parent ||
            leaf.SystemId != root.SystemId || leaf.Qty != before) return null;
        var seen = 0;
        foreach (var row in estimate.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.IsSystem) continue;
            if (row.ParentPositionId == child || row.ParentPositionId == parent && row.Id != child) return null;
            var material = row.Id == child ? leaf : row.Id == parent ? root : null;
            if (material is null) continue;
            if (row.ParentPositionId != material.ParentId || row.IsSub != material.ParentId.HasValue ||
                row.IsAreaSummary || row.OutOfKp || row.SystemId != material.SystemId || row.Qty != material.Qty ||
                row.Price != material.Price || row.Name != material.Name || row.Unit != material.Unit) return null;
            seen++;
        }
        if (seen != 2) return null;
        var projected = EstimateEditPreview.TryComponentQuantity(estimate, new(child, "qty",
            after.ToString(CultureInfo.InvariantCulture)), parent, token);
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
