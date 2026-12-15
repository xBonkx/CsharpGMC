using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;

/// <summary>
/// PRC-VIS-05 acceptance: the supplier cell shows the original 14-DIP settings
/// glyph in #A21CAF only for <c>shop</c> rows with the workshop tooltip, the
/// selection counter is muted until a selection and then #1E40AF/SemiBold with
/// the Ctrl/Shift hint, an empty footer collapses without reserving space, and
/// supplier editing still uses the existing OneWay template/readback. Measured
/// on the compiled pane without SQL; 96/120/144 DPI renders are written.
/// </summary>
internal static class ProcurementShopSelectionChecks
{
    private const double Tolerance = 0.6;
    private static readonly Color Accent = Color.FromRgb(0x1E, 0x40, 0xAF);
    private static readonly Color ShopStroke = Color.FromRgb(0xA2, 0x1C, 0xAF);

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "prc_vis_05"));
        if (writeEvidence) Directory.CreateDirectory(output);

        using var fixture = new Fixture("PRC-VIS-05");
        var pane = fixture.Pane;
        var grid = (DataGrid)pane.FindName("BuyGrid");
        var rows = new[]
        {
            Row(0, "Покупная позиция", "buy", "ООО Поставка"),
            Row(1, "Изготовление 1", "shop", "Цех №1"),
            Row(2, "Изготовление 2", "shop", ""),
        };
        grid.ItemsSource = rows;
        fixture.Show();

        var supplierColumn = (DataGridTemplateColumn)grid.Columns.Single(c => Equals(c.Header, "Поставщик"));
        var realized = Descendants(grid).OfType<DataGridRow>()
            .Where(r => r.Item is ProcurementPreviewRow).ToArray();
        Require(realized.Length == rows.Length,
            $"PRC-VIS-05: expected {rows.Length} rows, realized {realized.Length}.");

        var buyCell = SupplierCell(realized.Single(r => ReferenceEquals(r.Item, rows[0])), supplierColumn);
        var shopCell = SupplierCell(realized.Single(r => ReferenceEquals(r.Item, rows[1])), supplierColumn);
        var emptyShopCell = SupplierCell(realized.Single(r => ReferenceEquals(r.Item, rows[2])), supplierColumn);

        AssertShopGlyph(buyCell, visible: false, rows[0]);
        AssertShopGlyph(shopCell, visible: true, rows[1]);
        AssertShopGlyph(emptyShopCell, visible: true, rows[2]);

        var shopText = Descendants(shopCell).OfType<TextBlock>().Single();
        Require(shopText.Text == "Цех №1", $"PRC-VIS-05: shop supplier text is '{shopText.Text}'.");
        Require(Equals(SupplierHost(shopCell).ToolTip, "Цех №1\nИзготовление в нашем цеху"),
            $"PRC-VIS-05: shop tooltip is '{SupplierHost(shopCell).ToolTip}'.");
        Require(Equals(SupplierHost(emptyShopCell).ToolTip, "Изготовление в нашем цеху"),
            "PRC-VIS-05: an empty shop supplier must still explain the workshop source.");
        Require(Equals(SupplierHost(buyCell).ToolTip, "ООО Поставка"),
            "PRC-VIS-05: a bought supplier must keep the plain tooltip.");

        var editor = (TextBox)supplierColumn.CellEditingTemplate.LoadContent();
        var binding = BindingOperations.GetBinding(editor, TextBox.TextProperty);
        Require(binding is { Mode: BindingMode.OneWay } && binding.Path?.Path == "Supplier",
            "PRC-VIS-05: supplier editing must stay a OneWay Supplier binding through the existing save path.");

        var counter = (TextBlock)pane.FindName("ProcurementSelectionText");
        Require(counter.Text == "Выделите строки →", $"PRC-VIS-05: initial counter is '{counter.Text}'.");
        Require(counter.Tag is null && counter.FontWeight == FontWeights.Normal,
            "PRC-VIS-05: the idle counter must stay muted and normal weight.");
        Require(ColorOf(counter.Foreground) != Accent,
            "PRC-VIS-05: the idle counter must not use the active accent.");
        Require(counter.ToolTip is string hint && hint.Contains("Ctrl", StringComparison.Ordinal) &&
            hint.Contains("Shift", StringComparison.Ordinal),
            "PRC-VIS-05: the selection hint must keep the Ctrl/Shift wording.");

        var nameColumn = grid.Columns.Single(c => Equals(c.Header, "Наименование"));
        grid.SelectedCells.Add(new DataGridCellInfo(rows[0], nameColumn));
        fixture.Flush();
        Require(counter.Text == "Выделено: 1 →", $"PRC-VIS-05: single selection counter is '{counter.Text}'.");
        Require(counter.Tag as string == "selected",
            "PRC-VIS-05: the active counter must switch its Tag.");
        Require(counter.FontWeight == FontWeights.SemiBold && ColorOf(counter.Foreground) == Accent,
            "PRC-VIS-05: the active counter must be #1E40AF SemiBold.");
        Require(((Expander)pane.FindName("MovementHistoryExpander")).Header as string == "Движение и замена: Покупная позиция",
            "PRC-VIS-05: a single selection must retarget the history header.");
        Require(!((Button)pane.FindName("ProcurementSupplierButton")).IsEnabled &&
            !((Button)pane.FindName("ProcurementStatusButton")).IsEnabled,
            "PRC-VIS-05: selection-only actions must stay disabled without a write snapshot.");

        grid.SelectedCells.Add(new DataGridCellInfo(rows[1], nameColumn));
        fixture.Flush();
        Require(counter.Text == "Выделено: 2 →", $"PRC-VIS-05: multi selection counter is '{counter.Text}'.");
        if (writeEvidence) Render(pane, Path.Combine(output, "prc-vis-05-selection.png"));

        grid.SelectedCells.Clear();
        fixture.Flush();
        Require(counter.Text == "Выделите строки →" && counter.Tag is null &&
            counter.FontWeight == FontWeights.Normal,
            "PRC-VIS-05: clearing the selection must restore the muted counter.");

        AssertRefreshSelection(fixture, grid, rows, nameColumn, counter);

        var footer = (TextBlock)pane.FindName("FooterText");
        Require(footer.Text == "", $"PRC-VIS-05: footer should start empty, was '{footer.Text}'.");
        Require(footer.Visibility == Visibility.Collapsed && footer.ActualHeight <= Tolerance,
            $"PRC-VIS-05: an empty footer still reserves {footer.ActualHeight:0.#} DIP.");
        footer.Text = "Проверка нижней строки";
        fixture.Flush();
        Require(footer.Visibility == Visibility.Visible && footer.ActualHeight > 0,
            "PRC-VIS-05: a filled footer must become visible.");
        Require(footer.TextWrapping == TextWrapping.Wrap &&
            Math.Abs(footer.Margin.Left - 2) <= Tolerance,
            "PRC-VIS-05: footer wrap/inset changed.");
        if (writeEvidence) Render(pane, Path.Combine(output, "prc-vis-05-footer.png"));
        footer.Text = "";
        fixture.Flush();

        Console.WriteLine("PASS PRC-VIS-05: shop-only 14-DIP #A21CAF settings glyph with workshop tooltip, " +
            "bought rows keep the plain supplier, selection counter switches to #1E40AF SemiBold with Ctrl/Shift " +
            "hint, empty footer reserves no space, OneWay supplier edit preserved; 96/120/144 DPI evidence.");
        if (writeEvidence) Console.WriteLine("PRC-VIS-05 evidence: " + output);
    }

    // Exercise both the normal sparse replacement and a synchronous nested
    // authoritative rebind with the same physical IDs but a different selection.
    // No SQL or test database is needed for either path.
    private static void AssertRefreshSelection(Fixture fixture, DataGrid grid,
        ProcurementPreviewRow[] rows, DataGridColumn column, TextBlock counter)
    {
        var pane = fixture.Pane;
        var apply = typeof(ProcurementPane).GetMethod("ApplyBuyDisplay", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("PRC-VIS-05: procurement display publisher was renamed.");
        var publish = typeof(ProcurementPane).GetMethod("PublishBuyDisplayChange", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("PRC-VIS-05: procurement restore owner was renamed.");
        void Apply(List<ProcurementPreviewRow> display) => apply.Invoke(pane, new object[] { display, false });
        void Select(ProcurementPreviewRow row)
        {
            var cell = new DataGridCellInfo(row, column);
            grid.CurrentCell = cell;
            grid.SelectedCells.Clear();
            grid.SelectedCells.Add(cell);
        }
        bool IsSelected(ProcurementPreviewRow row) =>
            grid.SelectedCells.Count == 1 && ReferenceEquals(grid.SelectedCells[0].Item, row) &&
            ReferenceEquals(grid.SelectedCells[0].Column, column) &&
            ReferenceEquals(grid.CurrentCell.Item, row) && ReferenceEquals(grid.CurrentCell.Column, column);

        Apply(rows.ToList());
        fixture.Flush();
        Select(rows[0]);
        var replacement = Row(0, "Обновлённая позиция", "buy", "ООО Поставка");
        Apply(new List<ProcurementPreviewRow> { replacement, rows[1], rows[2] });
        fixture.Flush();
        Require(IsSelected(replacement),
            "PRC-VIS-05: sparse refresh did not preserve the exact selected cell and anchor on the new row.");

        var oldView = (ListCollectionView)grid.ItemsSource;
        // A nested refresh replaces the view while the outer publication is
        // inside its synchronous event. Its new selection must win, even when
        // the earlier physical ID is still present in the new view.
        Action nested = () =>
        {
            Apply(new List<ProcurementPreviewRow> { rows[1], replacement, rows[2] });
            Select(rows[1]);
        };
        publish.Invoke(pane, new object[] { oldView, nested });
        fixture.Flush();
        Require(!ReferenceEquals(grid.ItemsSource, oldView) && IsSelected(rows[1]) &&
            counter.Text == "Выделено: 1 →",
            "PRC-VIS-05: a stale outer refresh restored its previous selection over a newer view.");
        grid.SelectedCells.Clear();
        fixture.Flush();
    }

    private static void AssertShopGlyph(DataGridCell cell, bool visible, ProcurementPreviewRow row)
    {
        var glyph = Descendants(cell).OfType<Viewbox>().Single();
        Require(glyph.Visibility == (visible ? Visibility.Visible : Visibility.Collapsed),
            $"PRC-VIS-05: glyph visibility for source '{row.Source}' is {glyph.Visibility}.");
        if (!visible)
        {
            Require(glyph.ActualWidth <= Tolerance && glyph.ActualHeight <= Tolerance,
                "PRC-VIS-05: a bought row still reserves the workshop glyph slot.");
            return;
        }
        Require(Math.Abs(glyph.Width - 14) <= Tolerance && Math.Abs(glyph.Height - 14) <= Tolerance,
            $"PRC-VIS-05: shop glyph is {glyph.Width:0.#}x{glyph.Height:0.#}, expected 14x14.");
        var path = Descendants(glyph).OfType<System.Windows.Shapes.Path>().Single();
        Require(path.Data?.ToString() == ((Geometry)cell.FindResource("GlyphSettings")).ToString(),
            "PRC-VIS-05: shop glyph is not the original GlyphSettings geometry.");
        Require(ColorOf(path.Stroke) == ShopStroke,
            $"PRC-VIS-05: shop glyph stroke is {ColorOf(path.Stroke)}, expected #A21CAF.");
        Require(glyph.Margin.Right >= 4 - Tolerance,
            "PRC-VIS-05: the shop glyph lost its 4-DIP gap to the supplier name.");
    }

    private static DataGridCell SupplierCell(DataGridRow row, DataGridColumn column) =>
        Descendants(row).OfType<DataGridCell>().Single(c => ReferenceEquals(c.Column, column));

    private static DockPanel SupplierHost(DataGridCell cell) =>
        Descendants(cell).OfType<DockPanel>().Single();

    private static ProcurementPreviewRow Row(int index, string name, string source, string supplier) => new()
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
        Supplier = supplier,
        StatusCode = "none",
        StatusLabel = "Не заказано",
    };

    private sealed class Fixture : IDisposable
    {
        internal Fixture(string title)
        {
            Pane = new ProcurementPane("", 0, title);
            var field = Pane.GetType().GetField("_needsReloadAfterAttach", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("PRC-VIS-05: initial SQL read guard was renamed.");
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

    private static Color ColorOf(Brush? brush) => (brush as SolidColorBrush)?.Color
        ?? throw new InvalidOperationException("PRC-VIS-05: expected a solid brush.");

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
            Require(content > 50, $"PRC-VIS-05 {dpi} DPI: the rendered pane is empty.");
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
