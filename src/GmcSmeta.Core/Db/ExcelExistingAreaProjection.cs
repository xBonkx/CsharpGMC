using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Match original collapsed rows in their original systems without unfolding
/// physical positions. Only quantity deltas are emitted, including the derived
/// summary area. The caller owns the SQL transaction and revision.
/// </summary>
internal sealed class ExcelExistingAreaProjection
{
    private sealed record Group(ExcelExistingDbRow Summary, ExcelExistingDbRow[] Children, bool Protected);
    private readonly Dictionary<long, Group> _groups = new();
    public IReadOnlyList<ExcelExistingDbRow> Rows { get; }
    public IReadOnlyCollection<string> InsertionSystems { get; }

    internal ExcelExistingAreaProjection(string mode, IReadOnlyList<ExcelExistingDbRow> raw,
        IReadOnlyDictionary<long, string> systems, IReadOnlyCollection<string> unique)
    {
        var summaries = raw.Where(r => AreaCollapsePlan.ExistingKey(r.ExtraJson).Length > 0).ToArray();
        if (mode == "" && summaries.Length != 0)
            throw new InvalidOperationException("Режим м² не соответствует свёрнутым строкам КП.");
        var summaryIds = summaries.Select(r => r.Id).ToHashSet();
        var childrenByParent = raw.Where(r => r.ParentId is not null)
            .ToLookup(r => r.ParentId!.Value);
        var mapped = new Dictionary<long, ExcelExistingDbRow>();
        var uniquePaths = unique.Select(x => ExcelExistingUpdatePlan.Normalize(x)).ToHashSet();
        foreach (var summary in summaries)
        {
            if (summary.ParentId is not null ||
                ExcelExistingUpdatePlan.Normalize(summary.Unit, true) != "м2")
                throw new InvalidOperationException("Некорректная сводная строка м².");
            var children = childrenByParent[summary.Id].OrderBy(r => r.Id).ToArray();
            if (children.Length == 0)
                throw new InvalidOperationException("Сводная строка м² не содержит исходных деталей.");
            var key = AreaCollapsePlan.ExistingKey(summary.ExtraJson);
            var blocked = Protected(summary) || children.Any(r => Protected(r) || r.HasChildren ||
                Area.Material(r.Name, r.Unit)?.Key != key || r.SystemId != summary.SystemId);
            if (!TryArea(children, null, out var area) || area != summary.Quantity)
                blocked = true;
            foreach (var child in children)
            {
                var origin = AreaCollapsePlan.OriginalLocation(child.ExtraJson);
                if (origin is null || !systems.TryGetValue(origin.Value.System, out var path) ||
                    (mode == "sys" && origin.Value.System != summary.SystemId))
                    throw new InvalidOperationException("Не найден исходный раздел детали свёртки м².");
                if (!uniquePaths.Contains(ExcelExistingUpdatePlan.Normalize(path))) blocked = true;
            }
            _groups.Add(summary.Id, new Group(summary, children, blocked));
            foreach (var child in children)
            {
                var origin = AreaCollapsePlan.OriginalLocation(child.ExtraJson)!.Value;
                mapped.Add(child.Id, child with
                {
                    SectionPath = systems[origin.System], ParentName = "",
                    HasDependencies = blocked, AreaMember = true
                });
            }
        }

        // Lost origin metadata must not be interpreted as a fresh root position.
        if (raw.Any(r => AreaCollapsePlan.OriginalLocation(r.ExtraJson) is not null && !mapped.ContainsKey(r.Id)))
            throw new InvalidOperationException("Исходная деталь м² не связана с корректной сводной строкой.");
        Rows = raw.Where(r => !summaryIds.Contains(r.Id)).Select(r =>
            mapped.TryGetValue(r.Id, out var child) ? child : r with
            { HasDependencies = r.HasDependencies || r.HasChildren || r.ParentId is not null }).ToArray();
        // Existing groups are maintained in place. Do not silently add an
        // unmatched raw detail as a second top-level position in a collapsed KP.
        InsertionSystems = mode == "" ? unique : Array.Empty<string>();
    }

    private static bool Protected(ExcelExistingDbRow row) =>
        row.HasDependencies || row.HasSignedAct ||
        (!string.IsNullOrWhiteSpace(row.Formulas) && row.Formulas != "{}");

    private static bool TryArea(ExcelExistingDbRow[] children, IReadOnlyDictionary<long, decimal>? changes,
        out decimal quantity)
    {
        quantity = 0m;
        try
        {
            var values = new List<(string Name, string Unit, double Qty, double? Manual)>();
            foreach (var row in children)
            {
                var qty = changes is not null && changes.TryGetValue(row.Id, out var next) ? next : row.Quantity;
                var per = Area.RowArea(row.Name, row.Unit, 1, null);
                if (qty < 0 || qty > NumberText.MaxNumber || per is not double p ||
                    !double.IsFinite(p) || p <= 0) return false;
                values.Add((row.Name, row.Unit, (double)qty, null));
            }
            quantity = AreaCellPresentation.SummaryQuantity(values);
            return true;
        }
        catch (InvalidOperationException) { return false; }
        catch (OverflowException) { return false; }
    }

    internal ExcelExistingQuantityUndoRow[] QuantityEdits(IReadOnlyDictionary<long, decimal> changes)
    {
        var byId = Rows.ToDictionary(r => r.Id);
        var deltas = new List<ExcelExistingQuantityUndoRow>();
        var affected = new HashSet<long>();
        foreach (var (id, quantity) in changes)
        {
            if (!byId.TryGetValue(id, out var old) || Protected(old) || !old.IsImported ||
                quantity < 0 || quantity == old.Quantity ||
                (!old.AreaMember && (old.ParentId is not null || old.HasChildren)))
                throw new InvalidOperationException("Исходная позиция защищена либо изменилась.");
            if (old.AreaMember) affected.Add(old.ParentId!.Value);
            deltas.Add(Edit(old, quantity));
        }
        foreach (var id in affected)
        {
            var group = _groups[id];
            if (group.Protected || !TryArea(group.Children, changes, out var quantity))
                throw new InvalidOperationException("Не удалось безопасно пересчитать площадь свёртки м².");
            if (group.Summary.Quantity != quantity)
                deltas.Add(Edit(group.Summary, quantity));
        }
        return deltas.ToArray();
    }

    private static ExcelExistingQuantityUndoRow Edit(ExcelExistingDbRow old, decimal quantity) =>
        new(old.Id, old.SystemId, old.ParentId, old.Name, old.Unit, old.Quantity, quantity,
            old.Price, old.PurchasePrice, old.WorkPrice, old.Note, old.Formulas, old.SourceRow, old.ExtraJson);
}
