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

    [Theory]
    [InlineData("none", "buy", "", "buy")]
    [InlineData("shop_queued", "buy", "shop_queued", "shop")]
    [InlineData("shop_work", "buy", "shop_work", "shop")]
    [InlineData("paid", "shop", "paid", "shop")]
    public void StageUsesLegacySourceTransition(string input, string source, string stage, string expectedSource)
    {
        var desired = SqlProcurementFieldPolicy.Prepare(SqlProcurementField.Stage, input, Day);
        Assert.Equal(stage, desired.Value);
        Assert.Equal(expectedSource, SqlProcurementFieldPolicy.DesiredCompanion(SqlProcurementField.Stage,
            SqlWriteValue.From(source), desired).Value);
        Assert.True(SqlProcurementFieldPolicy.CompanionFirst(SqlProcurementField.Stage));
    }

    [Theory]
    [InlineData("Цех 1", "shop")]
    [InlineData(" цЕх ", "shop")]
    [InlineData("Поставщик", "buy")]
    public void SupplierSelectionOwnsDerivedSourceButClearPreservesIt(string name, string expected)
    {
        Assert.Equal(expected, SqlProcurementFieldPolicy.DesiredCompanion(SqlProcurementField.Supplier,
            SqlWriteValue.From("buy"), SqlWriteValue.From(12L), name).Value);
        Assert.Equal("shop", SqlProcurementFieldPolicy.DesiredCompanion(SqlProcurementField.Supplier,
            SqlWriteValue.From("shop"), SqlWriteValue.From(null)).Value);
        Assert.Throws<ArgumentException>(() => SqlProcurementFieldPolicy.Prepare(SqlProcurementField.Supplier, name, Day));
        Assert.Throws<ArgumentException>(() => SqlProcurementFieldPolicy.Prepare(SqlProcurementField.Stage, "invented", Day));
    }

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
