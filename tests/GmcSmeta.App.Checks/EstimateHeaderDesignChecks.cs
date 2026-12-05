using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using GmcSmeta.Core.Domain;
using static CostTabToolbarChecks;

internal static class EstimateHeaderDesignChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(EstimateView view, string directory)
    {
        var document = (EstimateDocument)typeof(EstimateView).GetField("_estimate", Private)!.GetValue(view)!;
        var window = Window.GetWindow(view);
        var header = Named<FrameworkElement>(view, "DocumentHeaderLayout");
        var title = Named<TextBlock>(view, "TitleText");
        var crumb = Named<TextBlock>(view, "SubtitleText");
        var kind = Named<TextBlock>(view, "DocumentKindText");
        var company = Named<TextBlock>(view, "CompanyText");
        var lockChip = Named<Border>(view, "LockChip");
        var phase = Named<Button>(view, "PhaseButton");
        var tools = Named<FrameworkElement>(view, "EstimateToolsBar");
        var actions = new[] { "UndoButton", "RedoButton", "MoreActionsButton", "ExportButton" }
            .Select(name => Named<Button>(view, name)).ToArray();
        var originalWidth = window.Width;
        var originalHeight = window.Height;
        var originalCrumb = crumb.Text;
        var originalTitle = title.Text;
        var originalLock = lockChip.Visibility;
        var states = new List<object>();
        double[] Box(FrameworkElement element)
        {
            var point = element.TranslatePoint(new Point(), view);
            return [point.X, point.Y, element.ActualWidth, element.ActualHeight];
        }

        try
        {
            window.Width = 1920;
            window.Height = 1080;
            window.UpdateLayout();
            var initial = header.ActualHeight;
            var metadata = (DocRow)typeof(EstimateView).GetField("_doc", Private)!.GetValue(view)!;
            var setDocument = typeof(EstimateView).GetMethod("SetDocument", Private)!;
            try
            {
                foreach (var (positions, systems) in new[] { (0, 0), (9999999, 9999999) })
                {
                    setDocument.Invoke(view, [document with { Positions = positions, Systems = systems, Locked = true },
                        metadata, null]);
                    window.UpdateLayout();
                    Require(header.ActualHeight == initial && lockChip.IsVisible &&
                        title.ToolTip?.ToString()?.Contains($"{positions} позиций · {systems} систем") == true,
                        "Counts or signed state changed the height or escaped the tooltip");
                }
            }
            finally
            {
                setDocument.Invoke(view, [document, metadata, null]);
                window.UpdateLayout();
            }
            var chips = new[] { "DocumentKindChip", "CompanyChip", "LockChip" }
                .Select(name => Named<Border>(view, name)).ToArray();
            Require(chips.All(chip => chip.CornerRadius == new CornerRadius(9) &&
                chip.Padding == new Thickness(9, 2, 9, 2) && chip.MinHeight == 20), "Chip geometry");
            Require(chips[0].Background.ToString() == "#FFE8F0FE" &&
                    chips[1].Background.ToString() == "#FFF1F4F9", "Chip palette");
            Require(Math.Abs(Baseline(crumb) - Baseline(kind)) <= 1 &&
                    Math.Abs(Baseline(crumb) - Baseline(company)) <= 1, "Metadata baselines");
            Require(Box(chips[0])[0] - Box(crumb)[0] - crumb.ActualWidth == 14 &&
                    Box(chips[1])[0] - Box(chips[0])[0] - chips[0].ActualWidth == 6, "Metadata gaps");
            double Baseline(TextBlock label) => Box(label)[1] + new FormattedText(label.Text,
                System.Globalization.CultureInfo.CurrentCulture, label.FlowDirection,
                new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch),
                label.FontSize, label.Foreground, VisualTreeHelper.GetDpi(label).PixelsPerDip).Baseline;
            var tabs = new[] { "KpDocumentTabs", "ContractDocumentTabs" }
                .Select(name => Named<StackPanel>(view, name)).Single(panel => panel.IsVisible);
            var expected = new[] { "GroupButton", "SortButton", "EstimateColumnsButton", "EstimateSearch" }
                .Select(name => Box(Named<FrameworkElement>(view, name))).ToArray();
            Require(expected.Max(box => box[1]) - expected.Min(box => box[1]) <= 3,
                "The estimate toolbar must fit on one row at 1920 DIP");
            Require(actions.Select(button => Box(button)[1] + button.ActualHeight / 2).Distinct().Count() == 1,
                "Header action centers must align");
            Require(!actions[0].IsEnabled && !actions[1].IsEnabled && actions[3].IsEnabled,
                "Empty undo and redo start disabled while export stays enabled");
            Require(view.FindName("HelpButton") is null, "Removed help button must stay absent");
            foreach (var tab in tabs.Children.OfType<RadioButton>().ToArray())
            {
                tab.IsChecked = true;
                window.UpdateLayout();
                if (tab.Name == "ContractActsTab")
                    Require(!header.IsVisible, "The act workspace has dedicated document identity");
                else
                    Require(header.ActualHeight == initial, "Identity header changed on " + tab.Content);
                states.Add(new { tab = tab.Content, visible = header.IsVisible, header = Box(header), tabs = Box(tabs) });
                if (tab.Name != "ContractCostsTab") continue;
                foreach (var name in new[] { "ContractMaterialsModeTab", "ContractSummaryModeTab", "ContractTotalsModeTab" })
                {
                    var subsection = Named<RadioButton>(view, name);
                    subsection.IsChecked = true;
                    window.UpdateLayout();
                    Require(header.ActualHeight == initial, "Identity header changed on " + name);
                    states.Add(new { tab = subsection.Content, visible = header.IsVisible, header = Box(header), tabs = Box(tabs) });
                }
            }
            tabs.Children.OfType<RadioButton>().First().IsChecked = true;
            window.UpdateLayout();
            var normal = new
            {
                storedTitle = document.Title, navigation = metadata.NavigationName, title = title.Text, crumb = crumb.Text, kind = kind.Text, company = company.Text,
                tooltip = title.ToolTip?.ToString(), titleBox = Box(title), crumbBox = Box(crumb), kindBox = Box(kind),
                companyBox = Box(company), phase = phase.IsVisible ? Box(phase) : null,
                actions = actions.Select(Box).ToArray(), toolbar = Box(tools), tabs = Box(tabs), header = Box(header),
            };
            PairedDumpWriter.Capture(header, Path.Combine(directory, $"header-{document.ContractId}-wide.png"));
            CheckPhase(view, document, phase);
            // Make the signed badge and long strings visible without writing to the demo database.
            window.Width = 870;
            window.Height = 630;
            crumb.Text = string.Concat(Enumerable.Repeat(originalCrumb + " ", 12));
            title.Text = string.Concat(Enumerable.Repeat(originalTitle + " ", 12));
            window.UpdateLayout();
            var narrow = header.ActualHeight;
            lockChip.Visibility = Visibility.Visible;
            window.UpdateLayout();
            Require(header.ActualHeight == narrow, "Long names and signed state must keep one metadata row");
            Require(Box(crumb)[0] + crumb.ActualWidth <= Box(kind)[0] &&
                    Box(kind)[0] + kind.ActualWidth <= Box(company)[0], "Metadata labels overlap");
            var stem = "header-" + document.ContractId;
            foreach (var dpi in new[] { 96, 120, 144 })
                PairedDumpWriter.Capture(header, Path.Combine(directory, $"{stem}-narrow-{dpi}.png"), dpi);
            PairedDumpWriter.Write(directory, stem + ".json", new
            {
                dpi = VisualTreeHelper.GetDpi(view).PixelsPerInchX, normal, states, narrow = Box(header),
                narrowCrumb = Box(crumb), narrowKind = Box(kind), narrowCompany = Box(company), signed = Box(lockChip),
            });
            Console.WriteLine($"PASS header {document.ContractId}: stable on {states.Count} tabs, one-row toolbar, long signed header.");
        }
        finally
        {
            crumb.Text = originalCrumb;
            title.Text = originalTitle;
            lockChip.Visibility = originalLock;
            window.Width = originalWidth;
            window.Height = originalHeight;
            window.UpdateLayout();
        }
    }

    private static void CheckPhase(EstimateView view, EstimateDocument document, Button phase)
    {
        if (!phase.IsVisible) return;
        var field = typeof(EstimateView).GetField("_estimate", Private)!;
        var update = typeof(EstimateView).GetMethod("UpdatePhaseButton", Private)!;
        var label = Named<TextBlock>(view, "PhaseButtonText");
        var glyph = Named<System.Windows.Shapes.Path>(view, "PhaseGlyph");
        try
        {
            foreach (var (key, caption, color) in new[]
            {
                ("", "? · Этап подготовки не указан", "#FF94A3B8"),
                ("volumes", "1 · Объёмы", "#FF64748B"),
                ("prices", "2 · Цены", "#FF2563EB"),
                ("review", "3 · СМР и проверка", "#FFD97706"),
                ("ready", "4 · Готово к отправке", "#FF0891B2"),
                ("sent", "5 · Отправлено заказчику", "#FF16A34A"),
            })
            {
                field.SetValue(view, document with { KpPhase = key });
                update.Invoke(view, null);
                view.UpdateLayout();
                Require(label.Text == caption && glyph.Stroke.ToString() == color &&
                    ReferenceEquals(glyph.Data, view.FindResource(key == "sent" ? "GlyphCheck" : "GlyphHistory")) &&
                    phase.Padding == new Thickness(10, 6, 10, 6) && phase.ToolTip?.ToString()?.Contains(caption[4..]) == true,
                    "Phase caption, glyph or spacing differs for " + key);
            }
        }
        finally
        {
            field.SetValue(view, document);
            update.Invoke(view, null);
        }
        phase.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var menu = PresentationSource.CurrentSources.OfType<PresentationSource>()
            .SelectMany(source => source.RootVisual is { } root ? Walk<ContextMenu>(root) : [])
            .Single(candidate => candidate.IsOpen && ReferenceEquals(candidate.PlacementTarget, phase));
        try
        {
            Require(menu.Items.OfType<MenuItem>().Count() == 6 &&
                menu.Items.OfType<MenuItem>().Last().Header?.ToString() == "Этап не указан",
                "Phase button must open its original menu");
        }
        finally { menu.IsOpen = false; }
    }

}
