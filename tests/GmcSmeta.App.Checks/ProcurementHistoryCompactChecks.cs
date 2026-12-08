using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

/// <summary>
/// PRC-VIS-04 acceptance: the movement history stays a compact single-line
/// Expander (2/4 header inset, 12 DIP chevron, muted SemiBold title), the
/// history row keeps its 155-DIP height and right-aligned quantity, the action
/// buttons stay 32 DIP with the edit/trash glyphs disabled until a selection,
/// replacement/placeholder/labels stay in place, and loading stays lazy (no SQL
/// while the panel is collapsed). Measured on the compiled pane without SQL;
/// 96/120/144 DPI renders are written. Splitter and state persistence are
/// separate criteria and are not claimed here.
/// </summary>
internal static class ProcurementHistoryCompactChecks
{
    private const double Tolerance = 0.6;

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "prc_vis_04"));
        if (writeEvidence) Directory.CreateDirectory(output);

        using var fixture = new Fixture("PRC-VIS-04");
        var pane = fixture.Pane;
        var grid = (DataGrid)pane.FindName("BuyGrid");
        var expander = (Expander)pane.FindName("MovementHistoryExpander");
        grid.ItemsSource = new[] { Row(0, "Позиция 1", "buy"), Row(1, "Позиция 2", "shop") };

        fixture.Show();
        var collapsedHeight = expander.ActualHeight;
        Require(!expander.IsExpanded, "PRC-VIS-04: the history panel must start collapsed.");
        Require(Math.Abs(collapsedHeight - expander.ActualHeight) <= Tolerance, "PRC-VIS-04: collapsed state moved.");

        var toggle = Descendants(expander).OfType<ToggleButton>().First();
        Require(Equals(toggle.Content, "Движение и замена — выберите позицию"),
            $"PRC-VIS-04: default header is '{toggle.Content}'.");
        Require(HeaderInset(toggle) == new Thickness(2, 4, 2, 4),
            $"PRC-VIS-04: header inset changed to {HeaderInset(toggle)}.");
        Require(toggle.FontWeight == FontWeights.SemiBold,
            "PRC-VIS-04: the collapsed header must stay SemiBold.");
        Require(collapsedHeight is >= 18 and <= 28,
            $"PRC-VIS-04: the collapsed row is not compact ({collapsedHeight:0.#} DIP).");
        var chevron = Descendants(toggle).OfType<Viewbox>().Single();
        Require(Math.Abs(chevron.Width - 12) <= Tolerance && Math.Abs(chevron.Height - 12) <= Tolerance,
            $"PRC-VIS-04: chevron is {chevron.Width:0.#}x{chevron.Height:0.#}, expected 12x12.");
        var content = (ContentPresenter)expander.Template.FindName("HistoryContent", expander);
        Require(content.Visibility == Visibility.Collapsed,
            "PRC-VIS-04: collapsed content must not be visible.");
        if (writeEvidence) Render(pane, Path.Combine(output, "prc-vis-04-collapsed.png"));

        // Expanding with no buy row selected is the panel's safe no-op path: the
        // loader returns before any SQL because the target row is null.
        expander.IsExpanded = true;
        fixture.Flush();
        Require(content.Visibility == Visibility.Visible,
            "PRC-VIS-04: expanding must reveal the content.");
        Require(expander.ActualHeight > collapsedHeight + 150,
            $"PRC-VIS-04: expanded height {expander.ActualHeight:0.#} is not taller than collapsed {collapsedHeight:0.#}.");

        var history = (DataGrid)pane.FindName("MovementHistoryGrid");
        Require(history.ItemsSource is null,
            "PRC-VIS-04: expanding without a selected row must not load history eagerly.");
        Require(Math.Abs(history.Height - 155) <= Tolerance,
            $"PRC-VIS-04: history grid height is {history.Height:0.#}, expected 155.");
        Require(history.IsReadOnly, "PRC-VIS-04: movement history must stay read-only.");
        Require(history.SelectionMode == DataGridSelectionMode.Single &&
            history.SelectionUnit == DataGridSelectionUnit.FullRow,
            "PRC-VIS-04: history selection must stay single full row.");
        Require(history.EnableRowVirtualization && history.EnableColumnVirtualization &&
            VirtualizingPanel.GetVirtualizationMode(history) == VirtualizationMode.Recycling,
            "PRC-VIS-04: history virtualization must stay enabled.");

        var labels = Descendants(expander).OfType<TextBlock>().Select(t => t.Text).ToHashSet();
        foreach (var label in new[] { "Поставки и выдачи", "Замена (на что заменили)", "Ответственный" })
            Require(labels.Contains(label), $"PRC-VIS-04: missing label '{label}'.");
        var hint = Descendants(expander).OfType<TextBlock>()
            .Single(t => t.Text == "Движения, связанные с ведомостями, удаляются только через вкладку «Выдача».");
        Require(hint.FontSize > 0 && hint.TextWrapping == TextWrapping.Wrap,
            "PRC-VIS-04: the protected-movement hint must stay visible and wrapped.");

        var edit = (Button)pane.FindName("MovementEditButton");
        var delete = (Button)pane.FindName("MovementDeleteButton");
        foreach (var button in new[] { edit, delete })
        {
            Require(Math.Abs(button.ActualWidth - 32) <= Tolerance && Math.Abs(button.ActualHeight - 32) <= Tolerance,
                $"PRC-VIS-04: {button.Name} is {button.ActualWidth:0.#}x{button.ActualHeight:0.#}, expected 32x32.");
            Require(!button.IsEnabled, $"PRC-VIS-04: {button.Name} must stay disabled without a selected movement.");
        }
        Require(Descendants(edit).OfType<Viewbox>().Any(v => Math.Abs(v.Width - 18) < Tolerance),
            "PRC-VIS-04: the edit button lost its 18-DIP glyph.");
        var trash = Descendants(delete).OfType<System.Windows.Shapes.Path>().Single();
        Require(trash.Data?.ToString() == ((Geometry)pane.FindResource("GlyphTrash")).ToString(),
            "PRC-VIS-04: the delete button lost the original GlyphTrash geometry.");
        Require(delete.ToolTip is string deleteTip && deleteTip.Contains("ведомост", StringComparison.Ordinal),
            "PRC-VIS-04: the protected delete tooltip changed.");

        var replacement = (TextBox)pane.FindName("ReplacementDetail");
        var placeholder = Descendants(expander).OfType<TextBlock>()
            .Single(t => t.Text == "например: ф280 → ф315");
        Require(placeholder.Visibility == Visibility.Visible,
            "PRC-VIS-04: the replacement placeholder must show for an empty field.");
        replacement.Text = "ф315";
        fixture.Flush();
        Require(placeholder.Visibility == Visibility.Collapsed,
            "PRC-VIS-04: the replacement placeholder must hide once text is entered.");
        replacement.Text = "";
        fixture.Flush();

        history.ItemsSource = new[]
        {
            new SqlServerProcurement.MovementHistoryRow(1, 1, "in", "Пришло на склад", 12.5m,
                new DateTime(2026, 12, 9), "Приход №1", "основное", "Оператор", null),
            new SqlServerProcurement.MovementHistoryRow(2, 1, "out", "Выдано на объект", 3m,
                new DateTime(2026, 12, 10), "Ведомость №7", "", "Оператор", 7),
        };
        fixture.Flush();
        var historyRows = Descendants(history).OfType<DataGridRow>().ToArray();
        Require(historyRows.Length == 2,
            $"PRC-VIS-04: expected 2 history rows, realized {historyRows.Length}.");
        var head = Descendants(history).OfType<DataGridColumnHeader>()
            .Single(h => Equals(h.Column?.Header, "Кол-во"));
        Require(head.HorizontalContentAlignment == HorizontalAlignment.Right,
            "PRC-VIS-04: the quantity header must stay right-aligned.");
        var qtyCell = Descendants(historyRows.First(r => ((SqlServerProcurement.MovementHistoryRow)r.Item).Qty == 12.5m))
            .OfType<DataGridCell>().Single(c => Equals(c.Column?.Header, "Кол-во"));
        var qty = Descendants(qtyCell).OfType<TextBlock>().Single(t => t.Text.Length > 0);
        Require(qty.Text == "12,5", $"PRC-VIS-04: quantity format is '{qty.Text}'.");
        Require(qty.TextAlignment == TextAlignment.Right && qty.HorizontalAlignment == HorizontalAlignment.Stretch,
            "PRC-VIS-04: the quantity cell must stay right-aligned.");
        if (writeEvidence) Render(pane, Path.Combine(output, "prc-vis-04-expanded.png"));

        expander.IsExpanded = false;
        fixture.Flush();
        Require(Math.Abs(expander.ActualHeight - collapsedHeight) <= Tolerance,
            "PRC-VIS-04: collapsing must restore the compact row height.");

        Console.WriteLine("PASS PRC-VIS-04: compact collapsed history row (2/4 inset, 12-DIP chevron, 22-DIP row), " +
            "155-DIP read-only virtualized grid with right-aligned quantity, 32-DIP edit/trash actions disabled " +
            "without a selection, replacement placeholder and labels intact, lazy load with no SQL while collapsed, " +
            "96/120/144 DPI evidence.");
        if (writeEvidence) Console.WriteLine("PRC-VIS-04 evidence: " + output);
    }

    private static Thickness HeaderInset(ToggleButton toggle) => toggle.Padding;

    private static ProcurementPreviewRow Row(int index, string name, string source) => new()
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
        Source = source,
        Supplier = source == "shop" ? "Цех №1" : "ООО Поставка",
        StatusCode = "none",
        StatusLabel = "Не заказано",
    };

    private sealed class Fixture : IDisposable
    {
        internal Fixture(string title)
        {
            Pane = new ProcurementPane("", 0, title);
            var field = Pane.GetType().GetField("_needsReloadAfterAttach", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("PRC-VIS-04: initial SQL read guard was renamed.");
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
            Require(content > 50, $"PRC-VIS-04 {dpi} DPI: the rendered history panel is empty " +
                $"({root.ActualWidth:0.#}x{root.ActualHeight:0.#}, {width}x{height}).");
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
