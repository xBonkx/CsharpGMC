using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedAccessListHistoryTests
{
    const string Valid = """{"People":[{"Id":11,"Fio":"Тест","Post":"Монтажник","Birth":"Не показывать"}],"Cars":[{"Id":11,"Model":"Тестовая","Plate":"Номер"}],"OperationId":"00000000-0000-0000-0000-000000000001"}""";

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(2, 1, 1)]
    [InlineData(1, 1, 0)]
    public void WrongObjectAndInvalidIssueAreRejectedBeforeOpeningSql(long requestedOwner, long storedOwner, long issueId)
    {
        var issue = new GmcSmeta.Core.Db.SqlServerPeopleAccess.Issue(issueId,storedOwner,DateTime.UnixEpoch,"Tester");
        Assert.Throws<ArgumentException>(() => { _ = GmcSmeta.Core.Db.SqlServerPeopleAccess.IssuedListRowsAsync("","",null!,requestedOwner,issue,default); });
    }

    [Fact]
    public void ReadsIssuedImageInOrderWithoutPresentDayDirectoryOrBirthDates()
    {
        var rows = AccessListHistoryPreview.Read(Valid);
        Assert.Equal(new AccessListHistoryPreview.Row("Сотрудник", "Тест", "Монтажник"), rows[0]);
        Assert.Equal(new AccessListHistoryPreview.Row("Автомобиль", "Тестовая", "Номер"), rows[1]);
        Assert.Equal(2, rows.Count);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"People\":[]}")]
    [InlineData("{\"People\":[{\"Id\":1}],\"Cars\":[]}")]
    [InlineData("{\"People\":null,\"Cars\":[]}")]
    public void MissingOrMalformedArchiveIsNotPresentedAsAnEmptyList(string json) =>
        Assert.Throws<InvalidDataException>(() => AccessListHistoryPreview.Read(json));

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Cars\":[]}")]
    [InlineData("{\"People\":[] ,\"Cars\":[]}")]
    [InlineData("{\"People\":[{\"Fio\":\"Name\",\"Post\":\"Post\"}],\"Cars\":[]}")]
    public void RestoreRequiresExactCompleteSelectionBeforeReplacingDraft(string json) =>
        Assert.Throws<InvalidDataException>(() => AccessListHistoryPreview.ReadSelection(json));

    [Fact]
    public void RestoreDistinguishesUnavailableIdsAndOmittedOrExplicitMetadata()
    {
        var legacy = AccessListHistoryPreview.ReadSelection(Valid);
        Assert.Equal(new long[] { 11 }, legacy.People);
        Assert.Equal(new long[] { 11 }, legacy.Cars);
        Assert.False(legacy.HasCompany);
        Assert.Null(legacy.Intro);
        var missing = legacy.Missing([11], [], []);
        Assert.Empty(missing.People);
        Assert.Equal(new long[] { 11 }, missing.Cars);
        Assert.True(missing.Any);
        Assert.False(legacy.Missing([11], [11], []).Any);
        var metadata = AccessListHistoryPreview.ReadSelection(Valid[..^1] + ",\"CompanyId\":22,\"Intro\":\" draft \"}");
        Assert.True(metadata.HasCompany);
        Assert.Equal(22L, metadata.CompanyId);
        Assert.Equal(" draft ", metadata.Intro);
        Assert.Equal(22L, metadata.Missing([11], [11], [23]).Company);
        var none = AccessListHistoryPreview.ReadSelection(Valid[..^1] + ",\"CompanyId\":null}");
        Assert.True(none.HasCompany);
        Assert.Null(none.CompanyId);
        Assert.False(none.Missing([11], [11], []).Any);
        Assert.Throws<InvalidDataException>(() => AccessListHistoryPreview.ReadSelection(Valid[..^1] + ",\"CompanyId\":-1}"));
        Assert.Throws<InvalidDataException>(() => AccessListHistoryPreview.ReadSelection(Valid[..^1] + ",\"CompanyId\":22,\"companyid\":23}"));
        Assert.Throws<InvalidDataException>(() => AccessListHistoryPreview.ReadSelection(Valid[..^1] + ",\"Intro\":13}"));
    }

    [Fact]
    public void RejectsDuplicatePersonOrContradictoryIdentities()
    {
        Assert.Throws<InvalidDataException>(() => AccessListHistoryPreview.Read(Valid.Replace("\"Id\":11,\"Fio\"", "\"Id\":11,\"id\":12,\"Fio\"")));
        Assert.Throws<InvalidDataException>(() => AccessListHistoryPreview.Read(Valid.Replace("\"Birth\":\"Не показывать\"}", "\"Birth\":\"Не показывать\"},{\"id\":11,\"fio\":\"Другой\",\"post\":\"Мастер\"}")));
    }
}
