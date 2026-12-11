using System.Globalization;
using System.Text.Json.Nodes;

namespace GmcSmeta.Core.Db;

/// <summary>Exact local delta for independent position cells. All other changes
/// remain on the strict snapshot path until their dependencies are supported.</summary>
internal sealed partial class UndoCellPatch
{
    private static readonly HashSet<string> FormulaFields = ["qty", "price", "purchase_price", "work_price"];
    private static readonly HashSet<string> Fields = [.. FormulaFields, "note",
        "work_cost", "work_sell", "cost_color", "cost_note"];
    internal static bool IsDirectCostField(string field) =>
        field is "work_cost" or "work_sell" or "cost_color" or "cost_note";
    internal static bool IsDirectCostText(string field) => field is "cost_color" or "cost_note";
    // Only direct articles; SMR mode/system amounts and discount are coupled.
    private static readonly HashSet<string> TotalsFields = ["pnr_cost", "transport_cost", "consumables_cost",
        "other_cost", "reserve_cost", "pnr_amount", "transport_amount"];
    internal sealed record TotalsEdit(string Field, object? Expected, object? Target)
    {
        internal decimal? Value => Target is null ? null : Convert.ToDecimal(Target, CultureInfo.InvariantCulture);
    }
    internal sealed record Edit(long Id, string Field, object? Expected, object? Target,
        string? ExpectedFormula, string? TargetFormula, Dictionary<string, object?> OriginalRow)
    {
        internal string Input => TargetFormula ?? Convert.ToString(Target, CultureInfo.InvariantCulture) ?? "";
    }

    internal IReadOnlyList<Edit> Edits { get; }
    internal IReadOnlyList<TotalsEdit> TotalsEdits { get; }
    internal IReadOnlyList<ProcurementEdit> ProcurementEdits { get; }
    private UndoCellPatch(List<Edit> edits, List<TotalsEdit> totalsEdits,
        List<ProcurementEdit> procurementEdits, List<OrderEdit>? orderEdits = null)
    {
        Edits = edits;
        TotalsEdits = totalsEdits;
        ProcurementEdits = procurementEdits;
        OrderEdits = orderEdits ?? [];
    }

    private static JsonObject Formulas(Dictionary<string, object?> row)
    {
        var raw = Convert.ToString(row.GetValueOrDefault("formulas"), CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(raw) ? new JsonObject() :
            JsonNode.Parse(raw) as JsonObject ?? throw new FormatException("Некорректные формулы.");
    }

    private static string? Formula(JsonObject formulas, string field) =>
        formulas[field]?.GetValue<string>();

    // Compare the non-editable formula map without mutating either parsed
    // object. The same parsed maps can then supply the cell delta.
    private static bool SameNonCellFormulas(JsonObject a, JsonObject b)
    {
        foreach (var (key, value) in a)
            if (!FormulaFields.Contains(key) &&
                (!b.TryGetPropertyValue(key, out var other) || !JsonNode.DeepEquals(value, other)))
                return false;
        foreach (var (key, _) in b)
            if (!FormulaFields.Contains(key) && !a.ContainsKey(key)) return false;
        return true;
    }

    private static bool SameRow(Dictionary<string, object?> a, Dictionary<string, object?> b,
        bool ignoreCells = false, bool normalizeFormulas = false, bool ignoreTotals = false,
        JsonObject? parsedA = null, JsonObject? parsedB = null)
    {
        bool SameKey(string key)
        {
            if (ignoreCells && Fields.Contains(key)) return true;
            if (ignoreTotals && TotalsFields.Contains(key)) return true;
            if (key == "formulas" && (ignoreCells || normalizeFormulas))
            {
                var af = parsedA ?? Formulas(a);
                var bf = parsedB ?? Formulas(b);
                return ignoreCells ? SameNonCellFormulas(af, bf) : JsonNode.DeepEquals(af, bf);
            }
            return a.TryGetValue(key, out var av) && b.TryGetValue(key, out var bv) && Equals(av, bv);
        }

        // SQL snapshots use ordinal keys. Avoid a HashSet/Union allocation
        // per row; keep the original union semantics for unusual comparers.
        if (OrdinalKeys(a) && OrdinalKeys(b))
        {
            foreach (var key in a.Keys)
                if (!SameKey(key)) return false;
            foreach (var key in b.Keys)
                if (!a.ContainsKey(key) && !SameKey(key)) return false;
            return true;
        }
        foreach (var key in a.Keys.Union(b.Keys))
            if (!SameKey(key)) return false;
        return true;
    }

    private static bool OrdinalKeys(Dictionary<string, object?> row) =>
        row.Comparer == EqualityComparer<string>.Default || row.Comparer == StringComparer.Ordinal;

    private static bool SameRows(IReadOnlyList<Dictionary<string, object?>> a,
        IReadOnlyList<Dictionary<string, object?>> b, bool normalizeFormulas = false) =>
        a.Count == b.Count && a.Zip(b).All(pair => SameRow(pair.First, pair.Second, normalizeFormulas: normalizeFormulas));

    internal static bool Equivalent(UndoSnapshot a, UndoSnapshot b) =>
        a.ContractId == b.ContractId && a.TableNames.ToHashSet().SetEquals(b.TableNames) &&
        a.TableNames.All(table => SameRows(a.Rows(table), b.Rows(table), table == "positions"));

    internal static UndoCellPatch? TryCreate(UndoSnapshot expected, UndoSnapshot target)
    {
        try
        {
            if (expected.ContractId != target.ContractId ||
                expected.Rows("contract").Any(row => row.GetValueOrDefault("stage_of") is not null) ||
                expected.Rows("stage_context").Count != 0 ||
                !expected.TableNames.ToHashSet().SetEquals(target.TableNames))
                return null;
            if (TryOrderEdits(expected, target) is { Count: > 0 } order)
                return new UndoCellPatch([], [], [], order);
            if (expected.TableNames.Any(t => t is not ("positions" or "contract" or "procurement") && !SameRows(expected.Rows(t), target.Rows(t))))
                return null;
            var oldContract = expected.Rows("contract");
            var newContract = target.Rows("contract");
            if (oldContract.Count != 1 || newContract.Count != 1 ||
                !SameRow(oldContract[0], newContract[0], ignoreTotals: true)) return null;
            var totals = new List<TotalsEdit>();
            foreach (var field in TotalsFields)
            {
                if (oldContract[0].ContainsKey(field) != newContract[0].ContainsKey(field)) return null;
                var before = oldContract[0].GetValueOrDefault(field);
                var after = newContract[0].GetValueOrDefault(field);
                if (!Equals(before, after)) totals.Add(new TotalsEdit(field, before, after));
            }
            var from = expected.Rows("positions");
            var to = target.Rows("positions");
            if (from.Count != to.Count) return null;
            var edits = new List<Edit>();
            for (var i = 0; i < from.Count; i++)
            {
                var old = from[i];
                var next = to[i];
                // Narrow receipt projections share untouched SQL rows. Empty
                // formula maps have no dependencies or cell deltas to parse.
                // Keep malformed/nonempty formulas and unusual IDs on the
                // original path, including validation of unchanged rows.
                if (expected.IsSqlReadback && target.IsSqlReadback &&
                    ReferenceEquals(old, next) &&
                    old.GetValueOrDefault("id") is (long or int) &&
                    (old.GetValueOrDefault("formulas") is null ||
                        old.GetValueOrDefault("formulas") is string raw &&
                        (string.IsNullOrWhiteSpace(raw) || raw == "{}")))
                    continue;
                var oldFormulas = Formulas(old);
                var newFormulas = Formulas(next);
                if (!SameRow(old, next, ignoreCells: true, parsedA: oldFormulas, parsedB: newFormulas))
                    return null;
                var id = Convert.ToInt64(old["id"], CultureInfo.InvariantCulture);
                foreach (var field in Fields)
                {
                    if (!old.TryGetValue(field, out var before) || !next.TryGetValue(field, out var after))
                    {
                        if (old.ContainsKey(field) != next.ContainsKey(field) ||
                            Formula(oldFormulas, field) != Formula(newFormulas, field)) return null;
                        continue;
                    }
                    var beforeFormula = Formula(oldFormulas, field);
                    var afterFormula = Formula(newFormulas, field);
                    if (Equals(before, after) && beforeFormula == afterFormula) continue;
                    if (field == "note" && (before is not string || after is not string ||
                        beforeFormula is not null || afterFormula is not null)) return null;
                    if (IsDirectCostField(field))
                    {
                        // Direct cost writers do not touch the formula dictionary.
                        // Refuse unknown formula dependencies rather than replay them.
                        if (beforeFormula is not null || afterFormula is not null ||
                            !ValidDirectCostValue(field, before) || !ValidDirectCostValue(field, after))
                            return null;
                    }
                    edits.Add(new Edit(id, field, before, after, beforeFormula, afterFormula, old));
                }
            }
            var procurement = TryProcurementEdits(expected, target);
            if (procurement is null) return null;
            // Do not infer independence for a mixed procurement/position or
            // contract mutation. Keep the existing strict fallback for it.
            if (procurement.Count > 0 && (edits.Count > 0 || totals.Count > 0)) return null;
            return edits.Count == 0 && totals.Count == 0 && procurement.Count == 0
                ? null : new UndoCellPatch(edits, totals, procurement);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException or InvalidOperationException or ArgumentException or OverflowException)
        { return null; }
    }

    private static bool ValidDirectCostValue(string field, object? value)
    {
        if (value is null) return true;
        if (IsDirectCostText(field))
            return value is string text && (field != "cost_color" || text.Length == 0 ||
                System.Text.RegularExpressions.Regex.IsMatch(text, @"^#[0-9A-Fa-f]{6}$"));
        return value is double d && double.IsFinite(d) || value is decimal ||
            value is float f && float.IsFinite(f) || value is int || value is long;
    }

    // Build the expected result from the live document, not a stale whole
    // snapshot. Check every affected cell and row identity before any write.
    internal UndoSnapshot? Project(UndoSnapshot current, UndoSnapshot expected)
    {
        try
        {
            var currentContract = current.Rows("contract");
            var expectedContract = expected.Rows("contract");
            if (current.ContractId != expected.ContractId || currentContract.Count != 1 ||
                expectedContract.Count != 1 || !SameRow(currentContract[0], expectedContract[0], ignoreTotals: true))
                return null;
            var tables = current.TableNames.ToDictionary(table => table,
                table => current.Rows(table).Select(row => new Dictionary<string, object?>(row)).ToList());
            foreach (var edit in TotalsEdits)
            {
                var row = tables["contract"][0];
                if (!row.TryGetValue(edit.Field, out var actual) || !Equals(actual, edit.Expected)) return null;
                row[edit.Field] = edit.Target;
            }
            if (!tables.TryGetValue("positions", out var positions)) return null;
            var byId = positions.ToDictionary(row => Convert.ToInt64(row["id"], CultureInfo.InvariantCulture));
            foreach (var edit in Edits)
            {
                if (!byId.TryGetValue(edit.Id, out var row) ||
                    !SameRow(row, edit.OriginalRow, ignoreCells: true) ||
                    !row.TryGetValue(edit.Field, out var actual) || !Equals(actual, edit.Expected)) return null;
                var formulas = Formulas(row);
                if (Formula(formulas, edit.Field) != edit.ExpectedFormula) return null;
                row[edit.Field] = edit.Target;
                if (FormulaFields.Contains(edit.Field))
                {
                    if (edit.TargetFormula is null) formulas.Remove(edit.Field);
                    else formulas[edit.Field] = edit.TargetFormula;
                    row["formulas"] = formulas.ToJsonString();
                }
            }
            if (!ProjectProcurement(current, expected, tables) ||
                !ProjectOrder(current, expected, tables)) return null;
            return new UndoSnapshot(current.ContractId, tables);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException or InvalidOperationException or ArgumentException or OverflowException)
        { return null; }
    }
}
