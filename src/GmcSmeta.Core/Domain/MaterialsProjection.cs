using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Raw material display amounts and group projections; formatting and WPF rows stay in the view.</summary>
public static class MaterialsProjection
{
    public sealed record PositionValues(decimal? UnitCost, decimal Amount, decimal? CostSum,
        decimal? Markup, decimal? Margin, bool MarkupWarn, bool NoCost, bool NoPrice);

    internal static (bool NoCost, bool NoPrice) MissingFlags(CostMaterialsPosition p, decimal? cost) =>
        (p.ParentId is null && cost is null && p.Price != 0m && !p.Work,
         p.ParentId is null && p.Price == 0m);

    public static PositionValues Position(CostMaterialsPosition p)
    {
        var sub = p.ParentId is not null;
        var cost = p.UnitCost;
        var amount = Money.Amount(p.Qty, p.Price);
        decimal? costSum = cost is decimal unit ? Money.Amount(p.Qty, unit) : null;
        decimal? markup = !sub && p.Price != 0m && cost is decimal c && c != 0m
            ? (p.Price / c - 1m) * 100m : null;
        decimal? margin = markup is not null ? Money.Round2(amount - cost!.Value * p.Qty) : null;
        var flags = MissingFlags(p, cost);
        return new(cost, amount, costSum, markup, margin,
            markup is decimal value && (value > 300m || value < 0m), flags.NoCost, flags.NoPrice);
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
            !CostReadbackEquality.Ordered(preview.Positions, observed.Positions, token,
                static (before, after) => before.SameNativeInputs(after)))
            return null;
        return equivalent;
    }

    /// <summary>Optimistic display only; SQL still validates and executes the
    /// accepted edit even if the display values are already equal.</summary>
    internal static readonly Func<CostMaterialsPosition, long> PreviewRowId = static row => row.Id;

    public static CostMaterialsData PreviewRows(CostMaterialsData data, IReadOnlySet<long> ids,
        Func<CostMaterialsPosition, CostMaterialsPosition> project)
    {
        var next = CostRowPreview.MapSelectedById(data.Positions, ids, PreviewRowId, project);
        return ReferenceEquals(next, data.Positions) ? data : data with { Positions = next };
    }

    internal static CostMaterialsData PreviewTransfer(CostMaterialsData snapshot, IReadOnlyList<SqlWriteChange> changes)
    {
        // This is the existing writer's complete PlacePositions result, not a second move planner.
        var systems = changes.Where(c => c.Target.Field == "system_id").ToDictionary(c => c.Target.Id, c => (long)c.Desired.Value!);
        var order = changes.Where(c => c.Target.Field == "order").ToDictionary(c => c.Target.Id, c => (int)c.Desired.Value!);
        var rank = snapshot.Systems.Select((sys, i) => (sys.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var positions = snapshot.Positions.OrderBy(p => rank[systems[p.Id]]).ThenBy(p => order[p.Id]).ThenBy(p => p.Id)
            .Select(p => p.SystemId == systems[p.Id] ? p : p with { SystemId = systems[p.Id] }).ToArray();
        return snapshot with { Positions = positions };
    }

    /// <summary>Optimistic transport display only. Preserve the existing
    /// snapshot on an exact no-op; the caller must still submit its SQL command.</summary>
    public static CostMaterialsData PreviewTransport(CostMaterialsData data, decimal? cost,
        decimal amount, string note) =>
        data.TransportCost == cost && data.TransportAmount == amount && data.TransportNoteJson == note
            ? data
            : data with { TransportCost = cost, TransportAmount = amount, TransportNoteJson = note };

    // Per-projection display index. Section and position IDs can coincide, so roots and
    // children are separate key spaces. Append in native order, even for interleaved rows.
    internal sealed class KpBands
    {
        private readonly Dictionary<(bool Child, long Owner), List<CostMaterialsPosition>> _rows = [];
        internal void Add(CostMaterialsPosition row)
        {
            var key = row.ParentId is long parent ? (true, parent) : (false, row.SystemId);
            if (!_rows.TryGetValue(key, out var band)) _rows.Add(key, band = []);
            band.Add(row);
        }
        internal IReadOnlyList<CostMaterialsPosition> Get(bool child, long owner) =>
            _rows.TryGetValue((child, owner), out var band) ? band : Array.Empty<CostMaterialsPosition>();

        internal static KpBands From(IReadOnlyList<CostMaterialsPosition> rows, CancellationToken token)
        {
            var bands = new KpBands();
            foreach (var row in rows) { token.ThrowIfCancellationRequested(); bands.Add(row); }
            return bands;
        }
    }

    /// <summary>One lookup preparation for detached workers and UI fallback.
    /// TopIndices remain valid across verified non-structural refreshes.</summary>
    public static (List<CostMaterialsPosition> Top, Dictionary<long, CostMaterialsPosition> ById,
        Dictionary<long, int> TopIndices) BuildLookup(IReadOnlyList<CostMaterialsPosition> rows,
        CancellationToken token = default) => BuildLookup(rows, token, null);

    internal static (List<CostMaterialsPosition> Top, Dictionary<long, CostMaterialsPosition> ById,
        Dictionary<long, int> TopIndices) BuildLookup(IReadOnlyList<CostMaterialsPosition> rows,
        CancellationToken token, KpBands? bands)
    {
        token.ThrowIfCancellationRequested();
        var top = new List<CostMaterialsPosition>();
        var byId = new Dictionary<long, CostMaterialsPosition>(rows.Count);
        var topIndices = new Dictionary<long, int>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.ParentId is null)
            {
                topIndices[row.Id] = top.Count;
                top.Add(row);
            }
            byId[row.Id] = row;
            bands?.Add(row);
        }
        return (top, byId, topIndices);
    }

    /// <summary>Refresh Dispatcher-owned lookups for the exact previous snapshot.
    /// No mutation until the complete stable ID/parent/order proof succeeds.
    /// Large/ambiguous/structural changes use the caller's full rebuild.</summary>
    public static bool TryRefreshLookup(IReadOnlyList<CostMaterialsPosition> previous,
        IReadOnlyList<CostMaterialsPosition> next, List<CostMaterialsPosition> top,
        Dictionary<long, CostMaterialsPosition> byId, int maxChanged = 128,
        IReadOnlyDictionary<long, int>? topIndices = null)
    {
        if (previous.Count != next.Count || byId.Count != previous.Count) return false;
        // The optional ordinal map is created alongside Top and ById and
        // remains paired with them. Without that proof retain the old scan.
        var sparse = topIndices is not null && topIndices.Count == top.Count
            ? CostRowPreview.TryGetChangedIndices(previous, next) : null;
        List<(CostMaterialsPosition Row, int TopIndex)>? changes = null;
        var topIndex = 0;
        foreach (var i in (IEnumerable<int>?)sparse ?? Enumerable.Range(0, previous.Count))
        {
            var old = previous[i];
            var row = next[i];
            var index = -1;
            if (old.ParentId is null)
            {
                if (sparse is null) index = topIndex++;
                else if (!topIndices!.TryGetValue(old.Id, out index) || index < 0) return false;
            }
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
        if (sparse is null && topIndex != top.Count) return false;
        if (changes is not null)
            foreach (var (row, index) in changes)
            {
                byId[row.Id] = row;
                if (index >= 0) top[index] = row;
            }
        return true;
    }

    public static Dictionary<long, string> SystemLabels(
        IEnumerable<(long Id, string Name, bool IsSub, long? ParentId)> systems) =>
        SummarySystemSelection.DirectParentLabels(systems.Select(s =>
            (s.Id, s.Name, s.IsSub ? s.ParentId : null)), " > ");

    public sealed record SupplierGroup(string Supplier, List<CostMaterialsPosition> Members, decimal Cost);

    internal static IEnumerable<(string Key,List<CostMaterialsPosition> Members)> SupplierBands(
        IEnumerable<CostMaterialsPosition> top,CancellationToken token=default) =>
        CostViewGroups.BySupplier(top,static p=>p.Supplier,token);

    public static IEnumerable<SupplierGroup> SupplierGroups(IEnumerable<CostMaterialsPosition> top)
    {
        foreach (var g in SupplierBands(top))
            yield return new SupplierGroup(g.Key, g.Members, g.Members.Sum(p => (p.UnitCost ?? 0m) * p.Qty));
    }
}
