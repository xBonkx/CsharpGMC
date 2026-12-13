namespace GmcSmeta.Core.Db;

/// <summary>Closed whitelist of numeric columns in the narrow plain-position protocol.</summary>
public enum SqlPositionNumericField { PurchasePrice, Quantity, SalePrice, WorkPrice }

internal static class SqlPositionNumericPolicy
{
    internal static string Column(SqlPositionNumericField field) => field switch
    {
        SqlPositionNumericField.PurchasePrice => "purchase_price",
        SqlPositionNumericField.Quantity => "qty",
        SqlPositionNumericField.SalePrice => "price",
        SqlPositionNumericField.WorkPrice => "work_price",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    internal static string FormulaTarget(SqlPositionNumericField field) => "formula_" + Column(field);
    internal static string Kind(SqlPositionNumericField field, bool history = false) =>
        "position_" + Column(field) + "_key" + (history ? "_history" : "");
    internal static bool RequiresUnsigned(SqlPositionNumericField field) =>
        Column(field) != "purchase_price";

    internal static (SqlWriteValue Value, SqlWriteValue Formula) Prepare(SqlPositionNumericField field,
        SqlWriteValue original, SqlWriteValue originalFormula, string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var column = Column(field);
        var error = SqlServerDatabase.ValidateCellInput(column, input, out _, out _, out var value);
        if (error is not null) throw new ArgumentException(error, nameof(input));
        if (original.Value is not (null or double)) throw new ArgumentException("SQL-native float original required.");
        var formula = SqlFormulaKeyEvidence.FromInput(column, input);
        var old = original.Value is null ? (decimal?)null :
            Convert.ToDecimal(original.Value, System.Globalization.CultureInfo.InvariantCulture);
        var desired = old == value && originalFormula.Equals(formula) ? original :
            SqlWriteValue.From(value is null ? null : (object)(double)value.Value);
        return (desired, formula);
    }
}
