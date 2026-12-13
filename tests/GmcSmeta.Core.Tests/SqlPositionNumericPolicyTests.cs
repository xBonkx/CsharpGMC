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
        Assert.Throws<ArgumentException>(() => SqlPositionNumericPolicy.Prepare(field, prepared.Value, prepared.Formula, "-1"));
    }

    [Fact]
    public void UnknownEnumDoesNotBecomeSqlIdentifier()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPositionNumericPolicy.Column((SqlPositionNumericField)999));
    }
}
