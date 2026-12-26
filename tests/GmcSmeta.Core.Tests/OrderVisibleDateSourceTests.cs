namespace GmcSmeta.Core.Tests;

public sealed class OrderVisibleDateSourceTests
{
    [Theory]
    [InlineData("OrdersWindow.xaml.cs", "private async void Make_Click(", "new OrderIssueService.Request(", "Task.Run(() => OrderIssueService.Issue(_db, request))")]
    [InlineData("OrdersWindow.Scoped.cs", "private async Task MakeScopedAsync(", "new ScopedOrderIssueService.Request(", "Task.Run(() => ScopedOrderIssueService.Generate(request))")]
    public void BothIssueRoutesAcceptVisibleDateBeforeRequestOrFileGeneration(string file, string start, string request, string generation)
    {
        var source = AppResourceSource.ReadSource(file);
        var issue = source[source.IndexOf(start, StringComparison.Ordinal)..];
        var parse = issue.IndexOf("if (!KsCreateActDialog.TryParseVisibleDate(DayPicker, out var selectedDate))", StringComparison.Ordinal);
        var focus = issue.IndexOf("DayPicker.Focus();", parse, StringComparison.Ordinal);
        var refuse = issue.IndexOf("return;", focus, StringComparison.Ordinal);
        var accepted = issue.IndexOf("var when = selectedDate.Date;", refuse, StringComparison.Ordinal);
        var number = issue.IndexOf("var number = PeopleRules.Clean(NumberBox.Text);", accepted, StringComparison.Ordinal);
        var capture = issue.IndexOf(request, number, StringComparison.Ordinal);
        var write = issue.IndexOf(generation, capture, StringComparison.Ordinal);
        Assert.True(parse >= 0 && focus > parse && refuse > focus && accepted > refuse && number > accepted &&
            capture > number && write > capture);
        Assert.Contains("Error(\"Выберите дату.\");", issue[parse..refuse]);
        Assert.Contains("person with { }, when, number, NumberBox.Text,", issue[capture..write]);
        Assert.DoesNotContain("DayPicker.SelectedDate is not DateTime when", issue[..write]);
        Assert.Contains("OrderAgreementPolicy.BlockReason(_site, _companies)", issue[..parse]);
        if (file.EndsWith(".Scoped.cs", StringComparison.Ordinal))
        {
            Assert.Contains("if (!ScopedAdmissionCurrent)", issue[..parse]);
            Assert.Contains("if (_pendingScopedOrder is not null) { await RecoverScopedAsync(); return; }", issue[..parse]);
            Assert.Contains("RequireScopedGeneration(basis.Cursor)", issue[parse..capture]);
        }
        else
        {
            Assert.Contains("if (!LegacyAdmissionCurrent)", issue[..parse]);
            Assert.Contains("if (_registrationUncertain)", issue[..parse]);
            Assert.Contains("if (IsScoped) { await MakeScopedAsync(); return; }", issue[..parse]);
        }
        Assert.Contains("DateTime.TryParse(picker.Text, picker.Language.GetSpecificCulture(), DateTimeStyles.None, out parsed)",
            AppResourceSource.ReadSource("KsCreateActDialog.cs"));
    }
}