namespace GmcSmeta.Core.Db;

internal sealed partial class UndoCellPatch
{
    internal sealed record OrderEdit(string Table, long Id, int Expected, int Target);
    internal IReadOnlyList<OrderEdit> OrderEdits { get; }

    private static readonly string[] OrderTables = ["systems", "positions"];

    private static bool SameOrderTopology(string table,
        IReadOnlyList<Dictionary<string, object?>> a, IReadOnlyList<Dictionary<string, object?>> b)
    {
        if (a.Count != b.Count) return false;
        string[] fields = table == "systems"
            ? ["id", "contract_id", "parent_id", "order"]
            : ["id", "system_id", "parent_id", "order"];
        return a.Zip(b).All(pair => fields.All(field =>
            pair.First.TryGetValue(field, out var left) &&
            pair.Second.TryGetValue(field, out var right) && Equals(left, right)));
    }

    // Only receipts changing order, not membership, parent or any financial
    // value. Full topology is fenced, because dense renumbering can affect
    // the neighbors of a moved row. Never restore an old whole document.
    private static List<OrderEdit>? TryOrderEdits(UndoSnapshot expected, UndoSnapshot target)
    {
        if (!expected.TableNames.Contains("systems") || !expected.TableNames.Contains("positions") ||
            expected.Rows("contract").Count != 1 ||
            expected.TableNames.Any(table => !OrderTables.Contains(table) &&
                !SameRows(expected.Rows(table), target.Rows(table)))) return null;
        var edits = new List<OrderEdit>();
        foreach (var table in OrderTables)
        {
            var from = expected.Rows(table);
            var to = target.Rows(table);
            if (from.Count != to.Count) return null;
            var ids = new HashSet<long>();
            for (var i = 0; i < from.Count; i++)
            {
                var old = from[i];
                var next = to[i];
                var sharedSqlRow = expected.IsSqlReadback && target.IsSqlReadback && ReferenceEquals(old, next);
                if ((!sharedSqlRow && (!old.Keys.ToHashSet().SetEquals(next.Keys) ||
                    old.Keys.Any(key => key != "order" && !Equals(old[key], next[key])))) ||
                    !old.TryGetValue("id", out var rawId) || rawId is null ||
                    !old.TryGetValue("order", out var before) || before is not int fromOrder ||
                    !next.TryGetValue("order", out var after) || after is not int toOrder)
                    return null;
                var id = SqlInteger.RequireInt64(rawId);
                if (id <= 0 || !ids.Add(id)) return null;
                if (fromOrder != toOrder) edits.Add(new(table, id, fromOrder, toOrder));
            }
        }
        // Real SQL snapshots have both membership fields. Keep even malformed
        // or incomplete historical snapshots out of the selective path.
        if (OrderTables.Any(table => !SameOrderTopology(table, expected.Rows(table), expected.Rows(table))))
            return null;
        return edits;
    }

    private bool ProjectOrder(UndoSnapshot current, UndoSnapshot expected,
        Dictionary<string, List<Dictionary<string, object?>>> tables)
    {
        if (OrderEdits.Count == 0) return true;
        if (current.Rows("stage_context").Count != 0 ||
            OrderTables.Any(table => !SameOrderTopology(table, current.Rows(table), expected.Rows(table))))
            return false;
        foreach (var group in OrderEdits.GroupBy(edit => edit.Table))
        {
            if (!tables.TryGetValue(group.Key, out var rows)) return false;
            var byId = rows.ToDictionary(row => SqlInteger.RequireInt64(row["id"]));
            foreach (var edit in group)
            {
                if (!byId.TryGetValue(edit.Id, out var row) ||
                    !Equals(row.GetValueOrDefault("order"), edit.Expected)) return false;
                row["order"] = edit.Target;
            }
        }
        return true;
    }
}
