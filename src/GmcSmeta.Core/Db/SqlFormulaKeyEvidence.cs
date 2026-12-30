using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Exact logical formula-key evidence: missing key is SQL scalar null, present
/// JSON null is the string "null", present text is a canonical JSON string token.
/// Raw JSON container formatting is not a logical field value. Preserve it for
/// no-op; on mutation preserve every unrelated JSON value, not whitespace.
/// </summary>
internal static class SqlFormulaKeyEvidence
{
    private static readonly HashSet<string> KnownKeys = new(["qty", "price", "purchase_price", "work_price"], StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static SqlWriteValue Read(SqlWriteValue map, string field)
    {
        var obj = Parse(map);
        return Read(obj, field);
    }

    // Coherent projections share the physical map across a row. Extract
    // selected logical keys in one parse, not a parse per displayed column.
    internal static IReadOnlyDictionary<string, SqlWriteValue> ReadSelected(SqlWriteValue map, IEnumerable<string> fields)
    {
        var obj = Parse(map);
        return fields.ToDictionary(field => field, field => Read(obj, field), StringComparer.Ordinal);
    }

    private static SqlWriteValue Read(JsonObject obj, string field)
    {
        RequireField(field);
        if (!obj.TryGetPropertyValue(field, out var value)) return SqlWriteValue.From(null);
        if (value is null) return SqlWriteValue.From("null");
        if (value is not JsonValue scalar || !scalar.TryGetValue<string>(out var text))
            throw new InvalidDataException("Expected a text or null formula key.");
        return SqlWriteValue.From(JsonSerializer.Serialize(text, Options));
    }

    internal static SqlWriteValue FromInput(string field, string input)
    {
        RequireField(field);
        var text = NumberText.FormulaText(input);
        return SqlWriteValue.From(text is null ? null : JsonSerializer.Serialize(text, Options));
    }

    internal static SqlWriteValue Patch(SqlWriteValue map, string field, SqlWriteValue expected, SqlWriteValue desired)
    {
        var obj = Parse(map);
        if (!Read(obj, field).Equals(expected)) throw new InvalidOperationException("Formula key original mismatch.");
        if (expected.Equals(desired)) return map;
        if (desired.Value is null) obj.Remove(field);
        else if (desired.Value is string token)
        {
            using var doc = JsonDocument.Parse(token);
            var element = doc.RootElement;
            if (element.ValueKind == JsonValueKind.Null && token == "null") obj[field] = null;
            else if (element.ValueKind == JsonValueKind.String &&
                JsonSerializer.Serialize(element.GetString(), Options) == token)
                obj[field] = element.GetString();
            else throw new InvalidDataException("Invalid canonical formula evidence.");
        }
        else throw new InvalidDataException("Invalid formula evidence.");
        var result = obj.ToJsonString(Options);
        if (result.Length > SqlWriteBinaryCodec.MaxTextLength) throw new InvalidDataException("Formula map budget exceeded.");
        return SqlWriteValue.From(result);
    }

    // Retention metadata only: native literal writing can canonicalize the
    // raw map. Require precisely the same JSON object and absent literal key
    // on each side, while actual SQL receipt/inverse retain the exact raw maps.
    internal static bool SameLiteralMap(SqlWriteValue before,SqlWriteValue after,string field)
    {
        var old=Parse(before);var next=Parse(after);
        return Read(old,field).Value is null&&Read(next,field).Value is null&&JsonNode.DeepEquals(old,next);
    }

    private static JsonObject Parse(SqlWriteValue map)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.Value is null) return new();
        if (map.Value is not string text || text.Length > SqlWriteBinaryCodec.MaxTextLength)
            throw new InvalidDataException("Invalid or oversized formula map.");
        if (string.IsNullOrWhiteSpace(text)) return new();
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Formula map is not an object.");
            // Duplicate keys are ambiguous, including aliases differing only by case.
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Ambiguous duplicate formula key.");
                if (property.Name is not ("qty" or "price" or "purchase_price" or "work_price") &&
                    KnownKeys.Contains(property.Name))
                    throw new InvalidDataException("Ambiguous case-variant formula key.");
            }
            return JsonNode.Parse(text)!.AsObject();
        }
        catch (JsonException ex) { throw new InvalidDataException("Malformed formula map.", ex); }
    }

    private static void RequireField(string field)
    {
        if (field is not ("qty" or "price" or "purchase_price" or "work_price"))
            throw new ArgumentOutOfRangeException(nameof(field));
    }
}
