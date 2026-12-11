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
        var first = Normalize(e.Current);
        if (first.Length == 0) return "";
        while (e.MoveNext())
            if (Normalize(e.Current) != first) return "";
        return first;
    }

    public static string Background(string? color, string fallback = "White") =>
        Normalize(color) is { Length: > 0 } valid ? valid : fallback;
}

/// <summary>Frozen display order of top material rows. Owns only the sort
/// snapshot, not UI controls, prices, persistence or the SQL revision.</summary>
public sealed class MaterialsOrder
{
    private readonly Dictionary<long, MatSortKey> _materialsFrozenKeys = new();
    private (int ContractId, string Mode, string Sort)? _materialsFrozenDoc;
    // Keep only an immutable ID sequence and its sorted index permutation,
    // never old financial rows. The comparison culture participates in order.
    private sealed record FrozenPermutation(long[] SourceIds, int[] Indices,
        System.Globalization.CultureInfo Culture);
    private FrozenPermutation? _permutation;
    private const int MaxCachedRows = 100_000;

    /// <summary>Independent frozen keys for a detached view calculation.
    /// The caller owns publication and must reject a superseded fork.</summary>
    public MaterialsOrder Fork()
    {
        var copy = new MaterialsOrder
        {
            _materialsFrozenDoc = _materialsFrozenDoc,
            _permutation = _permutation, // immutable arrays; Reset replaces, never mutates
        };
        foreach (var pair in _materialsFrozenKeys)
            copy._materialsFrozenKeys.Add(pair.Key, pair.Value);
        return copy;
    }

    public void Reset()
    {
        _materialsFrozenKeys.Clear();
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
        var doc = (contractId, mode, sort);
        if (_materialsFrozenDoc != doc)
        {
            _materialsFrozenKeys.Clear();
            _materialsFrozenDoc = doc;
            _permutation = null;
        }
        if (sort == "kp" && mode == "kp")
            return top.ToList();
        // A price/name edit cannot change existing frozen keys. Reuse the
        // previous stable permutation only for the exact same ordered IDs
        // and comparison culture. All returned rows come from the new input.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (_permutation is { } cached && ReferenceEquals(cached.Culture, culture) &&
            cached.SourceIds.Length == top.Count)
        {
            var same = true;
            for (var i = 0; i < top.Count; i++)
                if (cached.SourceIds[i] != top[i].Id) { same = false; break; }
            if (same) return ApplyPermutation(top, cached.Indices);
        }
        // LINQ caches each frozen key once during the full stable sort.
        for (var i = 0; i < top.Count; i++)
        {
            var p = top[i];
            if (!_materialsFrozenKeys.ContainsKey(p.Id))
                _materialsFrozenKeys.Add(p.Id, MaterialsSortKey(p, i, sort, colors));
        }
        if (top.Count > MaxCachedRows)
        {
            _permutation = null;
            return top.OrderBy(p => _materialsFrozenKeys[p.Id]).ToList();
        }
        var indices = Enumerable.Range(0, top.Count)
            .OrderBy(i => _materialsFrozenKeys[top[i].Id]).ToArray();
        _permutation = new(top.Select(p => p.Id).ToArray(), indices, culture);
        return ApplyPermutation(top, indices);
    }

    private static List<CostMaterialsPosition> ApplyPermutation(
        IReadOnlyList<CostMaterialsPosition> top, int[] indices)
    {
        var result = new List<CostMaterialsPosition>(indices.Length);
        foreach (var i in indices) result.Add(top[i]);
        return result;
    }
}
