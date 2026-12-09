// Keep existing call sites and MessageBoxResult contracts, but route application
// prompts through our WPF theme instead of the native Windows message box.
global using MessageBox = GmcSmeta.App.StyledMessageBox;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GmcSmeta.App;

internal static class StyledMessageBox
{
    internal static MessageBoxResult Show(string messageBoxText, string caption = "",
        MessageBoxButton button = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None,
        MessageBoxResult defaultResult = MessageBoxResult.None,
        MessageBoxOptions options = MessageBoxOptions.None) =>
        Show(null, messageBoxText, caption, button, icon, defaultResult, options);

    internal static MessageBoxResult Show(Window? owner, string messageBoxText, string caption = "",
        MessageBoxButton button = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None,
        MessageBoxResult defaultResult = MessageBoxResult.None,
        MessageBoxOptions options = MessageBoxOptions.None) =>
        ShowCore(owner, messageBoxText, caption, button, icon, defaultResult, options, false);

    internal static bool ConfirmDelete(Window? owner, string title, string message) =>
        ShowCore(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No, MessageBoxOptions.None, true) == MessageBoxResult.Yes;

    private static MessageBoxResult ShowCore(Window? owner, string message, string title,
        MessageBoxButton buttons, MessageBoxImage icon, MessageBoxResult defaultResult,
        MessageBoxOptions options, bool destructive)
    {
        // Unspecified defaults on questions/warnings must be safe even in
        // the native fallback (startup errors and worker threads).
        // Explicit defaults and informational prompts retain their contract.
        if (defaultResult == MessageBoxResult.None &&
            icon is MessageBoxImage.Question or MessageBoxImage.Warning)
            defaultResult = buttons switch
            {
                MessageBoxButton.YesNo => MessageBoxResult.No,
                MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
                _ => defaultResult
            };
        var app = Application.Current;
        // An early launch failure must remain reportable before WPF resources exist.
        // Never synchronously dispatch from a worker which the UI could be waiting for.
        if (app is null || !app.Dispatcher.CheckAccess() || app.Dispatcher.HasShutdownStarted ||
            app.TryFindResource("PythonToolbarButton") is not Style ||
            (app.MainWindow is null && app.ShutdownMode != ShutdownMode.OnExplicitShutdown) ||
            options != MessageBoxOptions.None)
            return System.Windows.MessageBox.Show(message, title, buttons, icon, defaultResult, options);

        if (owner is null || !owner.IsVisible || PresentationSource.FromVisual(owner) is null)
            owner = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
                ?? (app.MainWindow is { IsVisible: true } main ? main : null);

        var choices = buttons switch
        {
            MessageBoxButton.OK => new[] { MessageBoxResult.OK },
            MessageBoxButton.OKCancel => new[] { MessageBoxResult.OK, MessageBoxResult.Cancel },
            MessageBoxButton.YesNo => new[] { MessageBoxResult.Yes, MessageBoxResult.No },
            MessageBoxButton.YesNoCancel => new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel },
            _ => throw new ArgumentOutOfRangeException(nameof(buttons))
        };
        var defaultChoice = choices.Contains(defaultResult) ? defaultResult : choices[0];
        // Closing a confirmation must never approve an operation.
        var cancelChoice = buttons switch
        {
            MessageBoxButton.OK => MessageBoxResult.OK,
            MessageBoxButton.YesNo => MessageBoxResult.No,
            _ => MessageBoxResult.Cancel
        };
        var result = cancelChoice;
        var heading = string.IsNullOrWhiteSpace(title) ? "ГМЦ-Смета" : title;
        var dialog = new Window
        {
            Title = heading, Width = 480, MinWidth = 320,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false, Background = Brushes.White,
            Foreground = Brush("#0F172A"),
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
        };
        if (owner is not null) dialog.Owner = owner;
        DynamicFormLayout.Apply(dialog);

        var root = new DockPanel();
        var footer = new Border
        {
            Background = Brush("#F8FAFC"), BorderBrush = Brush("#E4E8EF"),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        footer.SetResourceReference(Border.PaddingProperty, "LayoutPromptFooterPadding");
        DockPanel.SetDock(footer, Dock.Bottom);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        Button? focus = null;
        foreach (var choice in destructive ? choices.Reverse() : choices)
        {
            var action = new Button
            {
                Content = choice switch
                {
                    MessageBoxResult.Yes => destructive ? "Удалить" : "Да",
                    MessageBoxResult.No => destructive ? "Отмена" : "Нет",
                    MessageBoxResult.Cancel => "Отмена",
                    _ => "ОК"
                },
                MinWidth = 80, IsDefault = choice == defaultChoice
            };
            action.SetResourceReference(FrameworkElement.StyleProperty,
                destructive && choice == MessageBoxResult.Yes ? "DangerButton" :
                choice == MessageBoxResult.OK || (choice == MessageBoxResult.Yes && !destructive)
                    ? "PythonToolbarPrimary" : "PythonToolbarButton");
            if (actions.Children.Count > 0)
                action.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogTrailingActionGap");
            action.Click += (_, _) => { result = choice; dialog.Close(); };
            actions.Children.Add(action);
            if (choice == defaultChoice) focus = action;
        }
        footer.Child = actions;
        root.Children.Add(footer);

        var body = new StackPanel();
        body.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormDialogMargin");
        var titleText = new TextBlock { Text = heading, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        titleText.SetResourceReference(TextBlock.FontSizeProperty, "UiH2Size");
        if (destructive || icon == MessageBoxImage.Error) titleText.Foreground = Brush("#B91C1C");
        else if (icon == MessageBoxImage.Warning) titleText.Foreground = Brush("#92400E");
        body.Children.Add(titleText);
        var detail = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Brush("#475569") };
        detail.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogMessageGap");
        body.Children.Add(detail);
        root.Children.Add(new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        dialog.Content = root;
        dialog.Loaded += (_, _) => focus?.Focus();
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; result = cancelChoice; dialog.Close(); }
        };
        dialog.ShowDialog();
        return result;
    }

    private static Brush Brush(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
}
