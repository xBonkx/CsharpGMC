using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsCreationPeriodTests
{
    [Fact]
    public void AcceptsSingleDayAndEarlierCompletedPeriod()
    {
        var date = new DateTime(2026, 11, 30);
        new KsCreationPeriod(date, date, date).Validate();
        new KsCreationPeriod(date, date.AddDays(-10), date.AddDays(-1)).Validate();
    }

    [Fact]
    public void RejectsReversedAndFuturePeriodBeforeOpeningSql()
    {
        var date = new DateTime(2026, 11, 30);
        Assert.Throws<ArgumentException>(() => new KsCreationPeriod(date, date, date.AddDays(-1)).Validate());
        Assert.Throws<ArgumentException>(() => new KsCreationPeriod(date, date, date.AddDays(1)).Validate());
        Assert.Throws<ArgumentException>(() => GmcSmeta.Core.Db.SqlServerActs.Create(
            "invalid connection", 1, "revision", new KsCreationPeriod(date, date, date.AddDays(1))));
    }

    [Fact]
    public void DefaultStartUsesPreviousClosingDateAndSkipsFutureActs()
    {
        var d = new DateTime(2026, 12, 4);
        SqlServerActs.ActInfo Act(long id, DateTime date, DateTime? end) =>
            new(id, id.ToString(), date, null, end, false, 0, 0);
        var acts = new[] { Act(5, d.AddDays(2), d.AddDays(2)),
            Act(2, d.AddDays(-2), d.AddDays(-3)), Act(1, d.AddDays(-8), d.AddDays(-8)) };
        Assert.Equal(d.AddDays(-3), KsCreationPeriod.SuggestStart(acts, d.AddMonths(-2), d));
        Assert.Equal(d.AddDays(-8), KsCreationPeriod.SuggestStart(acts, d.AddMonths(-2), d.AddDays(-5)));
    }

    [Fact]
    public void FirstActUsesContractStartWithSafeFallbacks()
    {
        var d = new DateTime(2026, 12, 4);
        var empty = Array.Empty<SqlServerActs.ActInfo>();
        Assert.Equal(d.AddMonths(-1), KsCreationPeriod.SuggestStart(empty, d.AddMonths(-1), d));
        Assert.Equal(d, KsCreationPeriod.SuggestStart(empty, null, d));
        Assert.Equal(d, KsCreationPeriod.SuggestStart(empty, d.AddDays(1), d));
    }

    [Fact]
    public void CreateDialogUsesSharedNativeDateFieldsAndStandardKeyboardActions()
    {
        var source = AppResourceSource.ReadSource("KsCreateActDialog.cs");
        Assert.Contains("DynamicFormLayout.Apply(dialog)", source);
        Assert.Contains("WorkspaceWindowUi.Heading(\"Новый акт КС-2\")", source);
        Assert.Contains("Text = source, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap", source);
        Assert.Contains("WorkspaceWindowUi.Hint(", source);
        Assert.Contains("WorkspaceWindowUi.Heading(\"Даты и период\")", source);
        Assert.Contains("DynamicFormLayout.Secondary(caption, \"LayoutCompactCaptionGap\")", source);
        Assert.Contains("picker.SetResourceReference(FrameworkElement.StyleProperty, \"UiDateField\")", source);
        Assert.Contains("DynamicFormLayout.Field(picker)", source);
        Assert.Contains("AutomationProperties.SetName(picker, caption)", source);
        Assert.Contains("SelectedDate = value.Date, SelectedDateFormat = DatePickerFormat.Short", source);
        Assert.Contains("body.Children.Add(datePanel)", source);
        Assert.Contains("Grid.SetColumn(lastPanel, 1)", source);
        Assert.Contains("LayoutFormColumnGap", source);
        Assert.Contains("WindowStartupLocation = WindowStartupLocation.CenterOwner", source);
        Assert.Contains("Owner = Window.GetWindow(owner)", source);
        Assert.Contains("ShowInTaskbar = false", source);
        Assert.Contains("DynamicFormLayout.StyleActions(create, cancel)", source);
        Assert.Contains("DynamicFormLayout.WithFooter(body, buttons)", source);
        Assert.Contains("Content = \"Отмена\", IsCancel = true", source);
        Assert.Contains("Content = \"Создать акт\", IsDefault = false", source);
        Assert.DoesNotContain("Content = \"Создать акт\", IsDefault = true", source);
        Assert.Contains("date.Template?.FindName(\"PART_TextBox\", date) is DatePickerTextBox input", source);
        Assert.Contains("input.Focus();", source);
        Assert.Contains("input.SelectAll();", source);
        Assert.DoesNotContain("new GridLength(160)", source);
        Assert.DoesNotContain("ControlTemplate", source);
    }

    [Fact]
    public void StyledCreateDialogKeepsBothManualOverridesAndValidatesVisibleTextBeforeResult()
    {
        var source = AppResourceSource.ReadSource("KsCreateActDialog.cs");
        Assert.Contains("Field(\"Дата акта\", today, 0)", source);
        Assert.Contains("Field(\"Период с\", KsCreationPeriod.SuggestStart(previousActs, contractStart, today), 1)", source);
        Assert.Contains("Field(\"Период по\", today, 2)", source);
        Assert.Contains("field.SelectedDateChanged +=", source);
        Assert.Contains("field.AddHandler(TextBoxBase.TextChangedEvent", source);
        Assert.Contains("!syncing && dialog.IsLoaded && field.IsKeyboardFocusWithin", source);
        Assert.Contains("Track(first, () => manualFrom = true)", source);
        Assert.Contains("Track(last, () => manualTo = true)", source);
        Assert.Contains("if (!manualFrom) first.SelectedDate = KsCreationPeriod.SuggestStart(previousActs, contractStart, selected)", source);
        Assert.Contains("if (!manualTo) last.SelectedDate = selected.Date", source);
        Assert.Contains("finally { syncing = false; }", source);
        var submit = source.Split("create.Click +=")[1];
        Assert.Contains("TryParseVisibleDate(date, out var d)", submit);
        Assert.Contains("manualFrom && !TryParseVisibleDate(first, out f)", submit);
        Assert.Contains("manualTo && !TryParseVisibleDate(last, out t)", submit);
        Assert.Contains("DateTime.TryParse(picker.Text, picker.Language.GetSpecificCulture(), DateTimeStyles.None, out parsed)", source);
        Assert.DoesNotContain("DateTime.TryParse(date.Text", source);
        Assert.Contains("var f = KsCreationPeriod.SuggestStart(previousActs, contractStart, d)", submit);
        Assert.Contains("var t = d.Date", submit);
        Assert.Contains("new KsCreationPeriod(d.Date, f.Date, t.Date)", submit);
        Assert.True(submit.IndexOf("candidate.Validate()", StringComparison.Ordinal) <
            submit.IndexOf("dialog.DialogResult = true", StringComparison.Ordinal));
        Assert.Contains("return dialog.ShowDialog() == true ? result : null", submit);
        Assert.DoesNotContain("SqlServerActs.Create(", source);
    }

}
