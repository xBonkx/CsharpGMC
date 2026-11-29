using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

/// <summary>Explicit keyboard policy for modal forms, not a global key handler.</summary>
internal static class ModalFormKeyboard
{
    internal static Button Cancel(string caption = "Отмена")
    {
        var button = new Button { Content = caption, IsCancel = true,
            Padding = LayoutSpacing.Get("LayoutDialogActionPadding"), MinWidth = 90 };
        button.SetResourceReference(FrameworkElement.StyleProperty, "PythonToolbarButton");
        return button;
    }

    internal static StackPanel Footer(Button primary, Button cancel)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = LayoutSpacing.Get("LayoutFormFooterGap") };
        primary.Margin = LayoutSpacing.Get("LayoutDialogActionGap");
        row.Children.Add(primary);
        row.Children.Add(cancel);
        return row;
    }

    internal static void Configure(Window window, Control initial, Button cancel,
        params Control[] order)
    {
        cancel.IsCancel = true;
        cancel.IsDefault = false;
        for (var index = 0; index < order.Length; index++)
        {
            order[index].TabIndex = index;
            if (order[index] is Button action)
                action.IsDefault = false;
        }

        // Initial load only; never steal focus from an active editor on a reload.
        window.Loaded += InitialFocus;
        void InitialFocus(object sender, RoutedEventArgs args)
        {
            window.Loaded -= InitialFocus;
            if (TryFocus(initial)) return;
            foreach (var control in order)
                if (control is not Button && TryFocus(control)) return;
            TryFocus(cancel);
        }
    }

    private static bool TryFocus(Control field) =>
        field.IsEnabled && field.IsVisible && field.Focusable && field.IsTabStop && field.Focus();
}
