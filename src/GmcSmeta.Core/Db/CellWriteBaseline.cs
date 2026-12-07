using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Evidence from the revision-fenced document read, never a freshly substituted
/// revision. Independent scalar cells may differ; structure and dependencies may not.
/// The object is immutable so queued input keeps its original comparison values.
/// </summary>
public sealed class CellWriteBaseline
{
    private static readonly HashSet<string> Cells =
        ["qty", "price", "purchase_price", "work_price", "name", "unit", "note"];
    internal UndoSnapshot Snapshot { get; }
    internal string Context { get; }
    public int ContractId => Snapshot.ContractId;

    internal CellWriteBaseline(UndoSnapshot snapshot, string context)
    {
        Snapshot = snapshot;
        Context = context;
    }

    internal static bool Supports(string field) => Cells.Contains(field);

    private static Dictionary<string, object?>? Position(UndoSnapshot snapshot, long id) =>
        snapshot.Rows("positions").FirstOrDefault(row =>
            Convert.ToInt64(row["id"], CultureInfo.InvariantCulture) == id);

    private static string Formula(Dictionary<string, object?> row, string field)
    {
        var text = Convert.ToString(row.GetValueOrDefault("formulas"), CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(text)) return "";
        // Invalid JSON fails closed; the caller must not guess at its meaning.
        return (JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Некорректные формулы."))
            [field]?.ToJsonString() ?? "";
    }

    private static string Cell(Dictionary<string, object?> row, string field) =>
        JsonSerializer.Serialize(new { Value = row.GetValueOrDefault(field), Formula = Formula(row, field) });

    private static string Display(Dictionary<string, object?> row, string field)
    {
        var formula = Formula(row, field);
        if (formula.Length > 0) return (JsonSerializer.Deserialize<string>(formula) ?? formula) +
            " (" + Convert.ToString(row.GetValueOrDefault(field), CultureInfo.CurrentCulture) + ")";
        return Convert.ToString(row.GetValueOrDefault(field), CultureInfo.CurrentCulture) ?? "(пусто)";
    }

    private static string Dependencies(UndoSnapshot snapshot) => JsonSerializer.Serialize(
        snapshot.TableNames.OrderBy(key => key, StringComparer.Ordinal).ToDictionary(key => key,
            key => snapshot.Rows(key).Select(row => row.Where(pair => key != "positions" ||
                (!Cells.Contains(pair.Key) && pair.Key is not "formulas" and not "catalog_item_id"))
                .Concat(key == "positions" ? new[] { new KeyValuePair<string, object?>("formula_dependencies", OtherFormulas(row)) } : [])
                .OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value))));

    private static string OtherFormulas(Dictionary<string, object?> row)
    {
        var text = Convert.ToString(row.GetValueOrDefault("formulas"));
        if (string.IsNullOrWhiteSpace(text)) return "[]";
        var formulas = JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Некорректные формулы.");
        return JsonSerializer.Serialize(formulas.Where(pair => !Cells.Contains(pair.Key)).OrderBy(pair => pair.Key));
    }

    internal string? Conflict(CellWriteBaseline now, long id, string field, string input)
    {
        if (ContractId != now.ContractId || !Supports(field)) return "Нет исходных данных для безопасного сравнения.";
        var before = Position(Snapshot, id);
        var current = Position(now.Snapshot, id);
        if (before is null || current is null) return "Позиция удалена или перенесена. Правка не записана.";
        if (Cell(before, field) != Cell(current, field))
            return $"Эту ячейку изменили. Исходное: «{Display(before, field)}». " +
                $"Сейчас на сервере: «{Display(current, field)}». Ваш ввод: «{input}». " +
                "Правка не записана. После обновления можно оставить серверное значение или ввести своё заново.";
        // A renamed/reclassified item is not independent of its quantity or
        // price: name/unit also determine catalog identity and area rules.
        if (Cell(before, "name") != Cell(current, "name") || Cell(before, "unit") != Cell(current, "unit") ||
            !Equals(before.GetValueOrDefault("catalog_item_id"), current.GetValueOrDefault("catalog_item_id")))
            return "Название или единицу измерения изменили. Обновите строку перед записью.";
        if (Context != now.Context || Dependencies(Snapshot) != Dependencies(now.Snapshot))
            return "Изменились структура, блокировка или связанные расчёты документа. Правка не записана; сравните данные после обновления.";
        return null;
    }

    // Advance only our cell. Replacing the whole baseline by `after` would
    // silently bless a colleague's value for an already queued edit to that cell.
    internal CellWriteBaseline Advance(CellWriteBaseline after, long id, string field)
    {
        var originals = Snapshot.Rows("positions").ToDictionary(
            row => Convert.ToInt64(row["id"], CultureInfo.InvariantCulture));
        var tables = after.Snapshot.TableNames.ToDictionary(key => key,
            key => after.Snapshot.Rows(key).Select(row => new Dictionary<string, object?>(row)).ToList());
        foreach (var row in tables["positions"])
        {
            if (!originals.TryGetValue(Convert.ToInt64(row["id"], CultureInfo.InvariantCulture), out var old)) continue;
            var own = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture) == id;
            if (!own || field is not ("name" or "unit"))
                row["catalog_item_id"] = old.GetValueOrDefault("catalog_item_id");
            var currentFormulas = string.IsNullOrWhiteSpace(Convert.ToString(row.GetValueOrDefault("formulas")))
                ? new JsonObject() : JsonNode.Parse((string)row["formulas"]!)!.AsObject();
            foreach (var cell in Cells)
            {
                if (own && cell == field) continue;
                row[cell] = old.GetValueOrDefault(cell);
                var formula = Formula(old, cell);
                if (formula.Length == 0) currentFormulas.Remove(cell);
                else currentFormulas[cell] = JsonNode.Parse(formula);
            }
            row["formulas"] = currentFormulas.ToJsonString();
        }
        return new CellWriteBaseline(new UndoSnapshot(ContractId, tables), after.Context);
    }
}
