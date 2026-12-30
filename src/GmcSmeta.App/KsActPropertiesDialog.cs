using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

internal static class KsActPropertiesDialog
{
    internal sealed record GroupChoice(string Key, DateTime Date, bool IsNew = false)
    {
        public string Label => $"КС-3 № {Key}" + (IsNew ? " (новая)" : "") + $" · {Date:dd.MM.yyyy}";
    }

    internal static (SqlServerActs.ActDraftEdit Edit, string Message)? Show(FrameworkElement owner,
        SqlServerActs.ActDetails details, bool showDs, SqlServerKsContractScope.Scope? scope = null)
    {
        var dialog = new Window
        {
            Title = "Свойства КС-2",
            Width = 500,
            MinWidth = 390,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(owner),
        };
        DynamicFormLayout.Apply(dialog);
        var grid = new Grid();
        var row = 0;
        var tab = 0;

        void AddRow(FrameworkElement content)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(content, row++);
            grid.Children.Add(content);
        }

        void Section(string title, bool separate = false)
        {
            if (separate)
            {
                var line = new Separator();
                line.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormGroupSeparatorGap");
                AddRow(line);
            }
            AddRow(WorkspaceWindowUi.Heading(title));
        }

        TextBox Input(string caption, string text)
        {
            var box = new TextBox { Text = text, TabIndex = tab++, MinWidth = 0,
                VerticalContentAlignment = VerticalAlignment.Center };
            DynamicFormLayout.Field(box);
            box.SetResourceReference(Control.PaddingProperty, "LayoutCompactFieldPadding");
            System.Windows.Automation.AutomationProperties.SetName(box, caption);
            return box;
        }

        FrameworkElement Labeled(string caption, FrameworkElement control)
        {
            var panel = new StackPanel();
            var label = DynamicFormLayout.Secondary(caption);
            label.TextWrapping = TextWrapping.Wrap;
            label.SetResourceReference(FrameworkElement.MarginProperty, "LayoutCompactCaptionGap");
            panel.Children.Add(label);
            panel.Children.Add(control);
            panel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
            return panel;
        }

        void Columns(params (FrameworkElement Element, double Weight)[] cells)
        {
            var line = new Grid();
            for (var i = 0; i < cells.Length; i++)
            {
                var (element, weight) = cells[i];
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
                if (i < cells.Length - 1)
                {
                    var wrapper = new Border { Child = element };
                    wrapper.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormColumnGap");
                    Grid.SetColumn(wrapper, i);
                    line.Children.Add(wrapper);
                }
                else
                {
                    Grid.SetColumn(element, i);
                    line.Children.Add(element);
                }
            }
            AddRow(line);
        }

        Section("Реквизиты акта");
        var num = Input("Номер КС-2", details.Number);
        var groups = scope is null ? Array.Empty<KsWorkspaceProjection.Ks3Group>() :
            KsWorkspaceProjection.Build(scope.Acts).ToArray();
        var act = scope?.Acts.SingleOrDefault(a => a.Id == details.Id && a.ContractId == details.ContractId);
        var origin = act is null ? null : KsWorkspaceProjection.GroupKey(act);
        var choices = new System.Collections.ObjectModel.ObservableCollection<GroupChoice>(
            groups.Select(g => new GroupChoice(g.Key, g.Date)));
        var picker = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(GroupChoice.Label),
            SelectedItem = choices.FirstOrDefault(c => c.Key == origin), TabIndex = tab++, MinWidth = 0,
            IsEnabled = scope?.LegalAgreementId is not null && origin is not null };
        DynamicFormLayout.Field(picker);
        System.Windows.Automation.AutomationProperties.SetName(picker, "Привязка к КС-3");
        var plus = new Button { Content = "+", Width = 34, MinWidth = 34, ToolTip = "Создать новую КС-3",
            IsEnabled = picker.IsEnabled, TabIndex = tab++, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Stretch };
        WorkspaceWindowUi.StyleButton(plus);
        plus.SetResourceReference(Control.PaddingProperty, "LayoutNoInset");
        DynamicFormLayout.Field(plus);
        System.Windows.Automation.AutomationProperties.SetName(plus, "Создать новую КС-3");
        plus.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogTrailingActionGap");
        var groupField = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(plus, Dock.Right);
        groupField.Children.Add(plus);
        groupField.Children.Add(picker);
        if (!picker.IsEnabled) groupField.ToolTip = "Привязка доступна для юридического договора.";
        Columns((Labeled("Номер КС-2", num), 1), (Labeled("Привязка к КС-3", groupField), 2));

        Section("Даты и период", separate: true);
        var dt = Input("Дата акта", details.Date.ToString("dd.MM.yyyy"));
        var fr = Input("Период с", details.PeriodFrom.ToString("dd.MM.yyyy"));
        var to = Input("Период по", details.PeriodTo.ToString("dd.MM.yyyy"));
        // Keep historically different end dates. Follow the act date only
        // until the user explicitly edits the period end in this dialog.
        var followActDate = details.PeriodTo.Date == details.Date.Date;
        var syncingEnd = false;
        to.TextChanged += (_, _) =>
        {
            if (!syncingEnd) followActDate = false;
        };
        dt.TextChanged += (_, _) =>
        {
            if (!followActDate) return;
            try
            {
                var parsed = KsDraftDates.ParseRuDate(dt.Text);
                syncingEnd = true;
                to.Text = parsed.ToString("dd.MM.yyyy");
            }
            catch (FormatException) { /* allow incomplete input */ }
            finally { syncingEnd = false; }
        };
        Columns((Labeled("Дата акта", dt), 1), (Labeled("Период с", fr), 1),
            (Labeled("Период по", to), 1));
        plus.Click += (_, _) =>
        {
            DateTime date;
            try
            {
                date = KsDraftDates.ParseRuDate(dt.Text);
            }
            catch (FormatException ex)
            {
                MessageBox.Show(dialog, ex.Message, "Свойства КС-2", MessageBoxButton.OK, MessageBoxImage.Warning);
                dt.Focus();
                return;
            }
            var created = NewGroup(dialog, groups, date);
            if (created is null) return;
            foreach (var pending in choices.Where(c => c.IsNew).ToArray()) choices.Remove(pending);
            choices.Add(created);
            picker.SelectedItem = created;
        };
        TextBox? dsNo = null, dsDate = null, dsExtra = null;
        if (showDs)
        {
            Section("Дополнительные соглашения", separate: true);
            dsNo = Input("Доп. соглашение №", details.DsNo);
            dsDate = Input("Дата доп. соглашения", details.DsDate);
            Columns((Labeled("Номер ДС", dsNo), 1), (Labeled("Дата ДС", dsDate), 1));
            dsExtra = Input("Другие ДС (если есть)", details.DsExtra);
            dsExtra.AcceptsReturn = true;
            dsExtra.MinHeight = 64;
            dsExtra.MaxHeight = 180;
            dsExtra.VerticalContentAlignment = VerticalAlignment.Top;
            dsExtra.TextWrapping = TextWrapping.Wrap;
            dsExtra.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            AddRow(Labeled("Другие ДС (если есть)", dsExtra));
        }
        var buttons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var ok = new Button
        {
            Content = "Сохранить",
            TabIndex = tab + 1, MinWidth = 108,
        };
        var cancel = new Button { Content = "Отмена", IsCancel = true, TabIndex = tab, MinWidth = 84 };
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
                // Keep the modal open for the same draft-header refusal as both native writers.
                _ = SqlServerActs.NormalizeDraft(edit);
                if (picker.IsEnabled && picker.SelectedItem is GroupChoice selected && origin is not null &&
                    scope is not null && act is not null)
                {
                    var naturalGroupChanged = act.ExplicitKs3Group is null &&
                        KsWorkspaceProjection.GroupKey(act with { Number = edit.Number }) != origin;
                    var savedGroupDateChanged = act.ExplicitKs3Group is not null &&
                        edit.Date.Date != act.Date.Date;
                    if (selected.Key != origin || naturalGroupChanged || savedGroupDateChanged)
                    {
                        edit = edit with { GroupTransfer = new SqlServerActs.Ks3Transfer(origin,
                            selected.Key, selected.IsNew, selected.IsNew ? selected.Date : null) };
                        _ = scope.ExplicitGroups.PlanDraftTransfer(scope, details.Id, edit);
                    }
                }
                dialog.DialogResult = true;
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
            {
                MessageBox.Show(dialog, ex.Message, "Свойства КС-2", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        return dialog.ShowDialog() == true && edit is not null ? (edit, message) : null;
    }

    internal static GroupChoice? NewGroup(Window? owner, IReadOnlyList<KsWorkspaceProjection.Ks3Group> groups, DateTime actDate)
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
        body.Children.Add(WorkspaceWindowUi.Heading("Реквизиты КС-3"));
        body.Children.Add(DynamicFormLayout.Secondary("Номер КС-3", "LayoutCompactCaptionGap"));
        number.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
        number.SetResourceReference(Control.PaddingProperty, "LayoutCompactFieldPadding");
        body.Children.Add(number);
        body.Children.Add(DynamicFormLayout.Secondary("Дата КС-3", "LayoutCompactCaptionGap"));
        body.Children.Add(date);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true };
        var ok = new Button { Content = "Создать" };
        DynamicFormLayout.StyleActions(ok, cancel);
        ok.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogTrailingActionGap");
        footer.Children.Add(cancel); footer.Children.Add(ok);
        dialog.Content = DynamicFormLayout.WithFooter(body, footer);
        GroupChoice? result = null;
        ok.Click += (_, _) =>
        {
            var choice = TryReadNewGroup(number.Text, date, used, actDate);
            if (choice is null)
            {
                MessageBox.Show(dialog, "Укажите свободный номер КС-3 без точки и дату не раньше КС-2.",
                    "Новая КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            result = choice;
            dialog.DialogResult = true;
        };
        dialog.Loaded += (_, _) => { number.Focus(); number.SelectAll(); };
        return dialog.ShowDialog() == true ? result : null;
    }

    internal static GroupChoice? TryReadNewGroup(string text, DatePicker date, IReadOnlySet<string> used, DateTime actDate)
    {
        var key = text.Trim();
        if (key.Length == 0 || key.Length > 40 || key == "Без номера" ||
            KsWorkspaceProjection.GroupKey(key) != key || used.Contains(key) ||
            !KsCreateActDialog.TryParseVisibleDate(date, out var selectedDate) || selectedDate.Date < actDate.Date)
            return null;
        return new GroupChoice(key, selectedDate.Date, true);
    }
}
