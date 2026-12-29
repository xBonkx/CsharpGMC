using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>One persistent row-marking palette for estimate and cost views.</summary>
public static class RowColorPalette
{
    public static IReadOnlyList<(string Name, string Hex)> Colors { get; } =
        Array.AsReadOnly(new (string Name, string Hex)[]
        {
            ("Жёлтый", "#FFF1A8"), ("Зелёный", "#D4F0C8"), ("Красный", "#F9D0D0"),
            ("Голубой", "#D2E6FF"), ("Оранжевый", "#FFDDB3"), ("Сиреневый", "#E6DAFA"),
            ("Серый", "#E3E6EA"),
        });

    public static int Rank(string color, IReadOnlyList<(string Name, string Hex)>? colors = null)
    {
        colors ??= Colors;
        for (var i = 0; i < colors.Count; i++)
            if (string.Equals(colors[i].Hex, color, StringComparison.OrdinalIgnoreCase))
                return i;
        return colors.Count;
    }

    // Existing custom hex colors remain valid; malformed legacy values are not WPF brushes.
    public static string Normalize(string? color) =>
        color is { Length: 7 } && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit)
            ? color.ToUpperInvariant() : "";

    public static string Common(IEnumerable<string> colors)
    {
        using var e = colors.GetEnumerator();
        if (!e.MoveNext()) return "";
        var raw = e.Current;
        var first = Normalize(raw);
        if (first.Length == 0) return "";
        while (e.MoveNext())
        {
            var color = e.Current;
            // Both the original and canonical spelling of this valid first
            // color prove the same result without another normalization.
            if (color != raw && color != first && Normalize(color) != first) return "";
        }
        return first;
    }

    public static string Background(string? color, string fallback = "White") =>
        Normalize(color) is { Length: > 0 } valid ? valid : fallback;
}

/// <summary>Frozen display order of top material rows. Owns only the sort
/// snapshot, not UI controls, prices, persistence or the SQL revision.</summary>
public sealed class MaterialsOrder
{
    private Dictionary<long, MatSortKey> _materialsFrozenKeys = new();
    private bool _sharedKeys;
    private (int ContractId, string Mode, string Sort)? _materialsFrozenDoc;
    // Keep only an immutable ID sequence and its sorted index permutation,
    // never old financial rows. The comparison culture participates in order.
    private sealed record FrozenPermutation(long[] SourceIds, int[]? Indices,
        System.Globalization.CultureInfo Culture);
    private FrozenPermutation? _permutation;
    private const int MaxCachedRows = 100_000;

    /// <summary>Independent frozen keys for a detached view calculation.
    /// The caller owns publication and must reject a superseded fork.</summary>
    public MaterialsOrder Fork()
    {
        // A detached read must not copy all sort keys on the Dispatcher. Neither
        // owner mutates the shared dictionary; adding the first NEW key detaches it.
        _sharedKeys = true;
        return new MaterialsOrder
        {
            _materialsFrozenDoc = _materialsFrozenDoc,
            _materialsFrozenKeys = _materialsFrozenKeys,
            _sharedKeys = true,
            _permutation = _permutation,
        };
    }

    // Structural diagnostics: do not expose mutable keys or the cached index array.
    internal bool UsesIdentityPermutation => _permutation is { Indices: null };
    internal bool SharesFrozenRanksWith(MaterialsOrder other) =>
        ReferenceEquals(_materialsFrozenKeys, other._materialsFrozenKeys);
    internal bool SharesFrozenOrderWith(MaterialsOrder other) =>
        _permutation is not null && ReferenceEquals(_permutation,other._permutation) &&
        _materialsFrozenDoc==other._materialsFrozenDoc && SharesFrozenRanksWith(other);

    public void Reset()
    {
        if (_sharedKeys) _materialsFrozenKeys = new();
        else _materialsFrozenKeys.Clear();
        _sharedKeys = false;
        _materialsFrozenDoc = null;
        _permutation = null;
    }

    private readonly record struct MatSortKey(int NullRank, decimal Num1, decimal Num2, string Text, int OrigIdx)
        : IComparable<MatSortKey>
    {
        public int CompareTo(MatSortKey other)
        {
            if (NullRank != other.NullRank) return NullRank.CompareTo(other.NullRank);
            if (Num1 != other.Num1) return Num1.CompareTo(other.Num1);
            if (Num2 != other.Num2) return Num2.CompareTo(other.Num2);
            var byText = string.Compare(Text, other.Text, StringComparison.CurrentCultureIgnoreCase);
            if (byText != 0) return byText;
            return OrigIdx.CompareTo(other.OrigIdx);
        }
    }

    private static MatSortKey MaterialsSortKey(CostMaterialsPosition p, int origIdx, string sort,
        IReadOnlyList<(string Name, string Hex)> colors)
    {
        var cu = p.UnitCost;
        // Markup is only a key for markup sorting. Other modes must not
        // divide prices or compute a potentially very large percentage.
        var mk = sort == "markup" && cu is decimal unit && p.Price != 0m && unit != 0m
            ? (p.Price / unit - 1m) * 100m : (decimal?)null;
        return sort switch
        {
            "name" => new MatSortKey(0, 0m, 0m, p.Name, origIdx),
            "cost_up" => new MatSortKey(cu is null ? 1 : 0, cu ?? 0m, 0m, p.Name, origIdx),
            "cost_down" => new MatSortKey(cu is null ? 1 : 0, -(cu ?? 0m), 0m, p.Name, origIdx),
            "costsum" => new MatSortKey(cu is null ? 1 : 0, -(cu ?? 0m) * p.Qty, 0m, "", origIdx),
            "markup" => new MatSortKey(mk is null ? 1 : 0, mk ?? 0m, 0m, "", origIdx),
            "color" => new MatSortKey(0, RowColorPalette.Rank(p.CostColor, colors), 0m, "", origIdx),
            _ => new MatSortKey(0, 0m, 0m, "", origIdx),
        };
    }

    /// <summary>Keep edited rows at their original sort rank until an explicit
    /// view choice or document/mode change; new rows receive new keys.</summary>
    public List<CostMaterialsPosition> Order(int contractId, string mode, string sort,
        IReadOnlyList<CostMaterialsPosition> top, IReadOnlyList<(string Name, string Hex)> colors)
    {
        return Order(contractId, mode, sort, top, colors, CancellationToken.None);
    }

    internal List<CostMaterialsPosition> Order(int contractId, string mode, string sort,
        IReadOnlyList<CostMaterialsPosition> top, IReadOnlyList<(string Name, string Hex)> colors, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var doc = (contractId, mode, sort);
        if (_materialsFrozenDoc != doc)
        {
            Reset();
            _materialsFrozenDoc = doc;
        }
        if (sort == "kp" && mode == "kp") return ApplyPermutation(top, null, token);
        // Use the previous permutation only with exactly the same ordered IDs and culture.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (_permutation is { } cached && ReferenceEquals(cached.Culture, culture) &&
            cached.SourceIds.Length == top.Count)
        {
            var same = true;
            for (var i = 0; i < top.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (cached.SourceIds[i] != top[i].Id) { same = false; break; }
            }
            if (same) return ApplyPermutation(top, cached.Indices, token);
        }
        var ids = top.Count <= MaxCachedRows ? new long[top.Count] : null;
        var ordered = true;
        var previous = default(MatSortKey);
        for (var i = 0; i < top.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var p = top[i];
            if (ids is not null) ids[i] = p.Id;
            if (!_materialsFrozenKeys.TryGetValue(p.Id, out var key))
            {
                key = MaterialsSortKey(p, i, sort, colors);
                if (_sharedKeys)
                {
                    _materialsFrozenKeys = new(_materialsFrozenKeys);
                    _sharedKeys = false;
                }
                _materialsFrozenKeys.Add(p.Id, key);
            }
            // Compare the frozen key, not the current price/name. Duplicate IDs
            // and newly inserted rows can invert ranks even in plain document order.
            if (ordered && i > 0 && previous.CompareTo(key) > 0) ordered = false;
            previous = key;
        }

        if (ordered)
        {
            // Document-order groups normally arrive in exactly this order.
            // null denotes the identity permutation without an N-element index array.
            _permutation = ids is null ? null : new(ids, null, culture);
            return ApplyPermutation(top, null, token);
        }
        MatSortKey Frozen(long id)
        {
            token.ThrowIfCancellationRequested();
            return _materialsFrozenKeys[id];
        }
        if (ids is null)
        {
            _permutation = null;
            var result = top.OrderBy(p => Frozen(p.Id)).ToList();
            token.ThrowIfCancellationRequested();
            return result;
        }
        var indices = Enumerable.Range(0, ids.Length).OrderBy(i => Frozen(ids[i])).ToArray();
        _permutation = new(ids, indices, culture);
        return ApplyPermutation(top, indices, token);
    }

    private static List<CostMaterialsPosition> ApplyPermutation(
        IReadOnlyList<CostMaterialsPosition> top, int[]? indices, CancellationToken token)
    {
        if (indices is null && top is List<CostMaterialsPosition> or CostMaterialsPosition[])
        {
            // The common case is a contiguous root list: one bulk copy of current references.
            token.ThrowIfCancellationRequested();
            var copy = top.ToList();
            token.ThrowIfCancellationRequested();
            return copy;
        }
        var result = new List<CostMaterialsPosition>(top.Count);
        for (var i = 0; i < top.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            result.Add(top[indices is null ? i : indices[i]]);
        }
        token.ThrowIfCancellationRequested();
        return result;
    }
}
