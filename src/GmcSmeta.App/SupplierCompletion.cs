using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Shared inline completion for supplier cells and bulk prompts.</summary>
internal static class SupplierCompletion
{
    internal static void Attach(FrameworkElement element, IEnumerable<string> names, string? connectionString = null) =>
        AttachAsync(element, names, connectionString is null ? null :
            () => Task.Run(() => SqlServerSuppliers.ReadNames(connectionString)));

    internal static void AttachAsync(FrameworkElement element, IEnumerable<string> names,
        Func<Task<IReadOnlyList<string>>>? fetchNames) => AttachCore(element,names,fetchNames,null,default);

    // Input must be a captured immutable document, not a live WPF collection.
    internal static void AttachDeferredNames(FrameworkElement element,IEnumerable<string> captured,int initialRows,
        CancellationToken token,string? connectionString = null) => AttachCore(element,captured.Take(initialRows),
            connectionString is null ? null : () => Task.Run(() => SqlServerSuppliers.ReadNames(connectionString)),
            () => Task.Run(() =>
            Normalize(captured.Select(name => { token.ThrowIfCancellationRequested(); return name; })),token),token);

    private static void AttachCore(FrameworkElement element,IEnumerable<string> names,
        Func<Task<IReadOnlyList<string>>>? fetchNames,Func<Task<string[]>>? fullDocument,CancellationToken cancel)
    {
        var choices = Normalize(names);
        var token = new object();
        TextBox? editor = null;
        var typedByUser = false;
        string? Match(string typed) => choices.FirstOrDefault(n => n.Length > typed.Length
            && n.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase));
        void Complete(string typed, string match)
        {
            editor!.Text = typed + match[typed.Length..];
            editor.Select(typed.Length, editor.Text.Length - typed.Length);
        }
        bool Install()
        {
            if (editor is not null) return true;
            if (element is ContentPresenter presenter) presenter.ApplyTemplate();
            editor = GridEditInteraction.FindTextEditor(element);
            if (editor is null) return false;
            if (editor.GetValue(CleanupProperty) is Action detach) detach();
            editor.SetValue(TokenProperty, token);
            TextCompositionEventHandler input = (_, e) =>
            {
                if (editor.IsReadOnly || string.IsNullOrEmpty(e.Text) || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
                var start = editor.SelectionStart;
                var typed = editor.Text.Remove(start, editor.SelectionLength).Insert(start, e.Text);
                typedByUser = true;
                if (start + e.Text.Length != typed.Length) return;
                if (Match(typed) is not { } match) return;
                Complete(typed, match);
                e.Handled = true;
            };
            KeyEventHandler key = (_, e) => { if (e.Key is Key.Back or Key.Delete or Key.Escape) typedByUser = false; };
            editor.PreviewTextInput += input;
            editor.PreviewKeyDown += key;
            var installed = editor;
            editor.SetValue(CleanupProperty, (Action)(() =>
            {
                installed.PreviewTextInput -= input;
                installed.PreviewKeyDown -= key;
            }));
            return true;
        }
        if (!Install()) element.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => Install()));
        if (fetchNames is not null || fullDocument is not null) _ = LoadNamesAsync();

        async Task LoadNamesAsync()
        {
            try
            {
                var sorted = fullDocument is null ? null : await fullDocument().ConfigureAwait(false);
                var shared = fetchNames is null ? null : await fetchNames().ConfigureAwait(false);
                if (cancel.IsCancellationRequested) return;
                await element.Dispatcher.InvokeAsync(() =>
                {
                    if (cancel.IsCancellationRequested || editor is not null && !ReferenceEquals(editor.GetValue(TokenProperty), token)) return;
                    choices = sorted is null ? Normalize(choices.Concat(shared!)) :
                        shared is null ? sorted : Normalize(sorted.Concat(shared));
                    if (editor is not { IsLoaded: true, IsKeyboardFocusWithin: true } || !typedByUser ||
                        editor.SelectionStart + editor.SelectionLength != editor.Text.Length) return;
                    var typed = editor.Text[..editor.SelectionStart];
                    if (typed.Length > 0 && Match(typed) is { } match) Complete(typed, match);
                });
            }
            catch { /* Suggestions are optional: retain free input and locally known names. */ }
        }
    }

    private static string[] Normalize(IEnumerable<string> names) => names
        .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim())
        .Distinct(StringComparer.CurrentCultureIgnoreCase)
        .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
    private static readonly DependencyProperty TokenProperty = DependencyProperty.RegisterAttached(
        "Token", typeof(object), typeof(SupplierCompletion));
    private static readonly DependencyProperty CleanupProperty = DependencyProperty.RegisterAttached(
        "Cleanup", typeof(Action), typeof(SupplierCompletion));
}
