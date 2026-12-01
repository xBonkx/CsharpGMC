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
        long targetSystem, long? after, bool allowCrossSystem, out bool moneyPending)
    {
        moneyPending = false;
        var headers = source.Rows.Where(r => r.IsSystem).ToArray();
        var positions = source.Rows.Where(r => !r.IsSystem).ToArray();
        if (headers.Length != source.Systems || positions.Length != source.Positions ||
            positions.Length != source.Totals.Positions || positions.Length > EstimateDragPlan.MaxPositions ||
            headers.Select(r => r.SystemId).Distinct().Count() != headers.Length ||
            positions.Select(r => r.Id).Distinct().Count() != positions.Length ||
            !positions.SequenceEqual(source.PositionsInOrder) ||
            !source.Rows.Select(r => r.SortKey).SequenceEqual(Enumerable.Range(0, source.Rows.Count)))
            return null;
        try
        {
            var sections = headers.Select(r => new EstimateDragPlan.Section(r.SystemId,
                r.ParentSystemId, r.SortKey, r.Name)).ToArray();
            var order = positions.Select(r => new EstimateDragPlan.Position(r.Id,
                r.SystemId, r.ParentPositionId, r.SortKey)).ToArray();
            var plan = EstimateDragPlan.PlacePositions(order, sections, selected, targetSystem, after);
            var changesSystems = EstimateDragPlan.ChangesPositionSystems(order, plan);
            if (changesSystems && (!allowCrossSystem || source.MoneyFromStages)) return null;
            // Do not infer the destination depth from the old root/component.
            // Match EstimateReader: root system level 0, subsection level 1,
            // then positions and their components one/two levels below.
            if (headers.Any(h => h.Level != (h.ParentSystemId is null ? 0 : 1)))
                return null;
            var byId = positions.ToDictionary(r => (long)r.Id);
            var assignments = plan.Assignments.ToLookup(r => r.SystemId);
            // Validate automatic numbering against the exact reader convention.
            // Manual form numbers are never rewritten, including duplicate/blank labels.
            int number = 1;
            string Number(EstimateRow row) => source.PrintManualNumbering ? row.Num :
                row.IsSystem ? (row.Name == "Без системы" ? "" : (number++).ToString()) :
                row.IsSub || row.OutOfKp ? "" : (number++).ToString();
            if (!source.Rows.All(r => r.Num == Number(r))) return null;
            number = 1;
            var next = new List<EstimateRow>(source.Rows.Count);
            void Append(EstimateRow row)
            {
                var num = Number(row);
                next.Add(row.SortKey == next.Count && row.Num == num
                    ? row : row with { SortKey = next.Count, Num = num });
            }
            foreach (var header in headers)
            {
                Append(header);
                foreach (var assignment in assignments[header.SystemId])
                {
                    var row = byId[assignment.Id];
                    if (row.SystemId != header.SystemId)
                        row = row with
                        {
                            SystemId = header.SystemId,
                            Level = header.Level + (row.IsSub ? 2 : 1),
                            ParentSystemId = null
                        };
                    Append(row);
                }
            }
            if (next.Count != source.Rows.Count) return null;
            moneyPending = changesSystems;
            return source with { Rows = next, PositionsInOrder = next.Where(r => !r.IsSystem).ToArray() };
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
}
