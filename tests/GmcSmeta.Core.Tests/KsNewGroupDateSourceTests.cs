namespace GmcSmeta.Core.Tests;

public sealed class KsNewGroupDateSourceTests
{
    [Fact]
    public void ParentActDateUsesTheSameStrictParserBeforeOpeningNewGroup()
    {
        var source = AppResourceSource.ReadSource("KsActPropertiesDialog.cs");
        var plus = source[source.IndexOf("plus.Click +=", StringComparison.Ordinal)..
            source.IndexOf("TextBox? dsNo", StringComparison.Ordinal)];
        var parse = plus.IndexOf("date = KsDraftDates.ParseRuDate(dt.Text);", StringComparison.Ordinal);
        var invalid = plus.IndexOf("catch (FormatException ex)", parse, StringComparison.Ordinal);
        var focus = plus.IndexOf("dt.Focus();", invalid, StringComparison.Ordinal);
        var refuse = plus.IndexOf("return;", focus, StringComparison.Ordinal);
        var open = plus.IndexOf("var created = NewGroup(dialog, groups, date);", refuse, StringComparison.Ordinal);
        var change = plus.IndexOf("choices.Add(created);", open, StringComparison.Ordinal);
        Assert.True(parse >= 0 && invalid > parse && focus > invalid && refuse > focus && open > refuse && change > open);
        Assert.Contains("MessageBoxButton.OK, MessageBoxImage.Warning", plus[invalid..refuse]);
        Assert.Contains("if (created is null) return;", plus[open..change]);
        Assert.DoesNotContain("DateTime.TryParse", plus);
        Assert.DoesNotContain("details.Date", plus);
        Assert.Contains("KsDraftDates.Normalize(dt.Text, fr.Text, to.Text)", source);
    }

    [Fact]
    public void ActPropertiesValidatesItsExactDraftBeforeTransferAndModalAcceptance()
    {
        var source = AppResourceSource.ReadSource("KsActPropertiesDialog.cs");
        var save = source[source.IndexOf("ok.Click +=", StringComparison.Ordinal)..
            source.IndexOf("internal static GroupChoice? NewGroup(", StringComparison.Ordinal)];
        var dates = save.IndexOf("KsDraftDates.Normalize(dt.Text, fr.Text, to.Text)", StringComparison.Ordinal);
        var draft = save.IndexOf("edit = new SqlServerActs.ActDraftEdit(", dates, StringComparison.Ordinal);
        var validate = save.IndexOf("_ = SqlServerActs.NormalizeDraft(edit);", draft, StringComparison.Ordinal);
        var transfer = save.IndexOf("scope.ExplicitGroups.PlanDraftTransfer", validate, StringComparison.Ordinal);
        var accept = save.IndexOf("dialog.DialogResult = true;", transfer, StringComparison.Ordinal);
        var catchArgument = save.IndexOf("or ArgumentException)", accept, StringComparison.Ordinal);
        Assert.True(dates >= 0 && draft > dates && validate > draft && transfer > validate &&
            accept > transfer && catchArgument > accept);
        Assert.Contains("num.Text.Trim().Length == 0 ? details.Number : num.Text.Trim()", save[draft..validate]);
        Assert.Contains("message = adjustment;", save[dates..draft]);
        Assert.Contains("MessageBoxButton.OK, MessageBoxImage.Warning", save[catchArgument..]);
        Assert.Contains("return dialog.ShowDialog() == true && edit is not null ? (edit, message) : null;", save);
    }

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