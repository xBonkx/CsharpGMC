using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Workspace deletion prompts use the shared form chrome, never native MessageBox.</summary>
public sealed class WorkspaceDeletionDialog : Window
{
    private WorkspaceDeletionDialog(string title, string message, bool confirm, bool discard)
    {
        Title = title;
        Width = 480;
        MinWidth = 320;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brushes.White;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(FontSizeProperty, "UiBodySize");
        Foreground = Brush("#0F172A");
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        var root = new DockPanel();
        var footer = new Border
        {
            Background = Brush("#F8FAFC"), BorderBrush = Brush("#E4E8EF"),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        footer.SetResourceReference(Border.PaddingProperty, "LayoutPromptFooterPadding");
        DockPanel.SetDock(footer, Dock.Bottom);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var close = new Button { Content = confirm ? "Отмена" : "Понятно", IsCancel = true, IsDefault = true };
        close.SetResourceReference(StyleProperty, confirm ? "PythonToolbarButton" : "PythonToolbarPrimary");
        close.Click += (_, _) => DialogResult = false;
        actions.Children.Add(close);
        if (confirm)
        {
            var proceed = new Button { Content = discard ? "Всё равно удалить" : "Продолжить", IsDefault = false };
            proceed.SetResourceReference(StyleProperty, "DangerButton");
            proceed.SetResourceReference(MarginProperty, "LayoutDialogTrailingActionGap");
            proceed.Click += (_, _) => DialogResult = true;
            actions.Children.Add(proceed);
        }
        footer.Child = actions;
        root.Children.Add(footer);
        var body = new StackPanel();
        body.SetResourceReference(MarginProperty, "LayoutFormDialogMargin");
        var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        heading.SetResourceReference(TextBlock.FontSizeProperty, "UiH2Size");
        body.Children.Add(heading);
        var messageBlock = new TextBlock
        {
            Text = message, TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("#475569")
        };
        messageBlock.SetResourceReference(MarginProperty, "LayoutDialogMessageGap");
        body.Children.Add(messageBlock);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = root;
        DynamicFormLayout.Apply(this);
        Loaded += (_, _) => close.Focus();
    }

    public static void Warn(Window owner, string title, string message) =>
        new WorkspaceDeletionDialog(title, message, false, false) { Owner = owner }.ShowDialog();

    public static bool Confirm(Window owner, string title, string message, bool discard = false) =>
        new WorkspaceDeletionDialog(title, message, true, discard) { Owner = owner }.ShowDialog() == true;

    private static Brush Brush(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
}
