using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Demo;
using GmcSmeta.Core.Domain;
using static CostTabToolbarChecks;

internal static class EstimateFooterDesignChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(string output, string database, Action<EstimateView, string>? gridCheck = null, int[]? documentIds = null)
    {
        Require(DemoMode.Active && Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1",
            "Use the isolated desktop and bound demo profile.");
        Directory.CreateDirectory(output);
        var connection = DemoMode.CreateConnectionString(database);
        string Revision()
        {
            using var sql = SqlServerDatabase.Open(connection);
            return SqlServerDatabase.Revision(sql);
        }
        var revision = Revision();
        var window = new MainWindow { Width = 1920, Height = 1010, ShowInTaskbar = false, WindowState = WindowState.Normal };
        try
        {
            window.InitializeWorkspaceNavigation();
            window.Show();
            var startup = window.InitializeWorkspaceAsync(offerRetry: false);
            Program.PumpUntil(() => startup.IsCompleted, "demo startup");
            Require(startup.GetAwaiter().GetResult(), "Demo startup failed");
            var workspace = Named<ContentControl>(window, "PageHost");
            foreach (var id in documentIds ?? (gridCheck is null ? new[] { 2, 5, 6 } : new[] { 2 }))
            {
                window.RetentionOpen(id);
                Program.PumpUntil(() => workspace.Content is EstimateView page && page.IsLoaded && page.IsEnabled &&
                    !page.CacheReadOrWriteInProgress && ReadSnapshot(page)?.ContractId == id, $"load demo estimate {id}");
                var view = (EstimateView)workspace.Content;
                var snapshot = ReadSnapshot(view)!;
                try
                {
                    if (gridCheck is not null)
                        gridCheck(view, output);
                    else if (id == 2) CheckScenarios(window, view, snapshot, output);
                    else
                    {
                        Apply(view, snapshot);
                        CheckToggle(view, output, $"demo-{id}");
                    }
                }
                finally { Apply(view, snapshot); }
            }
        }
        finally { window.Close(); }
        Require(Revision() == revision, "Footer acceptance changed the demo database");
        Console.WriteLine("PASS demo database revision unchanged.");
    }

    private static EstimateDocument? ReadSnapshot(EstimateView view) =>
        (EstimateDocument?)typeof(EstimateView).GetField("_estimate", Instance)!.GetValue(view);

    private static void Apply(EstimateView view, EstimateDocument snapshot)
    {
        typeof(EstimateView).GetMethod("PublishEstimateMoney", Instance)!.Invoke(view, [snapshot]);
        typeof(EstimateView).GetMethod("SetSmrControls", Instance)!.Invoke(view, [snapshot]);
        view.UpdateLayout();
    }

    private static void CheckScenarios(Window window, EstimateView view, EstimateDocument snapshot, string output)
    {
        const decimal totalAmount = 1061164m;
        var vat = decimal.Round(totalAmount * 22 / 122, 2);
        var standard = snapshot with
        {
            VatTop = false, VatRate = 22, Locked = false, SmrMode = "sum", MoneyFromStages = false,
            Statistics = new EstimateStatistics(650000, 409414, 0),
            Totals = snapshot.Totals with
            {
                Materials = 650000, Smr = 409414, Transport = 1200, Pnr = 550, VatRate = 22,
                Total = totalAmount, Net = totalAmount - vat, Vat = vat, DiscountPercent = 0
            }
        };
        var pnr = Named<FrameworkElement>(view, "PnrCard");
        var transport = Named<FrameworkElement>(view, "TransportCard");
        var total = Named<Border>(view, "TotalCard");
        var money = new[] { "SmrEdit", "TransportEdit", "PnrEdit" }.Select(name => Named<TextBox>(view, name)).ToArray();
        foreach (var (name, data, pnrVisible) in new[]
        {
            ("amount", standard, true),
            ("zero-expenses", standard with { Totals = standard.Totals with { Pnr = 0, Transport = 0 } }, false),
            ("position-zero", standard with { SmrMode = "pos", Totals = standard.Totals with { Pnr = 0 } }, true),
            ("signed", standard with { Locked = true }, true),
            ("stage-money", standard with { MoneyFromStages = true }, true),
            ("remainder", standard with { Locked = true, Totals = standard.Totals with { Pnr = 0, Transport = 0 } }, false),
            ("vat-on-top", standard with { VatTop = true }, true),
            ("discount", standard with { Totals = standard.Totals with { DiscountPercent = 5, DiscountAmount = 1000 } }, true),
        })
        {
            Apply(view, data);
            EnsureExpanded(view);
            Require(transport.IsVisible && pnr.IsVisible == pnrVisible && total.IsVisible, $"Expense card visibility: {name}");
            foreach (var editor in money.Where(e => e.IsVisible))
            {
                Require(editor.FontSize == 16 && editor.FontWeight == FontWeights.SemiBold &&
                    editor.TextAlignment == TextAlignment.Right && editor.Padding == new Thickness(6, 1, 6, 1),
                    "Money input style: " + editor.Name);
                Require(Math.Abs(editor.ActualHeight - 29) <= 1, $"{editor.Name}: Qt money editor is 29 DIP; WPF {editor.ActualHeight} DIP");
            }
            if (name == "amount")
            {
                Require(money[0].Text.Replace('\u00A0', ' ').Replace('\u202F', ' ') == "409 414,00", "SMR format/value");
                CheckCards(view, visibleCount: 4, columns: 4);
                var combo = Named<ComboBox>(view, "SmrModeCombo");
                Require(combo.ActualHeight is >= 28 and <= 34, $"Mode selector height {combo.ActualHeight}");
                PairedDumpWriter.Write(output, "wpf-footer.json", new
                {
                    dpi = VisualTreeHelper.GetDpi(view).PixelsPerInchX,
                    editorHeights = money.Select(e => e.ActualHeight).ToArray(),
                    comboHeight = combo.ActualHeight
                });
            }
            if (name is "signed" or "remainder") Require(money.All(e => e.IsReadOnly), "Signed amounts are read-only");
            if (name == "stage-money") Require(money[0].IsReadOnly && money[1].IsReadOnly, "Stage-derived amounts are read-only");
            CheckToggle(view, output, name);
        }
        Apply(view, standard);
        foreach (var width in new[] { 1366d, 1920d })
        {
            window.Width = width;
            window.UpdateLayout();
            CheckToggle(view, output, $"width-{width}");
        }
    }

    private static void EnsureExpanded(EstimateView view)
    {
        var cards = Named<EstimateTotalsCardsPanel>(view, "TotalsCards");
        if (!cards.IsVisible)
        {
            Click(Named<Button>(view, "ToggleTotalsButton"));
            view.UpdateLayout();
        }
        Require(cards.IsVisible, "Totals cards are unavailable");
    }

    private static void CheckToggle(EstimateView view, string output, string name)
    {
        EnsureExpanded(view);
        var footer = Named<DockPanel>(view, "TotalsFooterPanel");
        var toggle = Named<Button>(view, "ToggleTotalsButton");
        var panel = Named<EstimateTotalsCardsPanel>(view, "TotalsCards");
        var grid = Named<DataGrid>(view, "EstimateGrid");
        var summary = Named<TextBlock>(view, "TotalsSummary");
        var before = grid.ActualHeight;
        var expandedHeight = footer.ActualHeight;
        var cardBounds = Bounds(panel, footer);
        var toggleBounds = Bounds(toggle, footer);
        Require(DockPanel.GetDock(toggle) == Dock.Right && Math.Abs(toggleBounds.Top - cardBounds.Top) <= 1 &&
            toggleBounds.Left - cardBounds.Right >= 9 && toggleBounds.Right <= footer.ActualWidth + 1,
            "The toggle must share the first row and remain outside the cards: " + name);
        CheckToggleLabel(toggle, "Скрыть итоги", "ArrowDown");
        Capture(footer, output, name + "-expanded", view.Background, footer);
        Click(toggle);
        view.UpdateLayout();
        CheckToggleLabel(toggle, "Показать итоги", "ArrowUp");
        Console.WriteLine($"{name}: footer {expandedHeight:F0} -> {footer.ActualHeight:F0}, table {before:F0} -> {grid.ActualHeight:F0} DIP.");
        Require(summary.IsVisible && !panel.IsVisible && footer.ActualHeight < expandedHeight &&
            grid.ActualHeight >= before + expandedHeight - footer.ActualHeight - 1,
            "Collapsing the cards must release working height to the estimate grid");
        Capture(footer, output, name + "-collapsed", view.Background, summary, toggle);
        Click(toggle);
        view.UpdateLayout();
        Require(Math.Abs(grid.ActualHeight - before) <= 1 && panel.IsVisible && !summary.IsVisible,
            "Expansion must restore the original layout");
    }

    private static void CheckToggleLabel(Button toggle, string caption, string glyph)
    {
        Require(Equals(toggle.Content, caption) && AutomationProperties.GetName(toggle) == caption &&
            toggle.IsTabStop && toggle.ToolTip is string, "Toggle caption or accessible name: " + caption);
        EstimateToolbarDesignChecks.CheckGlyph(toggle, glyph);
    }

    private static void CheckCards(EstimateView view, int visibleCount, int columns)
    {
        var panel = Named<EstimateTotalsCardsPanel>(view, "TotalsCards");
        var cards = panel.Children.OfType<Border>().Where(card => card.IsVisible).ToArray();
        Require(cards.Length == visibleCount, "Unexpected number of cards");
        var first = Bounds(cards[0], panel);
        for (var index = 0; index < cards.Length; index++)
        {
            var card = cards[index];
            var slot = Bounds(card, panel);
            Require(Math.Abs(slot.Width - first.Width) <= 1 &&
                Math.Abs(slot.Left - (index % columns) * (first.Width + 10)) <= 2 &&
                card.Padding == new Thickness(16, 11, 16, 11),
                "Card widths, gap or padding differ: " + card.Name);
            var contents = Bounds((FrameworkElement)card.Child, card);
            Require(Math.Abs(contents.Left - card.Padding.Left - card.BorderThickness.Left) <= 1 &&
                Math.Abs(contents.Top - card.Padding.Top - card.BorderThickness.Top) <= 1,
                "Nested content has additional insets: " + card.Name);
        }
        Require(Math.Abs(Bounds(cards[^1], panel).Right - panel.ActualWidth) <= 1, "Trailing card has an extra gap");
    }

    private static void Capture(FrameworkElement footer, string output, string name, Brush background,
        params FrameworkElement[] parts)
    {
        var scene = new DrawingVisual();
        using (var context = scene.RenderOpen())
        {
            context.DrawRectangle(background, null, new Rect(footer.RenderSize));
            // Exclude the collapsed cards' previously rendered bounds, which a
            // VisualBrush of the entire footer can retain for this capture.
            foreach (var part in parts)
            {
                var bounds = part == footer ? new Rect(footer.RenderSize) : Bounds(part, footer);
                var brush = new VisualBrush(part) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Center };
                context.DrawRectangle(brush, null, bounds);
            }
        }
        foreach (var dpi in new[] { 96, 120, 144 })
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(footer.ActualWidth * dpi / 96d),
                (int)Math.Ceiling(footer.ActualHeight * dpi / 96d), dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(scene);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, $"{name}-{dpi}.png"));
            encoder.Save(stream);
        }
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));
}
