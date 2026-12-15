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
        Assert.Equal(new DateTime(2026, 12, 20),
            SqlProcurementFieldPolicy.Prepare(SqlProcurementField.PaidDate, "20.12.2026", Day).Value);
        Assert.Null(SqlProcurementFieldPolicy.Prepare(SqlProcurementField.PaidDate, "", Day).Value);
        Assert.Equal(System.Data.SqlDbType.Date, SqlProcurementFieldPolicy.Storage(SqlProcurementField.PaidDate).Type);
        Assert.Equal(SqlPositionFeedFields.ProcurementPaidDate, SqlProcurementFeedProjection.GroupFor("paid_date"));
        Assert.True(SqlProcurementFieldPolicy.IsScreenDetail(SqlProcurementField.PaidDate));
        Assert.Equal(0, (int)(SqlPositionFeedFields.ProcurementAll & SqlPositionFeedFields.ProcurementPaidDate));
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
    public void ProjectionInvalidationIsExactWhilePendingMasksCoverCompanions()
    {
        Assert.Equal(SqlPositionFeedFields.OrderRef,SqlProcurementFeedProjection.ProjectionGroup(SqlProcurementField.OrderRef));
        Assert.Equal(SqlPositionFeedFields.OrderRef|SqlPositionFeedFields.ProcurementStage,
            SqlProcurementFeedProjection.PendingMask(SqlProcurementField.OrderRef));
        Assert.Equal(SqlPositionFeedFields.OrderRef|SqlPositionFeedFields.ProcurementStage|SqlPositionFeedFields.Supplier,
            SqlProcurementFeedProjection.PendingMask(SqlProcurementField.Stage));
        Assert.Equal(SqlPositionFeedFields.ProcurementStage|SqlPositionFeedFields.Supplier,
            SqlProcurementFeedProjection.PendingMask(SqlProcurementField.Supplier));
        Assert.Equal(SqlPositionFeedFields.ProcurementStage|SqlPositionFeedFields.OrderRef,
            SqlProcurementFeedProjection.GroupFor("stage"));
        Assert.Equal(SqlPositionFeedFields.ProcurementStage|SqlPositionFeedFields.Supplier,
            SqlProcurementFeedProjection.GroupFor("source"));
        Assert.Equal(SqlPositionFeedFields.Supplier,SqlProcurementFeedProjection.GroupFor("supplier_id"));
        Assert.Equal(SqlPositionFeedFields.ProcurementNote,SqlProcurementFeedProjection.PendingMask(SqlProcurementField.Note));
    }

    [Fact]
    public void ProcurementDisplayUsesExactTypedEvidenceNotFreeTextSupplier()
    {
        Assert.Equal("12.5",SqlProcurementFieldOriginal.FormatInput(SqlProcurementField.FactCost,SqlWriteValue.From(12.5d)));
        Assert.Equal("",SqlProcurementFieldOriginal.FormatInput(SqlProcurementField.FactCost,SqlWriteValue.From(null)));
        Assert.Equal("13.12.2026",SqlProcurementFieldOriginal.FormatInput(SqlProcurementField.DueDate,SqlWriteValue.From(Day)));
        Assert.Equal("Цех",SqlProcurementFieldOriginal.FormatInput(SqlProcurementField.Supplier,SqlWriteValue.From(42L),"Цех"));
        Assert.Equal("",SqlProcurementFieldOriginal.FormatInput(SqlProcurementField.Supplier,SqlWriteValue.From(null)));
        Assert.Equal("  exact original  ",SqlProcurementFieldOriginal.FormatInput(SqlProcurementField.Note,SqlWriteValue.From("  exact original  ")));
    }

    [Fact]
    public void SupplierCaptureRefusesOrdinaryTargetBeforeNetwork()
    {
        const string cs="Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        const string nonce="abcdef0123456789abcdef0123456789";
        Assert.Throws<InvalidOperationException>(() => { _ = SqlSupplierChoice.CaptureOwnedSchema32Async(cs,nonce,42); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = SqlSupplierChoice.CaptureOwnedSchema32Async(cs,nonce,0); });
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

    [Theory]
    [InlineData(SqlProcurementField.Replacement, "  existing  ", "  existing  ", "  existing  ", false)]
    [InlineData(SqlProcurementField.Replacement, "first\nsecond", "first\r\nsecond", "first\r\nsecond", false)]
    [InlineData(SqlProcurementField.Responsible, "existing", "existing", " existing ", false)]
    [InlineData(SqlProcurementField.Responsible, "  existing  ", "  existing  ", "", true)]
    [InlineData(SqlProcurementField.InvoiceRef, "A-10 ", "A-10", "A-10", false)]
    [InlineData(SqlProcurementField.InvoiceRef, "A-10 ", "A-10", "", true)]
    public void OnlyEditedScreenFieldsBecomeNativeWrites(SqlProcurementField field, string original,
        string published, string input, bool expected) =>
        Assert.Equal(expected, SqlProcurementFieldPolicy.HasChangedScreenInput(field,
            SqlWriteValue.From(original), published, input, Day));

    [Fact]
    public void DisplayRoundingDoesNotTurnNoOpIntoWriteOrHideExplicitNativeChange()
    {
        var native = SqlWriteValue.From(1.234567890123d);
        Assert.False(SqlProcurementFieldPolicy.HasChangedScreenInput(SqlProcurementField.FactCost,
            native, "1,234568", "1,234568", Day));
        Assert.True(SqlProcurementFieldPolicy.HasChangedScreenInput(SqlProcurementField.FactCost,
            native, "1,234568", "1.234568", Day));
        Assert.False(SqlProcurementFieldPolicy.HasChangedScreenInput(SqlProcurementField.FactCost,
            native, "1,234568", "1.234567890123", Day));
        Assert.True(SqlProcurementFieldPolicy.HasChangedScreenInput(SqlProcurementField.FactCost,
            native, "1,234568", "", Day));
        Assert.False(SqlProcurementFieldPolicy.HasChangedScreenInput(SqlProcurementField.Stage,
            SqlWriteValue.From(""), "none", "none", Day));
        Assert.True(SqlProcurementFieldPolicy.HasChangedScreenInput(SqlProcurementField.Note,
            SqlWriteValue.From("  exact original  "), "  exact original  ", "exact original", Day));
    }

    [Fact]
    public void DetailsUseNativeBitAndExactTextWithoutChangingLegacyFeedMask()
    {
        Assert.Equal(true, SqlProcurementFieldPolicy.Prepare(SqlProcurementField.DirectToSite, "1", Day).Value);
        Assert.Equal(false, SqlProcurementFieldPolicy.Prepare(SqlProcurementField.DirectToSite, "0", Day).Value);
        Assert.True(SqlProcurementFieldPolicy.HasChangedScreenInput(SqlProcurementField.DirectToSite,
            SqlWriteValue.From(true), "1", "0", Day));
        Assert.False(SqlProcurementFieldPolicy.HasChangedScreenInput(SqlProcurementField.DirectToSite,
            SqlWriteValue.From(false), "0", "0", Day));
        Assert.Throws<ArgumentException>(() => SqlProcurementFieldPolicy.Prepare(SqlProcurementField.DirectToSite, "true", Day));
        Assert.Equal("1", SqlProcurementFieldOriginal.FormatInput(SqlProcurementField.DirectToSite, SqlWriteValue.From(true)));
        Assert.Equal("", SqlProcurementFieldPolicy.Prepare(SqlProcurementField.Replacement, " ", Day).Value);
        Assert.Throws<ArgumentException>(() => SqlProcurementFieldPolicy.Prepare(SqlProcurementField.Responsible, new string('x', 129), Day));
        Assert.Equal(0, (int)(SqlPositionFeedFields.ProcurementAll & SqlPositionFeedFields.ProcurementDetails));
        Assert.Equal(SqlPositionFeedFields.ProcurementDirectToSite, SqlProcurementFeedProjection.GroupFor("direct_to_site"));
    }
}
