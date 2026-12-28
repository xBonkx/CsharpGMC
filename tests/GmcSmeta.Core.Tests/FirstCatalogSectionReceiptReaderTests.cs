namespace GmcSmeta.Core.Tests;

public sealed class FirstCatalogSectionReceiptReaderTests
{
    [Fact]
    public void RequiredFirstSectionReceiptsUseStaticReadWithoutRelaxingAuditOnlyPaths()
    {
        var source = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.CatalogFirstSection.cs");
        const string required = "SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,source,";
        Assert.Equal(2, source.Split(required, StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(conn,tx,source,", source);
        Assert.Contains("if(requireProtected || emitted is not null)", source);
        Assert.Contains("if(batch is not null)", source);
        Assert.Contains("if(emitted is not null && !payload.AsSpan().SequenceEqual(emitted))", source);
        Assert.Contains("expected=DecodeFirstSectionIds(source,payload);", source);
        Assert.Contains("OrderRemovedFirstFamily(source,payload,sectionId,seen)", source);
    }
}
