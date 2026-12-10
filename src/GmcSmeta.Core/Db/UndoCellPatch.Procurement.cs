using System.Globalization;

namespace GmcSmeta.Core.Db;

internal sealed partial class UndoCellPatch
{
    // Existing procurement rows only. A change of supplier/source/stage/cost
    // is one dependency group; order/invoice/payment another. Other fields
    // are separate. Direct-to-site, buy_name and insert/delete remain strict.
    private static readonly string[][] ProcurementGroups =
    [
        ["supplier_id", "source", "stage", "cost_price"],
        ["order_ref", "invoice_ref", "paid_date"],
        ["due_date"], ["responsible"], ["replacement"], ["note"]
    ];
    private static readonly HashSet<string> ProcurementFields =
        ProcurementGroups.SelectMany(group => group).ToHashSet(StringComparer.Ordinal);

    internal sealed record ProcurementEdit(long Id, long PositionId, string Field,
        object? Expected, object? Target, Dictionary<string, object?> OriginalRow);

    internal static bool IsProcurementField(string field) => ProcurementFields.Contains(field);

    private static bool SameProcurementShape(Dictionary<string, object?> a, Dictionary<string, object?> b) =>
        a.Keys.ToHashSet().SetEquals(b.Keys) &&
        a.Keys.Where(key => !IsProcurementField(key)).All(key => Equals(a[key], b[key]));

    private static bool ValidProcurementValue(string field, object? value) => field switch
    {
        "supplier_id" => value is null || value is long id && id > 0 || value is int i && i > 0,
        "cost_price" => value is null || value is double d && double.IsFinite(d),
        "due_date" or "paid_date" => value is null || value is DateTime date && date.TimeOfDay == TimeSpan.Zero,
        "source" => value is "shop" or "buy",
        "stage" => value is string stage && stage.Length <= 16,
        "order_ref" or "invoice_ref" or "responsible" => value is string text && text.Length <= 128,
        "replacement" or "note" => value is string,
        _ => false
    };

    private static List<ProcurementEdit>? TryProcurementEdits(UndoSnapshot expected, UndoSnapshot target)
    {
        var from = expected.Rows("procurement");
        var to = target.Rows("procurement");
        if (from.Count != to.Count) return null;
        var edits = new List<ProcurementEdit>();
        for (var i = 0; i < from.Count; i++)
        {
            var old = from[i];
            var next = to[i];
            if (!SameProcurementShape(old, next)) return null;
            if (SameRow(old, next)) continue;
            var id = Convert.ToInt64(old["id"], CultureInfo.InvariantCulture);
            var position = Convert.ToInt64(old["position_id"], CultureInfo.InvariantCulture);
            if (id <= 0 || position <= 0) return null;
            foreach (var field in ProcurementFields)
            {
                if (!old.TryGetValue(field, out var before)) continue;
                var after = next[field];
                if (Equals(before, after)) continue;
                if (!ValidProcurementValue(field, before) || !ValidProcurementValue(field, after))
                    return null;
                edits.Add(new ProcurementEdit(id, position, field, before, after, old));
            }
        }
        // Never allow duplicate procurement identities in a replay.
        if (edits.GroupBy(e => e.PositionId).Any(g => g.Select(e => e.Id).Distinct().Count() != 1))
            return null;
        return edits;
    }

    private bool ProjectProcurement(UndoSnapshot current, UndoSnapshot expected,
        Dictionary<string, List<Dictionary<string, object?>>> tables)
    {
        if (ProcurementEdits.Count == 0) return true;
        if (!tables.TryGetValue("procurement", out var rows)) return false;
        long Id(Dictionary<string, object?> row, string key) =>
            Convert.ToInt64(row[key], CultureInfo.InvariantCulture);
        var byId = rows.ToDictionary(row => Id(row, "id"));
        var livePositions = current.Rows("positions").ToDictionary(row => Id(row, "id"));
        var oldPositions = expected.Rows("positions").ToDictionary(row => Id(row, "id"));
        foreach (var group in ProcurementEdits.GroupBy(edit => edit.Id))
        {
            var first = group.First();
            if (!byId.TryGetValue(first.Id, out var row) ||
                !SameProcurementShape(row, first.OriginalRow) ||
                rows.Count(r => Id(r, "position_id") == first.PositionId) != 1 ||
                !livePositions.TryGetValue(first.PositionId, out var livePosition) ||
                !oldPositions.TryGetValue(first.PositionId, out var oldPosition) ||
                !SameRow(livePosition, oldPosition, ignoreCells: true))
                return false;
            // A change in the target row's movement/issue history is a
            // dependency conflict, not a reason to rewind that history.
            foreach (var table in new[] { "movements", "shipment_lines" })
            {
                var oldLinks = expected.Rows(table).Where(r => Id(r, "position_id") == first.PositionId).ToArray();
                var newLinks = current.Rows(table).Where(r => Id(r, "position_id") == first.PositionId).ToArray();
                if (!SameRows(oldLinks, newLinks)) return false;
            }
            // Validate every member of each affected dependency group BEFORE
            // projecting any changes. Colleague notes/other groups stay intact.
            // An order reference can implicitly set stage. Even if that
            // particular receipt did not change stage, replay must not detach
            // the order from a later stage/source/supplier/cost decision.
            var orderChanged = group.Any(e => e.Field == "order_ref");
            var stageChanged = group.Any(e => e.Field == "stage");
            // Mirror the inline stage/order write dependencies in both replay
            // directions. A later order, invoice, payment or delivery date
            // must not be detached from a newer stage decision.
            foreach (var fields in ProcurementGroups.Where(fields => group.Any(e => fields.Contains(e.Field)) ||
                orderChanged && fields.Contains("stage") ||
                stageChanged && fields.Contains("order_ref") ||
                (stageChanged || orderChanged) && fields.Contains("due_date")))
                foreach (var field in fields)
                {
                    if (row.ContainsKey(field) != first.OriginalRow.ContainsKey(field) ||
                        !Equals(row.GetValueOrDefault(field), first.OriginalRow.GetValueOrDefault(field)))
                        return false;
                }
            foreach (var edit in group)
            {
                if (!row.TryGetValue(edit.Field, out var actual) || !Equals(actual, edit.Expected)) return false;
                row[edit.Field] = edit.Target;
            }
        }
        return true;
    }
}
