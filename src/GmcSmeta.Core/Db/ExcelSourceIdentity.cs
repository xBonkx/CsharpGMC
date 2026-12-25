using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GmcSmeta.Core.Db;

/// <summary>Contract-local provenance; positions.id is the internal identity.
/// No external ID or schema migration. Legacy src remains the first known name.
/// Only the last confirmed source name participates in automatic matching.</summary>
public static class ExcelSourceIdentity
{
    private static JsonObject Object(string? extra) =>
        string.IsNullOrWhiteSpace(extra) ? new JsonObject() :
        JsonNode.Parse(extra) as JsonObject ??
            throw new InvalidOperationException("Служебные данные позиции не являются объектом JSON.");

    private static string? Value(JsonObject data, string key) =>
        data[key] is JsonValue v && v.TryGetValue<string>(out var text) &&
        !string.IsNullOrWhiteSpace(text) ? text : null;

    public static bool Valid(string? extra)
    {
        try { _ = Object(extra); return true; }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public static string? FirstName(string? extra)
    {
        try { return Value(Object(extra), "src"); }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    public static string MatchName(string? extra, string visible)
    {
        try
        {
            var data = Object(extra);
            return Value(data, "excel_source_name") ?? Value(data, "src") ?? visible;
        }
        catch (JsonException) { return visible; }
        catch (InvalidOperationException) { return visible; }
    }

    private const string FirstSource = "src";
    private const string CurrentSource = "excel_source_name";
    private const string ImportedQuantity = "excel_imported_qty";

    public static string Initial(string extra, string source, decimal quantity)
    {
        var data = Object(extra);
        data[FirstSource] = source;
        data[CurrentSource] = source;
        data[ImportedQuantity] = quantity.ToString(CultureInfo.InvariantCulture);
        return data.ToJsonString();
    }

    internal static string InitialFromCells(Dictionary<string, string> extra, string source, decimal quantity)
    {
        // Fresh imports have scalar cell values, not arbitrary JSON. Copy the
        // ordered fields without first creating and parsing a JSON string.
        var data = new Dictionary<string, string>(checked(extra.Count + 3), StringComparer.Ordinal);
        foreach (var (key, value) in extra)
        {
            // Keep the original normalization/duplicate rejection on exotic
            // keys: invalid-surrogate replacements can collide on JSON parse.
            foreach (var ch in key)
                if (char.IsSurrogate(ch))
                    return Initial(JsonSerializer.Serialize(extra), source, quantity);
            data.Add(key, value);
        }
        data[FirstSource] = source;
        data[CurrentSource] = source;
        data[ImportedQuantity] = quantity.ToString(CultureInfo.InvariantCulture);
        return JsonSerializer.Serialize(data);
    }

    // A confirmed source rename with a manual SQL quantity must not replace
    // either the manual quantity or the previous imported-quantity baseline.
    internal static string Renamed(string extra,string source)
    {
        var data=Object(extra);
        if (Value(data,FirstSource) is null)
            throw new InvalidOperationException("Не подтверждена исходная маркировка Excel.");
        data[CurrentSource]=source;
        return data.ToJsonString();
    }

    public static string Applied(string extra, string source, decimal quantity)
    {
        var data = Object(extra);
        // For a legacy row without provenance the historical initial name
        // is unknown. Record the first confirmed imported name, not a guess.
        if (Value(data, "src") is null) data["src"] = source;
        data["excel_source_name"] = source;
        data["excel_imported_qty"] = quantity.ToString(CultureInfo.InvariantCulture);
        return data.ToJsonString();
    }
}
