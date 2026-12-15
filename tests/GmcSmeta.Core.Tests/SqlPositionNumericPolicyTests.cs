using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlPositionNumericPolicyTests
{
    [Theory]
    [InlineData(SqlPositionNumericField.PurchasePrice, "purchase_price", false)]
    [InlineData(SqlPositionNumericField.Quantity, "qty", true)]
    [InlineData(SqlPositionNumericField.SalePrice, "price", true)]
    [InlineData(SqlPositionNumericField.WorkPrice, "work_price", true)]
    public void AllFieldsShareLegacyParsingAndExactFormulaEvidence(SqlPositionNumericField field, string column, bool unsigned)
    {
        Assert.Equal(column, SqlPositionNumericPolicy.Column(field));
        Assert.Equal("formula_" + column, SqlPositionNumericPolicy.FormulaTarget(field));
        Assert.Equal("position_" + column + "_key", SqlPositionNumericPolicy.Kind(field));
        Assert.Equal("position_" + column + "_key_history", SqlPositionNumericPolicy.Kind(field, history: true));
        Assert.Equal(unsigned, SqlPositionNumericPolicy.RequiresUnsigned(field));
        var prepared = SqlPositionNumericPolicy.Prepare(field, SqlWriteValue.From(1d), SqlWriteValue.From(null), "12*1,15");
        Assert.Equal(13.8d, prepared.Value.Value);
        Assert.Equal(SqlFormulaKeyEvidence.FromInput(column, "12*1,15"), prepared.Formula);
        var clear = SqlPositionNumericPolicy.Prepare(field, prepared.Value, prepared.Formula, "");
        Assert.Equal(unsigned ? (object)0d : null, clear.Value.Value);
        Assert.Null(clear.Formula.Value);
        // Replacing an expression by its evaluated literal must remove only
        // this key. Decimal parsing must not round an unchanged native FLOAT.
        var native = SqlWriteValue.From(Math.BitIncrement(13.8d));
        var literal = SqlPositionNumericPolicy.Prepare(field, native, prepared.Formula, "13,8");
        Assert.Same(native, literal.Value);
        Assert.Null(literal.Formula.Value);
        var explicitNull = SqlPositionNumericPolicy.Prepare(field, native, SqlWriteValue.From("null"), "13,8");
        Assert.Same(native, explicitNull.Value);
        Assert.Null(explicitNull.Formula.Value);
        Assert.Throws<ArgumentException>(() => SqlPositionNumericPolicy.Prepare(field, prepared.Value, prepared.Formula, "-1"));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost, "work_cost", false)]
    [InlineData(SqlPositionNumericField.WorkSell, "work_sell", true)]
    public void SummaryPlanningFieldsUseLegacyScalarRules(SqlPositionNumericField field, string column, bool unsigned)
    {
        Assert.Equal(column, SqlPositionNumericPolicy.Column(field));
        Assert.False(SqlPositionNumericPolicy.HasFormula(field));
        Assert.Equal(unsigned, SqlPositionNumericPolicy.RequiresUnsigned(field));
        Assert.Equal("position_" + column + "_scalar", SqlPositionNumericPolicy.Kind(field));
        Assert.Throws<ArgumentException>(() => SqlPositionNumericPolicy.FormulaTarget(field));
        var input = SqlPositionNumericPolicy.Prepare(field, SqlWriteValue.From(1d), SqlWriteValue.From(null), "-2*3");
        Assert.Equal(-6d, input.Value.Value);
        Assert.Null(input.Formula.Value);
        foreach (var raw in new[] { "  -2*3  ", "  ", "12,5", "1/0" })
        {
            var error = SqlServerCostSummary.ValidatePlanningInput(raw, out var trimmed, out var expected);
            Assert.Equal(raw.Trim(), trimmed);
            if (error is null)
            {
                var scoped = SqlPositionNumericPolicy.Prepare(field, input.Value, input.Formula, raw);
                Assert.Equal(expected is null ? null : (object)(double)expected.Value, scoped.Value.Value);
                Assert.Null(scoped.Formula.Value);
            }
            else
                Assert.Throws<ArgumentException>(() => SqlPositionNumericPolicy.Prepare(field, input.Value, input.Formula, raw));
        }
        Assert.Null(SqlServerCostSummary.ValidatePlanningInput(null, out var empty, out var cleared));
        Assert.Equal("", empty);
        Assert.Null(cleared);
        Assert.Null(SqlPositionNumericPolicy.Prepare(field, input.Value, input.Formula, "").Value.Value);
        Assert.Throws<ArgumentException>(() => SqlPositionNumericPolicy.Prepare(field, input.Value, input.Formula, "1/0"));
        Assert.Throws<ArgumentException>(() => SqlPositionNumericPolicy.Prepare(field, input.Value, SqlWriteValue.From("formula"), "1"));
        Assert.Throws<ArgumentException>(() => SqlPositionNumericPolicy.Prepare(field, SqlWriteValue.From("1"), input.Formula, "1"));
    }

    [Theory]
    [InlineData(100, 25, 125)]
    [InlineData(100, -100, 0)]
    [InlineData(1.235, 0, 1.24)]
    public void MarkupUsesExistingPythonRounding(double cost, int percent, double expected)
    {
        var result = SqlPositionNumericPolicy.PrepareMarkup(SqlWriteValue.From(null), SqlWriteValue.From(cost), percent);
        Assert.Equal(expected, result.Value);
    }

    [Fact]
    public void MarkupSkippedRowsRetainExactOriginalAndRejectInvalidRange()
    {
        var sell = SqlWriteValue.From(12d);
        Assert.Same(sell, SqlPositionNumericPolicy.PrepareMarkup(sell, SqlWriteValue.From(null), 10));
        Assert.Same(sell, SqlPositionNumericPolicy.PrepareMarkup(sell, SqlWriteValue.From(0d), 10));
        foreach (var tiny in new[] { 1e-30, -1e-30, double.Epsilon, -double.Epsilon })
        {
            Assert.Equal(0m, Convert.ToDecimal(tiny));
            Assert.Same(sell, SqlPositionNumericPolicy.PrepareMarkup(sell, SqlWriteValue.From(tiny), 10));
            var empty = SqlWriteValue.From(null);
            Assert.Same(empty, SqlPositionNumericPolicy.PrepareMarkup(empty, SqlWriteValue.From(tiny), -100));
        }
        // A representable nonzero cost is not a skipped row, even if the
        // final monetary rounding yields zero.
        Assert.Equal(0d, SqlPositionNumericPolicy.PrepareMarkup(sell, SqlWriteValue.From(1e-28), 10).Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPositionNumericPolicy.PrepareMarkup(sell, SqlWriteValue.From(1d), -101));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPositionNumericPolicy.PrepareMarkup(sell, SqlWriteValue.From(-1d), 10));
    }

    [Fact]
    public void ManualAreaUsesLegacyParserAndRetainsNullAndUnchangedNativeValues()
    {
        const SqlPositionNumericField field = SqlPositionNumericField.ManualArea;
        var empty = SqlWriteValue.From(null);
        Assert.Equal("area_manual", SqlPositionNumericPolicy.Column(field));
        Assert.False(SqlPositionNumericPolicy.HasFormula(field));
        Assert.True(SqlPositionNumericPolicy.RequiresUnsigned(field));
        var parsed = SqlPositionNumericPolicy.Prepare(field, empty, empty, "2*1,5");
        Assert.Equal(3d, parsed.Value.Value);
        Assert.Null(parsed.Formula.Value);
        Assert.Null(SqlPositionNumericPolicy.Prepare(field, parsed.Value, empty, "").Value.Value);
        Assert.Equal(0d, SqlPositionNumericPolicy.Prepare(field, empty, empty, "0").Value.Value);
        var native = SqlWriteValue.From(3d + 1e-10);
        Assert.Same(native, SqlPositionNumericPolicy.Prepare(field, native, empty, "3").Value);
        Assert.Throws<ArgumentException>(() => SqlPositionNumericPolicy.Prepare(field, empty, empty, "-1"));
        Assert.Throws<ArgumentException>(() => SqlPositionNumericPolicy.Prepare(field, empty, empty, "1/0"));
        Assert.Throws<ArgumentException>(() => SqlPositionNumericPolicy.Prepare(field, empty, SqlWriteValue.From("formula"), "1"));
    }

    [Theory]
    [InlineData(1.0000000000000002)]
    [InlineData(1e-30)]
    public void QuantityAuditRoundTripsNativeValueWithoutDecimalRounding(double original)
    {
        var native = SqlWriteValue.From(original);
        var text = SqlPurchasePriceKeyCommand.FormatAuditValue(SqlPositionNumericField.Quantity, native);
        var roundTrip = double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(BitConverter.DoubleToInt64Bits(original), BitConverter.DoubleToInt64Bits(roundTrip));
        Assert.InRange(text.Length, 1, 24);
        Assert.Equal("", SqlPurchasePriceKeyCommand.FormatAuditValue(SqlPositionNumericField.Quantity, SqlWriteValue.From(null)));
        Assert.Equal("1", SqlPurchasePriceKeyCommand.FormatAuditValue(SqlPositionNumericField.SalePrice,
            SqlWriteValue.From(Math.BitIncrement(1d))));
    }

    [Fact]
    public void UnknownEnumDoesNotBecomeSqlIdentifier()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPositionNumericPolicy.Column((SqlPositionNumericField)999));
    }
}
