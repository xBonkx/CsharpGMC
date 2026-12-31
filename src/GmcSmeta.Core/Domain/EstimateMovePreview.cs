namespace GmcSmeta.Core.Domain;

/// <summary>Display-only reorder using the same pure placement planner as SQL.
/// Cross-system transfers preserve the last confirmed financial data; the caller
/// must display dependent amounts as pending until authoritative readback.</summary>
public static class EstimateMovePreview
{
    public static EstimateDocument? TryCreate(EstimateDocument source, IReadOnlyList<long> selected,
        long targetSystem, long? after) =>
        TryCreate(source, selected, targetSystem, after, allowCrossSystem: false, out _);

    public static EstimateDocument? TryCreate(EstimateDocument source, IReadOnlyList<long> selected,
        long targetSystem, long? after, bool allowCrossSystem, out bool moneyPending) =>
        TryCreatePositionPreview(source, selected, targetSystem, after, allowCrossSystem, null, out moneyPending);

    private static EstimateDocument? TryCreatePositionPreview(EstimateDocument source, IReadOnlyList<long> selected,
        long targetSystem, long? after, bool allowCrossSystem, EstimateDragPlan.Position[]? preparedOrder,
        out bool moneyPending)
    {
        moneyPending = false;
        var headers = source.Rows.Where(r => r.IsSystem).ToArray();
        var positions = source.Rows.Where(r => !r.IsSystem).ToArray();
        if (!CompleteSnapshot(source, headers, positions)) return null;
        try
        {
            var sections = headers.Select(r => new EstimateDragPlan.Section(r.SystemId,
                r.ParentSystemId, r.SortKey, r.Name)).ToArray();
            // Arrow planning already made an order vector. Reuse it only
            // after the full snapshot guard and exact ordered tuple comparison.
            var order = preparedOrder is not null && MatchesPositionOrder(preparedOrder, positions)
                ? preparedOrder : positions.Select(r => new EstimateDragPlan.Position(r.Id,
                    r.SystemId, r.ParentPositionId, r.SortKey)).ToArray();
            var plan = EstimateDragPlan.PlacePositions(order, sections, selected, targetSystem, after);
            return RenderPlacement(source,headers,positions,plan,allowCrossSystem,out moneyPending);
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static bool MatchesPositionOrder(EstimateDragPlan.Position[] order, EstimateRow[] positions)
    {
        if (order.Length != positions.Length) return false;
        for (var i = 0; i < order.Length; i++)
        {
            var prepared = order[i];
            var current = positions[i];
            if (prepared.Id != current.Id || prepared.SystemId != current.SystemId ||
                prepared.ParentId != current.ParentPositionId || prepared.Order != current.SortKey) return false;
        }
        return true;
    }

    // Display-only; never supplies membership/order evidence to a writer.
    internal static EstimateDocument? FromTransferAssignments(EstimateDocument source,EstimateDragPlan.PositionsResult plan,
        out bool moneyPending)
    {
        moneyPending = false;
        var headers = source.Rows.Where(r => r.IsSystem).ToArray();
        var positions = source.Rows.Where(r => !r.IsSystem).ToArray();
        if (!CompleteSnapshot(source,headers,positions)) return null;
        return RenderPlacement(source,headers,positions,plan,true,out moneyPending);
    }

    private static EstimateDocument? RenderPlacement(EstimateDocument source,EstimateRow[] headers,EstimateRow[] positions,
        EstimateDragPlan.PositionsResult plan,bool allowCrossSystem,out bool moneyPending)
    {
        moneyPending = false;
        // Do not infer the destination depth from the old root/component.
        // Match EstimateReader: root system level 0, subsection level 1,
        // then positions and their components one/two levels below.
        if (headers.Any(h => h.Level != (h.ParentSystemId is null ? 0 : 1)))
            return null;
        bool changesSystems = false;
        var byId = positions.ToDictionary(r => (long)r.Id);
        var assignments = plan.Assignments.ToLookup(r => r.SystemId);
        var next = new List<EstimateRow>(source.Rows.Count);
        foreach (var header in headers)
        {
            next.Add(header);
            foreach (var assignment in assignments[header.SystemId])
            {
                if (!byId.Remove(assignment.Id,out var row)) return null;
                if (row.SystemId != header.SystemId)
                {
                    if (!allowCrossSystem || source.MoneyFromStages) return null;
                    changesSystems = true;
                    row = row with
                    {
                        SystemId = header.SystemId,
                        Level = header.Level + (row.IsSub ? 2 : 1),
                        ParentSystemId = null
                    };
                }
                next.Add(row);
            }
        }
        if (byId.Count != 0) return null;
        var result = Renumber(source, next);
        moneyPending = result is not null && changesSystems;
        return result;
    }

    /// <summary>Reorder a whole system (including its subsections) or move a
    /// subsection. Position ownership stays unchanged; only the subsection's
    /// parent and display order may change.</summary>
    public static EstimateDocument? TryCreateSection(EstimateDocument source, long sectionId,
        long? targetParent, long? after, bool allowReparent, out bool moneyPending)
    {
        moneyPending = false;
        var headers = source.Rows.Where(r => r.IsSystem).ToArray();
        var positions = source.Rows.Where(r => !r.IsSystem).ToArray();
        // Sibling section order does not submit or mutate any positions. Keep
        // the position budget for position moves and financial reparenting.
        var siblingOrder = headers.Any(r => r.SystemId == sectionId && r.ParentSystemId == targetParent);
        if (!CompleteSnapshot(source, headers, positions, allowLargePositionCount: siblingOrder)) return null;
        try
        {
            var sections = headers.Select(r => new EstimateDragPlan.Section(r.SystemId,
                r.ParentSystemId, r.SortKey, r.Name)).ToArray();
            var moving = sections.SingleOrDefault(r => r.Id == sectionId);
            if (moving is null || (moving.ParentId is null) != (targetParent is null)) return null;
            var plan = targetParent is long parent
                ? EstimateDragPlan.PlaceSubsection(sections, sectionId, parent, after)
                : EstimateDragPlan.PlaceGroup(sections, sectionId, after);
            var reparent = EstimateDragPlan.ReparentsSection(sections, plan, sectionId);
            if (reparent && (!allowReparent || source.MoneyFromStages)) return null;
            var byId = headers.ToDictionary(r => (long)r.SystemId);
            var bySection = positions.ToLookup(r => (long)r.SystemId);
            var next = new List<EstimateRow>(source.Rows.Count);
            foreach (var assignment in plan.Assignments)
            {
                var header = byId[assignment.Id];
                var parentId = assignment.ParentId is long id ? checked((int)id) : (int?)null;
                next.Add(header.ParentSystemId == parentId ? header : header with { ParentSystemId = parentId });
                next.AddRange(bySection[assignment.Id]);
            }
            var result = Renumber(source, next);
            moneyPending = result is not null && reparent;
            return result;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Mirror MovePosition's sibling-only component swap without
    /// normalising the selected component to its root. The confirmed snapshot
    /// remains untouched; a malformed or incomplete hierarchy has no preview.</summary>
    public static EstimateDocument? TryCreateComponentStep(EstimateDocument source,
        long positionId, int direction)
    {
        if (direction is not (-1 or 1) || positionId <= 0) return null;
        var headers = source.Rows.Where(r => r.IsSystem).ToArray();
        var positions = source.Rows.Where(r => !r.IsSystem).ToArray();
        if (!CompleteSnapshot(source, headers, positions)) return null;
        var row = positions.SingleOrDefault(r => r.Id == positionId);
        if (row is not { IsSub: true, ParentPositionId: int parentId }) return null;
        var parent = positions.SingleOrDefault(r => r.Id == parentId);
        if (parent is null || parent.IsSub || parent.ParentPositionId is not null ||
            parent.SystemId != row.SystemId || row.Level != parent.Level + 1 ||
            !headers.Any(h => h.SystemId == row.SystemId)) return null;

        var siblings = positions.Where(r => r.ParentPositionId == parentId).ToArray();
        var siblingIds = siblings.Select(r => r.Id).ToHashSet();
        // SQL TreeOrder produces a contiguous sibling block immediately after
        // its root. Reject a snapshot with foreign, nested or misplaced rows.
        if (siblings.Any(r => !r.IsSub || r.SystemId != parent.SystemId ||
                r.Level != parent.Level + 1) ||
            !siblings.Select(r => r.SortKey).SequenceEqual(
                Enumerable.Range(parent.SortKey + 1, siblings.Length)) ||
            positions.Any(r => r.ParentPositionId is int id && siblingIds.Contains(id))) return null;
        var index = Array.FindIndex(siblings, r => r.Id == positionId);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= siblings.Length) return null;
        var next = source.Rows.ToList();
        var a = row.SortKey;
        var b = siblings[target].SortKey;
        (next[a], next[b]) = (next[b], next[a]);
        return Renumber(source, next);
    }

    // Section order does not own position values. Move complete contiguous blocks
    // of the current native snapshot, never reconstruct a position from history.
    internal static EstimateDocument? TryCreateSectionOrder(EstimateDocument source, IReadOnlyList<long> order)
    {
        var headers = source.Rows.Where(r => r.IsSystem).ToArray();
        if (order.Count != headers.Length || headers.Length is < 2 or > EstimateDragPlan.MaxPositions ||
            headers[0].SortKey != 0 || !CompleteSnapshot(source, headers,
                source.Rows.Where(r => !r.IsSystem).ToArray(), allowLargePositionCount: true) ||
            source.NativePositionOrders is not { } native || native.Count != source.Positions) return null;

        var ends = headers.Select((h, i) => (h, end: i + 1 < headers.Length ? headers[i + 1].SortKey : source.Rows.Count))
            .ToDictionary(b => (long)b.h.SystemId);
        var next = new List<EstimateRow>(source.Rows.Count);
        int? rootSystem = null;
        foreach (var id in order)
        {
            if (!ends.Remove(id, out var block)) return null;
            var header = block.h;
            if (header.ParentSystemId is null) rootSystem = header.SystemId;
            else if (header.ParentSystemId != rootSystem) return null;
            if (header.Level != (header.ParentSystemId is null ? 0 : 1)) return null;
            next.Add(header);
            int? root = null;
            for (var i = header.SortKey + 1; i < block.end; i++)
            {
                var row = source.Rows[i];
                if (row.Id <= 0 || row.SystemId != id || !native.TryGetValue(row.Id, out var basis) ||
                    basis.SystemId != id || basis.ParentId != row.ParentPositionId ||
                    row.IsSub != row.ParentPositionId.HasValue || row.Level != header.Level + (row.IsSub ? 2 : 1) ||
                    row.IsSub && row.ParentPositionId != root) return null;
                if (!row.IsSub) root = row.Id;
                next.Add(row);
            }
        }
        return Renumber(source, next);
    }

    // Display a complete, already-proved order of one section. Reuse the same
    // canonical numbering as a forward move; the confirmed source is untouched.
    internal static EstimateDocument? TryCreatePositionOrder(EstimateDocument source, int system,
        IReadOnlyList<long> order)
    {
        if (order.Count is < 2 or > EstimateDragPlan.MaxPositions) return null;
        var positions = source.Rows.Where(r => !r.IsSystem).ToArray();
        if (!CompleteSnapshot(source, source.Rows.Where(r => r.IsSystem).ToArray(), positions,
                allowLargePositionCount: true)) return null;
        var members = positions.Where(r => r.SystemId == system).ToDictionary(r => (long)r.Id);
        if (members.Count != order.Count) return null;
        var rows = source.Rows.ToList();
        var header = rows.FindIndex(r => r.IsSystem && r.SystemId == system);
        if (header < 0 || order.Count > rows.Count - header - 1) return null;
        long? parent = null;
        for (var i = 0; i < order.Count; i++)
        {
            var slot = header + 1 + i;
            if (source.Rows[slot].IsSystem || source.Rows[slot].SystemId != system ||
                !members.Remove(order[i], out var row) || order[i] <= 0 ||
                row.IsSub != row.ParentPositionId.HasValue ||
                row.ParentPositionId is int ancestor && ancestor != parent) return null;
            if (!row.IsSub) parent = row.Id;
            rows[slot] = row;
        }
        return Renumber(source, rows);
    }

    // A queued arrow step owns immutable IDs/anchor and its display snapshot.
    // None of these plans changes financial ownership or crosses a parent boundary.
    public abstract record ArrowStep(EstimateDocument Preview)
    {
        // True only when this command changes financial ownership. The UI
        // accumulates this flag across the burst until authoritative readback.
        public bool ChangesMoneyOwner { get; init; }
        public long? ExpandDestination { get; init; }
    }
    public sealed record PositionsArrowStep(EstimateDragPlan.StepDestination Destination,
        EstimateDocument Preview) : ArrowStep(Preview);
    public sealed record ComponentArrowStep(long SystemId, long PositionId, int Direction,
        EstimateDocument Preview) : ArrowStep(Preview);
    public sealed record SectionArrowStep(EstimateDragPlan.SectionStepDestination Destination,
        EstimateDocument Preview) : ArrowStep(Preview);

    public static ArrowStep? TryPlanArrowStep(EstimateDocument source,
        IReadOnlyList<EstimateRow> selected, int direction)
    {
        if (direction is not (-1 or 1) || selected.Count == 0 ||
            selected.Count > EstimateDragPlan.MaxPositions ||
            selected.Select(r => r.SortKey).Distinct().Count() != selected.Count ||
            selected.Any(r => (r.IsAreaSummary && (r.IsSystem || r.IsSub || r.ParentPositionId is not null)) || r.SystemId <= 0 ||
                r.SortKey < 0 || r.SortKey >= source.Rows.Count ||
                source.Rows[r.SortKey] != r || (!r.IsSystem && r.Id <= 0))) return null;

        var row = selected[0];
        if (selected.Any(r => r.IsSystem))
        {
            if (selected.Count != 1 || !row.IsSystem) return null;
            var sections = source.Rows.Where(r => r.IsSystem).Select(r =>
                new EstimateDragPlan.Section(r.SystemId, r.ParentSystemId, r.SortKey, r.Name)).ToArray();
            var step = EstimateDragPlan.PlanSectionStep(sections, row.SystemId, direction);
            if (step is null) return null;
            var preview = TryCreateSection(source, step.SectionId, step.ParentId,
                step.AfterId, allowReparent: false, out var moneyPending);
            return preview is not null && !moneyPending ? new SectionArrowStep(step, preview) : null;
        }

        if (selected.Count == 1 && row.IsSub)
        {
            var preview = TryCreateComponentStep(source, row.Id, direction);
            return preview is not null
                ? new ComponentArrowStep(row.SystemId, row.Id, direction, preview) : null;
        }

        var order = source.PositionsInOrder.Select(r => new EstimateDragPlan.Position(
            r.Id, r.SystemId, r.ParentPositionId, r.SortKey)).ToArray();
        // Reject corrupt duplicate IDs before PlanStep builds its ID map.
        if (order.Select(r => r.Id).Distinct().Count() != order.Length) return null;
        var destination = EstimateDragPlan.PlanStep(order, selected.Select(r => (long)r.Id).ToArray(), direction);
        if (destination is null) return null;
        var next = TryCreatePositionPreview(source, destination.Roots, destination.SystemId,
            destination.AfterId, false, order, out _);
        return next is not null ? new PositionsArrowStep(destination, next) : null;
    }

    // Explicit drag anchors use the same immutable commands as arrows.
    // Cross-owner placement requires an explicit opt-in and pending money.
    public static ArrowStep? TryPlanPositionPlacement(EstimateDocument source,
        IReadOnlyList<long> roots, long targetSystem, long? after, bool allowCrossSystem = false)
    {
        if (roots.Count == 0 || roots.Count > EstimateDragPlan.MaxPositions ||
            roots.Distinct().Count() != roots.Count || roots.Contains(after ?? 0)) return null;
        var ids = roots.ToHashSet();
        var rows = source.PositionsInOrder.Where(r => ids.Contains(r.Id)).ToArray();
        if (rows.Length != roots.Count || rows.Any(r => r.IsSub ||
            r.ParentPositionId is not null || r.Id <= 0)) return null;
        var next = TryCreate(source, roots, targetSystem, after, allowCrossSystem, out var moneyPending);
        return next is not null && !source.Rows.SequenceEqual(next.Rows)
            ? new PositionsArrowStep(new(targetSystem, roots.ToArray(), after), next)
            {
                ChangesMoneyOwner = moneyPending,
                ExpandDestination = moneyPending ? targetSystem : null
            } : null;
    }

    public static ArrowStep? TryPlanSectionPlacement(EstimateDocument source,
        long sectionId, long? parent, long? after, bool allowReparent = false)
    {
        var matches = source.Rows.Where(r => r.IsSystem && r.SystemId == sectionId).Take(2).ToArray();
        if (matches.Length != 1 || sectionId <= 0 || after == sectionId) return null;
        var row = matches[0];
        if ((row.ParentSystemId is null) != (parent is null) ||
            (!allowReparent && row.ParentSystemId != parent)) return null;
        if (parent is long parentId && !source.Rows.Any(r =>
            r.IsSystem && r.SystemId == parentId && r.ParentSystemId is null)) return null;
        // A root anchor must be a root; a subsection anchor must have the
        // same parent. Do not silently normalize a foreign anchor.
        if (after is long anchor && !source.Rows.Any(r => r.IsSystem &&
            r.SystemId == anchor && r.ParentSystemId == parent)) return null;
        var next = TryCreateSection(source, sectionId, parent, after,
            allowReparent, out var moneyPending);
        return next is not null && !source.Rows.SequenceEqual(next.Rows)
            ? new SectionArrowStep(new(sectionId, parent, after), next)
            {
                ChangesMoneyOwner = moneyPending,
                ExpandDestination = moneyPending ? parent : null
            } : null;
    }

    private static bool CompleteSnapshot(EstimateDocument source, EstimateRow[] headers, EstimateRow[] positions,
        bool allowLargePositionCount = false)
    {
        return !(headers.Length != source.Systems || positions.Length != source.Positions ||
            positions.Length != source.Totals.Positions ||
            (!allowLargePositionCount && positions.Length > EstimateDragPlan.MaxPositions) ||
            headers.Select(r => r.SystemId).Distinct().Count() != headers.Length ||
            positions.Select(r => r.Id).Distinct().Count() != positions.Length ||
            !positions.SequenceEqual(source.PositionsInOrder) ||
            !source.Rows.Select(r => r.SortKey).SequenceEqual(Enumerable.Range(0, source.Rows.Count)) );
    }

    private static EstimateDocument? Renumber(EstimateDocument source, List<EstimateRow> next)
    {
        if (next.Count != source.Rows.Count) return null;
        // Exact reader convention; manual labels are never rewritten.
        int number = 1;
        Span<char> buffer = stackalloc char[32];
        string Number(EstimateRow row, Span<char> scratch)
        {
            if (source.PrintManualNumbering) return row.Num;
            if (row.IsSystem ? row.Name == "Без системы" : row.IsSub || row.OutOfKp) return "";
            var value = number++;
            // Mirror the same current-culture ToString and ordinal comparison.
            // Unchanged labels already belong to this immutable row; never
            // allocate their formatted string just to compare it and discard it.
            return value.TryFormat(scratch, out var written) && row.Num is not null &&
                row.Num.AsSpan().SequenceEqual(scratch[..written]) ? row.Num : value.ToString();
        }
        foreach (var row in source.Rows)
            if (row.Num != Number(row, buffer)) return null;
        number = 1;
        for (var i = 0; i < next.Count; i++)
        {
            var row = next[i];
            var num = Number(row, buffer);
            if (row.SortKey != i || row.Num != num) next[i] = row with { SortKey = i, Num = num };
        }
        return source with { Rows = next, PositionsInOrder = next.Where(r => !r.IsSystem).ToArray() };
    }
}
