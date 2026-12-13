using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

/// <summary>Opt-in chrome for PythonIconSearch. TextChanged stays with the owning view.</summary>
public static class GridSearchChrome
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(GridSearchChrome), new PropertyMetadata(false));
    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
        "Placeholder", typeof(string), typeof(GridSearchChrome), new PropertyMetadata("Найти позицию…"));
    public static string GetPlaceholder(DependencyObject target) => (string)target.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject target, string value) => target.SetValue(PlaceholderProperty, value);

    public static readonly DependencyProperty ClearNameProperty = DependencyProperty.RegisterAttached(
        "ClearName", typeof(string), typeof(GridSearchChrome), new PropertyMetadata("Очистить поиск"));
    public static string GetClearName(DependencyObject target) => (string)target.GetValue(ClearNameProperty);
    public static void SetClearName(DependencyObject target, string value) => target.SetValue(ClearNameProperty, value);

    public static readonly DependencyProperty ClearToolTipProperty = DependencyProperty.RegisterAttached(
        "ClearToolTip", typeof(string), typeof(GridSearchChrome), new PropertyMetadata("Очистить поиск"));
    public static string GetClearToolTip(DependencyObject target) => (string)target.GetValue(ClearToolTipProperty);
    public static void SetClearToolTip(DependencyObject target, string value) => target.SetValue(ClearToolTipProperty, value);

    // The template button explicitly binds to its own TextBox, not global focus.
    public static readonly DependencyProperty ClearTargetProperty = DependencyProperty.RegisterAttached(
        "ClearTarget", typeof(TextBox), typeof(GridSearchChrome), new PropertyMetadata(null, OnClearTargetChanged));
    public static TextBox? GetClearTarget(DependencyObject target) => (TextBox?)target.GetValue(ClearTargetProperty);
    public static void SetClearTarget(DependencyObject target, TextBox? value) => target.SetValue(ClearTargetProperty, value);

    private static void OnClearTargetChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not Button button) return;
        if (e.OldValue is TextBox) button.Click -= ClearClick;
        if (e.NewValue is TextBox) button.Click += ClearClick;
    }

    private static void ClearClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || GetClearTarget(button) is not { IsEnabled: true, IsReadOnly: false } search ||
            !GetEnabled(search)) return;
        GridSearchDebounce.ClearAndFocus(search);
        e.Handled = true;
    }
}
