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

    [Fact]
    public void RejectsDuplicatePersonOrContradictoryIdentities()
    {
        Assert.Throws<InvalidDataException>(() => AccessListHistoryPreview.Read(Valid.Replace("\"Id\":11,\"Fio\"", "\"Id\":11,\"id\":12,\"Fio\"")));
        Assert.Throws<InvalidDataException>(() => AccessListHistoryPreview.Read(Valid.Replace("\"Birth\":\"Не показывать\"}", "\"Birth\":\"Не показывать\"},{\"id\":11,\"fio\":\"Другой\",\"post\":\"Мастер\"}")));
    }
}
