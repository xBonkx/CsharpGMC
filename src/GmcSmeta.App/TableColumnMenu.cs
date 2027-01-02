using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Local column layout, shared by opt-in tables. Never edits rows or SQL.
/// Mode-controlled columns are excluded explicitly; no row menu is replaced.</summary>
public static class TableColumnMenu
{
    // Handle a focused header before its grid's row-menu instance handler.
    // WPF raises this same event for Shift+F10 and the Menu key.
    private static readonly DependencyPropertyKey HeaderMenuPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        "HeaderMenu", typeof(Action<FrameworkElement, PlacementMode>), typeof(TableColumnMenu), new PropertyMetadata(null));
    public static readonly DependencyProperty HeaderMenuProperty = HeaderMenuPropertyKey.DependencyProperty;
    public static Action<FrameworkElement, PlacementMode>? GetHeaderMenu(DependencyObject target) =>
        (Action<FrameworkElement, PlacementMode>?)target.GetValue(HeaderMenuProperty);

    static TableColumnMenu() => EventManager.RegisterClassHandler(typeof(DataGrid), ContextMenuService.ContextMenuOpeningEvent,
        new ContextMenuEventHandler((sender, e) =>
        {
            var grid = (DataGrid)sender;
            if (!ContextMenuTarget.IsKeyboardInvocation(e) || GetHeaderMenu(grid) is not { } open ||
                Keyboard.FocusedElement is not DataGridColumnHeader header || HeaderFrom(header, grid) != header) return;
            e.Handled = true;
            OpenHeaderMenu(grid, open, header, PlacementMode.Bottom);
        }));

    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(TableColumnMenu), new PropertyMetadata("", KeyChanged));
    public static void SetKey(DependencyObject target, string value) => target.SetValue(KeyProperty, value);
    public static string GetKey(DependencyObject target) => (string)target.GetValue(KeyProperty);

    public static readonly DependencyProperty ExcludeProperty = DependencyProperty.RegisterAttached(
        "Exclude", typeof(string), typeof(TableColumnMenu), new PropertyMetadata(""));
    public static void SetExclude(DependencyObject target, string value) => target.SetValue(ExcludeProperty, value);
    public static string GetExclude(DependencyObject target) => (string)target.GetValue(ExcludeProperty);

    public static readonly DependencyProperty ProtectProperty = DependencyProperty.RegisterAttached(
        "Protect", typeof(string), typeof(TableColumnMenu), new PropertyMetadata("Наименование"));
    public static void SetProtect(DependencyObject target, string value) => target.SetValue(ProtectProperty, value);
    public static string GetProtect(DependencyObject target) => (string)target.GetValue(ProtectProperty);

    public static readonly DependencyProperty StableIdProperty = DependencyProperty.RegisterAttached(
        "StableId", typeof(string), typeof(TableColumnMenu), new PropertyMetadata(""));
    public static void SetStableId(DependencyObject target, string value) => target.SetValue(StableIdProperty, value);
    public static string GetStableId(DependencyObject target) => (string)target.GetValue(StableIdProperty);

    public static readonly DependencyProperty MenuTitleProperty = DependencyProperty.RegisterAttached(
        "MenuTitle", typeof(string), typeof(TableColumnMenu), new PropertyMetadata(""));
    public static void SetMenuTitle(DependencyObject target, string value) => target.SetValue(MenuTitleProperty, value);
    public static string GetMenuTitle(DependencyObject target) => (string)target.GetValue(MenuTitleProperty);

    // An optional column can start hidden without being a mode-controlled column.
    public static readonly DependencyProperty DefaultHiddenProperty = DependencyProperty.RegisterAttached(
        "DefaultHidden", typeof(bool), typeof(TableColumnMenu), new PropertyMetadata(false));
    public static void SetDefaultHidden(DependencyObject target, bool value) => target.SetValue(DefaultHiddenProperty, value);
    public static bool GetDefaultHidden(DependencyObject target) => (bool)target.GetValue(DefaultHiddenProperty);

    // Explicit simple display properties for content-aware document widths.
    // These are view metadata only, never used to edit or bind the document.
    public static readonly DependencyProperty FitDisplayPathProperty = DependencyProperty.RegisterAttached(
        "FitDisplayPath", typeof(string), typeof(TableColumnMenu), new PropertyMetadata(""));
    public static void SetFitDisplayPath(DependencyObject target, string value) => target.SetValue(FitDisplayPathProperty, value);
    public static string GetFitDisplayPath(DependencyObject target) => (string)target.GetValue(FitDisplayPathProperty);
    public static readonly DependencyProperty FitExtraProperty = DependencyProperty.RegisterAttached(
        "FitExtra", typeof(double), typeof(TableColumnMenu), new PropertyMetadata(0d),
        value => value is double d && double.IsFinite(d) && d >= 0);
    public static void SetFitExtra(DependencyObject target, double value) => target.SetValue(FitExtraProperty, value);
    public static double GetFitExtra(DependencyObject target) => (double)target.GetValue(FitExtraProperty);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGrid, Layout> Layouts = new();

    // WPF smoke checks can use a temporary profile directory. Production always
    // uses the existing per-user location; this hook is internal and process-local.
    internal static string? TestProfileDirectory { get; set; }
    private static string ProfileDirectory => TestProfileDirectory ?? Path.Combine(
        GmcSmeta.Core.Isolation.IsolatedProfile.ApplicationData, "GMC-Smeta-Next", "column-layouts");

    internal static void RefreshDynamic(DataGrid grid, string key, bool ownHeaderMenu)
    {
        if (!ValidKey(key)) throw new ArgumentException("Invalid column layout key.", nameof(key));
        if (!Layouts.TryGetValue(grid, out var layout))
            layout = Attach(grid, key, ownHeaderMenu);
        layout.Rebuild(key);
    }

    internal static void EnableAutoGenerated(DataGrid grid, string key)
    {
        // Auto-generated columns are replaced when ItemsSource changes. Capture
        // the complete collection after WPF finishes generation, not each column.
        grid.AutoGeneratedColumns += (_, _) =>
            grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (grid.AutoGenerateColumns && grid.Columns.Count > 0) RefreshDynamic(grid, key, ownHeaderMenu: true);
            }));
    }

    internal static void RequestSummaryFit(DataGrid grid)
    {
        if (Layouts.TryGetValue(grid, out var layout)) layout.RequestSummaryFit();
    }

    internal static void InvalidateSummaryFit(DataGrid grid)
    {
        if (Layouts.TryGetValue(grid, out var layout)) layout.InvalidateSummaryFit();
    }

    internal static void PrepareSummaryWidthPatch(DataGrid grid)
    {
        if(Layouts.TryGetValue(grid,out var layout))layout.PrepareSummaryWidthPatch();
    }

    internal static void QueueSummaryWidthRows(DataGrid grid,IEnumerable<EstimateView.SummaryRow> rows)
    {
        if(Layouts.TryGetValue(grid,out var layout))layout.QueueSummaryWidthRows(rows);
    }

    internal static void QueueDocumentWidthRows(DataGrid grid,IEnumerable<object> rows)
    {
        if(Layouts.TryGetValue(grid,out var layout))layout.QueueDocumentWidthRows(rows);
    }

    internal static void AppendDynamicMenu(DataGrid grid, ItemsControl menu)
    {
        if (!Layouts.TryGetValue(grid, out var layout)) return;
        var columns = new MenuItem { Header = "Столбцы" };
        if (!layout.Populate(columns)) return;
        if (menu.Items.Count != 0) menu.Items.Add(new Separator());
        menu.Items.Add(columns);
    }

    private static bool ValidKey(string key) => ColumnLayoutKeyPolicy.IsValid(key);

    private static void KeyChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not DataGrid grid || e.NewValue is not string key || !ValidKey(key)) return;
        if (Layouts.TryGetValue(grid, out var existing))
        {
            existing.Rebuild(key);
            return;
        }
        var layout = Attach(grid, key, ownHeaderMenu: true);
        if (grid.IsLoaded) layout.Initialize();
    }

    private static Layout Attach(DataGrid grid, string key, bool ownHeaderMenu)
    {
        var layout = new Layout(grid, key);
        Layouts.Add(grid, layout);
        grid.Loaded += (_, _) => layout.OnLoaded();
        grid.Unloaded += (_, _) => layout.OnUnloaded();
        if (ownHeaderMenu) InstallHeaderMenu(grid, layout.Show);
        grid.ColumnReordered += (_, _) => layout.SaveOrder();
        grid.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(layout.ResizeStarted), true);
        grid.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(layout.ResizeCompleted), true);
        grid.PreviewMouseLeftButtonDown += layout.HeaderDoubleClick;
        return layout;
    }

    // Preview route distinguishes real column headers (including their resize
    // grippers) from cells, row headers, scrollbars and background. Handle the
    // input before ContextMenuService opens the grid's existing row menu.
    internal static void InstallHeaderMenu(DataGrid grid, Action<FrameworkElement, PlacementMode> open)
    {
        grid.SetValue(HeaderMenuPropertyKey, open);
        // Use the tunneling mouse event rather than the re-raised direct
        // right-button event; hit-test the actual point rather than selection.
        grid.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton != MouseButton.Right) return;
            var header = HeaderFrom(grid.InputHitTest(e.GetPosition(grid)) as DependencyObject, grid);
            if (header is null) return;
            e.Handled = true;
            OpenHeaderMenu(grid, open, header, PlacementMode.MousePoint);
        }), true);
    }

    private static void OpenHeaderMenu(DataGrid grid, Action<FrameworkElement, PlacementMode> open,
        DataGridColumnHeader header, PlacementMode placement)
    {
        // The WPF filler header has no column; never offer it a column or row menu.
        if (!header.IsLoaded || !header.IsVisible || !header.IsEnabled ||
            header.Column is not { Visibility: Visibility.Visible } column || !grid.Columns.Contains(column)) return;
        if (CanChange(grid)) open(header, placement);
        else
        {
            var notice = new ContextMenu { PlacementTarget = header, Placement = placement };
            notice.Items.Add(new MenuItem { Header = "Завершите редактирование, чтобы настроить столбцы", IsEnabled = false });
            notice.IsOpen = true;
        }
    }

    private static DataGridColumnHeader? HeaderFrom(DependencyObject? node, DataGrid grid)
    {
        DataGridColumnHeader? header = null;
        for (; node is not null; node = node is Visual || node is Visual3D
                 ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is DataGridColumnHeader h) header = h;
            if (node is DataGrid owner) return owner == grid ? header : null;
        }
        return null;
    }

    internal static bool CanChange(DataGrid grid) =>
        grid.IsEnabled && !GridEditInteraction.HasLayoutBlockingEdit(grid);

    internal static string Title(DataGridColumn column)
    {
        var explicitTitle = GetMenuTitle(column);
        if (!string.IsNullOrWhiteSpace(explicitTitle)) return explicitTitle;
        static IEnumerable<string> Parts(object? value)
        {
            if (value is TextBlock text) yield return text.Text;
            else if (value is Panel panel)
            {
                foreach (UIElement child in panel.Children)
                    foreach (var part in Parts(child)) yield return part;
            }
            else if (value is ContentControl control)
            {
                foreach (var part in Parts(control.Content)) yield return part;
            }
            else if (value is string str) yield return str;
        }
        var title = string.Join(" · ", Parts(column.Header).Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrWhiteSpace(title) ? "Столбец " + (column.DisplayIndex + 1) :
            string.Join(" ", title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    // Shared presentation and click contract for ordinary profiles and the
    // estimate-specific layout adapter. Only the supplied callbacks know how
    // each table stores its preferences or handles special columns.
    internal static void AddVisibilityHeading(ItemsControl menu) =>
        menu.Items.Add(new MenuItem { Header = "Показывать столбцы", IsEnabled = false });

    internal static MenuItem AddVisibilityToggle(ItemsControl menu, DataGridColumn column,
        string title, bool protectedColumn, Func<bool, bool> canSet, Action<bool> set)
    {
        var item = new MenuItem
        {
            Header = title,
            IsCheckable = true,
            IsChecked = column.Visibility == Visibility.Visible,
            IsEnabled = !protectedColumn,
            StaysOpenOnClick = true,
            ToolTip = protectedColumn ? "Этот столбец скрыть нельзя" : null
        };
        item.Click += (_, _) =>
        {
            if (!protectedColumn && canSet(item.IsChecked)) set(item.IsChecked);
            // Rejected/stale commands and special adapters must reflect actual
            // visibility, not WPF's automatic checkbox toggle.
            item.IsChecked = column.Visibility == Visibility.Visible;
        };
        menu.Items.Add(item);
        return item;
    }

    // Both profile adapters apply domain-specific visibility changes, then
    // refresh the menu from the actual column state (including rejected changes).
    internal static bool ApplyVisibilityChanges(
        IEnumerable<(MenuItem Item, DataGridColumn Column)> targets,
        Func<DataGridColumn, bool> allowed, Action<DataGridColumn> apply, Func<bool>? current = null)
    {
        foreach (var (item, column) in targets)
        {
            if (current?.Invoke() == false) return false;
            if (allowed(column)) apply(column);
            // A Visibility callback can synchronously bind a different profile.
            if (current?.Invoke() == false) return false;
            item.IsChecked = column.Visibility == Visibility.Visible;
        }
        return current?.Invoke() != false;
    }

    internal static void ApplySavedWidth(DataGridColumn column, double width)
    {
        width = Math.Clamp(width, column.MinWidth, Math.Max(column.MinWidth, column.MaxWidth));
        if (!column.Width.IsAbsolute || Math.Abs(column.Width.Value - width) > .001)
            column.Width = new DataGridLength(width);
    }

    internal enum LayoutCommand { ShowAll, ResetVisibility, ResetWidths, ResetOrder }

    internal static void AddLayoutCommand(ItemsControl menu, LayoutCommand command,
        Func<bool> current, Action execute, bool enabled = true)
    {
        var item = new MenuItem
        {
            Header = command switch
            {
                LayoutCommand.ShowAll => "Показать все столбцы",
                LayoutCommand.ResetVisibility => "Вернуть видимость столбцов по умолчанию",
                LayoutCommand.ResetWidths => "Вернуть ширину столбцов по умолчанию",
                LayoutCommand.ResetOrder => "Вернуть порядок столбцов",
                _ => throw new ArgumentOutOfRangeException(nameof(command))
            },
            IsEnabled = enabled
        };
        item.Click += (_, _) => { if (item.IsEnabled && current()) execute(); };
        menu.Items.Add(item);
    }

    private sealed class Preferences
    {
        public Preferences() { }
        public List<string> Hidden { get; set; } = new();
        public List<string> Shown { get; set; } = new();
        public Dictionary<string, double> Widths { get; set; } = new();
        public string? SummaryWidthPriority { get; set; }
        public List<string> Order { get; set; } = new();
    }

    private sealed record Entry(DataGridColumn Column, string Id, string Title, DataGridLength Width,
        int Index, bool Protected, bool Excluded, bool FixedOrder);

    private sealed class Layout(DataGrid grid, string key)
    {
        private Entry[] _entries = Array.Empty<Entry>();
        private SummaryColumnFit? _summaryFit;
        private DocumentColumnFit? _documentFit;

        private static bool IsKsNameFlexKey(string value) =>
            value is "ks-editor" or "contract-acts-summary" or "contract-acts-summary-compact" or "contract-acts-extra";

        // A reused grid can retain subscriptions from a former profile.
        // Only the fitter owning its current key may measure or apply widths,
        // including inside an already queued dispatcher callback.
        private bool OwnsSummaryFit() => _initialized && key == "estimate-summary";
        private bool OwnsDocumentFit() => _initialized && key != "estimate-summary";

        internal void InvalidateSummaryFit()
        {
            if (OwnsSummaryFit()) _summaryFit?.InvalidateMeasurements();
        }

        internal void PrepareSummaryWidthPatch()
        {
            if(OwnsSummaryFit())_summaryFit?.PrepareStablePatch();
        }

        internal void QueueSummaryWidthRows(IEnumerable<EstimateView.SummaryRow> rows)
        {
            if(OwnsSummaryFit())_summaryFit?.QueueRows(rows);
        }

        internal void QueueDocumentWidthRows(IEnumerable<object> rows)
        {
            if(OwnsDocumentFit())_documentFit?.QueueRows(rows);
        }

        internal void RequestSummaryFit()
        {
            if (OwnsSummaryFit()) _summaryFit?.Request();
            else if (OwnsDocumentFit()) _documentFit?.Request();
        }

        private double? DocumentPreferred(DataGridColumn column)
        {
            if (!_initialized) return null;
            var entry = _entries.FirstOrDefault(e => e.Column == column);
            if (entry is null || entry.Excluded || !entry.Width.IsAbsolute) return null;
            return _prefs.Widths.TryGetValue(entry.Id, out var manual) &&
                double.IsFinite(manual) && manual is >= 36 and <= 2000 ? null : entry.Width.Value;
        }

        private bool DocumentAutoFlex(DataGridColumn column)
        {
            if (!_initialized || key != "estimate-materials") return false;
            var entry = _entries.FirstOrDefault(e => e.Column == column);
            return entry is not null && !entry.Excluded && entry.Width.IsStar &&
                !(_prefs.Widths.TryGetValue(entry.Id, out var manual) &&
                    double.IsFinite(manual) && manual is >= 36 and <= 2000);
        }

        private double? SummaryPreferred(DataGridColumn column)
        {
            var entry = _entries.FirstOrDefault(e => e.Column == column);
            return entry is not null && _prefs.Widths.TryGetValue(entry.Id, out var width) &&
                double.IsFinite(width) && width is >= 36 and <= 2000 ? width : null;
        }

        private string? SummaryWidthPriority() => _entries.FirstOrDefault(e =>
            e.Id == _prefs.SummaryWidthPriority && e.Column.Visibility == Visibility.Visible)?.Column.SortMemberPath;

        internal void Rebuild(string newKey)
        {
            // Some ItemsSource changes reuse the same columns. Do not recapture
            // user-hidden columns as mode-controlled defaults.
            var sameColumns = SameColumns();
            if (key == newKey && sameColumns) return;
            var retained = _entries.Where(e => grid.Columns.Contains(e.Column)).ToArray();
            if (key != newKey)
            {
                // A reused grid must not carry old preferences into a new key,
                // even if the caller also replaced some dynamic columns. Retain
                // original identities, widths and protection metadata for the
                // surviving instances; never reclassify a user-hidden column.
                // Mode-controlled columns (Excluded) remain untouched.
                var wasApplying = _applying;
                _applying = true;
                try
                {
                    foreach (var entry in retained.Where(x => !x.Excluded))
                    {
                        if (!entry.Protected)
                            entry.Column.Visibility = GetDefaultHidden(entry.Column)
                                ? Visibility.Collapsed : Visibility.Visible;
                        entry.Column.Width = entry.Width;
                    }
                    if (sameColumns && grid.CanUserReorderColumns)
                        ApplyOrder(Array.Empty<string>());
                }
                finally { _applying = wasApplying; }
            }
            _initialized = false;
            _resizeStart = null;
            _documentFit?.ReleaseMinWidths();
            if (_summaryFit is not null) _summaryFit.Suspended = false;
            if (_documentFit is not null) _documentFit.Suspended = false;
            _entries = Array.Empty<Entry>();
            key = newKey;
            Initialize(retained);
        }
        private bool _initialized, _applying;
        private long _profileGeneration, _widthResetGeneration;
        private Preferences _prefs = new();
        private sealed record ResizeStart(Entry Entry, DataGridLength Width);
        private ResizeStart? _resizeStart;
        private string PathName => Path.Combine(ProfileDirectory, key + ".json");

        private Preferences Read()
        {
            try
            {
                var path = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(PathName);
                if (!File.Exists(path)) return new();
                var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) ?? new();
                value.Hidden ??= new();
                value.Shown ??= new();
                value.Widths ??= new();
                value.Order ??= new();
                return value;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException ||
                (GmcSmeta.Core.Isolation.IsolatedProfile.Active && ex is InvalidOperationException))
            { return new(); }
        }

        private void Save(Action<Preferences> change)
        {
            string? temporary = null;
            try
            {
                // Another window may already have saved this same table key.
                // Merge only the field changed by the current action.
                var latest = Read();
                change(latest);
                var path = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(PathName);
                GmcSmeta.Core.Isolation.IsolatedProfile.EnsureProfileDirectory(Path.GetDirectoryName(path)!);
                temporary = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path + "." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(temporary, JsonSerializer.Serialize(latest));
                File.Move(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(temporary), GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path), overwrite: true);
                _prefs = latest;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException ||
                (GmcSmeta.Core.Isolation.IsolatedProfile.Active && ex is InvalidOperationException)) { }
            finally
            {
                try { if (temporary is not null && File.Exists(temporary)) File.Delete(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(temporary)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException ||
                (GmcSmeta.Core.Isolation.IsolatedProfile.Active && ex is InvalidOperationException)) { }
            }
        }

        private static HashSet<string> Names(string value) =>
            value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.Ordinal);

        internal void Initialize(Entry[]? retained = null)
        {
            if (_initialized || grid.Columns.Count == 0) return;
            var exclude = Names(GetExclude(grid));
            var protect = Names(GetProtect(grid));
            // Initial XAML layout uses declared DisplayIndex. On a structural
            // dynamic rebuild, collection order is the builder's canonical
            // order; the old user's DisplayIndex is not a new default.
            var columns = retained is { Length: > 0 } && retained.Length != grid.Columns.Count
                ? grid.Columns.ToArray()
                : grid.Columns.OrderBy(c => c.DisplayIndex).ToArray();
            string Identity(DataGridColumn column)
            {
                var stable = GetStableId(column);
                if (!string.IsNullOrWhiteSpace(stable)) return stable;
                return !string.IsNullOrWhiteSpace(column.SortMemberPath) ? column.SortMemberPath :
                    column is DataGridBoundColumn { Binding: Binding binding } && !string.IsNullOrWhiteSpace(binding.Path?.Path)
                        ? binding.Path.Path : Title(column);
            }
            // DisplayIndex is user-controlled. Rebuilding the dynamic column
            // collection must not attach an existing profile entry to another
            // column just because equal binding identities changed order.
            var previous = (retained ?? []).ToDictionary(e => e.Column);
            var reserved = previous.Values.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
            var ids = new Dictionary<DataGridColumn, string>();
            foreach (var column in grid.Columns)
            {
                if (previous.TryGetValue(column, out var existing))
                {
                    ids.Add(column, existing.Id);
                    continue;
                }
                var identity = Identity(column);
                var suffix = 0;
                string id;
                do { id = identity + "#" + suffix++; } while (!reserved.Add(id));
                ids.Add(column, id);
            }
            _entries = columns.Select((column, index) =>
            {
                previous.TryGetValue(column, out var prior);
                var title = Title(column);
                var id = ids[column];
                var protectedColumn = prior?.Protected ?? (index == 0 || protect.Contains(title));
                var excluded = prior?.Excluded ?? (exclude.Contains(title) ||
                    (column.Visibility != Visibility.Visible && !GetDefaultHidden(column) && !protect.Contains(title)));
                // Retained columns may be hidden by the user. Do not treat
                // that persisted visibility as a new mode-controlled/fixed slot.
                var fixedOrder = prior?.FixedOrder ?? (index == 0 || index < grid.FrozenColumnCount ||
                    excluded || !column.CanUserReorder);
                return new Entry(column, id, title, prior?.Width ?? column.Width, index,
                    protectedColumn, excluded, fixedOrder);
            }).ToArray();
            _initialized = true;
            ApplyProfile(Read(), restoreDefaults: retained is { Length: > 0 });
            if (key == "estimate-summary")
            {
                _summaryFit ??= new SummaryColumnFit(grid, SummaryPreferred, OwnsSummaryFit, SummaryWidthPriority);
                RequestSummaryFit();
            }
            else
            {
                _documentFit ??= new DocumentColumnFit(grid, DocumentPreferred, OwnsDocumentFit,
                    retainViewportFrame: () => key == "estimate-materials", autoFlex: DocumentAutoFlex);
                _documentFit.Invalidate();
            }
        }

        // Cached grids keep their original entries, not the current manual widths
        // or hidden columns as new defaults. Reload the persisted profile when
        // reattached; another window may have independently reset any field.
        internal void OnLoaded()
        {
            if (!_initialized)
            {
                Initialize();
                return;
            }
            if (!Ready() || _resizeStart is not null) return;
            ApplyProfile(Read(), restoreDefaults: true);
            _documentFit?.Invalidate();
            RequestSummaryFit();
        }

        internal void OnUnloaded()
        {
            ++_profileGeneration;
            _resizeStart = null; // a detached header may never deliver DragCompleted
        }

        private void ApplyProfile(Preferences latest, bool restoreDefaults)
        {
            var snapshot = _entries;
            var generation = ++_profileGeneration;
            bool Current() => ProfileStillBound(snapshot, generation);
            _prefs = latest;
            var wasApplying = _applying;
            _applying = true;
            try
            {
                // A cached auto-fit may have raised MinWidth above another window's new manual width.
                if (restoreDefaults && OwnsDocumentFit()) _documentFit?.ReleaseMinWidths();
                // A column setter can synchronously switch the bound profile.
                // Keep the new profile's state instead of resuming the old loop.
                var entries = snapshot.Where(x => !x.Excluded).ToArray();
                bool Hidden(Entry entry) => latest.Hidden.Contains(entry.Id) ||
                    GetDefaultHidden(entry.Column) && !latest.Shown.Contains(entry.Id);
                // Show desired columns first so the last-visible-column guard
                // cannot strand an old hidden state during a profile reset.
                foreach (var entry in entries.Where(x => !x.Protected && !Hidden(x)))
                {
                    if (!Current()) return;
                    entry.Column.Visibility = Visibility.Visible;
                }
                foreach (var entry in entries.Where(x => !x.Protected && Hidden(x)))
                {
                    if (!Current()) return;
                    if (CanHide(entry.Column)) entry.Column.Visibility = Visibility.Collapsed;
                }
                foreach (var entry in entries)
                {
                    if (!Current()) return;
                    // Summary preferences are inputs to the viewport solver,
                    // not fixed widths that could overflow before a fit.
                    if (OwnsSummaryFit()) continue;
                    if (latest.Widths.TryGetValue(entry.Id, out var width) &&
                        double.IsFinite(width) && width is >= 36 and <= 2000)
                        ApplySavedWidth(entry.Column, width);
                    else if (restoreDefaults)
                        entry.Column.Width = entry.Width;
                }
                if (grid.CanUserReorderColumns)
                {
                    foreach (var entry in snapshot.Where(x => x.FixedOrder))
                    {
                        if (!Current()) return;
                        entry.Column.CanUserReorder = false;
                    }
                    ApplyOrder(latest.Order, Current);
                }
            }
            finally { _applying = wasApplying; }
        }

        private bool CanHide(DataGridColumn column) => column.Visibility != Visibility.Visible ||
            grid.Columns.Count(c => c.Visibility == Visibility.Visible) > 1;

        private bool ApplyOrder(IEnumerable<string> preferred, Func<bool>? stillBound = null)
        {
            var defaults = _entries.Select(x => x.Id).ToArray();
            var fixedIds = _entries.Where(x => x.FixedOrder).Select(x => x.Id).ToHashSet();
            var byId = _entries.ToDictionary(x => x.Id, x => x.Column);
            // The new unit-price column belongs next to the original remainder
            // in both progress profiles. Only old orders lacking Price are migrated.
            if (key is "contract-acts-summary" or "contract-acts-summary-compact")
                preferred = ColumnOrderPolicy.InsertMissingBefore(preferred, "Price#0", "LeftSum#0");
            var ordered = ColumnOrderPolicy.Normalize(defaults, preferred, fixedIds);
            for (int i = 0; i < ordered.Length; i++)
            {
                if (stillBound?.Invoke() == false) return false;
                if (byId[ordered[i]].DisplayIndex != i) byId[ordered[i]].DisplayIndex = i;
            }
            return stillBound?.Invoke() != false;
        }

        private bool SameColumns() => _initialized && grid.Columns.Count == _entries.Length &&
            _entries.All(x => grid.Columns.Contains(x.Column));

        private bool Ready() => !_applying && CanChange(grid) && SameColumns();

        private bool ProfileStillBound(Entry[] snapshot, long generation) =>
            ReferenceEquals(snapshot, _entries) && generation == _profileGeneration && SameColumns();

        private bool MatchesProfile(Entry[] snapshot, long generation) =>
            ProfileStillBound(snapshot, generation) && CanChange(grid);

        internal void Show(FrameworkElement anchor, PlacementMode placement)
        {
            // Loaded / RefreshDynamic prepare the profile. Opening a menu must not read its file.
            if (!Ready()) return;
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = placement };
            if (Populate(menu)) menu.IsOpen = true;
        }

        internal bool Populate(ItemsControl menu)
        {
            if (!Ready()) return false;
            var snapshot = _entries;
            var generation = _profileGeneration;
            bool SameProfile() => MatchesProfile(snapshot, generation);
            bool Current() => !_applying && SameProfile();
            AddVisibilityHeading(menu);
            var items = new List<(Entry Entry, MenuItem Item)>();
            foreach (var entry in _entries.Where(x => !x.Excluded).OrderBy(x => x.Column.DisplayIndex))
            {
                var item = AddVisibilityToggle(menu, entry.Column, Title(entry.Column), entry.Protected,
                    visible => Current() && (visible || CanHide(entry.Column)),
                    visible =>
                    {
                        entry.Column.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                        if (Current()) SaveVisibility(new[] { entry });
                    });
                items.Add((entry, item));
            }
            menu.Items.Add(new Separator());
            AddLayoutCommand(menu, LayoutCommand.ShowAll, Current, () =>
            {
                var editable = items.Where(x => !x.Entry.Protected).ToArray();
                if (!ApplyVisibilityChanges(editable.Select(x => (x.Item, x.Entry.Column)),
                    _ => true, column => column.Visibility = Visibility.Visible, Current)) return;
                SaveVisibility(editable.Select(x => x.Entry));
            });
            AddLayoutCommand(menu, LayoutCommand.ResetVisibility, Current, () =>
            {
                // Restore only the visibility profile. Do not expose mode columns
                // or touch widths/order; protected columns stay visible.
                if (!ApplyVisibilityChanges(items.Where(x => !x.Entry.Protected && !GetDefaultHidden(x.Entry.Column))
                    .Select(x => (x.Item, x.Entry.Column)), _ => true,
                    column => column.Visibility = Visibility.Visible, Current)) return;
                if (!ApplyVisibilityChanges(items.Where(x => !x.Entry.Protected && GetDefaultHidden(x.Entry.Column))
                    .Select(x => (x.Item, x.Entry.Column)), CanHide,
                    column => column.Visibility = Visibility.Collapsed, Current)) return;
                Save(prefs => { prefs.Hidden.Clear(); prefs.Shown.Clear(); });
                RequestSummaryFit();
            });
            AddLayoutCommand(menu, LayoutCommand.ResetWidths, Current, () =>
            {
                // A DragCompleted callback is still queued until WPF lays out
                // the new width. The newer reset must not be re-pinned by it.
                ++_widthResetGeneration;
                _resizeStart = null;
                if (_summaryFit is not null) _summaryFit.Suspended = false;
                if (_documentFit is not null) _documentFit.Suspended = false;
                foreach (var entry in snapshot.Where(x => !x.Excluded))
                {
                    if (!Current()) return;
                    entry.Column.Width = entry.Width;
                }
                // A width setter may synchronously replace the column profile.
                if (!Current()) return;
                Save(prefs => { prefs.Widths.Clear(); prefs.SummaryWidthPriority = null; });
                _documentFit?.Invalidate();
                if (OwnsSummaryFit()) InvalidateSummaryFit();
                else RequestSummaryFit();
            });
            // Restore only the flexible KS name column, retaining other preferences.
            if (IsKsNameFlexKey(key) && _entries.FirstOrDefault(e => e.Width.IsStar && !e.Excluded) is { } flex)
            {
                var fill = new MenuItem { Header = "Наименование — по свободной ширине" };
                fill.Click += (_, _) =>
                {
                    if (!Current()) return;
                    flex.Column.Width = flex.Width;
                    if (!Current()) return;
                    Save(prefs => prefs.Widths.Remove(flex.Id));
                    RequestSummaryFit();
                };
                menu.Items.Add(fill);
            }
            AddLayoutCommand(menu, LayoutCommand.ResetOrder, () => Current() && grid.CanUserReorderColumns, () =>
            {
                _applying = true;
                try
                {
                    // DisplayIndex callbacks can rebind the profile before the next setter or save.
                    if (!ApplyOrder(Array.Empty<string>(), SameProfile)) return;
                    Save(prefs => prefs.Order.Clear());
                }
                finally { _applying = false; }
            }, grid.CanUserReorderColumns);
            return true;
        }

        private void SaveVisibility(IEnumerable<Entry> changedEntries)
        {
            var changed = changedEntries.Where(x => !x.Excluded && !x.Protected).ToArray();
            var changedIds = changed.Select(x => x.Id).ToHashSet();
            Save(prefs =>
            {
                prefs.Hidden = prefs.Hidden.Where(id => !changedIds.Contains(id))
                    .Concat(changed.Where(x => x.Column.Visibility != Visibility.Visible)
                        .Select(x => x.Id)).Distinct().ToList();
                prefs.Shown = prefs.Shown.Where(id => !changedIds.Contains(id))
                    .Concat(changed.Where(x => GetDefaultHidden(x.Column) && x.Column.Visibility == Visibility.Visible)
                        .Select(x => x.Id)).Distinct().ToList();
            });
            RequestSummaryFit();
        }

        internal void SaveOrder()
        {
            if (!Ready() || !grid.CanUserReorderColumns) return;
            var snapshot = _entries;
            var generation = _profileGeneration;
            bool SameProfile() => MatchesProfile(snapshot, generation);
            _applying = true;
            try
            {
                var preferred = snapshot.OrderBy(x => x.Column.DisplayIndex).Select(x => x.Id).ToArray();
                // Normalizing fixed columns may synchronously load a new profile.
                if (!ApplyOrder(preferred, SameProfile)) return;
                var order = snapshot.OrderBy(x => x.Column.DisplayIndex).Select(x => x.Id).ToList();
                Save(prefs => prefs.Order = order);
            }
            finally { _applying = false; }
        }

        private ResizeStart? StartResize(object source)
        {
            if (!Ready()) return null;
            // A preview mouse event may hit the border inside the gripper template.
            var thumb = source as Thumb ?? (source as FrameworkElement)?.TemplatedParent as Thumb;
            if (thumb is null || HeaderFrom(thumb, grid)?.Column is not { } headerColumn) return null;
            // WPF's left gripper belongs to the previous *visible* column. Other
            // columns can change their star weights in the same drag, without
            // the user having chosen to pin their widths.
            var column = thumb.Name switch
            {
                "PART_RightHeaderGripper" => headerColumn,
                "PART_LeftHeaderGripper" => grid.Columns.Where(c => c.DisplayIndex < headerColumn.DisplayIndex &&
                    c.Visibility == Visibility.Visible).MaxBy(c => c.DisplayIndex),
                _ => null
            };
            if (_entries.FirstOrDefault(e => e.Column == column && !e.Excluded) is not { } entry) return null;
            var start = new ResizeStart(entry, entry.Column.Width);
            if (_summaryFit is not null) _summaryFit.Suspended = true;
            if (_documentFit is not null)
            {
                _documentFit.Suspended = true;
                _documentFit.ReleaseMinWidths();
                _documentFit.Invalidate(); // restore untouched content minima even after a canceled drag
            }
            return start;
        }

        internal void ResizeStarted(object sender, DragStartedEventArgs e) =>
            _resizeStart = StartResize(e.OriginalSource);

        internal void ResizeCompleted(object sender, DragCompletedEventArgs e)
        {
            var before = _resizeStart;
            if (before is null || HeaderFrom(e.OriginalSource as DependencyObject, grid) is null) return;
            _resizeStart = null;
            CompleteResize(e.Canceled ? null : before);
        }

        internal void HeaderDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && StartResize(e.OriginalSource) is { } before) CompleteResize(before);
        }

        private void CompleteResize(ResizeStart? before)
        {
            var entries = _entries;
            var generation = _profileGeneration;
            var widthResetGeneration = _widthResetGeneration;
            // Width and ActualWidth can differ until WPF finishes layout.
            grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                // Cached grids keep their column instances across visits.
                if (!ReferenceEquals(entries, _entries) || generation != _profileGeneration ||
                    widthResetGeneration != _widthResetGeneration) return;
                try { if (before is not null) SaveWidths(before, widthResetGeneration); }
                finally
                {
                    if (_resizeStart is null && _summaryFit is not null) _summaryFit.Suspended = false;
                    if (_resizeStart is null && _documentFit is not null) _documentFit.Suspended = false;
                    RequestSummaryFit();
                }
            }));
        }

        private void SaveWidths(ResizeStart before, long widthResetGeneration)
        {
            var target = before.Entry.Column;
            if (!Ready() || target.Visibility != Visibility.Visible || before.Width.Equals(target.Width) ||
                target.ActualWidth is < 36 or > 2000 || !double.IsFinite(target.ActualWidth)) return;
            var entries = _entries;
            var generation = _profileGeneration;
            var width = target.ActualWidth;
            // Only persist the real gripper target; WPF may have redistributed
            // its neighbours during the drag. Summary will fit these preferences
            // back to the viewport, keeping this target where minima permit.
            if (!OwnsSummaryFit())
            {
                ApplySavedWidth(target, width);
                if (!ProfileStillBound(entries, generation) || widthResetGeneration != _widthResetGeneration) return;
            }
            Save(prefs =>
            {
                prefs.Widths[before.Entry.Id] = width;
                if (OwnsSummaryFit()) prefs.SummaryWidthPriority = before.Entry.Id;
            });
        }
    }
}
