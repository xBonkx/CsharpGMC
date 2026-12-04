using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

internal static class KsActPropertiesDialog
{
    private sealed record GroupChoice(string Key, DateTime Date, bool IsNew = false)
    {
        public string Label => $"КС-3 № {Key}" + (IsNew ? " (новая)" : "") + $" · {Date:dd.MM.yyyy}";
    }

    internal static (SqlServerActs.ActDraftEdit Edit, string Message)? Show(FrameworkElement owner,
        SqlServerActs.ActDetails details, bool showDs, SqlServerKsContractScope.Scope? scope = null)
    {
        var dialog = new Window
        {
            Title = "Свойства акта",
            Width = 480,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(owner),
        };
        DynamicFormLayout.Apply(dialog);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        var row = 0;
        TextBox Field(string caption, string text)
        {
            var label = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormLabelMargin");
            var box = new TextBox { Text = text, TabIndex = row };
            box.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
            DynamicFormLayout.Field(box);
            System.Windows.Automation.AutomationProperties.SetName(box, caption);
            Grid.SetRow(label, row);
            Grid.SetColumn(label, 0);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.Children.Add(label);
            grid.Children.Add(box);
            row += 1;
            return box;
        }
        var num = Field("Номер КС-2", details.Number);
        var groups = scope is null ? Array.Empty<KsWorkspaceProjection.Ks3Group>() :
            KsWorkspaceProjection.Build(scope.Acts).ToArray();
        var act = scope?.Acts.SingleOrDefault(a => a.Id == details.Id && a.ContractId == details.ContractId);
        var origin = act is null ? null : KsWorkspaceProjection.GroupKey(act);
        var choices = new System.Collections.ObjectModel.ObservableCollection<GroupChoice>(
            groups.Select(g => new GroupChoice(g.Key, g.Date)));
        var picker = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(GroupChoice.Label),
            SelectedItem = choices.FirstOrDefault(c => c.Key == origin), TabIndex = row,
            IsEnabled = scope?.LegalAgreementId is not null && origin is not null };
        DynamicFormLayout.Field(picker);
        System.Windows.Automation.AutomationProperties.SetName(picker, "Привязка к КС-3");
        var plus = new Button { Content = "+", MinWidth = 34, ToolTip = "Создать новую КС-3",
            IsEnabled = picker.IsEnabled, TabIndex = row + 1 };
        WorkspaceWindowUi.StyleButton(plus);
        System.Windows.Automation.AutomationProperties.SetName(plus, "Создать новую КС-3");
        plus.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogTrailingActionGap");
        var groupField = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(plus, Dock.Right);
        groupField.Children.Add(plus);
        groupField.Children.Add(picker);
        groupField.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
        var groupLabel = new TextBlock { Text = "Привязка к КС-3", VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap };
        groupLabel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormLabelMargin");
        Grid.SetRow(groupLabel, row); Grid.SetColumn(groupLabel, 0);
        Grid.SetRow(groupField, row); Grid.SetColumn(groupField, 1);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(groupLabel); grid.Children.Add(groupField);
        if (!picker.IsEnabled) groupField.ToolTip = "Привязка доступна для юридического договора.";
        row += 2;
        var dt = Field("Дата акта", details.Date.ToString("dd.MM.yyyy"));
        plus.Click += (_, _) =>
        {
            var date = DateTime.TryParse(dt.Text, System.Globalization.CultureInfo.GetCultureInfo("ru-RU"),
                System.Globalization.DateTimeStyles.None, out var parsed) ? parsed.Date : details.Date;
            var created = NewGroup(dialog, groups, date);
            if (created is null) return;
            foreach (var pending in choices.Where(c => c.IsNew).ToArray()) choices.Remove(pending);
            choices.Add(created);
            picker.SelectedItem = created;
        };
        var fr = Field("Период с", details.PeriodFrom.ToString("dd.MM.yyyy"));
        var to = Field("по", details.PeriodTo.ToString("dd.MM.yyyy"));
        TextBox? dsNo = null, dsDate = null, dsExtra = null;
        if (showDs)
        {
            dsNo = Field("Доп. соглашение №", details.DsNo);
            dsDate = Field("от", details.DsDate);
            dsExtra = Field("Другие ДС (если есть)", details.DsExtra);
            dsExtra.AcceptsReturn = true;
            dsExtra.MinHeight = 64;
            dsExtra.MaxHeight = 180;
            dsExtra.TextWrapping = TextWrapping.Wrap;
            dsExtra.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        var buttons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var ok = new Button
        {
            Content = "Сохранить",
            TabIndex = row,
        };
        var cancel = new Button { Content = "Отмена", IsCancel = true, TabIndex = row + 1 };
        cancel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        DynamicFormLayout.StyleActions(ok, cancel);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        dialog.Content = DynamicFormLayout.WithFooter(grid, buttons);
        dialog.Loaded += (_, _) => { num.Focus(); num.SelectAll(); };

        SqlServerActs.ActDraftEdit? edit = null;
        string message = "";
        ok.Click += (_, _) =>
        {
            try
            {
                var (date, from, to2, adjustment) = KsDraftDates.Normalize(dt.Text, fr.Text, to.Text);
                message = adjustment;
                edit = new SqlServerActs.ActDraftEdit(
                    num.Text.Trim().Length == 0 ? details.Number : num.Text.Trim(),
                    date, from, to2, details.Smr, details.Transport, details.Pnr, details.SmrBySystem,
                    dsNo?.Text.Trim() ?? details.DsNo,
                    dsDate?.Text.Trim() ?? details.DsDate,
                    dsExtra?.Text.Trim() ?? details.DsExtra);
                if (picker.IsEnabled && picker.SelectedItem is GroupChoice selected && origin is not null &&
                    scope is not null && act is not null)
                {
                    var naturalGroupChanged = act.ExplicitKs3Group is null &&
                        KsWorkspaceProjection.GroupKey(act with { Number = edit.Number }) != origin;
                    if (selected.Key != origin || naturalGroupChanged)
                    {
                        edit = edit with { GroupTransfer = new SqlServerActs.Ks3Transfer(origin,
                            selected.Key, selected.IsNew, selected.IsNew ? selected.Date : null) };
                        _ = scope.ExplicitGroups.PlanDraftTransfer(scope, details.Id, edit);
                    }
                }
                dialog.DialogResult = true;
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException)
            {
                MessageBox.Show(dialog, ex.Message, "Свойства акта", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        return dialog.ShowDialog() == true && edit is not null ? (edit, message) : null;
    }

    private static GroupChoice? NewGroup(Window owner, IReadOnlyList<KsWorkspaceProjection.Ks3Group> groups, DateTime actDate)
    {
        var used = groups.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var max = groups.Select(g => int.TryParse(g.Key, out var n) && n > 0 && n < int.MaxValue ? n : 0).DefaultIfEmpty().Max();
        var number = new TextBox { Text = (max + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        DynamicFormLayout.Field(number);
        var date = new DatePicker { SelectedDate = actDate };
        DynamicFormLayout.Field(date);
        var dialog = new Window { Title = "Новая КС-3", Width = 380, SizeToContent = SizeToContent.Height,
            Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        DynamicFormLayout.Apply(dialog);
        var body = new StackPanel();
        body.Children.Add(DynamicFormLayout.Secondary("Номер КС-3"));
        body.Children.Add(number);
        body.Children.Add(DynamicFormLayout.Secondary("Дата КС-3", "LayoutDialogIntroGap"));
        body.Children.Add(date);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true };
        var ok = new Button { Content = "Создать", IsDefault = true };
        DynamicFormLayout.StyleActions(ok, cancel);
        ok.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogTrailingActionGap");
        footer.Children.Add(cancel); footer.Children.Add(ok);
        dialog.Content = DynamicFormLayout.WithFooter(body, footer);
        GroupChoice? result = null;
        ok.Click += (_, _) =>
        {
            var key = number.Text.Trim();
            if (key.Length == 0 || key.Length > 40 || key == "Без номера" ||
                KsWorkspaceProjection.GroupKey(key) != key || used.Contains(key) ||
                date.SelectedDate is not DateTime selectedDate || selectedDate.Date < actDate.Date)
            {
                MessageBox.Show(dialog, "Укажите свободный номер КС-3 без точки и дату не раньше КС-2.",
                    "Новая КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            result = new GroupChoice(key, selectedDate.Date, true);
            dialog.DialogResult = true;
        };
        dialog.Loaded += (_, _) => { number.Focus(); number.SelectAll(); };
        return dialog.ShowDialog() == true ? result : null;
    }
}
