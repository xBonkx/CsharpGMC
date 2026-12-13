using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlProcurementFieldPolicyTests
{
    private static readonly DateTime Day = new(2026, 12, 13);

    [Theory]
    [InlineData(" 1 234,5678 ", 1234.5678d)]
    [InlineData("0", 0d)]
    [InlineData("-0,25", -0.25d)]
    [InlineData("", null)]
    public void FactCostUsesProcurementParserAndSqlNativeEvidence(string input, double? expected) =>
        Assert.Equal(expected, SqlProcurementFieldPolicy.Prepare(SqlProcurementField.FactCost, input, Day).Value);

    [Fact]
    public void RelativeDateIsFrozenAtInputAndClearIsSqlNull()
    {
        Assert.Equal(new DateTime(2026, 12, 20),
            SqlProcurementFieldPolicy.Prepare(SqlProcurementField.DueDate, "+7", Day).Value);
        Assert.Null(SqlProcurementFieldPolicy.Prepare(SqlProcurementField.DueDate, " ", Day).Value);
        var localDay = DateTime.SpecifyKind(Day, DateTimeKind.Local);
        var localInput = SqlProcurementFieldPolicy.Prepare(SqlProcurementField.DueDate, "+7", localDay);
        Assert.Equal(DateTimeKind.Unspecified, Assert.IsType<DateTime>(localInput.Value).Kind);
        Assert.Equal(SqlProcurementFieldPolicy.Prepare(SqlProcurementField.DueDate, "+7", Day), localInput);
        Assert.Throws<ArgumentException>(() => SqlProcurementFieldPolicy.Prepare(SqlProcurementField.DueDate, "bad", Day));
    }

    [Theory]
    [InlineData("", "A-10", "ordered")]
    [InlineData("skip", "A-10", "ordered")]
    [InlineData("plan", "A-10", "ordered")]
    [InlineData("paid", "A-10", "paid")]
    [InlineData("plan", "", "plan")]
    [InlineData("shop_work", "A-10", "shop_work")]
    public void OrderKeepsExistingStagePolicy(string stage, string order, string expected) =>
        Assert.Equal(expected, SqlProcurementFieldPolicy.DesiredStage(SqlWriteValue.From(stage), SqlWriteValue.From(order)).Value);

    [Fact]
    public void TextLimitsRejectBeforeSqlAndEmptyIsNotNull()
    {
        Assert.Equal("", SqlProcurementFieldPolicy.Prepare(SqlProcurementField.Note, " ", Day).Value);
        Assert.Equal("счёт 123", SqlProcurementFieldPolicy.Prepare(SqlProcurementField.InvoiceRef, " счёт 123 ", Day).Value);
        Assert.Throws<ArgumentException>(() => SqlProcurementFieldPolicy.Prepare(SqlProcurementField.OrderRef, new string('x', 129), Day));
        Assert.Throws<ArgumentException>(() => SqlProcurementFieldPolicy.Prepare(SqlProcurementField.FactCost, "2*3", Day));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlProcurementFieldPolicy.Column((SqlProcurementField)999));
    }
}
