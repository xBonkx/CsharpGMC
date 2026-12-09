using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

/// <summary>
/// SHIP-VIS-01/02/03 acceptance on the compiled ShipmentsPane without SQL:
/// the 190-DIP search with loupe/clear/placeholder and the exact edit/check/x
/// action glyphs, the four-step bar (blue now, green ✓ done, muted pending,
/// authoritative fix/export transitions), and the shipment cards (title/date,
/// recipient warning, original Ok/Warn colours, count declension, tooltip,
/// selection). 96/120/144 DPI renders are written as evidence.
/// </summary>
internal static class ShipmentDesignChecks
{
    private const double Tolerance = 0.6;
    private static readonly Color Accent = Color.FromRgb(0x1E, 0x40, 0xAF);
    private static readonly Color Green = Color.FromRgb(0x15, 0x80, 0x3D);
    private static readonly Color Warn = Color.FromRgb(0xB4, 0x53, 0x09);

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "ship_vis"));
        if (writeEvidence) Directory.CreateDirectory(output);

        using var fixture = new Fixture("SHIP-VIS");
        var pane = fixture.Pane;
        fixture.Show();
        AuditSearch(pane, fixture, output, writeEvidence);
        AuditSteps(pane, fixture, output, writeEvidence);
        AuditCards(pane, fixture, output, writeEvidence);

        Console.WriteLine("PASS SHIP-VIS-01: 190-DIP adaptive icon search (shared 34-DIP style, no local height) " +
            "with GlyphSearch loupe, 'Найти…' placeholder, 26-DIP IconOnlyX clear and the original " +
            "edit/check/x action glyphs/tooltips in place, including a narrow 900-DIP window.");
        Console.WriteLine("PASS SHIP-VIS-02: four-step bar uses blue for the current step, green ✓ for done " +
            "steps and muted for pending, follows the authoritative fixed state and a successful export, " +
            "and collapses for an empty screen.");
        Console.WriteLine("PASS SHIP-VIS-03: shipment cards keep title/date wrap and full tooltip/accessible " +
            "name, warning colour for a missing recipient, original Ok/Warn pill colours, count declension, " +
            "selection background; 96/120/144 DPI evidence.");
        if (writeEvidence) Console.WriteLine("SHIP-VIS evidence: " + output);
    }

    private static void AuditSearch(ShipmentsPane pane, Fixture fixture, string output, bool writeEvidence)
    {
        var search = (TextBox)pane.FindName("RowSearch");
        var host = (Grid)search.Parent;
        Require(Math.Abs(host.Width - 190) <= Tolerance,
            $"SHIP-VIS-01: search host width is {host.Width:0.#}, expected 190.");
        Require(ReferenceEquals(search.ReadLocalValue(FrameworkElement.HeightProperty), DependencyProperty.UnsetValue),
            "SHIP-VIS-01: the search height must stay adaptive; the fixed 32-DIP field was replaced in ae5e1734.");
        Require(ReferenceEquals(search.ReadLocalValue(Control.PaddingProperty), DependencyProperty.UnsetValue),
            "SHIP-VIS-01: the search padding must come from the shared icon-search style.");
        Require(search.ActualHeight >= 32 - Tolerance && search.ActualHeight <= 44,
            $"SHIP-VIS-01: adaptive search height is {search.ActualHeight:0.#}, outside the 32-44 DIP field range.");

        var loupe = Descendants(host).OfType<Viewbox>().Single();
        var loupePath = Descendants(loupe).OfType<System.Windows.Shapes.Path>().Single();
        Require(ReferenceEquals(loupePath.Data, pane.FindResource("GlyphSearch")),
            "SHIP-VIS-01: the search loupe is not the original GlyphSearch geometry.");
        Require(ColorOf(loupePath.Stroke) == Color.FromRgb(0x94, 0xA3, 0xB8),
            $"SHIP-VIS-01: loupe stroke is {ColorOf(loupePath.Stroke)}, expected #94A3B8.");
        var placeholder = Descendants(host).OfType<TextBlock>().Single(t => t.Text == "Найти…");
        Require(placeholder.Visibility == Visibility.Visible,
            "SHIP-VIS-01: the empty-search placeholder must be visible.");
        var clear = Descendants(host).OfType<Button>().Single();
        Require(clear.Visibility == Visibility.Collapsed,
            "SHIP-VIS-01: the clear button must be hidden while the search is empty.");
        Require(ReferenceEquals(clear.ContentTemplate, pane.FindResource("IconOnlyX")),
            "SHIP-VIS-01: the clear button lost the original IconOnlyX glyph.");
        Require(Math.Abs(clear.Width - 26) <= Tolerance && Math.Abs(clear.Height - 26) <= Tolerance,
            $"SHIP-VIS-01: the clear button is {clear.Width:0.#}x{clear.Height:0.#}, expected 26x26.");

        search.Text = "ф315";
        fixture.Flush();
        Require(search.Text == "ф315" && placeholder.Visibility == Visibility.Collapsed,
            "SHIP-VIS-01: typing must hide the placeholder.");
        Require(clear.Visibility == Visibility.Visible,
            "SHIP-VIS-01: typing must reveal the clear button.");
        clear.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        fixture.Flush();
        Require(search.Text == "", $"SHIP-VIS-01: clear left '{search.Text}' in the search box.");
        Require(placeholder.Visibility == Visibility.Visible && clear.Visibility == Visibility.Collapsed,
            "SHIP-VIS-01: clearing must restore the placeholder and hide the clear button.");

        var actions = new (string Name, string Content, string Template)[]
        {
            ("DeleteShipmentButton", "Ещё", "IconLabelMore"),
            ("EditFixedButton", "Изменить", "IconLabelEdit"),
            ("FinishFixedButton", "Готово", "IconLabelCheck"),
            ("StockRowsButton", "Отметить всё, что на складе", "IconLabelCheck"),
            ("AddRowsButton", "Весь остаток", "IconLabelUpload"),
            ("RemoveRowsButton", "Убрать из ведомости", "IconLabelX"),
        };
        // The edit/finish pair is collapsed until a fixed shipment is edited; show
        // it here so its glyph and narrow-window placement can be measured too.
        var edit = (Button)pane.FindName("EditFixedButton");
        var finish = (Button)pane.FindName("FinishFixedButton");
        edit.Visibility = finish.Visibility = Visibility.Visible;
        fixture.Flush();
        foreach (var (name, content, template) in actions)
        {
            var button = (Button)pane.FindName(name);
            Require(Equals(button.Content, content), $"SHIP-VIS-01: {name} caption changed to '{button.Content}'.");
            Require(ReferenceEquals(button.ContentTemplate, pane.FindResource(template)),
                $"SHIP-VIS-01: {name} lost the original {template} glyph.");
            Require(button.ActualWidth > 0, $"SHIP-VIS-01: {name} collapsed at the current width.");
        }
        Require(((Button)pane.FindName("StockRowsButton")).ToolTip is string stockTip &&
            stockTip.Contains("остатка", StringComparison.Ordinal),
            "SHIP-VIS-01: the stock action tooltip changed.");
        Require(((Button)pane.FindName("AddRowsButton")).ToolTip is string restTip &&
            restTip.Contains("остаток", StringComparison.Ordinal),
            "SHIP-VIS-01: the rest action tooltip changed.");

        fixture.Window.Width = 900;
        fixture.Flush();
        requireNarrow(pane, "SHIP-VIS-01");
        edit.Visibility = finish.Visibility = Visibility.Collapsed;
        fixture.Flush();
        if (writeEvidence) Render(pane, Path.Combine(output, "ship-vis-01-search.png"));
        fixture.Window.Width = 1366;
        fixture.Flush();

        static void requireNarrow(ShipmentsPane pane, string id)
        {
            foreach (var name in new[] { "DeleteShipmentButton", "EditFixedButton", "FinishFixedButton",
                "StockRowsButton", "AddRowsButton", "RemoveRowsButton" })
            {
                var button = (Button)pane.FindName(name);
                var origin = button.TransformToAncestor(pane).Transform(new Point(0, 0));
                Require(button.ActualWidth > 0 && origin.X + button.ActualWidth <= pane.ActualWidth + Tolerance,
                    $"{id}: {name} is clipped in the narrow 900-DIP window.");
            }
        }
    }

    private static void AuditSteps(ShipmentsPane pane, Fixture fixture, string output, bool writeEvidence)
    {
        var update = typeof(ShipmentsPane).GetMethod("UpdateShipmentSteps", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("SHIP-VIS-02: step updater was renamed.");
        var exported = (HashSet<long>)typeof(ShipmentsPane)
            .GetField("_exportedShipments", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(pane)!;
        var bar = (Border)pane.FindName("ShipmentStepsBar");
        var steps = new[]
        {
            (ContentControl)pane.FindName("ShipmentStepPositions"),
            (ContentControl)pane.FindName("ShipmentStepRecipient"),
            (ContentControl)pane.FindName("ShipmentStepExport"),
            (ContentControl)pane.FindName("ShipmentStepIssue"),
        };

        // Draft with a recipient and two lines: first two steps done, export is current.
        var draft = new SqlServerShipments.ShipmentInfo(101, "12", new DateTime(2026, 12, 9),
            "Иванов", "Петров", Fixed: false, Lines: 2, Note: "");
        update.Invoke(pane, new object?[] { draft });
        fixture.Flush();
        Require(bar.Visibility == Visibility.Visible, "SHIP-VIS-02: the step bar must show for a shipment.");
        Require(steps[0].Tag as string == "done" && steps[1].Tag as string == "done" &&
            steps[2].Tag as string == "now" && steps[3].Tag as string == "",
            $"SHIP-VIS-02: draft tags are [{Tag(steps[0])},{Tag(steps[1])},{Tag(steps[2])},{Tag(steps[3])}].");
        AssertDone(steps[0], "Отметьте, что выдаёте");
        AssertDone(steps[1], "Укажите, кому");
        AssertCurrent(steps[2], "Распечатайте", pane);
        Require(steps[2].Content as string == "3  Распечатайте",
            $"SHIP-VIS-02: current caption is '{steps[2].Content}'.");
        Require(steps[3].Content as string == "4  Выдайте на объект",
            $"SHIP-VIS-02: pending caption is '{steps[3].Content}'.");
        Require(((Button)pane.FindName("ExportExcelButton")).Tag as string == "now" &&
            ((Button)pane.FindName("ExportPdfButton")).Tag as string == "now",
            "SHIP-VIS-02: export buttons must be highlighted for the export step.");
        Require(Descendants(bar).OfType<Viewbox>().Count() == 3 &&
            Descendants(bar).OfType<Viewbox>().All(v => Math.Abs(v.Width - 12) <= Tolerance),
            "SHIP-VIS-02: expected three 12-DIP vector step separators.");
        if (writeEvidence) Render(pane, Path.Combine(output, "ship-vis-02-export.png"));

        // A successful export (not cancel/error) advances to issue.
        exported.Add(draft.Id);
        update.Invoke(pane, new object?[] { draft });
        fixture.Flush();
        Require(steps[2].Tag as string == "done" && steps[3].Tag as string == "now",
            "SHIP-VIS-02: a successful export must complete the export step.");
        AssertDone(steps[2], "Распечатайте");
        AssertCurrent(steps[3], "Выдайте на объект", pane);
        Require(((Button)pane.FindName("ExportExcelButton")).Tag as string == "",
            "SHIP-VIS-02: export buttons must stop being current after export success.");

        // The authoritative fixed statement completes every step.
        var issued = draft with { Fixed = true };
        update.Invoke(pane, new object?[] { issued });
        fixture.Flush();
        Require(steps.All(s => s.Tag as string == "done"),
            "SHIP-VIS-02: a fixed statement must mark all four steps done.");
        Require(steps[3].Content as string == "✓ Выдайте на объект",
            $"SHIP-VIS-02: fixed issue caption is '{steps[3].Content}'.");
        if (writeEvidence) Render(pane, Path.Combine(output, "ship-vis-02-fixed.png"));

        // Empty screen: no shipment selected.
        update.Invoke(pane, new object?[] { null });
        fixture.Flush();
        Require(bar.Visibility == Visibility.Collapsed,
            "SHIP-VIS-02: the step bar must collapse on an empty screen.");
        Require(((Button)pane.FindName("ExportExcelButton")).Tag as string == "" &&
            ((Button)pane.FindName("ExportPdfButton")).Tag as string == "",
            "SHIP-VIS-02: empty screen must clear the export highlight.");

        static string Tag(ContentControl control) => control.Tag as string ?? "null";
    }

    private static void AssertDone(ContentControl step, string caption)
    {
        var chrome = (Border)step.Template.FindName("StepChrome", step);
        Require(step.Tag as string == "done" && step.Content as string == "✓ " + caption,
            $"SHIP-VIS-02: done caption changed to '{step.Content}'.");
        Require(ColorOf(step.Foreground) == Green,
            $"SHIP-VIS-02: done step colour is {ColorOf(step.Foreground)}, expected #15803D.");
        Require(chrome.Background is null or SolidColorBrush { Color.A: 0 },
            "SHIP-VIS-02: a done step must not keep the current-step background.");
    }

    private static void AssertCurrent(ContentControl step, string caption, ShipmentsPane pane)
    {
        var chrome = (Border)step.Template.FindName("StepChrome", step);
        Require(step.Tag as string == "now", $"SHIP-VIS-02: current tag is '{step.Tag}'.");
        Require(step.Content is string text && text.EndsWith(caption, StringComparison.Ordinal),
            $"SHIP-VIS-02: current caption changed to '{step.Content}'.");
        Require(ColorOf(chrome.Background) == Color.FromRgb(0xE8, 0xF0, 0xFE),
            $"SHIP-VIS-02: current background is {ColorOf(chrome.Background)}, expected #E8F0FE.");
        Require(ColorOf(step.Foreground) == Accent && step.FontWeight == FontWeights.Bold,
            "SHIP-VIS-02: the current step must stay #1E40AF Bold.");
        Require(ReferenceEquals(step.Style, pane.FindResource("ShipmentStep")),
            "SHIP-VIS-02: the shared ShipmentStep style was replaced.");
    }

    private static void AuditCards(ShipmentsPane pane, Fixture fixture, string output, bool writeEvidence)
    {
        var combo = (ListBox)pane.FindName("ShipmentCombo");
        var cards = new[]
        {
            new Card("№ 12  ·  09.12.2026", "кому — не указано", false, "Готовится", 1, false,
                "Иванов", "Петров", ""),
            new Card("№ 7  ·  08.12.2026", "ООО Ромашка", true, "✓ Выдано", 5, true,
                "ООО Ромашка", "Петров", "выдана"),
        };
        var building = typeof(ShipmentsPane)
            .GetField("_building", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("SHIP-VIS-03: build guard was renamed.");
        // Replacing the item source must not start a real SQL readback.
        building.SetValue(pane, true);
        try
        {
            combo.ItemsSource = cards;
            fixture.Flush();
        }
        finally
        {
            building.SetValue(pane, false);
        }
        var containers = Descendants(combo).OfType<ListBoxItem>().ToArray();
        Require(containers.Length == cards.Length,
            $"SHIP-VIS-03: expected {cards.Length} cards, realized {containers.Length}.");
        // The stack walk visits panel children last-to-first, so map by data item.
        var ordered = cards.Select(card => containers.Single(c => ReferenceEquals(c.DataContext, card))).ToArray();

        var lineCounts = new (int Count, string Text)[]
        {
            (1, "1 позиция"), (2, "2 позиции"), (4, "4 позиции"), (5, "5 позиций"),
            (11, "11 позиций"), (21, "21 позиция"), (22, "22 позиции"), (25, "25 позиций"),
        };
        foreach (var (count, expected) in lineCounts)
            Require(ShipmentCardText.PositionCount(count) == expected,
                $"SHIP-VIS-03: count {count} is '{ShipmentCardText.PositionCount(count)}', expected '{expected}'.");

        for (var i = 0; i < cards.Length; i++)
            AssertCard(ordered[i], cards[i], pane);

        // Selecting a card is read-only here: the real readback opens SQL, so the
        // selection event is suppressed and only the visual state is measured.
        building.SetValue(pane, true);
        try
        {
            combo.SelectedIndex = 0;
            fixture.Flush();
        }
        finally
        {
            building.SetValue(pane, false);
        }
        var card = (Border)ordered[0].Template.FindName("Card", ordered[0]);
        Require(ordered[0].IsSelected,
            "SHIP-VIS-03: clicking a card must select its container.");
        Require(ColorOf(card.Background) == Color.FromRgb(0xE8, 0xF0, 0xFE) &&
            ColorOf(card.BorderBrush) == Color.FromRgb(0x25, 0x63, 0xEB),
            "SHIP-VIS-03: the selected card lost its #E8F0FE/#2563EB chrome.");
        if (writeEvidence) Render(pane, Path.Combine(output, "ship-vis-03-cards.png"));
    }

    private static void AssertCard(ListBoxItem container, Card card, ShipmentsPane pane)
    {
        Require(Equals(AutomationProperties.GetName(container), card.Title),
            $"SHIP-VIS-03: accessible name is '{AutomationProperties.GetName(container)}'.");
        var title = Descendants(container).OfType<TextBlock>().First(t => t.Text == card.Title);
        Require(title.TextWrapping == TextWrapping.Wrap && title.FontWeight == FontWeights.Bold,
            "SHIP-VIS-03: the card title must stay wrapped and bold.");
        Require(Equals(title.ToolTip, card.Title),
            "SHIP-VIS-03: the card title must keep the full-title tooltip.");
        Require(container.ToolTip is string details && details.Contains(card.Title, StringComparison.Ordinal) &&
            details.Contains(card.RecipientCaption, StringComparison.Ordinal),
            $"SHIP-VIS-03: the card tooltip is '{container.ToolTip}'.");

        var recipient = Descendants(container).OfType<TextBlock>()
            .First(t => t.Text == card.RecipientCaption);
        Require(ColorOf(recipient.Foreground) == (card.HasRecipient
                ? ColorOf(((SolidColorBrush)pane.FindResource("UiMutedTextBrush")))
                : Warn),
            $"SHIP-VIS-03: recipient colour is {ColorOf(recipient.Foreground)}.");
        Require(Equals(recipient.ToolTip, card.RecipientCaption),
            "SHIP-VIS-03: the recipient caption must keep its tooltip.");

        var state = Descendants(container).OfType<TextBlock>().First(t => t.Text == card.StateCaption);
        var pill = (Border)VisualTreeHelper.GetParent(state);
        var expectedText = card.Fixed ? Green : Warn;
        Require(ColorOf(pill.Background) == (card.Fixed
                ? Color.FromRgb(0xE7, 0xF6, 0xEC)
                : Color.FromRgb(0xFE, 0xF3, 0xE2)),
            $"SHIP-VIS-03: state pill background is {ColorOf(pill.Background)}.");
        Require(ColorOf(state.Foreground) == expectedText &&
            state.FontWeight == (card.Fixed ? FontWeights.Normal : FontWeights.SemiBold),
            "SHIP-VIS-03: the state pill lost its Ok/Warn colour or weight.");

        var count = Descendants(container).OfType<TextBlock>()
            .First(t => t.Text == ShipmentCardText.PositionCount(card.Lines));
        Require(count.Text == ShipmentCardText.PositionCount(card.Lines),
            $"SHIP-VIS-03: line count caption is '{count.Text}'.");
    }

    private sealed record Card(string Title, string RecipientCaption, bool HasRecipient,
        string StateCaption, int Lines, bool Fixed, string Recipient, string IssuedBy, string Note)
    {
        public CardInfo Info => new(Fixed, Lines);
        public string LineCountCaption => ShipmentCardText.PositionCount(Lines);
        public string Details => Title + "\n" + RecipientCaption + "\n" + StateCaption + " · " + LineCountCaption;
    }

    private sealed record CardInfo(bool Fixed, int Lines);

    private static Color ColorOf(Brush? brush) => (brush as SolidColorBrush)?.Color
        ?? throw new InvalidOperationException("SHIP-VIS: expected a solid brush.");

    private sealed class Fixture : IDisposable
    {
        internal Fixture(string title)
        {
            Pane = new ShipmentsPane("", 0, title);
            var field = Pane.GetType().GetField("_needsReloadAfterAttach", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("SHIP-VIS: initial SQL read guard was renamed.");
            field.SetValue(Pane, false);
            Window = new Window
            {
                Width = 1366, Height = 820, ShowInTaskbar = false, ShowActivated = false,
                WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0, Top = 0, Content = Pane,
            };
        }

        internal ShipmentsPane Pane { get; }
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
            Require(content > 50, $"SHIP-VIS {dpi} DPI: the rendered pane is empty.");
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
