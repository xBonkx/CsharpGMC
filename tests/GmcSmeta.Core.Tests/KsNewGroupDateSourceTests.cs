namespace GmcSmeta.Core.Tests;

public sealed class KsNewGroupDateSourceTests
{
    [Fact]
    public void NewGroupAcceptsOnlyTheVisibleDateThroughTheExistingKsParser()
    {
        var source = AppResourceSource.ReadSource("KsActPropertiesDialog.cs");
        var group = source[source.IndexOf("internal static GroupChoice? NewGroup(", StringComparison.Ordinal)..
            source.IndexOf("internal static GroupChoice? TryReadNewGroup(", StringComparison.Ordinal)];
        var read = group.IndexOf("var choice = TryReadNewGroup(number.Text, date, used, actDate);", StringComparison.Ordinal);
        var invalid = group.IndexOf("if (choice is null)", read, StringComparison.Ordinal);
        var publish = group.IndexOf("result = choice;", invalid, StringComparison.Ordinal);
        var close = group.IndexOf("dialog.DialogResult = true;", publish, StringComparison.Ordinal);
        Assert.True(read >= 0 && invalid > read && publish > invalid && close > publish);
        Assert.Contains("return;", group[invalid..publish]);
        Assert.Contains("groups.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase)", group);
        Assert.Contains("IsCancel = true", group);
        Assert.Contains("return dialog.ShowDialog() == true ? result : null;", group);
        var validate = source[source.IndexOf("internal static GroupChoice? TryReadNewGroup(", StringComparison.Ordinal)..];
        Assert.Contains("var key = text.Trim();", validate);
        Assert.Contains("key.Length == 0 || key.Length > 40 || key == \"Без номера\"", validate);
        Assert.Contains("KsWorkspaceProjection.GroupKey(key) != key || used.Contains(key)", validate);
        Assert.Contains("!KsCreateActDialog.TryParseVisibleDate(date, out var selectedDate) || selectedDate.Date < actDate.Date", validate);
        Assert.Contains("return new GroupChoice(key, selectedDate.Date, true);", validate);
        Assert.DoesNotContain("date.SelectedDate", validate);
        Assert.DoesNotContain("date.SelectedDate is not DateTime selectedDate", group);
        Assert.Contains("DateTime.TryParse(picker.Text, picker.Language.GetSpecificCulture(), DateTimeStyles.None, out parsed)",
            AppResourceSource.ReadSource("KsCreateActDialog.cs"));
    }
}