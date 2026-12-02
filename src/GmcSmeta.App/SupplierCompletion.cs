using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace GmcSmeta.App;

/// <summary>Inline completion; the selected suffix is replaced by continued typing.
/// Enter and Escape remain owned by DataGrid commit/cancel.</summary>
internal static class SupplierCompletion
{
    internal static void Attach(FrameworkElement element, IEnumerable<string> names)
    {
        var choices = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim())
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
        void Install()
        {
            if (element is ContentPresenter presenter) presenter.ApplyTemplate();
            if (GridEditInteraction.FindTextEditor(element) is not { } editor) return;
            // Editors may be recycled. Replace the previous subscription.
            if (editor.GetValue(HandlerProperty) is TextCompositionEventHandler previous)
                editor.PreviewTextInput -= previous;
            TextCompositionEventHandler handler = (_, e) =>
            {
                if (editor.IsReadOnly || string.IsNullOrEmpty(e.Text) || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
                var start = editor.SelectionStart;
                var typed = editor.Text.Remove(start, editor.SelectionLength).Insert(start, e.Text);
                var caret = start + e.Text.Length;
                // Complete only at the end; middle-of-name edits and deletion remain normal.
                if (caret != typed.Length) return;
                var match = choices.FirstOrDefault(n => n.Length > typed.Length
                    && n.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase));
                if (match is null) return;
                editor.Text = typed + match[typed.Length..];
                editor.Select(caret, editor.Text.Length - caret);
                e.Handled = true;
            };
            editor.SetValue(HandlerProperty, handler);
            editor.PreviewTextInput += handler;
        }
        Install();
        element.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Install));
    }

    private static readonly DependencyProperty HandlerProperty = DependencyProperty.RegisterAttached(
        "Handler", typeof(TextCompositionEventHandler), typeof(SupplierCompletion));
}
