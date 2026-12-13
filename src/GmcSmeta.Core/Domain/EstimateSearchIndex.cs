namespace GmcSmeta.Core.Domain;

/// <summary>One authoritative row snapshot, one retained query result. The
/// structural parent map is built lazily; no editable view state is cached.
/// Owner-thread cache, not global. A detached fork shares only an immutable
/// completed parent map and computes its own cancellable match result.</summary>
public sealed class EstimateSearchIndex
{
    public EstimateSearchIndex(IReadOnlyList<EstimateRow> rows) =>
        Rows = rows ?? throw new ArgumentNullException(nameof(rows));

    public IReadOnlyList<EstimateRow> Rows { get; }
    private int[]? _parents;
    private string? _lastQuery;
    private string[]? _lastWords;
    private IReadOnlyList<EstimateRow>? _lastResult;

    public EstimateSearchIndex ForkForWorker() => new(Rows) { _parents = _parents };

    public bool HasCachedMatch(string? query) =>
        string.IsNullOrWhiteSpace(query) || (_lastResult is not null &&
            (string.Equals(query, _lastQuery, StringComparison.Ordinal) ||
             (_lastWords is not null && GridSearchQuery.Words(query)
                 .SequenceEqual(_lastWords, StringComparer.OrdinalIgnoreCase))));

    private int[] BuildParents(CancellationToken token)
    {
        var parents = new int[Rows.Count];
        var stack = new List<int>();
        for (var i = 0; i < Rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            while (stack.Count > 0 && Rows[stack[^1]].Level >= Rows[i].Level)
                stack.RemoveAt(stack.Count - 1);
            parents[i] = stack.Count == 0 ? -1 : stack[^1];
            stack.Add(i);
        }
        return parents;
    }

    public IReadOnlyList<EstimateRow> Match(string? query, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(query)) return Rows;
        if (_lastResult is not null && string.Equals(query, _lastQuery, StringComparison.Ordinal))
            return _lastResult;
        var words = GridSearchQuery.Words(query);
        // Matching already ignores case and splits on whitespace. Reuse an
        // equivalent query without rebuilding the visibility map or rows.
        if (_lastResult is not null && _lastWords is not null &&
            words.SequenceEqual(_lastWords, StringComparer.OrdinalIgnoreCase))
        {
            _lastQuery = query;
            return _lastResult;
        }
        var parents = _parents ??= BuildParents(token);
        var visible = new bool[Rows.Count];
        int? matchedLevel = null;
        for (var i = 0; i < Rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = Rows[i];
            if (matchedLevel is int level && row.Level <= level) matchedLevel = null;
            if (matchedLevel.HasValue) { visible[i] = true; continue; }

            if (!GridSearchQuery.MatchesAll(words, row.Name)) continue;
            visible[i] = true;
            matchedLevel = row.Level;
            for (var parent = parents[i]; parent >= 0 && !visible[parent]; parent = parents[parent])
                visible[parent] = true;
        }

        var result = new List<EstimateRow>();
        for (var i = 0; i < Rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (visible[i]) result.Add(Rows[i]);
        }
        token.ThrowIfCancellationRequested();
        _lastQuery = query;
        _lastWords = words;
        return _lastResult = result.AsReadOnly();
    }

    // Public projection callers may still supply a different snapshot.
    internal static IReadOnlyList<EstimateRow> Apply(IReadOnlyList<EstimateRow> rows,
        string? query, EstimateSearchIndex? index) =>
        index is not null && ReferenceEquals(index.Rows, rows)
            ? index.Match(query) : EstimateFilter.Apply(rows, query ?? "");
}
