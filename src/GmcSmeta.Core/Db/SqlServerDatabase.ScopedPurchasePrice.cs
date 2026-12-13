using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    // Match existing SaveCellCore normalization/no-op semantics. Keep the exact SQL
    // raw map for no-op and history evidence, including NULL, whitespace and ordering.
    internal static (SqlWriteValue Price, SqlWriteValue Formulas) PrepareScopedPurchasePrice(
        SqlWriteValue originalPrice, SqlWriteValue originalFormulas, string input)
    {
        ArgumentNullException.ThrowIfNull(originalPrice);
        ArgumentNullException.ThrowIfNull(originalFormulas);
        ArgumentNullException.ThrowIfNull(input);
        if (originalPrice.Value is not (null or double) || originalFormulas.Value is not (null or string))
            throw new ArgumentException("SQL-native purchase price and formula map required.");
        var error = ValidateCellInput("purchase_price", input, out _, out _, out var value);
        if (error is not null) throw new ArgumentException(error, nameof(input));
        var oldJson = (string?)originalFormulas.Value;
        JsonObject formulas;
        try
        {
            formulas = string.IsNullOrWhiteSpace(oldJson) ? new JsonObject() :
                JsonNode.Parse(oldJson) as JsonObject ?? throw new FormatException("Некорректный JSON формул.");
            var formulaText = NumberText.FormulaText(input);
            if (formulaText is null) formulas.Remove("purchase_price");
            else formulas["purchase_price"] = formulaText;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            throw new ArgumentException("Нельзя безопасно обновить сохранённые формулы.", nameof(originalFormulas), ex);
        }
        var normalized = formulas.ToJsonString(FormulaOptions);
        var oldNumber = originalPrice.Value is null ? (decimal?)null : Convert.ToDecimal(originalPrice.Value, CultureInfo.InvariantCulture);
        if (oldNumber == value && JsonEquivalent(oldJson, normalized)) return (originalPrice, originalFormulas);
        return (SqlWriteValue.From(value is null ? null : (object)(double)value.Value), SqlWriteValue.From(normalized));
    }
}
