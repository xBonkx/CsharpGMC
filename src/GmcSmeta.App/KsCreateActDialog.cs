using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;
using System.Windows.Controls.Primitives;

namespace GmcSmeta.App;

internal static class KsCreateActDialog
{
    internal static KsCreationPeriod? Show(FrameworkElement owner, string source,
        IReadOnlyList<SqlServerActs.ActInfo> previousActs, DateTime? contractStart)
    {
        var dialog = new Window
        {
            Title = "Новая КС-2", Width = 460, MinWidth = 390,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(owner),
        };
        DynamicFormLayout.Apply(dialog);
        var body = new StackPanel();
        body.Children.Add(WorkspaceWindowUi.Heading("Новый акт КС-2"));
        var contract = new TextBlock
        {
            Text = source, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        };
        contract.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
        body.Children.Add(contract);
        body.Children.Add(WorkspaceWindowUi.Hint(
            "Номер присвоится автоматически. После создания откроется акт для заполнения объёмов."));
        body.Children.Add(WorkspaceWindowUi.Heading("Даты и период"));

        (DatePicker Picker, StackPanel Panel) Field(string caption, DateTime value, int tab)
        {
            var picker = new DatePicker
            {
                SelectedDate = value.Date, SelectedDateFormat = DatePickerFormat.Short,
                TabIndex = tab, MinWidth = 0,
            };
            picker.SetResourceReference(FrameworkElement.StyleProperty, "UiDateField");
            DynamicFormLayout.Field(picker);
            System.Windows.Automation.AutomationProperties.SetName(picker, caption);
            var panel = new StackPanel();
            panel.Children.Add(DynamicFormLayout.Secondary(caption, "LayoutCompactCaptionGap"));
            panel.Children.Add(picker);
            panel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
            return (picker, panel);
        }
        var today = DateTime.Today;
        var (date, datePanel) = Field("Дата акта", today, 0);
        var (first, firstPanel) = Field("Период с", KsCreationPeriod.SuggestStart(previousActs, contractStart, today), 1);
        var (last, lastPanel) = Field("Период по", today, 2);
        body.Children.Add(datePanel);
        var period = new Grid();
        period.ColumnDefinitions.Add(new ColumnDefinition());
        period.ColumnDefinitions.Add(new ColumnDefinition());
        var from = new Border { Child = firstPanel };
        from.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormColumnGap");
        period.Children.Add(from);
        Grid.SetColumn(lastPanel, 1);
        period.Children.Add(lastPanel);
        body.Children.Add(period);
        var manualFrom = false;
        var manualTo = false;
        var syncing = false;

        // Calendar selection and typed edits both switch the field to manual mode.
        void Track(DatePicker field, Action markManual)
        {
            field.SelectedDateChanged += (_, _) =>
            {
                if (!syncing && dialog.IsLoaded) markManual();
            };
            field.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
            {
                if (!syncing && dialog.IsLoaded && field.IsKeyboardFocusWithin) markManual();
            }));
        }
        Track(first, () => manualFrom = true);
        Track(last, () => manualTo = true);
        date.SelectedDateChanged += (_, _) =>
        {
            if (date.SelectedDate is not DateTime selected) return;
            syncing = true;
            try
            {
                if (!manualFrom) first.SelectedDate = KsCreationPeriod.SuggestStart(previousActs, contractStart, selected);
                if (!manualTo) last.SelectedDate = selected.Date;
            }
            finally { syncing = false; }
        };
        var error = new TextBlock
        {
            Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap,
        };
        body.Children.Add(error);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 84, TabIndex = 3 };
        var create = new Button { Content = "Создать акт", IsDefault = false, MinWidth = 120, TabIndex = 4 };
        cancel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        DynamicFormLayout.StyleActions(create, cancel);
        buttons.Children.Add(cancel);
        buttons.Children.Add(create);
        dialog.Content = DynamicFormLayout.WithFooter(body, buttons);
        dialog.Loaded += (_, _) =>
        {
            // Focus the normal editable part, not the calendar button.
            date.ApplyTemplate();
            if (date.Template?.FindName("PART_TextBox", date) is DatePickerTextBox input)
            {
                input.Focus();
                input.SelectAll();
            }
            else date.Focus();
        };
        KsCreationPeriod? result = null;
        create.Click += (_, _) =>
        {
            // DatePicker.SelectedDate still contains the old value while its
            // text is incomplete. Parse the visible text before committing.
            if (!TryParseVisibleDate(date, out var d))
            {
                error.Text = "Укажите корректную дату акта.";
                return;
            }
            var f = KsCreationPeriod.SuggestStart(previousActs, contractStart, d);
            var t = d.Date;
            if ((manualFrom && !TryParseVisibleDate(first, out f)) ||
                (manualTo && !TryParseVisibleDate(last, out t)))
            {
                error.Text = "Укажите корректные даты периода.";
                return;
            }
            var candidate = new KsCreationPeriod(d.Date, f.Date, t.Date);
            try { candidate.Validate(); }
            catch (ArgumentException ex) { error.Text = ex.Message; return; }
            result = candidate;
            dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true ? result : null;
    }

    // WPF displays/parses DatePicker input in its Language, not necessarily
    // the thread's regional culture (03.04 must remain 3 April in ru-RU).
    internal static bool TryParseVisibleDate(DatePicker picker, out DateTime parsed) =>
        DateTime.TryParse(picker.Text, picker.Language.GetSpecificCulture(), DateTimeStyles.None, out parsed);
}
