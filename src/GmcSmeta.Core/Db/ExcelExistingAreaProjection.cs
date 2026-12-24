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
    private readonly string _mode;
    private readonly Dictionary<string, long> _originalSystems;
    private readonly Dictionary<(long System, string Key), Group[]> _groupTargets;
    public IReadOnlyList<ExcelExistingDbRow> Rows { get; }
    public IReadOnlyList<string> InsertionSystems { get; }
    internal IReadOnlyList<ExcelExistingSectionIdentity> NativeSections { get; init; } = Array.Empty<ExcelExistingSectionIdentity>();

    internal ExcelExistingAreaProjection(string mode, IReadOnlyList<ExcelExistingDbRow> raw,
        IReadOnlyDictionary<long, string> systems, IReadOnlyList<string> unique)
    {
        _mode = mode;
        _originalSystems = systems.Where(s => s.Value != Area.AllSystems)
            .GroupBy(s => ExcelExistingUpdatePlan.Normalize(s.Value))
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Key);
        if (Area.IsWholeCollapseMode(mode) && systems.Values.Count(s =>
                ExcelExistingUpdatePlan.Normalize(s) == ExcelExistingUpdatePlan.Normalize(Area.AllSystems)) > 1)
            throw new InvalidOperationException("Найдено несколько общих разделов м².");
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
                ExcelExistingUpdatePlan.Normalize(summary.Unit, true) != "м2" ||
                (Area.IsWholeCollapseMode(mode) && systems.GetValueOrDefault(summary.SystemId) != Area.AllSystems))
                throw new InvalidOperationException("Некорректная сводная строка м².");
            var children = childrenByParent[summary.Id].OrderBy(r => r.Id).ToArray();
            if (children.Length == 0)
                throw new InvalidOperationException("Сводная строка м² не содержит исходных деталей.");
            var key = AreaCollapsePlan.ExistingKey(summary.ExtraJson);
            var blocked = Protected(summary) || children.Any(r => Protected(r) || r.HasChildren ||
                Area.Material(r.Name, r.Unit)?.Key != key || r.SystemId != summary.SystemId ||
                (Area.IsRectangularCollapseMode(mode) && Area.KeepSeparateInRectangularMode(r.Name, r.Unit)));
            if (!TryArea(children, null, out var area) || area != summary.Quantity)
                blocked = true;
            foreach (var child in children)
            {
                var origin = AreaCollapsePlan.OriginalLocation(child.ExtraJson);
                if (origin is null || !systems.TryGetValue(origin.Value.System, out var path) ||
                    (!Area.IsWholeCollapseMode(mode) && origin.Value.System != summary.SystemId))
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
        // A separate read-only proof for retaining (never editing) an imported family.
        // Count every native child in the unfiltered projection, not just Excel matches.
        int? OrdinaryFamilyChildCount(ExcelExistingDbRow row)
        {
            if (mode!="" || row.HasDependencies || row.HasSignedAct || row.AreaMember || !row.IsImported || row.SourceRow is not >0) return null;
            if (row.ParentId is long parent) return parent>0 && !row.HasChildren && !childrenByParent.Contains(row.Id) ? 0 : null;
            // Zero is a native witness only when the unfiltered inverse lookup
            // also has no member; a stale HasChildren flag alone is insufficient.
            if (!row.HasChildren) return childrenByParent.Contains(row.Id) ? null : 0;
            int count=childrenByParent[row.Id].Count();
            return count is >0 and <=SqlWriteGeneratedIds.MaxCount ? count : null;
        }
        Rows = raw.Where(r => !summaryIds.Contains(r.Id)).Select(r =>
            mapped.TryGetValue(r.Id, out var child) ? child : r with
            { HasDependencies = r.HasDependencies || r.HasChildren || r.ParentId is not null,
              OrdinaryFamilyChildCount = OrdinaryFamilyChildCount(r) }).ToArray();
        _groupTargets = _groups.Values.GroupBy(g =>
            (Area.IsWholeCollapseMode(mode) ? 0L : g.Summary.SystemId, AreaCollapsePlan.ExistingKey(g.Summary.ExtraJson)))
            .ToDictionary(g => g.Key, g => g.ToArray());
        InsertionSystems = mode == "" ? unique : unique.Where(s =>
            _originalSystems.ContainsKey(ExcelExistingUpdatePlan.Normalize(s))).ToArray();
    }

    internal sealed record AdditionTarget(long Home, string Key, string Title,
        ExcelExistingDbRow? Summary, decimal Area);

    internal string? AdditionIssue(ExcelExistingSourceRow source)
    {
        if (_mode == "") return null;
        try { ResolveAddition(source); return null; }
        catch (InvalidOperationException ex) { return ex.Message; }
        catch (OverflowException) { return "Площадь новой детали вне допустимого диапазона."; }
    }

    internal AdditionTarget? ResolveAddition(ExcelExistingSourceRow source)
    {
        if (_mode == "") return null;
        if (!_originalSystems.TryGetValue(ExcelExistingUpdatePlan.Normalize(source.SectionPath), out var home))
            throw new InvalidOperationException("Исходный раздел отсутствует или неоднозначен.");
        if (Area.IsRectangularCollapseMode(_mode) &&
            Area.KeepSeparateInRectangularMode(source.Name, source.Unit)) return null;
        var material = Area.Material(source.Name, source.Unit);
        if (material is null)
        {
            if (Area.IsDuctFamily(source.Name))
                throw new InvalidOperationException("Не определяется группа или площадь нового воздуховода.");
            return null;
        }
        var per = Area.RowArea(source.Name, source.Unit, 1, null);
        if (per is not double p || !double.IsFinite(p) || p <= 0 ||
            source.Quantity < 0 || source.Quantity > NumberText.MaxNumber)
            throw new InvalidOperationException("Не определяется площадь новой детали м².");
        var area = Convert.ToDecimal(p * (double)source.Quantity);
        if (area < 0 || area > NumberText.MaxNumber)
            throw new InvalidOperationException("Площадь новой детали вне допустимого диапазона.");
        var groups = _groupTargets.GetValueOrDefault((Area.IsWholeCollapseMode(_mode) ? 0L : home, material.Value.Key));
        if (groups is { Length: > 1 } || groups is { Length: 1 } && groups[0].Protected)
            throw new InvalidOperationException("Группа м² неоднозначна или защищена закупками, формулами либо документами.");
        if (groups is null && area == 0)
            throw new InvalidOperationException("Для новой группы м² требуется положительная площадь.");
        return new AdditionTarget(home, material.Value.Key, material.Value.Title,
            groups?.Single().Summary, area);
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

    internal ExcelExistingQuantityUndoRow[] QuantityEdits(IReadOnlyDictionary<long, decimal> changes, bool allowUnchanged = false)
    {
        var byId = Rows.ToDictionary(r => r.Id);
        var deltas = new List<ExcelExistingQuantityUndoRow>();
        var affected = new HashSet<long>();
        foreach (var (id, quantity) in changes)
        {
            if (!byId.TryGetValue(id, out var old) || Protected(old) || !old.IsImported ||
                quantity < 0 || (!allowUnchanged && quantity == old.Quantity) ||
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
