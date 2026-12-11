using Row = GmcSmeta.App.EstimateView.MaterialsRow;

namespace GmcSmeta.App;

/// <summary>Dispatcher-owned lookup of the exact published KP hierarchy.
/// A full rebuild replaces the list. Sparse presentation patches retain keys
/// and row identities. Duplicate IDs are ambiguous and cannot be patched.</summary>
internal sealed class MaterialsKpRowIndex
{
    private readonly IReadOnlyList<Row> _rows;
    private readonly int _count;
    private readonly Dictionary<long, Row?> _positions = new();
    private readonly Dictionary<long, Row?> _headers = new();

    internal MaterialsKpRowIndex(IReadOnlyList<Row> rows)
    {
        _rows = rows;
        _count = rows.Count;
        foreach (var row in rows)
        {
            if (row.IsSystemHeader)
                Add(_headers, row.SystemId, row);
            if (row.PositionId > 0)
                Add(_positions, row.PositionId, row);
        }
    }

    private static void Add(Dictionary<long, Row?> map, long id, Row row)
    {
        if (!map.TryAdd(id, row)) map[id] = null;
    }

    internal bool Matches(IReadOnlyList<Row> rows) =>
        ReferenceEquals(_rows, rows) && rows.Count == _count;
    internal Row? Position(long id) => _positions.GetValueOrDefault(id);
    internal Row? Header(long id) => _headers.GetValueOrDefault(id);
}
