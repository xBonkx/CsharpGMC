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
        IEnumerable<IReadOnlyList<SqlWriteChange>> operations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (materials.Locked || materials.TransportAmount != estimate.Totals.Transport) return null;
        return PreviewContractInputs(estimate, operations, token, materials);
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
        static bool TryDecode(object? raw, out decimal value)
        {
            value = 0m;
            if (raw is null) return true;
            if (raw is not double number || !double.IsFinite(number) || number < 0 || number > (double)NumberText.MaxNumber)
                return false;
            value = Money.FromDouble(number); return true;
        }
    }
}
