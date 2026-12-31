using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Read-only grouping used by Python kp_editor._build_view (same / type).
/// Group keys use the same normalization as the catalog. Original rows,
/// their SortKey, price and SQL order are never modified.
/// </summary>
public static class EstimateGroups
{
    private static readonly Regex Word = new(@"^[\p{L}]+", RegexOptions.CultureInvariant);
    public const string Same = "same";
    public const string Type = "type";

    // Python spec_update.item_key: distinguish grouping from the catalog's
    // historical key. Names normalize ё→е, units also normalize m²/m³.
    // Cache only immutable text, never membership or the current row.
    private static readonly ConditionalWeakTable<string,string> Normalized = new();
    private static string Normalize(string? text) => string.IsNullOrEmpty(text) ? "" :
        Normalized.GetValue(text, static value =>
            Catalog.NormalizeName(value.Replace('ё', 'е').Replace('Ё', 'Е')));

    public static string Key(string? name, string? unit) =>
        Normalize(name) + "\u001f" +
        Normalize(unit).TrimEnd('.').Replace('²', '2').Replace('³', '3');

    public sealed record Group(
        string Key, string TypeKey, string Name, string Unit,
        IReadOnlyList<EstimateRow> Members,
        IReadOnlyList<EstimateRow> Components,
        decimal Quantity, decimal Amount,
        decimal? CommonPrice, decimal? CommonPurchase, decimal? CommonWork,
        bool MissingPrice, int FirstSortKey)
    {
        public IReadOnlyList<int> PositionIds => Members.Select(x => x.Id).ToArray();
        public bool MixedPurchase { get; init; }
        public bool MixedWork { get; init; }
    }

    public sealed record Section(string TypeKey, string Title, decimal Amount,
        int FirstSortKey, IReadOnlyList<Group> Groups);

    public static string TypeOf(string? name)
    {
        var match = Word.Match((name ?? "").Trim());
        return match.Success ? match.Value.ToLowerInvariant().Replace('ё', 'е') : "прочее";
    }

    /// <summary>Immutable authoritative grouping input. Reuse only for the
    /// same SQL row snapshot; never reuse it after a changed document.</summary>
    public sealed class Prepared
    {
        internal Prepared(IReadOnlyList<EstimateRow> rows, Group[] groups)
        {
            Rows = rows;
            Groups = groups;
            // Same mode emits a real root, not a virtual header, only for
            // these complete singleton leaf groups (before search/filter).
            _singletonLeaves = new HashSet<EstimateRow>(groups.Where(g=>g.Members.Count==1 && g.Components.Count==0)
                .Select(g=>g.Members[0]),ReferenceEqualityComparer.Instance);
        }

        private readonly HashSet<EstimateRow> _singletonLeaves;
        public IReadOnlyList<EstimateRow> Rows { get; }
        internal Group[] Groups { get; }
        internal bool IsSingletonLeaf(EstimateRow row)=>_singletonLeaves.Contains(row);
    }

    public static Prepared Prepare(IReadOnlyList<EstimateRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var components = rows.Where(r => r.IsSub && r.ParentPositionId is not null)
            .GroupBy(r => r.ParentPositionId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.SortKey).ToArray());

        var groups = rows.Where(r => !r.IsSystem && !r.IsSub && !r.OutOfKp)
            .GroupBy(r => Key(r.Name, r.Unit), StringComparer.Ordinal)
            .Select(g =>
            {
                var members = g.OrderBy(r => r.SortKey).ToArray();
                var allChildren = members.SelectMany(r =>
                    components.GetValueOrDefault(r.Id) ?? Array.Empty<EstimateRow>()).ToArray();
                var first = members[0];
                decimal quantity = 0, amount = 0;
                decimal? price = first.Price, purchase = first.PurchasePrice, work = first.WorkPrice;
                bool missing = false, mixedPurchase = false, mixedWork = false;
                foreach (var member in members)
                {
                    quantity += member.Qty;
                    amount += member.Amount;
                    mixedPurchase |= first.PurchasePrice != member.PurchasePrice;
                    mixedWork |= first.WorkPrice != member.WorkPrice;
                    if (price != member.Price) price = null;
                    if (purchase != member.PurchasePrice) purchase = null;
                    if (work != member.WorkPrice) work = null;
                    missing |= member.HasNoPrice;
                }
                return new Group(g.Key, TypeOf(first.Name),
                    first.Name, first.Unit, members, allChildren, quantity, amount,
                    price, purchase, work, missing, first.SortKey)
                    { MixedPurchase = mixedPurchase, MixedWork = mixedWork };
            })
            .ToArray();

        return new Prepared(rows, groups);
    }

    // Only the ordinary group's complete prepared price vector can predict its
    // displayed amount. The old reader sums rounded member amounts, not qty*common price.
    // A group label derives from the admitted native postimage, not the editor
    // string. Preserve SQL NULL as distinct from zero and require every member,
    // even no-ops; formula metadata does not supply a monetary value.
    internal sealed record PreparedRateFrame(IReadOnlyDictionary<long, decimal?> Rates, decimal? Uniform, bool IsUniform);

    internal static PreparedRateFrame? PreparedRates(IReadOnlyCollection<long> members,
        string field, IReadOnlyList<SqlWriteChange> changes, bool financialGraph = false)
    {
        if (field is not ("price" or "purchase_price" or "work_price" or "work_cost" or "work_sell")) return null;
        var ids = members.ToHashSet();
        if (ids.Count == 0 || ids.Count != members.Count || ids.Any(id => id <= 0)) return null;
        var values = new Dictionary<long, decimal?>(ids.Count);
        var uniform = new SummaryGroupAccumulator.UniformPrice();
        foreach (var change in changes)
        {
            // A linked financial graph can include related positions, acts and
            // articles. Only its submitted group rate may be painted here; the
            // separate complete-image verifier owns all dependent sums.
            if (change.Target.Entity != SqlWriteEntity.Position || !ids.Contains(change.Target.Id))
            { if (financialGraph) continue; return null; }
            if (change.Target.Field == "formula_" + field) continue;
            if (change.Target.Field != field) { if (financialGraph) continue; return null; }
            if (change.Desired.Value is not (null or double)) return null;
            var value = change.Desired.Value is double native ? native : (double?)null;
            if (value is double amount && (!double.IsFinite(amount) || (field is not ("work_cost" or "work_sell") && amount < 0) || Math.Abs(amount) > (double)NumberText.MaxNumber)) return null;
            decimal? shown = value is double number ? Money.FromDouble(number) : null;
            if (!values.TryAdd(change.Target.Id, shown)) return null;
            uniform.Add(shown, false);
        }
        return values.Count == ids.Count ? new(values, uniform.Value, uniform.IsUniform) : null;
    }

    internal static decimal? PreviewPreparedPriceAmount(EstimateDocument document,
        IReadOnlyList<long> members, decimal displayed, IReadOnlyList<SqlWriteChange> changes)
        => document.Locked || document.MoneyFromStages ? null :
            PreviewPreparedPriceAmount(document.PositionsInOrder, members, displayed, changes);

    // The interactive editor already owns the indexed immutable rows. Validate the
    // same complete vector without walking unrelated positions on the dispatcher.
    internal static decimal? PreviewPreparedPriceAmount(IReadOnlyList<EstimateRow> rows,
        IReadOnlyList<long> members, decimal displayed, IReadOnlyList<SqlWriteChange> changes)
    {
        if (members.Count < 2) return null;
        var ids = members.ToHashSet();
        if (ids.Count != members.Count) return null;
        ArgumentNullException.ThrowIfNull(changes, "source");
        var byId = new Dictionary<long, SqlWriteChange>(ids.Count);
        var duplicatePrice = false;
        foreach (var change in changes)
        {
            if (change.Target.Entity != SqlWriteEntity.Position || !ids.Contains(change.Target.Id) ||
                change.Target.Field is not ("price" or "formula_price")) return null;
            // Formula entries belong to this vector but do not contribute a price.
            // Keep validating later targets even after finding a duplicate price.
            if (change.Target.Field == "price" && !byId.TryAdd(change.Target.Id, change))
                duplicatePrice = true;
        }
        if (duplicatePrice || byId.Count != ids.Count) return null;
        try
        {
            decimal before = 0, after = 0;
            foreach (var row in rows)
            {
                if (!ids.Contains(row.Id)) continue;
                if (!byId.Remove(row.Id, out var change) || row.IsSystem || row.IsSub || row.IsAreaSummary || row.OutOfKp || row.ParentPositionId.HasValue ||
                    change.Expected.Value is not (null or double) || change.Desired.Value is not double next ||
                    !double.IsFinite(next) || next < 0 ||
                    (change.Expected.Value is double old ? !double.IsFinite(old) || Money.FromDouble(old)!=row.Price :
                        row.Price!=0m || row.NativeReadValues?.MatchesSaleBefore("price",change.Expected)!=true) ||
                    row.Amount != Money.Amount(row.Qty, row.Price) ||
                    row.NativeReadValues is {} native && !native.MatchesSaleBefore("price",change.Expected))
                    return null;
                before += row.Amount;
                after += Money.Amount(row.Qty, Money.FromDouble(next));
            }
            return byId.Count == 0 && before == displayed ? after : null;
        }
        catch (OverflowException) { return null; }
    }

    /// <summary>Build groups before filtering, including all equal positions
    /// when a single member matches. Out-of-KP rows remain excluded.</summary>
    public static IReadOnlyList<Section> Build(IReadOnlyList<EstimateRow> rows,
        string mode, string sort = EstimateViewProjection.DocumentOrder,
        string? query = null, bool missingOnly = false,
        IReadOnlyDictionary<string, int>? frozen = null) =>
        BuildPrepared(Prepare(rows), mode, sort, query, missingOnly, frozen);

    public static IReadOnlyList<Section> BuildPrepared(Prepared prepared,
        string mode, string sort = EstimateViewProjection.DocumentOrder,
        string? query = null, bool missingOnly = false,
        IReadOnlyDictionary<string, int>? frozen = null, EstimateSearchIndex? searchIndex = null)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (mode is not (Same or Type))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (!EstimateViewProjection.IsValidSort(sort))
            throw new ArgumentOutOfRangeException(nameof(sort));

        var allowed = string.IsNullOrWhiteSpace(query) ? null
            : EstimateSearchIndex.Apply(prepared.Rows, query, searchIndex).Select(r => r.SortKey).ToHashSet();
        var groups = !missingOnly && allowed is null ? prepared.Groups
            : prepared.Groups.Where(g => !missingOnly || g.MissingPrice)
                .Where(g => allowed is null ||
                    g.Members.Any(r => allowed.Contains(r.SortKey)) ||
                    g.Components.Any(r => allowed.Contains(r.SortKey))).ToArray();

        var field = EstimateViewProjection.SortField(sort);
        var descending = EstimateViewProjection.IsDescending(sort);
        var areaKeys = new EstimateAreaSortKeys(field);
        // Group color depends on all top-level members. Calculate once per
        // visible group rather than rescanning members in every comparison.
        var colorRanks = field == EstimateViewProjection.ByColor
            ? groups.ToDictionary(g => g.Key,
                g => RowColorPalette.Rank(RowColorPalette.Common(g.Members.Select(p => p.CostColor))),
                StringComparer.Ordinal)
            : null;
        int Compare(Group a, Group b)
        {
            if (frozen is not null && frozen.TryGetValue(a.Key, out var ai) &&
                frozen.TryGetValue(b.Key, out var bi) && ai != bi)
                return ai.CompareTo(bi);

            int? groupValue = field switch
            {
                EstimateViewProjection.ByColor => colorRanks![a.Key].CompareTo(colorRanks[b.Key]),
                EstimateViewProjection.ByAmount => a.Amount.CompareTo(b.Amount),
                EstimateViewProjection.ByPrice => (a.CommonPrice ?? 0).CompareTo(b.CommonPrice ?? 0),
                EstimateViewProjection.ByQuantity => a.Quantity.CompareTo(b.Quantity),
                EstimateViewProjection.ByPurchase => Nullable.Compare(a.CommonPurchase, b.CommonPurchase),
                EstimateViewProjection.ByWork => Nullable.Compare(a.CommonWork, b.CommonWork),
                EstimateViewProjection.ByWorkTotal => Nullable.Compare(a.CommonWork * a.Quantity, b.CommonWork * b.Quantity),
                _ => null
            };
            // Name, unit and document ordinal belong to the first member, as
            // do the remaining non-aggregate keys. Use the ordinary KP order.
            if (groupValue is not int value)
                return EstimateViewProjection.Compare(a.Members[0], b.Members[0], field, descending, null, areaKeys);
            return value != 0 ? (descending ? -Math.Sign(value) : value)
                : a.FirstSortKey.CompareTo(b.FirstSortKey);
        }

        var comparer = Comparer<Group>.Create(Compare);
        if (mode == Same)
        {
            var sorted = groups.OrderBy(g => g, comparer).ToArray();
            return new[] { new Section("", "", sorted.Sum(g => g.Amount),
                sorted.Length > 0 ? sorted.Min(g => g.FirstSortKey) : 0, sorted) };
        }

        // Type = first alphabetic word in title, Python _build_view.
        var sections = groups.GroupBy(g => g.TypeKey, StringComparer.Ordinal)
            .Select(g =>
            {
                var ordered = g.OrderBy(row => row, comparer).ToArray();
                var type = g.Key;
                var title = CultureInfo.GetCultureInfo("ru-RU").TextInfo.ToTitleCase(type);
                return new Section(type, $"{title} — {g.Sum(x => x.Members.Count)} строк",
                    g.Sum(x => x.Amount), g.Min(x => x.FirstSortKey), ordered);
            }).ToArray();
        var numericKeys = field is EstimateViewProjection.ByQuantity or EstimateViewProjection.ByPrice
            ? sections.ToDictionary(section => section.TypeKey, section => field == EstimateViewProjection.ByQuantity
                ? section.Groups.Sum(x => x.Quantity)
                : section.Groups.Max(x => x.CommonPrice ?? 0), StringComparer.Ordinal)
            : null;
        return sections.OrderBy(group => group, Comparer<Section>.Create((a, b) =>
            {
                var result = field switch
                {
                    EstimateViewProjection.ByName => EstimateViewProjection.NaturalCompare(a.Title, b.Title),
                    EstimateViewProjection.ByAmount => a.Amount.CompareTo(b.Amount),
                    EstimateViewProjection.ByQuantity or EstimateViewProjection.ByPrice =>
                        numericKeys![a.TypeKey].CompareTo(numericKeys[b.TypeKey]),
                    _ => 0
                };
                return result != 0 ? (descending ? -Math.Sign(result) : result)
                    : a.FirstSortKey.CompareTo(b.FirstSortKey);
            })).ToArray();
    }

    /// <summary>
    /// Resolve a group selected in the UI against a fresh SQL-side snapshot;
    /// never silently update a subset if the group composition has changed.
    /// </summary>
    public static bool SameMembers(IEnumerable<(long Id, string Name, string Unit,
        bool Top, bool Outside)> rows, string key, IReadOnlyCollection<long> selected)
    {
        if (selected.Count == 0 || selected.Count != selected.Distinct().Count())
            return false;
        var current = rows.Where(r => r.Top && !r.Outside &&
            Key(r.Name, r.Unit) == key).Select(r => r.Id).ToHashSet();
        return current.SetEquals(selected);
    }
}
