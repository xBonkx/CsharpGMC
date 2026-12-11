using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Raw material display amounts and group projections; formatting and WPF rows stay in the view.</summary>
public static class MaterialsProjection
{
    public sealed record PositionValues(decimal? UnitCost, decimal Amount, decimal? CostSum,
        decimal? Markup, decimal? Margin, bool MarkupWarn, bool NoCost, bool NoPrice);

    public static PositionValues Position(CostMaterialsPosition p)
    {
        var sub = p.ParentId is not null;
        var cost = p.UnitCost;
        var amount = Money.Round2(p.Qty * p.Price);
        decimal? costSum = cost is decimal unit ? Money.Round2(unit * p.Qty) : null;
        decimal? markup = !sub && p.Price != 0m && cost is decimal c && c != 0m
            ? (p.Price / c - 1m) * 100m : null;
        decimal? margin = markup is not null ? Money.Round2(amount - cost!.Value * p.Qty) : null;
        return new(cost, amount, costSum, markup, margin,
            markup is decimal value && (value > 300m || value < 0m),
            !sub && cost is null && p.Price != 0m && !p.Work, !sub && p.Price == 0m);
    }

    /// <summary>Keep immutable display collections only after a complete SQL
    /// readback proves their equality in original order. Return a NEW record
    /// from the authoritative read, not the optimistic object: the write
    /// queue still owns its actual SQL revision, baseline and receipt.</summary>
    public static CostMaterialsData? TryReuseEqualReadback(CostMaterialsData preview, CostMaterialsData observed,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        // Record equality checks all other stored fields (including lock and
        // transport metadata). Never reuse by price or totals alone.
        var equivalent = observed with { Systems = preview.Systems, Positions = preview.Positions };
        if (preview != equivalent ||
            !CostReadbackEquality.Ordered(preview.Systems, observed.Systems, token) ||
            !CostReadbackEquality.Ordered(preview.Positions, observed.Positions, token))
            return null;
        return equivalent;
    }

    /// <summary>Optimistic display only; SQL still validates and executes the
    /// accepted edit even if the display values are already equal.</summary>
    public static CostMaterialsData PreviewRows(CostMaterialsData data, IReadOnlySet<long> ids,
        Func<CostMaterialsPosition, CostMaterialsPosition> project)
    {
        CostMaterialsPosition[]? next = null;
        for (var i = 0; i < data.Positions.Count; i++)
        {
            var old = data.Positions[i];
            if (!ids.Contains(old.Id)) continue;
            var updated = project(old);
            if (updated == old) continue;
            next ??= data.Positions.ToArray();
            next[i] = updated;
        }
        return next is null ? data : data with { Positions = next };
    }

    /// <summary>Optimistic transport display only. Preserve the existing
    /// snapshot on an exact no-op; the caller must still submit its SQL command.</summary>
    public static CostMaterialsData PreviewTransport(CostMaterialsData data, decimal? cost,
        decimal amount, string note) =>
        data.TransportCost == cost && data.TransportAmount == amount && data.TransportNoteJson == note
            ? data
            : data with { TransportCost = cost, TransportAmount = amount, TransportNoteJson = note };

    /// <summary>Refresh Dispatcher-owned lookups for the exact previous snapshot.
    /// No mutation until the complete stable ID/parent/order proof succeeds.
    /// Large/ambiguous/structural changes use the caller's full rebuild.</summary>
    public static bool TryRefreshLookup(IReadOnlyList<CostMaterialsPosition> previous,
        IReadOnlyList<CostMaterialsPosition> next, List<CostMaterialsPosition> top,
        Dictionary<long, CostMaterialsPosition> byId, int maxChanged = 128)
    {
        if (previous.Count != next.Count || byId.Count != previous.Count) return false;
        List<(CostMaterialsPosition Row, int TopIndex)>? changes = null;
        var topIndex = 0;
        for (var i = 0; i < previous.Count; i++)
        {
            var old = previous[i];
            var row = next[i];
            var index = old.ParentId is null ? topIndex++ : -1;
            if (ReferenceEquals(old, row)) continue;
            if (old.Id != row.Id || old.ParentId != row.ParentId || old.SystemId != row.SystemId ||
                old.IsAreaSummary != row.IsAreaSummary ||
                !byId.TryGetValue(old.Id, out var cached) || !ReferenceEquals(cached, old) ||
                (index >= 0 && (index >= top.Count || !ReferenceEquals(top[index], old))))
                return false;
            changes ??= new();
            if (changes.Count >= maxChanged) return false;
            changes.Add((row, index));
        }
        if (topIndex != top.Count) return false;
        if (changes is not null)
            foreach (var (row, index) in changes)
            {
                byId[row.Id] = row;
                if (index >= 0) top[index] = row;
            }
        return true;
    }

    public static Dictionary<long, string> SystemLabels(
        IEnumerable<(long Id, string Name, bool IsSub, long? ParentId)> systems)
    {
        var list = systems.ToList();
        var names = list.ToDictionary(s => s.Id, s => s.Name);
        return list.ToDictionary(s => s.Id, s => s.IsSub && s.ParentId is long pid && names.TryGetValue(pid, out var name)
            ? name + " > " + s.Name : s.Name);
    }

    public sealed record SupplierGroup(string Supplier, List<CostMaterialsPosition> Members, decimal Cost);

    public static IEnumerable<SupplierGroup> SupplierGroups(IEnumerable<CostMaterialsPosition> top) =>
        top.GroupBy(p => p.Supplier)
            .OrderBy(g => g.Key == "" ? 1 : 0)
            .ThenBy(g => g.Key.ToLowerInvariant(), StringComparer.Ordinal)
            .Select(g => new SupplierGroup(g.Key, g.ToList(), g.Sum(p => (p.UnitCost ?? 0m) * p.Qty)));
}
