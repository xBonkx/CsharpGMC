using System.Collections;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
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
        AuditFilters(pane, fixture, output, writeEvidence);
        AuditTable(pane, fixture, output, writeEvidence);
        AuditLargeTable(pane, fixture);

        Console.WriteLine("PASS SHIP-VIS-01: 190-DIP adaptive icon search (shared 34-DIP style, no local height) " +
            "with GlyphSearch loupe, 'Найти…' placeholder, 26-DIP IconOnlyX clear and the original " +
            "edit/check/x action glyphs/tooltips in place, including a narrow 900-DIP window.");
        Console.WriteLine("PASS SHIP-VIS-02: four-step bar uses blue for the current step, green ✓ for done " +
            "steps and muted for pending, follows the authoritative fixed state and a successful export, " +
            "and collapses for an empty screen.");
        Console.WriteLine("PASS SHIP-VIS-03: shipment cards keep title/date wrap and full tooltip/accessible " +
            "name, warning colour for a missing recipient, original Ok/Warn pill colours, count declension, " +
            "selection background; 96/120/144 DPI evidence.");
        Console.WriteLine("PASS SHIP-VIS-04: 3:4:4 filter segments reuse the shared Segment style without a " +
            "GroupName, keep the draft filter while a fixed shipment forces «В ведомости», and preserve " +
            "search, document selection, scroll offset and cell selection.");
        Console.WriteLine("PASS SHIP-VIS-05: shipment table keeps eight aligned columns, 27-DIP font-bound " +
            "rows, green/blue quantity palette with #B45309 warning and QtyHint, muted «всё», and the " +
            "position-count totals; 2500-row scroll/selection and 96/120/144 DPI evidence.");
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

        var templateChrome = (Grid)search.Template.FindName("SearchChrome", search);
        Require(!GridSearchChrome.GetEnabled(search) && !templateChrome.IsVisible,
            "SHIP-VIS-01: legacy external search chrome must not share a visible template chrome.");
        var loupePath = Descendants(host).OfType<System.Windows.Shapes.Path>()
            .Single(path => path.IsVisible && ReferenceEquals(path.Data,pane.FindResource("GlyphSearch")));
        Require(ReferenceEquals(loupePath.Data, pane.FindResource("GlyphSearch")),
            "SHIP-VIS-01: the search loupe is not the original GlyphSearch geometry.");
        Require(ColorOf(loupePath.Stroke) == Color.FromRgb(0x94, 0xA3, 0xB8),
            $"SHIP-VIS-01: loupe stroke is {ColorOf(loupePath.Stroke)}, expected #94A3B8.");
        var placeholder = host.Children.OfType<TextBlock>().Single(t => t.Text == "Найти…");
        Require(placeholder.Visibility == Visibility.Visible,
            "SHIP-VIS-01: the empty-search placeholder must be visible.");
        var clear = host.Children.OfType<Button>().Single();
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
        Require(clear.Visibility == Visibility.Visible &&
            Descendants(host).OfType<Button>().Count(b => b.IsVisible && Equals(b.Content,clear.Content)) == 1,
            "SHIP-VIS-01: typing must reveal exactly one visible clear button.");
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
        update.Invoke(pane, new object?[] { draft, null });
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
        update.Invoke(pane, new object?[] { draft, null });
        fixture.Flush();
        Require(steps[2].Tag as string == "done" && steps[3].Tag as string == "now",
            "SHIP-VIS-02: a successful export must complete the export step.");
        AssertDone(steps[2], "Распечатайте");
        AssertCurrent(steps[3], "Выдайте на объект", pane);
        Require(((Button)pane.FindName("ExportExcelButton")).Tag as string == "",
            "SHIP-VIS-02: export buttons must stop being current after export success.");

        // The authoritative fixed statement completes every step.
        var issued = draft with { Fixed = true };
        update.Invoke(pane, new object?[] { issued, null });
        fixture.Flush();
        Require(steps.All(s => s.Tag as string == "done"),
            "SHIP-VIS-02: a fixed statement must mark all four steps done.");
        Require(steps[3].Content as string == "✓ Выдайте на объект",
            $"SHIP-VIS-02: fixed issue caption is '{steps[3].Content}'.");
        if (writeEvidence) Render(pane, Path.Combine(output, "ship-vis-02-fixed.png"));

        // Empty screen: no shipment selected.
        update.Invoke(pane, new object?[] { null, null });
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

    private static void AuditFilters(ShipmentsPane pane, Fixture fixture, string output, bool writeEvidence)
    {
        var track = (Border)pane.FindName("RowFilter");
        var host = (Grid)track.Child;
        var radios = new[]
        {
            (RadioButton)pane.FindName("RowFilterAll"),
            (RadioButton)pane.FindName("RowFilterStock"),
            (RadioButton)pane.FindName("RowFilterList"),
        };
        Require(Math.Abs(track.MinWidth - 330) <= Tolerance,
            $"SHIP-VIS-04: the filter track is {track.MinWidth:0.#} DIP wide, expected 330.");
        var widths = host.ColumnDefinitions.Select(column => column.Width.Value).ToArray();
        Require(widths.SequenceEqual(new[] { 3d, 4d, 4d }),
            $"SHIP-VIS-04: segment widths are [{string.Join(':', widths)}], expected 3:4:4.");
        var captions = new[] { "Все строки", "Можно выдать", "В ведомости" };
        for (var i = 0; i < radios.Length; i++)
        {
            var radio = radios[i];
            Require(radio.Content as string == captions[i],
                $"SHIP-VIS-04: segment {i} caption is '{radio.Content}'.");
            Require(ReferenceEquals(radio.Style, pane.FindResource("Segment")),
                $"SHIP-VIS-04: segment {i} lost the shared Segment style.");
            Require(ReferenceEquals(radio.Parent, host),
                "SHIP-VIS-04: the segments no longer share one logical group parent.");
            Require(string.IsNullOrEmpty(radio.GroupName),
                "SHIP-VIS-04: a window-wide GroupName would break the independent segment group.");
            Require(radio.ToolTip is string tip && tip.Length > 0,
                $"SHIP-VIS-04: segment {i} lost its tooltip.");
        }
        Require(!track.IsEnabled, "SHIP-VIS-04: the filter must be disabled without a shipment.");

        var draft = new SqlServerShipments.ShipmentInfo(101, "12", new DateTime(2026, 12, 9),
            "Иванов", "Петров", Fixed: false, Lines: 3, Note: "");
        var documents = new[]
        {
            new SqlServerShipments.ShipmentDocument(0, "Все документы объекта"),
            new SqlServerShipments.ShipmentDocument(1, "Договор 1"),
            new SqlServerShipments.ShipmentDocument(2, "Договор 2"),
        };
        var bundle = AttachRows(pane, fixture, draft, FilterRows(), documents, editable: true);
        var documentFilter = (ComboBox)pane.FindName("DocumentFilter");
        var search = (TextBox)pane.FindName("RowSearch");

        Require(track.IsEnabled, "SHIP-VIS-04: the filter must enable for an editable shipment.");
        Require(radios[0].IsChecked == true, "SHIP-VIS-04: «Все строки» must be the initial segment.");
        Require(bundle.Visible.Length == 6, $"SHIP-VIS-04: all-rows shows {bundle.Visible.Length}, expected 6.");
        Require(documentFilter.Visibility == Visibility.Visible,
            "SHIP-VIS-04: the document filter must show for two documents.");

        Require(pane.DisplayedDraftAdditions(bundle.View,2,onlyStock:true).Select(row=>row.PositionId).Order()
            .SequenceEqual(new long[]{2,6}) && pane.DisplayedDraftAdditions(bundle.View,1,onlyStock:true).Length==0,
            "Stock marking: eligible displayed rows only; an oversized scope must not be truncated.");
        Require(pane.DisplayedDraftAdditions(bundle.View,3,onlyStock:false).Select(row=>row.PositionId).Order()
            .SequenceEqual(new long[]{2,3,6}) && pane.DisplayedDraftAdditions(bundle.View,2,onlyStock:false).Length==0,
            "Whole remainder: includes zero-stock positive remainder, excludes recorded/fully issued rows, refuses overflow.");
        Click(radios[1], fixture);
        Require(radios[1].IsChecked == true && radios[0].IsChecked == false && radios[2].IsChecked == false,
            "SHIP-VIS-04: the three segments must stay mutually exclusive.");
        Require(bundle.Requested(pane) == 1, "SHIP-VIS-04: the stock segment was not remembered.");
        Require(bundle.Visible.Select(row => row.PositionId).OrderBy(id => id).SequenceEqual(new long[] { 1, 2, 5, 6 }),
            $"SHIP-VIS-04: stock filter shows [{string.Join(',', bundle.Visible.Select(row => row.PositionId))}].");

        Click(radios[2], fixture);
        Require(bundle.Requested(pane) == 2, "SHIP-VIS-04: the shipment segment was not remembered.");
        Require(bundle.Visible.Select(row => row.PositionId).OrderBy(id => id).SequenceEqual(new long[] { 1, 5 }),
            $"SHIP-VIS-04: shipment filter shows [{string.Join(',', bundle.Visible.Select(row => row.PositionId))}].");

        Require(pane.DisplayedDraftAdditions(bundle.View,64,onlyStock:true).Length==0 &&
            pane.DisplayedDraftAdditions(bundle.View,64,onlyStock:false).Length==0,
            "Stock marking: list-only rows are already present and cannot be added again.");

        // Search and document selection survive every segment change.
        Click(radios[0], fixture);
        documentFilter.SelectedIndex = 1;
        fixture.Flush();
        Require(bundle.Visible.Select(row => row.PositionId).OrderBy(id => id).SequenceEqual(new long[] { 1, 2, 3, 4, 5 }),
            "SHIP-VIS-04: the document filter did not narrow all rows to contract 1.");
        search.Text = "Труба";
        fixture.Flush();
        Click(radios[1], fixture);
        Require(search.Text == "Труба", "SHIP-VIS-04: a segment change cleared the search text.");
        Require(documentFilter.SelectedIndex == 1,
            "SHIP-VIS-04: a segment change reset the document selection.");
        Require(bundle.Visible.Select(row => row.PositionId).OrderBy(id => id).SequenceEqual(new long[] { 1, 2, 5 }),
            "SHIP-VIS-04: search/document/filter must intersect, not replace each other.");
        Require(pane.DisplayedDraftAdditions(bundle.View,1,onlyStock:true) is [{PositionId:2}] &&
            pane.DisplayedDraftAdditions(bundle.View,1,onlyStock:false) is [{PositionId:2}],
            "Stock marking: search/document/segment must narrow the stock scope to the one displayed absent row.");
        search.Clear();
        documentFilter.SelectedIndex = 0;
        fixture.Flush();
        Click(radios[0], fixture);

        // A fixed shipment forces «В ведомости» without overwriting the draft filter.
        bundle = AttachRows(pane, fixture, draft, FilterRows(), documents, editable: true);
        Click(radios[0], fixture);
        ReplaceCurrent(pane, fixture, draft with { Fixed = true });
        Invoke(pane, "SyncShipmentFilter", true, false);
        bundle.View.Refresh();
        fixture.Flush();
        Require(bundle.Requested(pane) == 0,
            "SHIP-VIS-04: the fixed shipment overwrote the draft filter instead of preserving it.");
        Require(radios[2].IsChecked == true && radios[0].IsChecked == false,
            "SHIP-VIS-04: a fixed shipment must force the «В ведомости» segment.");
        Require(!track.IsEnabled, "SHIP-VIS-04: a fixed shipment must lock the segment track.");
        Require(bundle.Visible.Select(row => row.PositionId).OrderBy(id => id).SequenceEqual(new long[] { 1, 5 }),
            "SHIP-VIS-04: the forced fixed filter must show only shipment rows.");

        // Returning to the draft restores the user's requested filter.
        ReplaceCurrent(pane, fixture, draft);
        Invoke(pane, "SyncShipmentFilter", true, true);
        bundle.View.Refresh();
        fixture.Flush();
        Require(bundle.Requested(pane) == 0 && radios[0].IsChecked == true && track.IsEnabled,
            "SHIP-VIS-04: the draft filter was not restored after the fixed shipment.");
        Require(bundle.Visible.Length == 6, "SHIP-VIS-04: restoring the draft filter must show all rows.");

        if (writeEvidence) Render(pane, Path.Combine(output, "ship-vis-04-filters.png"));
    }

    private static void AuditTable(ShipmentsPane pane, Fixture fixture, string output, bool writeEvidence)
    {
        var draft = new SqlServerShipments.ShipmentInfo(101, "12", new DateTime(2026, 12, 9),
            "Иванов", "Петров", Fixed: false, Lines: 3, Note: "");
        var documents = new[] { new SqlServerShipments.ShipmentDocument(0, "Все документы объекта") };
        var rows = FilterRows();
        AttachRows(pane, fixture, draft, rows, documents, editable: true);
        var grid = (DataGrid)pane.FindName("LinesGrid");

        Require(Math.Abs(grid.MinRowHeight - 27) <= Tolerance && grid.AlternationCount == 0,
            $"SHIP-VIS-05: row height/alternation are {grid.MinRowHeight:0.#}/{grid.AlternationCount}.");
        Require(grid.SelectionMode == DataGridSelectionMode.Extended &&
            grid.SelectionUnit == DataGridSelectionUnit.Cell,
            "SHIP-VIS-05: shipment selection must stay extended by cell.");
        Require(grid.EnableRowVirtualization && grid.EnableColumnVirtualization &&
            VirtualizingPanel.GetIsVirtualizing(grid) &&
            VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling,
            "SHIP-VIS-05: shipment grid virtualization/recycling changed.");
        Require(grid.Columns.Count == 8, $"SHIP-VIS-05: table has {grid.Columns.Count} columns, expected 8.");
        Require(grid.Columns.All(column => column.MinWidth >= 48),
            "SHIP-VIS-05: a column dropped below the 48-DIP minimum.");
        var nameColumn = grid.Columns[1];
        Require(nameColumn.Width.IsStar && Math.Abs(nameColumn.MinWidth - 240) <= Tolerance,
            "SHIP-VIS-05: the name column must stay star-sized with a 240-DIP minimum.");
        var columns = grid.Columns.ToDictionary(column => (string)column.Header);
        Require(columns["Выдать сейчас ✎"].HeaderStyle is { } nowHeader &&
            ReferenceEquals(nowHeader, pane.FindResource("ShipmentNowHeader")),
            "SHIP-VIS-05: the editable quantity header style changed.");
        Require(ReferenceEquals(columns["Выдать сейчас ✎"].CellStyle, pane.FindResource("ShipmentNowCell")) &&
            ReferenceEquals(((DataGridTextColumn)columns["Останется выдать"]).ElementStyle,
                pane.FindResource("ShipmentLeftText")),
            "SHIP-VIS-05: the quantity/left styles changed.");

        var realized = Descendants(grid).OfType<DataGridRow>().ToArray();
        var first = realized.Single(row => ReferenceEquals(row.Item, rows[0]));
        var second = realized.Single(row => ReferenceEquals(row.Item, rows[1]));
        var done = realized.Single(row => ReferenceEquals(row.Item, rows[3]));
        Require(ColorOf(first.Background) == Color.FromRgb(0xEC, 0xFD, 0xF3),
            $"SHIP-VIS-05: shipped row colour is {ColorOf(first.Background)}, expected #ECFDF3.");

        var firstQty = QtyCell(first, columns);
        var secondQty = QtyCell(second, columns);
        Require(ColorOf(firstQty.Background) == Color.FromRgb(0xEC, 0xFD, 0xF3) &&
            ColorOf(secondQty.Background) == Color.FromRgb(0xEE, 0xF4, 0xFF),
            "SHIP-VIS-05: the green/blue quantity-cell palette changed.");
        var firstText = Descendants(firstQty).OfType<TextBlock>().Single(text => text.Text == rows[0].Qty);
        Require(firstText.TextAlignment == TextAlignment.Right && firstText.FontWeight == FontWeights.Bold,
            "SHIP-VIS-05: shipped quantity must stay right-aligned and bold.");
        Require(Equals(firstText.ToolTip, rows[0].QtyHint),
            $"SHIP-VIS-05: quantity tooltip is '{firstText.ToolTip}'.");
        var secondText = Descendants(secondQty).OfType<TextBlock>().Single(text => text.Text == rows[1].Qty);
        Require(secondText.ToolTip is string overrunHint && overrunHint.Contains("больше", StringComparison.Ordinal),
            "SHIP-VIS-05: the stock-overrun quantity hint was lost.");
        var firstAlert = Descendants(firstQty).OfType<Viewbox>().Single();
        var secondAlert = Descendants(secondQty).OfType<Viewbox>().Single();
        Require(firstAlert.Visibility == Visibility.Collapsed && secondAlert.Visibility == Visibility.Visible,
            "SHIP-VIS-05: the stock-overrun alert must show only for the overrun row.");
        Require(Math.Abs(secondAlert.Width - 14) <= Tolerance && Math.Abs(secondAlert.Height - 14) <= Tolerance &&
            ColorOf(Descendants(secondAlert).OfType<System.Windows.Shapes.Path>().Single().Stroke) == Warn,
            "SHIP-VIS-05: the stock-overrun alert must stay 14 DIP and #B45309.");

        var leftCell = Descendants(done).OfType<DataGridCell>()
            .Single(cell => ReferenceEquals(cell.Column, columns["Останется выдать"]));
        var leftText = Descendants(leftCell).OfType<TextBlock>().Single(text => text.Text == "всё");
        Require(ColorOf(leftText.Foreground) == ColorOf((SolidColorBrush)pane.FindResource("UiMutedTextBrush")),
            "SHIP-VIS-05: a fully issued «всё» must stay muted.");

        var groupHeaders = Descendants(grid).OfType<Expander>()
            .Select(expander => (Group: (expander.DataContext as CollectionViewGroup)?.Name as ShipmentSystemGroup,
                Panel: expander.Header as DockPanel))
            .Where(pair => pair.Group is not null && pair.Panel is not null)
            .ToArray();
        var regular = groupHeaders.Single(pair => pair.Group!.ContractId == 1 && pair.Group.SystemId == 1);
        var subsystem = groupHeaders.Single(pair => pair.Group!.ContractId == 2 && pair.Group.SystemId == 3);
        Require(ColorOf(regular.Panel!.Background) == Color.FromRgb(0xF1, 0xF4, 0xF9) &&
            ColorOf(subsystem.Panel!.Background) == Color.FromRgb(0xE8, 0xF5, 0xFC),
            "SHIP-VIS-05: the group header palette changed.");

        var linesTile = (TextBlock)pane.FindName("LinesTile");
        var overTile = (TextBlock)pane.FindName("OverTile");
        var totalTile = (TextBlock)pane.FindName("TotalTile");
        var warning = (TextBlock)pane.FindName("StockWarningText");
        Require(linesTile.Text == ShipmentCardText.PositionCount(rows.Length),
            $"SHIP-VIS-05: line tile is '{linesTile.Text}'.");
        Require(overTile.Text == "1 позиция", $"SHIP-VIS-05: over tile is '{overTile.Text}'.");
        Require(warning.Visibility == Visibility.Visible &&
            warning.Text == "⚠ 1 позиция: выдаём больше, чем есть на складе",
            $"SHIP-VIS-05: stock warning is '{warning.Text}'.");
        Require(ColorOf(warning.Foreground) == Warn && warning.FontWeight == FontWeights.SemiBold,
            "SHIP-VIS-05: the stock warning must stay #B45309 SemiBold.");
        Require(totalTile.Text == "выдано 40% · осталось 3 позиции",
            $"SHIP-VIS-05: total tile is '{totalTile.Text}'.");
        Require(Equals(totalTile.ToolTip, "Выдано полностью 2 из 5 позиций всех документов объекта"),
            $"SHIP-VIS-05: total tile tooltip is '{totalTile.ToolTip}'.");

        var qtyColumn = columns["Выдать сейчас ✎"];
        grid.CurrentCell = new DataGridCellInfo(rows[0], qtyColumn);
        var editing = grid.BeginEdit();
        fixture.Flush();
        var editCell = QtyCell(first, columns);
        var editor = Descendants(editCell).OfType<TextBox>().SingleOrDefault();
        Require(editing && editCell.IsEditing && editor is not null,
            "SHIP-VIS-05: the quantity cell did not enter edit mode.");
        Require(editor!.TextAlignment == TextAlignment.Right,
            "SHIP-VIS-05: the quantity editor must stay right-aligned.");
        Require(ColorOf(editCell.Background) == Colors.White,
            $"SHIP-VIS-05: the editing cell is {ColorOf(editCell.Background)}, expected white.");
        Require(Descendants(editCell).OfType<Viewbox>().Single().Visibility == Visibility.Collapsed,
            "SHIP-VIS-05: the stock alert must hide while editing.");
        grid.CancelEdit();
        fixture.Flush();

        grid.SelectedCells.Add(new DataGridCellInfo(rows[0], qtyColumn));
        fixture.Flush();
        var selectedCell = QtyCell(first, columns);
        Require(grid.SelectedCells.Any(cell => ReferenceEquals(cell.Item, rows[0])),
            "SHIP-VIS-05: the selected cell no longer references its row.");
        Require(ColorOf(selectedCell.Background) == ColorOf((SolidColorBrush)pane.FindResource("GridSelectionBrush")),
            $"SHIP-VIS-05: selected quantity cell is {ColorOf(selectedCell.Background)}, expected the selection brush.");

        if (writeEvidence) Render(pane, Path.Combine(output, "ship-vis-05-grid.png"));
    }

    private static void AuditLargeTable(ShipmentsPane pane, Fixture fixture)
    {
        const int count = 2500;
        var draft = new SqlServerShipments.ShipmentInfo(202, "13", new DateTime(2026, 12, 9),
            "Иванов", "Петров", Fixed: false, Lines: count, Note: "");
        var rows = Enumerable.Range(1, count).Select(i => new ShipmentPreviewRow
        {
            ContractId = 1,
            SystemId = (i - 1) / 250 + 1,
            SystemLabel = "Система " + ((i - 1) / 250 + 1),
            PositionId = i,
            Name = "Материал " + i,
            Unit = "шт",
            Qty = i % 2 == 0 ? "1" : "",
            ByEstimate = "10",
            StockText = "1",
            LeftText = "1",
            InShipment = i % 2 == 0,
            CanChange = true,
            Stock = 1,
            Remaining = 1,
            Suggested = 1,
            Planned = true,
            FullyIssued = i % 2 == 0,
        }).ToArray();
        var bundle = AttachRows(pane, fixture, draft, rows,
            new[] { new SqlServerShipments.ShipmentDocument(0, "Все документы объекта") }, editable: true);
        var grid = (DataGrid)pane.FindName("LinesGrid");
        var radios = new[] { (RadioButton)pane.FindName("RowFilterAll"), (RadioButton)pane.FindName("RowFilterStock"),
            (RadioButton)pane.FindName("RowFilterList") };
        Require(bundle.Visible.Length == count, $"SHIP-VIS-05: large table shows {bundle.Visible.Length} rows.");
        var scroll = grid.Template?.FindName("DG_ScrollViewer", grid) as ScrollViewer
            ?? Descendants(grid).OfType<ScrollViewer>().First();
        scroll.ScrollToVerticalOffset(1000);
        fixture.Flush();
        Require(scroll.VerticalOffset > 0, "SHIP-VIS-05: the 2500-row table did not scroll.");
        var target = rows[501]; // PositionId 502 is shipped and stays visible.
        var column = grid.Columns[1];
        grid.CurrentCell = new DataGridCellInfo(target, column);
        grid.SelectedCells.Add(new DataGridCellInfo(target, column));
        fixture.Flush();
        var offset = scroll.VerticalOffset;
        Click(radios[2], fixture);
        Require(bundle.Visible.Length == count / 2,
            $"SHIP-VIS-05: the shipment segment shows {bundle.Visible.Length}, expected {count / 2}.");
        Require(grid.SelectedCells.Any(cell => ReferenceEquals(cell.Item, target)),
            "SHIP-VIS-05: filtering lost the selected 2500-row cell.");
        Require(scroll.VerticalOffset > 0 && Math.Abs(scroll.VerticalOffset - offset) <= 2,
            $"SHIP-VIS-05: filtering moved the scroll from {offset:0.#} to {scroll.VerticalOffset:0.#}.");
        var realized = Descendants(grid).OfType<DataGridRow>().Count();
        Require(realized > 0 && realized < 200,
            $"SHIP-VIS-05: recycling realized {realized} rows, expected fewer than 200.");
    }

    private static ShipmentPreviewRow[] FilterRows() => new[]
    {
        Row(1, 1, 1, "Труба 1", "2", "5", "2", InShipment: true, stock: 5, remaining: 3,
            planned: true, fullyIssued: false, overrun: false),
        Row(2, 1, 1, "Труба 2", "", "5", "2", InShipment: false, stock: 5, remaining: 2,
            planned: true, fullyIssued: false, overrun: true),
        Row(3, 1, 1, "Труба 3", "", "", "2", InShipment: false, stock: 0, remaining: 2,
            planned: true, fullyIssued: false, overrun: false),
        Row(4, 1, 1, "Уголок 4", "", "2", "всё", InShipment: false, stock: 2, remaining: 0,
            planned: true, fullyIssued: true, overrun: false),
        Row(5, 1, 2, "Труба 5", "1", "", "всё", InShipment: true, stock: 0, remaining: 0,
            planned: true, fullyIssued: true, overrun: false),
        Row(6, 2, 3, "Труба 6", "", "1", "1", InShipment: false, stock: 1, remaining: 1,
            planned: false, fullyIssued: false, overrun: false, subsystem: true),
    };

    private static ShipmentPreviewRow Row(long id, long contract, long system, string name, string qty,
        string stockText, string leftText, bool InShipment, decimal stock, decimal remaining,
        bool planned, bool fullyIssued, bool overrun, bool subsystem = false) => new()
    {
        ContractId = contract,
        SystemId = system,
        SystemLabel = "Система " + system,
        PositionId = id,
        Name = name,
        Unit = "м",
        Qty = qty,
        ByEstimate = "10",
        IssuedTotal = InShipment ? "8" : "",
        StockText = stockText,
        LeftText = leftText,
        InShipment = InShipment,
        CanChange = true,
        Stock = stock,
        Remaining = remaining,
        Suggested = remaining,
        RecordedQty = InShipment ? 2 : 0,
        StockOverrun = overrun,
        Planned = planned,
        FullyIssued = fullyIssued,
        IsSubsystem = subsystem,
    };

    private static DataGridCell QtyCell(DataGridRow row, IReadOnlyDictionary<string, DataGridColumn> columns) =>
        Descendants(row).OfType<DataGridCell>().Single(cell =>
            ReferenceEquals(cell.Column, columns["Выдать сейчас ✎"]));

    private static RowBundle AttachRows(ShipmentsPane pane, Fixture fixture,
        SqlServerShipments.ShipmentInfo info, IReadOnlyList<ShipmentPreviewRow> rows,
        IReadOnlyList<SqlServerShipments.ShipmentDocument> documents, bool editable)
    {
        var collection = new ObservableCollection<ShipmentPreviewRow>(rows);
        var building = Field(pane, "_building");
        building.SetValue(pane, true);
        try
        {
            Field(pane, "_rows").SetValue(pane, collection);
            Field(pane, "_snapshotCanWrite").SetValue(pane, editable);
            Field(pane, "_revision").SetValue(pane, "synthetic");
            Field(pane, "_shipmentId").SetValue(pane, info.Id);
            var combo = (ListBox)pane.FindName("ShipmentCombo");
            combo.ItemsSource = new ArrayList { MakeShipmentItem(info) };
            combo.SelectedIndex = 0;
            var documentFilter = (ComboBox)pane.FindName("DocumentFilter");
            documentFilter.ItemsSource = documents.ToList();
            documentFilter.SelectedIndex = 0;
            documentFilter.Visibility = editable && documents.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { building.SetValue(pane, false); }
        var view = new ListCollectionView(collection);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ShipmentPreviewRow.SystemGroup)));
        var rowVisible = pane.GetType().GetMethod("RowVisible", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("SHIP-VIS: row predicate was renamed.");
        view.Filter = item => (bool)rowVisible.Invoke(pane, new[] { item })!;
        ((DataGrid)pane.FindName("LinesGrid")).ItemsSource = view;
        Invoke(pane, "SyncShipmentFilter", true, editable);
        Invoke(pane, "UpdateSummary", rows.Count, null);
        fixture.Flush();
        return new RowBundle(view, Field(pane, "_requestedRowFilter"));
    }

    private static object MakeShipmentItem(SqlServerShipments.ShipmentInfo info)
    {
        var type = typeof(ShipmentsPane).GetNestedType("ShipmentItem", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("SHIP-VIS: shipment item was renamed.");
        return Activator.CreateInstance(type,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
            new object[] { info.Id, info }, null)!;
    }

    private static void ReplaceCurrent(ShipmentsPane pane, Fixture fixture, SqlServerShipments.ShipmentInfo info)
    {
        var building = Field(pane, "_building");
        building.SetValue(pane, true);
        try
        {
            var combo = (ListBox)pane.FindName("ShipmentCombo");
            combo.ItemsSource = new ArrayList { MakeShipmentItem(info) };
            combo.SelectedIndex = 0;
        }
        finally { building.SetValue(pane, false); }
        fixture.Flush();
    }

    private static void Click(RadioButton radio, Fixture fixture)
    {
        radio.IsChecked = true;
        radio.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        fixture.Flush();
    }

    private static FieldInfo Field(ShipmentsPane pane, string name) =>
        pane.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"SHIP-VIS: field {name} was renamed.");

    private static object? Invoke(ShipmentsPane pane, string name, params object?[] arguments) =>
        (pane.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"SHIP-VIS: method {name} was renamed."))
        .Invoke(pane, arguments);

    private sealed class RowBundle
    {
        private readonly FieldInfo _requested;

        internal RowBundle(ListCollectionView view, FieldInfo requested)
        {
            View = view;
            _requested = requested;
        }

        internal ListCollectionView View { get; }
        internal ShipmentPreviewRow[] Visible => View.Cast<ShipmentPreviewRow>().ToArray();
        internal int Requested(ShipmentsPane pane) => (int)_requested.GetValue(pane)!;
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
