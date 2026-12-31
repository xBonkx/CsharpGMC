namespace GmcSmeta.Core.Tests;

public sealed class KsGroupEditDateSourceTests
{
    [Fact]
    public void GroupEditValidatesVisibleDateBeforeClosingAndHandsOffExactAcceptedNumberAndDate()
    {
        var source = AppResourceSource.ReadSource("AllContractActsWindow.Groups.cs");
        var edit = source[source.IndexOf("private async void EditGroupNumber(", StringComparison.Ordinal)..];
        Assert.Contains("if (!CanUseTree || _scope is not { } scope || group.Acts.Any(a => a.Signed)) return;", edit);
        var handler = edit.IndexOf("ok.Click +=", StringComparison.Ordinal);
        var parse = edit.IndexOf("if (!KsCreateActDialog.TryParseVisibleDate(datePicker, out var parsed))", handler, StringComparison.Ordinal);
        var focus = edit.IndexOf("datePicker.Focus();", parse, StringComparison.Ordinal);
        var refuse = edit.IndexOf("return;", focus, StringComparison.Ordinal);
        var accept = edit.IndexOf("acceptedDate = parsed.Date;", refuse, StringComparison.Ordinal);
        var acceptedNumber = edit.IndexOf("acceptedNumber = input.Text.Trim();", accept, StringComparison.Ordinal);
        var close = edit.IndexOf("dialog.DialogResult = true;", acceptedNumber, StringComparison.Ordinal);
        var show = edit.IndexOf("if (dialog.ShowDialog() != true || !CanUseTree || !ReferenceEquals(scope, _scope)) return;", close, StringComparison.Ordinal);
        var captured = edit.IndexOf("if (acceptedDate is not DateTime date || acceptedNumber is not string number) return;", show, StringComparison.Ordinal);
        var noChange = edit.IndexOf("if (number == group.Key && date.Date == group.Date.Date) return;", captured, StringComparison.Ordinal);
        var write = edit.IndexOf("await ReassignAsync(group.Key, number, group.Acts.Select(a => a.Id).ToArray(), true, date.Date, cardCurrent);", noChange, StringComparison.Ordinal);
        Assert.True(handler >= 0 && parse > handler && focus > parse && refuse > focus && accept > refuse &&
            acceptedNumber > accept && close > acceptedNumber && show > close && captured > show && noChange > captured && write > noChange);
        Assert.DoesNotContain("input.Text", edit[show..write]);
        Assert.Contains("MessageBoxButton.OK, MessageBoxImage.Warning", edit[parse..refuse]);
        Assert.Contains("ModalFormKeyboard.Configure(dialog, input, cancel, input, datePicker, cancel, ok);", edit);
        Assert.Contains("IsCancel = true", edit);
        Assert.DoesNotContain("datePicker.SelectedDate", edit);
        Assert.Contains("DateTime.TryParse(picker.Text, picker.Language.GetSpecificCulture(), DateTimeStyles.None, out parsed)",
            AppResourceSource.ReadSource("KsCreateActDialog.cs"));
    }
}