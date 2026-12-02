using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Compact application-styled confirmation for transferring summary SMR into estimate systems.</summary>
public sealed class SummaryTransferConfirmDialog : Window
{
    private SummaryTransferConfirmDialog(Window? owner, string message)
    {
        Title = "Перенести СМР в смету?";
        Width = 560;
        MinWidth = 360;
        MaxWidth = 620;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        if (owner is not null) Owner = owner;
        ShowInTaskbar = false;
        Background = Brushes.White;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(FontSizeProperty, "UiBodySize");
        Foreground = Brush("#0F172A");
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

        var root = new DockPanel();
        var footer = new Border
        {
            Background = Brush("#F8FAFC"),
            BorderBrush = Brush("#E4E8EF"),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        footer.SetResourceReference(Border.PaddingProperty, "LayoutPromptFooterPadding");
        DockPanel.SetDock(footer, Dock.Bottom);

        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true, IsDefault = true, TabIndex = 0 };
        cancel.SetResourceReference(StyleProperty, "PythonToolbarButton");
        cancel.SetResourceReference(MarginProperty, "LayoutDialogActionGap");
        cancel.Click += (_, _) => DialogResult = false;
        var proceed = new Button { Content = "Продолжить", IsDefault = false, TabIndex = 1 };
        proceed.SetResourceReference(StyleProperty, "PythonToolbarPrimary");
        proceed.SetResourceReference(MarginProperty, "LayoutDialogTrailingActionGap");
        AutomationProperties.SetName(proceed, "Продолжить перенос СМР в смету");
        proceed.Click += (_, _) => DialogResult = true;
        actions.Children.Add(cancel);
        actions.Children.Add(proceed);
        footer.Child = actions;
        root.Children.Add(footer);

        var body = new StackPanel();
        body.SetResourceReference(MarginProperty, "LayoutFormDialogMargin");
        var messageRow = new StackPanel { Orientation = Orientation.Horizontal };
        var glyph = new TextBlock
        {
            Text = "?",
            Foreground = Brush("#2563EB"),
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        glyph.SetResourceReference(TextBlock.FontSizeProperty, "UiH2Size");
        var question = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(17),
            Background = Brush("#EFF4FF"),
            VerticalAlignment = VerticalAlignment.Top,
            Child = glyph
        };
        messageRow.Children.Add(question);

        var textColumn = new StackPanel();
        textColumn.SetResourceReference(MarginProperty, "LayoutDialogMessageGap");
        var heading = new TextBlock { Text = Title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        heading.SetResourceReference(TextBlock.FontSizeProperty, "UiH2Size");
        textColumn.Children.Add(heading);
        var description = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("#475569")
        };
        description.SetResourceReference(MarginProperty, "LayoutDialogIntroGap");
        textColumn.Children.Add(description);
        messageRow.Children.Add(textColumn);
        body.Children.Add(messageRow);
        root.Children.Add(new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        Content = root;
        DynamicFormLayout.Apply(this);
        Loaded += (_, _) => cancel.Focus();
    }

    public static bool Confirm(Window? owner, string message) =>
        new SummaryTransferConfirmDialog(owner, message).ShowDialog() == true;

    private static Brush Brush(string hex) =>
        (Brush)new BrushConverter().ConvertFromString(hex)!;
}
