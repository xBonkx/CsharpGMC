using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;

namespace GmcSmeta.App;

/// <summary>Local errors remain available after restart, without opening SQL or an external editor.</summary>
internal sealed class ErrorJournalWindow : Window
{
    internal ErrorJournalWindow(Window? owner, Func<string>? read = null)
    {
        var readReport = read ?? (() => ErrorJournalReport.Read());
        Title = "Журнал ошибок";
        Width = 820; Height = 560; MinWidth = 480; MinHeight = 320;
        if (owner is not null) Owner = owner;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        DynamicFormLayout.Apply(this);
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(FontSizeProperty, "UiBodySize");
        var panel = new DockPanel();
        panel.SetResourceReference(MarginProperty, "LayoutFormDialogMargin");
        var note = new TextBlock { Text = "Ошибки сохраняются на этом ПК. Для проверки другого компьютера нужен его отчёт.",
            TextWrapping = TextWrapping.Wrap };
        note.SetResourceReference(MarginProperty, "LayoutFormGroupSeparatorGap");
        DockPanel.SetDock(note, Dock.Top); panel.Children.Add(note);
        var actions = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right };
        actions.SetResourceReference(MarginProperty, "LayoutReviewFooterGap");
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);
        var box = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = readReport() };
        panel.Children.Add(box);
        Button Action(string caption)
        {
            var button = new Button { Content = caption };
            WorkspaceWindowUi.StyleButton(button);
            button.SetResourceReference(MarginProperty, "LayoutDialogActionGap");
            actions.Children.Add(button); return button;
        }
        var refresh = Action("Обновить"); refresh.Click += (_, _) => box.Text = readReport();
        var copy = Action("Скопировать отчёт");
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(box.Text); }
            catch (System.Runtime.InteropServices.ExternalException)
            { MessageBox.Show(this, "Буфер обмена занят. Повторите копирование.", Title); }
        };
        var close = Action("Закрыть"); close.IsCancel = true; close.Click += (_, _) => Close();
        Content = panel;
    }
}
