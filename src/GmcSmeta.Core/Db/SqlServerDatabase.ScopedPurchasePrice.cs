using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    // Match existing SaveCellCore normalization/no-op semantics. Keep the exact SQL
    // raw map for no-op and history evidence, including NULL, whitespace and ordering.
    internal static (SqlWriteValue Price, SqlWriteValue Formulas) PrepareScopedPurchasePrice(
        SqlWriteValue originalPrice, SqlWriteValue originalFormulas, string input, string field = "purchase_price",
        bool preserveLiteralFormulaMap = false)
    {
        if (field is not ("price" or "purchase_price" or "work_price" or "qty")) throw new ArgumentOutOfRangeException(nameof(field));
        ArgumentNullException.ThrowIfNull(originalPrice);
        ArgumentNullException.ThrowIfNull(originalFormulas);
        ArgumentNullException.ThrowIfNull(input);
        if (originalPrice.Value is not (null or double) || originalFormulas.Value is not (null or string))
            throw new ArgumentException("SQL-native purchase price and formula map required.");
        var error = ValidateCellInput(field, input, out _, out _, out var value);
        if (error is not null) throw new ArgumentException(error, nameof(input));
        var oldJson = (string?)originalFormulas.Value;
        JsonObject formulas;
        var preserveMap=false;
        try
        {
            formulas = string.IsNullOrWhiteSpace(oldJson) ? new JsonObject() :
                JsonNode.Parse(oldJson) as JsonObject ?? throw new FormatException("Некорректный JSON формул.");
            var formulaText = NumberText.FormulaText(input);
            if (formulaText is null)
            {
                // A reviewed literal workbook keeps the exact original bytes
                // unless it replaces an existing formula of this very field.
                var removed=formulas.Remove(field);
                preserveMap=preserveLiteralFormulaMap && !removed;
            }
            else formulas[field] = formulaText;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            throw new ArgumentException("Нельзя безопасно обновить сохранённые формулы.", nameof(originalFormulas), ex);
        }
        var normalized = formulas.ToJsonString(FormulaOptions);
        var oldNumber = originalPrice.Value is null ? (decimal?)null : Convert.ToDecimal(originalPrice.Value, CultureInfo.InvariantCulture);
        if (oldNumber == value && JsonEquivalent(oldJson, normalized)) return (originalPrice, originalFormulas);
        return (SqlWriteValue.From(value is null ? null : (object)(double)value.Value), preserveMap?originalFormulas:SqlWriteValue.From(normalized));
    }
}
