namespace GmcSmeta.Core.Domain;

/// <summary>
/// Pure, deterministic version of builder.place_positions/place_group/
/// place_subsection, with complete hierarchy validation before SQL writes.
/// All writes are later checked again inside one SQL Server transaction.
/// </summary>
public static class EstimateDragPlan
{
    public const int MaxPositions = 10000;

    public sealed record Section(long Id, long? ParentId, int Order, string Name);
    public sealed record Position(long Id, long SystemId, long? ParentId, int Order);
    public sealed record PositionAssignment(long Id, long SystemId, int Order);
    public sealed record SectionAssignment(long Id, long? ParentId, int Order);

    public sealed record PositionsResult(
        IReadOnlyList<PositionAssignment> Assignments,
        IReadOnlyList<long> MovedRoots, bool Changed);

    public sealed record SectionsResult(
        IReadOnlyList<SectionAssignment> Assignments, bool Changed);

    // Keep the last stationary root of each section in the frozen display.
    internal static IReadOnlyDictionary<long, long?> PreviousSurvivorRoots(
        IEnumerable<(long Id, long SystemId)> orderedRoots, IReadOnlySet<long> moving)
    {
        var previous = new Dictionary<long, long>();
        var anchors = new Dictionary<long, long?>();
        foreach (var (id, system) in orderedRoots)
        {
            anchors[id] = previous.TryGetValue(system, out var survivor) ? survivor : null;
            if (!moving.Contains(id)) previous[system] = id;
        }
        return anchors;
    }

    public static PositionsResult PlacePositions(
        IReadOnlyCollection<Position> source,
        IReadOnlyCollection<Section> sections,
        IReadOnlyList<long> selected,
        long targetSystem,
        long? afterPosition)
    {
        var sectionById = ValidateSections(sections);
        if (source is null || source.Count > MaxPositions ||
            selected is null || selected.Count == 0 ||
            selected.Count > MaxPositions || targetSystem <= 0)
            throw new ArgumentException("Некорректное выделение строк КП.");
        if (!sectionById.ContainsKey(targetSystem))
            throw new InvalidOperationException("Целевой раздел не принадлежит документу.");

        var all = source.ToDictionary(p => p.Id);
        if (all.Count != source.Count ||
            source.Any(p => p.Id <= 0 || p.SystemId <= 0 ||
                            !sectionById.ContainsKey(p.SystemId)) ||
            selected.Any(id => id <= 0 || !all.ContainsKey(id)))
            throw new InvalidOperationException("Список позиций изменился или содержит чужие ID.");
        if (selected.Distinct().Count() != selected.Count)
            throw new InvalidOperationException("Повторяющаяся позиция в выделении.");

        var roots = new Dictionary<long, List<Position>>(sectionById.Count);
        var children = new Dictionary<long, List<Position>>();
        foreach (var system in sections)
            roots[system.Id] = new List<Position>();
        foreach (var row in source)
        {
            if (row.ParentId is null) roots[row.SystemId].Add(row);
            else
            {
                if (!all.TryGetValue(row.ParentId.Value, out var parent) ||
                    parent.ParentId is not null || parent.SystemId != row.SystemId)
                    throw new InvalidOperationException("Нарушена структура комплектующих.");
                if (!children.TryGetValue(parent.Id, out var bucket))
                    children[parent.Id] = bucket = new List<Position>();
                bucket.Add(row);
            }
        }
        foreach (var part in roots.Values)
            part.Sort((a, b) => a.Order != b.Order
                ? a.Order.CompareTo(b.Order) : a.Id.CompareTo(b.Id));
        foreach (var part in children.Values)
            part.Sort((a, b) => a.Order != b.Order
                ? a.Order.CompareTo(b.Order) : a.Id.CompareTo(b.Id));

        // Python place_positions: dragging a component moves its root and
        // all siblings. Preserve on-screen selection order, once per root.
        var moveRoots = selected.Select(id => all[id].ParentId ?? id)
            .Distinct().ToArray();
        var moving = moveRoots.ToHashSet();
        long? anchorRoot = null;
        if (afterPosition is long anchor)
        {
            if (!all.TryGetValue(anchor, out var a))
                throw new InvalidOperationException("Строка назначения удалена.");
            anchorRoot = a.ParentId ?? a.Id;
            if (a.SystemId != targetSystem)
                throw new InvalidOperationException("Строка назначения не в выбранном разделе.");
            if (moving.Contains(anchorRoot.Value))
                throw new InvalidOperationException("Нельзя переместить позиции после самих себя.");
        }

        // These lists are private to the plan; compact only the affected
        // source lists, rather than copying all roots (including empty sections).
        Predicate<Position> isMoving = p => moving.Contains(p.Id);
        foreach (var systemId in moveRoots.Select(id => all[id].SystemId).Distinct())
            roots[systemId].RemoveAll(isMoving);
        var destination = roots[targetSystem];
        var index = anchorRoot is long after
            ? destination.FindIndex(p => p.Id == after) + 1 : 0;
        if (index < 0 || index > destination.Count ||
            anchorRoot is not null && index == 0)
            throw new InvalidOperationException("Якорная строка больше не существует.");
        destination.InsertRange(index, moveRoots.Select(id => all[id]));

        var newOrder = new List<PositionAssignment>(source.Count);
        foreach (var sys in sections)
        {
            var sequence = roots[sys.Id];
            var rank = 0;
            foreach (var root in sequence)
            {
                newOrder.Add(new PositionAssignment(root.Id, sys.Id, rank++));
                if (children.TryGetValue(root.Id, out var subs))
                    foreach (var child in subs)
                        newOrder.Add(new PositionAssignment(child.Id, sys.Id, rank++));
            }
        }
        if (newOrder.Count != source.Count)
            throw new InvalidOperationException("При построении порядка потеряна строка.");
        var changed = newOrder.Any(x =>
        {
            var prior = all[x.Id];
            return prior.SystemId != x.SystemId || prior.Order != x.Order;
        });
        return new PositionsResult(newOrder, moveRoots, changed);
    }

    public sealed record SectionStepDestination(long SectionId, long? ParentId, long? AfterId);

    public static SectionStepDestination? PlanSectionStep(
        IReadOnlyCollection<Section> sections, long sectionId, int direction)
    {
        if (direction is not (-1 or 1)) return null;
        Dictionary<long, Section> byId;
        try { byId = ValidateSections(sections); }
        catch (InvalidOperationException) { return null; }
        if (!byId.TryGetValue(sectionId, out var moving)) return null;
        var siblings = sections.Where(r => r.ParentId == moving.ParentId)
            .OrderBy(r => r.Order).ThenBy(r => r.Id).ToArray();
        var index = Array.FindIndex(siblings, r => r.Id == sectionId);
        if (index < 0 || index + direction < 0 || index + direction >= siblings.Length) return null;
        var anchorIndex = direction < 0 ? index - 2 : index + 1;
        return new(sectionId, moving.ParentId, anchorIndex < 0 ? null : siblings[anchorIndex].Id);
    }

    public sealed record SectionJumpChoice(long? AfterId, string Label, long? ParentId = null)
    {
        public long PickerId => AfterId ?? ParentId ?? 0; // native child/root ID, or document start
    }

    /// <summary>Explicit native destinations; by default only siblings.
    /// A caller with the reparent writer may additionally offer other root sections.</summary>
    public static IReadOnlyList<SectionJumpChoice> SectionJumpChoices(
        IReadOnlyCollection<Section> sections, long sectionId, bool allowReparent = false)
    {
        Dictionary<long, Section> byId;
        try { byId = ValidateSections(sections); }
        catch (InvalidOperationException) { return Array.Empty<SectionJumpChoice>(); }
        if (!byId.TryGetValue(sectionId, out var moving)) return Array.Empty<SectionJumpChoice>();
        var siblings = sections.Where(r => r.ParentId == moving.ParentId)
            .OrderBy(r => r.Order).ThenBy(r => r.Id).ToArray();
        var current = Array.FindIndex(siblings, r => r.Id == sectionId);
        if (current < 0) return Array.Empty<SectionJumpChoice>();
        long? currentAfter = current == 0 ? null : siblings[current - 1].Id;
        var choices = new List<SectionJumpChoice>();
        if (currentAfter is not null)
            choices.Add(new(null, moving.ParentId is null ? "В начало сметы" : "В начало системы", moving.ParentId));
        var remaining = siblings.Where(r => r.Id != sectionId).ToArray();
        for (var i = 0; i < remaining.Length; i++)
        {
            var anchor = remaining[i];
            if (anchor.Id == currentAfter) continue;
            var name = Name(anchor);
            var ordinal = i < current ? i + 1 : i + 2;
            choices.Add(new(anchor.Id, i == remaining.Length - 1
                ? $"В конец — после «{name}» (№ {ordinal})"
                : $"После «{name}» (№ {ordinal})", moving.ParentId));
        }
        if (allowReparent && moving.ParentId is long oldParent)
        {
            var children = sections.ToLookup(r => r.ParentId);
            var roots = children[null].OrderBy(r => r.Order).ThenBy(r => r.Id).ToArray();
            for (var i = 0; i < roots.Length; i++)
            {
                var parent = roots[i];
                if (parent.Id == oldParent) continue;
                var label = $"В «{Name(parent)}» (система № {i+1})";
                choices.Add(new(null, $"{label} — в начало", parent.Id));
                var subs = children[parent.Id].OrderBy(r => r.Order).ThenBy(r => r.Id).ToArray();
                for (var j = 0; j < subs.Length; j++)
                    choices.Add(new(subs[j].Id, $"{label} — после «{Name(subs[j])}» (№ {j+1})", parent.Id));
            }
        }
        return choices;

        static string Name(Section section) => string.IsNullOrWhiteSpace(section.Name) ? "Без названия" : section.Name;
    }

    public sealed record StepDestination(long SystemId, IReadOnlyList<long> Roots, long? AfterId);

    /// <summary>Move the selected roots as one block over the previous/next
    /// unselected root, within a single system. Noncontiguous selection is
    /// gathered in document order; selected components resolve to their root.
    /// No implicit move across a system boundary.</summary>
    public static StepDestination? PlanStep(IReadOnlyList<Position> documentOrder,
        IReadOnlyList<long> selected, int direction)
    {
        if (direction is not (-1 or 1) || selected.Count == 0 ||
            selected.Count > MaxPositions || documentOrder.Count > MaxPositions ||
            selected.Distinct().Count() != selected.Count) return null;
        var byId = documentOrder.ToDictionary(p => p.Id);
        if (selected.Any(id => !byId.ContainsKey(id))) return null;
        var rootIds = selected.Select(id => byId[id].ParentId ?? id).ToHashSet();
        if (rootIds.Any(id => !byId.TryGetValue(id, out var root) ||
            root.ParentId is not null || root.SystemId <= 0)) return null;
        if (selected.Any(id => byId[id].SystemId != byId[byId[id].ParentId ?? id].SystemId)) return null;
        // The global ID map already proved uniqueness and validated every selected
        // component against its root. Only selected roots and their neighbour are
        // needed; never materialize or sort all roots to locate a sparse block.
        var system = byId[rootIds.First()].SystemId;
        var ordered = new long[rootIds.Count];
        int found = 0;
        long? previous = null, beforePrevious = null, upAnchor = null;
        bool canMoveUp = false;
        foreach (var row in documentOrder)
        {
            if (row.ParentId is not null || row.SystemId != system) continue;
            if (rootIds.Contains(row.Id))
            {
                if (found == 0)
                {
                    canMoveUp = previous.HasValue;
                    upAnchor = beforePrevious;
                }
                ordered[found++] = row.Id;
                if (found == ordered.Length && direction < 0)
                    return canMoveUp ? new StepDestination(system, ordered, upAnchor) : null;
            }
            else if (found == ordered.Length)
                return new StepDestination(system, ordered, row.Id); // first root after the last selection
            beforePrevious = previous;
            previous = row.Id;
        }
        // Missing roots here also covers a mixed-system selection. Down at the
        // end of the document has no next root; neither case submits a move.
        return null;
    }

    public static bool ChangesPositionSystems(IReadOnlyCollection<Position> source, PositionsResult plan)
    {
        var systems = source.ToDictionary(p => p.Id, p => p.SystemId);
        return plan.Assignments.Count != systems.Count ||
            plan.Assignments.Any(p => !systems.TryGetValue(p.Id, out var system) || system != p.SystemId);
    }

    public static SectionsResult PlaceGroup(
        IReadOnlyCollection<Section> source, long movingSystem, long? afterSystem)
    {
        var byId = ValidateSections(source);
        if (!byId.TryGetValue(movingSystem, out var moving))
            throw new InvalidOperationException("Перетаскиваемая система не найдена.");
        var movingRoot = moving.ParentId ?? movingSystem;
        long? afterRoot = null;
        if (afterSystem is long id)
        {
            if (!byId.TryGetValue(id, out var row))
                throw new InvalidOperationException("Система назначения удалена.");
            afterRoot = row.ParentId ?? row.Id;
            if (afterRoot == movingRoot)
                throw new InvalidOperationException("Нельзя переместить систему после себя.");
        }

        var groups = Groups(source);
        var group = groups.Single(x => x[0].Id == movingRoot);
        groups.Remove(group);
        var index = afterRoot is long after
            ? groups.FindIndex(x => x[0].Id == after) + 1 : 0;
        if (afterRoot is not null && index == 0)
            throw new InvalidOperationException("Система назначения исчезла.");
        groups.Insert(index, group);
        return ToSectionResult(byId, groups);
    }

    public static SectionsResult PlaceSubsection(
        IReadOnlyCollection<Section> source, long subsectionId,
        long targetParent, long? afterSubsection)
    {
        var byId = ValidateSections(source);
        if (!byId.TryGetValue(subsectionId, out var subsection) ||
            subsection.ParentId is null)
            throw new InvalidOperationException("Перетаскивать как подраздел можно только подраздел.");
        if (targetParent == subsectionId)
            throw new InvalidOperationException("Нельзя переместить подраздел в самого себя.");
        if (!byId.TryGetValue(targetParent, out var target))
            throw new InvalidOperationException("Целевая система удалена.");
        targetParent = target.ParentId ?? target.Id;
        if (afterSubsection == subsectionId)
            throw new InvalidOperationException("Нельзя поставить подраздел после самого себя.");

        var groups = Groups(source);
        var src = groups.Single(x => x[0].Id == subsection.ParentId.Value);
        src.RemoveAll(x => x.Id == subsectionId);
        var dst = groups.Single(x => x[0].Id == targetParent);
        var index = 1;
        if (afterSubsection is long anchor)
        {
            index = dst.FindIndex(x => x.Id == anchor) + 1;
            if (index <= 1)
                throw new InvalidOperationException("Якорный подраздел не существует в этой системе.");
        }
        dst.Insert(index, subsection with { ParentId = targetParent });
        return ToSectionResult(byId, groups);
    }

    /// <summary>
    /// Whether a planned section drop changes its parent (financial grouping).
    /// Reordering inside the same parent is safe with existing linked documents;
    /// reparenting requires a SQL Server dependency check.
    /// </summary>
    public static bool ReparentsSection(IReadOnlyCollection<Section> source,
        SectionsResult plan, long sectionId)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(plan);
        var before = source.Single(x => x.Id == sectionId);
        var after = plan.Assignments.Single(x => x.Id == sectionId);
        return before.ParentId != after.ParentId;
    }

    private static List<List<Section>> Groups(IReadOnlyCollection<Section> sections)
    {
        var roots = sections.Where(x => x.ParentId is null)
            .OrderBy(x => x.Order).ThenBy(x => x.Id).ToArray();
        // Index children once; a 10,000-section tree must not rescan
        // every header once per root. Preserve native order/ID tie-breaks.
        var children = sections.Where(x => x.ParentId is not null).ToLookup(x => x.ParentId!.Value);
        return roots.Select(root =>
        {
            var group = new List<Section> { root };
            group.AddRange(children[root.Id].OrderBy(x => x.Order).ThenBy(x => x.Id));
            return group;
        }).ToList();
    }

    // Validate once and reuse the exact membership index for planning.
    private static Dictionary<long, Section> ValidateSections(IReadOnlyCollection<Section> sections)
    {
        if (sections is null || sections.Count == 0 || sections.Count > MaxPositions)
            throw new InvalidOperationException("Список систем пуст или повреждён.");
        var byId = new Dictionary<long, Section>(sections.Count);
        foreach (var section in sections)
            if (section.Id <= 0 || byId.Count == MaxPositions || !byId.TryAdd(section.Id, section))
                throw new InvalidOperationException("Список систем пуст или повреждён.");
        if (byId.Count != sections.Count)
            throw new InvalidOperationException("Список систем пуст или повреждён.");
        foreach (var system in byId.Values)
            if (system.ParentId is long id &&
                (!byId.TryGetValue(id, out var parent) || parent.ParentId is not null))
                throw new InvalidOperationException("Подраздел привязан к чужой системе.");
        return byId;
    }

    private static SectionsResult ToSectionResult(
        IReadOnlyDictionary<long, Section> original, List<List<Section>> groups)
    {
        var flat = new List<SectionAssignment>(original.Count);
        foreach (var group in groups)
            foreach (var item in group)
                flat.Add(new SectionAssignment(item.Id, item.ParentId, flat.Count));
        if (flat.Count != original.Count)
            throw new InvalidOperationException("При переносе потеряна система.");
        return new SectionsResult(flat, flat.Any(x =>
        {
            var before = original[x.Id];
            return before.Order != x.Order || before.ParentId != x.ParentId;
        }));
    }
}
