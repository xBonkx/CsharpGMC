using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

/// <summary>
/// PRC-VIS-01 acceptance: the compiled procurement pane keeps the Python search
/// affordances (leading 16-DIP magnifier, placeholder, clear button that clears
/// the query and returns focus) and the system picker (150-DIP minimum, original
/// chevron, 0/1/2/N title, filtered accent independent of the open popup, long
/// name ellipsis). Other filters stay untouched when the query is cleared.
/// Measured without SQL; 96/120/144 DPI renders are written as evidence.
/// </summary>
internal static class ProcurementFilterChecks
{
    private const double Tolerance = 0.6;
    private static readonly Color Muted = Color.FromRgb(0x94, 0xA3, 0xB8);
    private static readonly Color Accent = Color.FromRgb(0x1E, 0x40, 0xAF);
    private static readonly Color AccentBackground = Color.FromRgb(0xE8, 0xF0, 0xFE);
    private static readonly Color AccentBorder = Color.FromRgb(0x25, 0x63, 0xEB);
    private const string LongSystem = "Очень длинная система водоснабжения и канализации объекта";

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "prc_vis_01"));
        if (writeEvidence) Directory.CreateDirectory(output);
        ProcurementSheetImportPlacementChecks.Run();

        using var fixture = new Fixture("PRC-VIS-01");
        var pane = fixture.Pane;

        var rows = new List<ProcurementPreviewRow>
        {
            Row(0, "Позиция 1", "ООО Поставка"),
            Row(1, "Позиция 2", "ООО Второй"),
            Row(2, "Позиция 3", ""),
        };
        SetField(pane, "_allRows", rows);
        SetField(pane, "_allSystems", new List<SqlServerProcurement.SystemChoice>
        {
            new(1, null, "Система A", 0),
            new(2, null, "Система A", 1),
            new(3, null, LongSystem, 2),
        });
        Invoke(pane, "RebuildScopeFilters");
        ((DataGrid)pane.FindName("BuyGrid")).ItemsSource = rows;
        fixture.Show();

        var search = (TextBox)pane.FindName("ProcurementSearchBox");
        AssertSearch(search, pane);

        var searchGrid = (Grid)VisualTreeHelper.GetParent(search);
        var placeholder = searchGrid.Children.OfType<TextBlock>()
            .Single(t => t.Text == "Найти позицию…");
        var clear = searchGrid.Children.OfType<Button>().Single();
        // The shared template also instantiates opt-in chrome, but Procurement
        // owns external controls; a hidden template button is not a second UI action.
        var templateChrome = (Grid)search.Template.FindName("SearchChrome", search);
        Require(!GridSearchChrome.GetEnabled(search) && !templateChrome.IsVisible,
            "PRC-VIS-01: legacy external search chrome must not share a visible template chrome.");
        Require(search.Text.Length == 0, $"PRC-VIS-01: search starts with '{search.Text}'.");
        Require(placeholder.Visibility == Visibility.Visible,
            "PRC-VIS-01: the placeholder must be visible for an empty query.");
        Require(clear.Visibility == Visibility.Collapsed && clear.ActualWidth <= Tolerance,
            "PRC-VIS-01: the clear button must not reserve space for an empty query.");
        Require(AutomationProperties.GetName(clear) == "Очистить поиск по закупкам",
            "PRC-VIS-01: the clear button lost its accessible name.");

        var toggle = (ToggleButton)pane.FindName("ProcurementSystemToggle");
        var systemItems = (ItemsControl)pane.FindName("ProcurementSystemItems");
        AssertPickerInitial(toggle, pane);

        SelectSystem(pane, 1);
        fixture.Flush();
        AssertPickerFiltered(toggle, "Система A · #1", "Система A · #1");
        Require(GetSelectedIds(pane).SetEquals(new long[] { 1 }),
            "PRC-VIS-01: selecting a system must update the selected ids.");

        SelectSystem(pane, 2);
        fixture.Flush();
        AssertPickerFiltered(toggle, "Система A · #1, Система A · #2",
            "Система A · #1, Система A · #2");

        SelectSystem(pane, 3);
        fixture.Flush();
        AssertPickerFiltered(toggle, "Систем: 3",
            $"Система A · #1, Система A · #2, {LongSystem}");
        Require(GetSelectedIds(pane).Count == 3,
            "PRC-VIS-01: three checked systems must stay selected.");

        Invoke(pane, "ProcurementSystemsClear_Click", new Button(), new RoutedEventArgs());
        fixture.Flush();
        Require(toggle.Content as string == "Все системы" && toggle.Tag is null,
            $"PRC-VIS-01: clearing the systems must restore 'Все системы', was '{toggle.Content}'.");
        Require(toggle.ToolTip as string == "Показать только выбранные системы (можно несколько)",
            "PRC-VIS-01: the empty system hint was not restored.");
        Require(GetSelectedIds(pane).Count == 0,
            "PRC-VIS-01: the reset must clear every selected system id.");
        var choices = ((IEnumerable<ProcurementSystemFilterChoice>)systemItems.ItemsSource).ToArray();
        Require(choices.Length == 3 && choices.All(choice => !choice.IsSelected),
            "PRC-VIS-01: the popup choices must reflect the reset.");

        // One long name: the title is capped and ellipsized instead of widening the toolbar.
        SelectSystem(pane, 3);
        fixture.Flush();
        AssertPickerFiltered(toggle, LongSystem, LongSystem);
        Require(toggle.ActualWidth >= 150 - Tolerance && toggle.ActualWidth <= 220 + Tolerance,
            $"PRC-VIS-01: the picker is {toggle.ActualWidth:0.#} DIP wide, expected 150–220.");
        var title = Descendants(toggle).OfType<TextBlock>().Single();
        Require(title.Text == LongSystem && title.TextTrimming == TextTrimming.CharacterEllipsis,
            "PRC-VIS-01: a long system name must keep character ellipsis in the picker.");

        // Category and supplier are unrelated filters: clearing the query must keep them.
        var supplier = (ComboBox)pane.FindName("ProcurementSupplierFilter");
        supplier.SelectedItem = ((IEnumerable<ProcurementSupplierFilterChoice>)supplier.ItemsSource)
            .Single(choice => choice.Key == "ООО Поставка");
        var late = (RadioButton)pane.FindName("ProcFilterLate");
        late.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Require(GetField<string>(pane, "_activeCategory") == "late",
            "PRC-VIS-01: the category click did not select 'Просрочено'.");
        // Do not let the queued category refresh rebuild the synthetic grid.
        SetField(pane, "_categoryRefreshPending", false);
        SetField(pane, "_categoryDispatchQueued", false);
        fixture.Flush();

        search.Text = "болт";
        fixture.Flush();
        Require(placeholder.Visibility == Visibility.Collapsed,
            "PRC-VIS-01: the placeholder must hide as soon as text is entered.");
        Require(Descendants(searchGrid).OfType<Button>().Count(b => b.IsVisible && Equals(b.Content,clear.Content)) == 1,
            "PRC-VIS-01: exactly one clear action must be visible while typing.");
        Require(clear.Visibility == Visibility.Visible &&
            Math.Abs(clear.ActualWidth - 26) <= Tolerance &&
            Math.Abs(clear.ActualHeight - 26) <= Tolerance,
            $"PRC-VIS-01: the clear button is {clear.ActualWidth:0.#}×{clear.ActualHeight:0.#}, expected 26×26.");
        if (writeEvidence) Render(pane, Path.Combine(output, "prc-vis-01-filter.png"));

        clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        fixture.Flush();
        Require(search.Text.Length == 0, $"PRC-VIS-01: clear left '{search.Text}' in the query.");
        Require(placeholder.Visibility == Visibility.Visible && clear.Visibility == Visibility.Collapsed,
            "PRC-VIS-01: clearing the query must restore the placeholder and hide the clear button.");
        Require(search.IsKeyboardFocused,
            "PRC-VIS-01: clearing the query must return keyboard focus to the search box.");
        Require(GetField<string>(pane, "_activeCategory") == "late",
            "PRC-VIS-01: clearing the query must keep the selected category.");
        Require((supplier.SelectedItem as ProcurementSupplierFilterChoice)?.Key == "ООО Поставка",
            "PRC-VIS-01: clearing the query must keep the selected supplier.");
        Require(toggle.Content as string == LongSystem && toggle.Tag as string == "filtered",
            "PRC-VIS-01: clearing the query must keep the selected system title.");

        Console.WriteLine("PASS PRC-VIS-01: procurement search keeps the 16-DIP magnifier, placeholder, " +
            "26×26 clear button with focus return, and the system picker keeps its 150-DIP minimum, " +
            "original chevron, 0/1/2/N titles, long-name ellipsis and independent filtered accent; " +
            "clearing the query preserves category/supplier/system filters; 96/120/144 DPI evidence.");
        if (writeEvidence) Console.WriteLine("PRC-VIS-01 evidence: " + output);
    }

    private static void AssertSearch(TextBox search, ProcurementPane pane)
    {
        Require(Equals(search.Style, pane.FindResource("PythonIconSearch")),
            "PRC-VIS-01: the search box must keep the shared PythonIconSearch style.");
        Require(search.ToolTip as string == "Поиск по названию, системе, поставщику, заявке и счёту",
            $"PRC-VIS-01: search tooltip is '{search.ToolTip}'.");

        var host = (Grid)VisualTreeHelper.GetParent(search);
        var magnifier = Descendants(host).OfType<System.Windows.Shapes.Path>()
            .Single(path => path.IsVisible && path.Data?.ToString() ==
                ((Geometry)pane.FindResource("GlyphSearch")).ToString());
        Require(ColorOf(magnifier.Stroke) == Muted,
            $"PRC-VIS-01: the leading magnifier is {ColorOf(magnifier.Stroke)}, expected #94A3B8.");
        var box = Ancestor<Viewbox>(magnifier);
        Require(Math.Abs(box.ActualWidth - 16) <= 1 && Math.Abs(box.ActualHeight - 16) <= 1,
            $"PRC-VIS-01: the leading magnifier is {box.ActualWidth:0.#}×{box.ActualHeight:0.#}, expected 16×16.");
    }

    private static void AssertPickerInitial(ToggleButton toggle, ProcurementPane pane)
    {
        Require(Equals(toggle.Style, pane.FindResource("ProcurementSystemPicker")),
            "PRC-VIS-01: the system picker must keep its shared style.");
        Require(Math.Abs(toggle.MinWidth - 150) <= Tolerance,
            $"PRC-VIS-01: the picker minimum is {toggle.MinWidth:0.#}, expected 150.");
        Require(toggle.Content as string == "Все системы" && toggle.Tag is null,
            $"PRC-VIS-01: the idle picker is '{toggle.Content}' / '{toggle.Tag}'.");
        Require(toggle.ToolTip as string == "Показать только выбранные системы (можно несколько)",
            $"PRC-VIS-01: the idle picker tooltip is '{toggle.ToolTip}'.");
        var chevron = Descendants(toggle).OfType<System.Windows.Shapes.Path>()
            .Single(path => path.Data?.ToString() ==
                ((Geometry)pane.FindResource("GlyphChevronDown")).ToString());
        Require(chevron.Stroke is not null, "PRC-VIS-01: the picker chevron lost its stroke binding.");
    }

    private static void AssertPickerFiltered(ToggleButton toggle, string expectedTitle, string expectedTooltip)
    {
        Require(toggle.Content as string == expectedTitle,
            $"PRC-VIS-01: picker title is '{toggle.Content}', expected '{expectedTitle}'.");
        Require(toggle.ToolTip as string == expectedTooltip,
            $"PRC-VIS-01: picker tooltip is '{toggle.ToolTip}', expected '{expectedTooltip}'.");
        Require(toggle.Tag as string == "filtered",
            "PRC-VIS-01: a non-empty system selection must set the filtered tag.");
        Require(ColorOf(toggle.Background) == AccentBackground &&
            ColorOf(toggle.BorderBrush) == AccentBorder &&
            ColorOf(toggle.Foreground) == Accent &&
            toggle.FontWeight == FontWeights.SemiBold,
            "PRC-VIS-01: the filtered picker must use the #E8F0FE/#2563EB/#1E40AF SemiBold accent.");
    }

    private static void SelectSystem(ProcurementPane pane, long id)
    {
        Invoke(pane, "ProcurementSystem_CheckChanged",
            new CheckBox { Tag = id, IsChecked = true }, new RoutedEventArgs());
        // The interactive path defers the actual rebuild until SQL data exists.
        SetField(pane, "_categoryRefreshPending", false);
    }

    private static HashSet<long> GetSelectedIds(ProcurementPane pane) =>
        GetField<HashSet<long>>(pane, "_selectedSystemIds");

    private static T Ancestor<T>(DependencyObject child) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(child); current is not null;
             current = VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        throw new InvalidOperationException($"PRC-VIS-01: no {typeof(T).Name} ancestor.");
    }

    private static ProcurementPreviewRow Row(int index, string name, string supplier) => new()
    {
        PositionId = index + 1,
        SystemId = 1,
        ParentSystemId = 1,
        Name = name,
        BuyName = name,
        EstimateName = name,
        Unit = "шт",
        Qty = "1",
        GroupLabel = "Система 1",
        GroupTitle = "Система 1",
        GroupIdentity = "system:1",
        Supplier = supplier,
        StatusCode = "none",
        StatusLabel = "Не заказано",
    };

    private static void SetField(object target, string name, object value)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"PRC-VIS-01: field {name} was renamed.");
        field.SetValue(target, value);
    }

    private static T GetField<T>(object target, string name)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"PRC-VIS-01: field {name} was renamed.");
        return (T)(field.GetValue(target)
            ?? throw new InvalidOperationException($"PRC-VIS-01: field {name} is null."));
    }

    private static void Invoke(object target, string name, params object[] args)
    {
        var method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"PRC-VIS-01: method {name} was renamed.");
        method.Invoke(target, args);
    }

    private sealed class Fixture : IDisposable
    {
        internal Fixture(string title)
        {
            Pane = new ProcurementPane("", 0, title);
            var field = Pane.GetType()
                .GetField("_needsReloadAfterAttach", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("PRC-VIS-01: initial SQL read guard was renamed.");
            field.SetValue(Pane, false);
            Window = new Window
            {
                Width = 1366, Height = 820, ShowInTaskbar = false, ShowActivated = false,
                WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0, Top = 0, Content = Pane,
            };
        }

        internal ProcurementPane Pane { get; }
        internal Window Window { get; }

        internal void Show()
        {
            Window.Show();
            Window.Activate();
            Flush();
        }

        internal void Flush()
        {
            Window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Window.UpdateLayout();
            Window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Window.UpdateLayout();
        }

        public void Dispose()
        {
            Window.Content = null;
            Window.Close();
        }
    }

    private static Color ColorOf(Brush? brush) => (brush as SolidColorBrush)?.Color
        ?? throw new InvalidOperationException("PRC-VIS-01: expected a solid brush.");

    private static void Render(FrameworkElement root, string path)
    {
        foreach (var dpi in new[] { 96, 120, 144 })
        {
            var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi / 96d));
            var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi / 96d));
            var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            var content = 0;
            for (var i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 3] > 0) content++;
            Require(content > 50, $"PRC-VIS-01 {dpi} DPI: the rendered pane is empty.");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var target = dpi == 96 ? path : Path.Combine(Path.GetDirectoryName(path)!,
                Path.GetFileNameWithoutExtension(path) + $"-{dpi}.png");
            using var stream = File.Create(target);
            encoder.Save(stream);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.TryPop(out var child))
        {
            yield return child;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(child); i++)
                stack.Push(VisualTreeHelper.GetChild(child, i));
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
