using System.Collections.Immutable;

namespace GmcSmeta.Core.Db;

[Flags]
public enum CostMissingPrice
{
    None = 0, MaterialPrice = 1, MaterialCost = 2, WorkSell = 4, WorkCost = 8
}

/// <summary>Flags and counts for one accepted SQL summary snapshot.</summary>
public sealed class CostMissingPriceIndex
{
    private readonly Dictionary<long, CostMissingPrice> _byId;
    private readonly int[] _histogram;
    private readonly ImmutableDictionary<long,CostMissingPrice> _overrides;
    private readonly bool _unique;

    private CostMissingPriceIndex(Dictionary<long,CostMissingPrice> baseline,int[] histogram,
        ImmutableDictionary<long,CostMissingPrice> overrides)
    {
        _byId=baseline;_histogram=histogram;_overrides=overrides;_unique=true;
    }

    public CostMissingPriceIndex(IEnumerable<CostSummaryRow> rows, CancellationToken token = default)
        : this(rows, token, null) { }

    // The full Summary search index can consume the very same native row and
    // computed flags while this constructor builds its canonical histogram.
    internal CostMissingPriceIndex(IEnumerable<CostSummaryRow> rows, CancellationToken token,
        Action<CostSummaryRow,CostMissingPrice>? prepared)
    {
        token.ThrowIfCancellationRequested();
        _byId=new();_histogram=new int[16];_overrides=ImmutableDictionary<long,CostMissingPrice>.Empty;
        var unique=true;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var flags = FlagsOf(row);
            if(!_byId.TryAdd(row.Id,flags)) {_byId[row.Id]|=flags;unique=false;}
            _histogram[(int)flags]++;
            prepared?.Invoke(row,flags);
        }
        _unique=unique;
    }

    public static CostMissingPrice FlagsOf(CostSummaryRow row) =>
        (row.NoPrice ? CostMissingPrice.MaterialPrice : CostMissingPrice.None)
        | (row.NoCost ? CostMissingPrice.MaterialCost : CostMissingPrice.None)
        | (row.NowSell ? CostMissingPrice.WorkSell : CostMissingPrice.None)
        | (row.NowCost ? CostMissingPrice.WorkCost : CostMissingPrice.None);

    // The existing group delta carries the authoritative native before row;
    // this index need not store a second row-reference dictionary. A replacement
    // touches only its flag and the shared sixteen-bucket histogram.
    internal CostMissingPriceIndex? TryAdvance(CostSummaryGroupDelta previousGroup,CostSummaryRow before,CostSummaryRow after)
    {
        if(!_unique || !previousGroup.Contains(before) || before.Id!=after.Id || before.SystemId!=after.SystemId ||
            !_byId.TryGetValue(before.Id,out var original))return null;
        var old=_overrides.GetValueOrDefault(before.Id,original);
        var next=FlagsOf(after);
        if(old!=FlagsOf(before))return null;
        if(old==next)return this;
        var histogram=(int[])_histogram.Clone();
        if(histogram[(int)old]<=0)return null;
        histogram[(int)old]--;histogram[(int)next]++;
        var overrides=next==original?_overrides.Remove(before.Id):_overrides.SetItem(before.Id,next);
        return new(_byId,histogram,overrides);
    }

    // Embedded summary's enabled-but-empty missing-price filter matches
    // nothing, unlike the standalone pane's unfiltered None selection.
    public int CountAny(CostMissingPrice selected) =>
        selected == CostMissingPrice.None ? 0 : Count(selected);

    public static bool MatchesAny(CostSummaryRow row, CostMissingPrice selected) =>
        (FlagsOf(row) & selected) != 0;

    public int Count(CostMissingPrice selected)
    {
        var count = 0;
        for (var mask = 0; mask < _histogram.Length; mask++)
            if (selected == CostMissingPrice.None || (mask & (int)selected) != 0)
                count += _histogram[mask];
        return count;
    }

    // Preserve standalone WPF pane's existing transport/extra visibility.
    public bool Includes(long id, CostMissingPrice selected) =>
        selected == CostMissingPrice.None || id < 0 ||
        (_overrides.GetValueOrDefault(id,_byId.GetValueOrDefault(id)) & selected) != 0;
}
