using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

internal static class KsCreateActDialog
{
    internal static KsCreationPeriod? Show(FrameworkElement owner, string source, DateTime from)
    {
        var dialog = new Window
        {
            Title = "Новая КС-2", Width = 460, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(owner),
        };
        DynamicFormLayout.Apply(dialog);
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = source, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,

        });
        body.Children.Add(new TextBlock
        {
            Text = "Номер присвоится автоматически. После создания откроется акт для заполнения объёмов.",
            TextWrapping = TextWrapping.Wrap,
        });
        DatePicker Field(string caption, DateTime value)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center });
            var picker = new DatePicker { SelectedDate = value.Date, SelectedDateFormat = DatePickerFormat.Short };
            System.Windows.Automation.AutomationProperties.SetName(picker, caption);
            Grid.SetColumn(picker, 1);
            row.Children.Add(picker);
            row.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
            body.Children.Add(row);
            return picker;
        }
        var today = DateTime.Today;
        var date = Field("Дата акта", today);
        var first = Field("Период с", from > today ? today : from);
        var last = Field("Период по", today);
        var error = new TextBlock
        {
            Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap,

        };
        body.Children.Add(error);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true };
        var create = new Button { Content = "Создать акт" };
        cancel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        DynamicFormLayout.StyleActions(create, cancel);
        buttons.Children.Add(cancel);
        buttons.Children.Add(create);
        dialog.Content = DynamicFormLayout.WithFooter(body, buttons);
        KsCreationPeriod? result = null;
        create.Click += (_, _) =>
        {
            // DatePicker.SelectedDate still contains the old value while its
            // text is incomplete. Parse the visible text before committing.
            if (!DateTime.TryParse(date.Text, out var d) || !DateTime.TryParse(first.Text, out var f) ||
                !DateTime.TryParse(last.Text, out var t))
            {
                error.Text = "Укажите корректные даты акта и периода.";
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
}
