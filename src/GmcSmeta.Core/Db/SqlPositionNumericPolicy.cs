namespace GmcSmeta.Core.Db;

/// <summary>Closed whitelist of numeric columns in the narrow plain-position protocol.</summary>
public enum SqlPositionNumericField { PurchasePrice, Quantity, SalePrice, WorkPrice, WorkCost, WorkSell, ManualArea }

internal static class SqlPositionNumericPolicy
{
    internal static string Column(SqlPositionNumericField field) => field switch
    {
        SqlPositionNumericField.PurchasePrice => "purchase_price",
        SqlPositionNumericField.Quantity => "qty",
        SqlPositionNumericField.SalePrice => "price",
        SqlPositionNumericField.WorkPrice => "work_price",
        SqlPositionNumericField.WorkCost => "work_cost",
        SqlPositionNumericField.WorkSell => "work_sell",
        SqlPositionNumericField.ManualArea => "area_manual",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    internal static bool HasFormula(SqlPositionNumericField field) => Column(field) is not ("work_cost" or "work_sell" or "area_manual");
    internal static string FormulaTarget(SqlPositionNumericField field) => HasFormula(field)
        ? "formula_" + Column(field) : throw new ArgumentException("Planning costs have no stored formula key.", nameof(field));
    internal static string Kind(SqlPositionNumericField field, bool history = false) =>
        "position_" + Column(field) + (HasFormula(field) ? "_key" : "_scalar") + (history ? "_history" : "");
    internal static bool RequiresUnsigned(SqlPositionNumericField field) =>
        Column(field) is not ("purchase_price" or "work_cost");

    internal static IEnumerable<SqlWriteExpectation> Dependencies(SqlNoteWriteBaseline original, SqlPositionNumericField field)
    {
        foreach (var dependency in original.Dependencies(RequiresUnsigned(field))) yield return dependency;
        if (!HasFormula(field))
            yield return new(new(SqlWriteEntity.Position, original.PositionId, "out_of_kp"), SqlWriteValue.From(false));
    }

    internal static void RequireMarkupPercent(decimal percent)
    {
        if (percent < -100m || percent > 10000m)
            throw new ArgumentOutOfRangeException(nameof(percent));
    }

    internal static SqlWriteValue PrepareMarkup(SqlWriteValue sell, SqlWriteValue cost, decimal percent)
    {
        RequireMarkupPercent(percent);
        if (sell.Value is not (null or double) || cost.Value is not (null or double))
            throw new ArgumentException("SQL-native cost and sell originals required.");
        // Legacy converts the native FLOAT to decimal before testing zero.
        // A nonzero sub-decimal cost can round to zero; retain the exact sell.
        var legacyCost = Convert.ToDecimal(cost.Value, System.Globalization.CultureInfo.InvariantCulture);
        if (legacyCost == 0m) return sell;
        var price = SqlServerCostOperations.PriceFromMarkup(legacyCost, percent);
        if (price < 0m || price > NumberText.MaxNumber)
            throw new ArgumentOutOfRangeException(nameof(percent), "Цена СМР вне допустимого диапазона.");
        if (sell.Value is double old && Convert.ToDecimal(old) == price) return sell;
        return SqlWriteValue.From((double)price);
    }

    // Compare the native value and its own logical key, including an earlier
    // unpublished edit of the same field. Equal display text is insufficient.
    internal static bool Unchanged(SqlPositionNumericField field,SqlWriteValue value,SqlWriteValue formula,
        string input,string? previousInput=null)
    {
        try
        {
            if(previousInput is not null)(value,formula)=Prepare(field,value,formula,previousInput);
            var desired=Prepare(field,value,formula,input);
            return desired.Value.Equals(value) && desired.Formula.Equals(formula);
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidDataException or OverflowException){return false;}
    }

    internal static (SqlWriteValue Value, SqlWriteValue Formula) Prepare(SqlPositionNumericField field,
        SqlWriteValue original, SqlWriteValue originalFormula, string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var column = Column(field);
        if (original.Value is not (null or double)) throw new ArgumentException("SQL-native float original required.");
        if (!HasFormula(field))
        {
            if (field == SqlPositionNumericField.ManualArea)
            {
                if (originalFormula.Value is not null ||
                    !GmcSmeta.Core.Domain.AreaCellPresentation.TryParseManual(input, out var manual))
                    throw new ArgumentException("Некорректная площадь м² на единицу.", nameof(input));
                // Preserve the existing manual-area tolerance and native NULL.
                var next = manual is decimal v ? (double?)v : null;
                if (next is double area && original.Value is double previous &&
                    Math.Abs(previous - area) <= 1e-9) return (original, originalFormula);
                return (SqlWriteValue.From(next), originalFormula);
            }
            // SaveSummaryCells accepts positive and negative planning amounts,
            // stores empty as SQL NULL, and does not persist formula text.
            if (originalFormula.Value is not null) throw new ArgumentException("Planning scalar has no formula.");
            var problem = SqlServerCostSummary.ValidatePlanningInput(input, out _, out var planning);
            if (problem is not null) throw new ArgumentException(problem, nameof(input));
            return (SqlWriteValue.From(planning is null ? null : (object)(double)planning.Value), SqlWriteValue.From(null));
        }
        var error = SqlServerDatabase.ValidateCellInput(column, input, out _, out _, out var value);
        if (error is not null) throw new ArgumentException(error, nameof(input));
        var formula = SqlFormulaKeyEvidence.FromInput(column, input);
        var old = original.Value is null ? (decimal?)null :
            Convert.ToDecimal(original.Value, System.Globalization.CultureInfo.InvariantCulture);
        // Removing a formula while retaining its evaluated decimal value
        // changes only the logical key, not the native FLOAT representation.
        var desired = old == value && (originalFormula.Equals(formula) || formula.Value is null) ? original :
            SqlWriteValue.From(value is null ? null : (object)(double)value.Value);
        return (desired, formula);
    }
}
