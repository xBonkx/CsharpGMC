using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// SPACE-11 acceptance: a nested Border must not repeat the outer page inset.
/// Offline mode compiles the production EstimateView (no SQL connection is opened)
/// and inspects the expanded visual tree at 1615 and 1061 DIP. Frame chrome and
/// shadow stay on the named Border; the inner content starts exactly at
/// padding + border thickness, and the header/footer margins are the only page
/// edges. Template-internal borders are excluded from the empty-frame scan.
/// </summary>
internal static class FrameOwnershipChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const double WideWidth = 1615;
    private const double NarrowWidth = 1061;
    private const double ShellHeight = 1000;

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "space11"));
        if (writeEvidence) Directory.CreateDirectory(output);

        var view = CreateView();
        var host = new Border { Background = Brushes.White, Child = view };
        try
        {
            var wide = Measure(host, view, WideWidth, ShellHeight);
            Assert(wide, view, "wide 1615 DIP");
            if (writeEvidence)
            {
                Write(Path.Combine(output, "space11-measurements.txt"), wide);
                Render(host, Path.Combine(output, "space11-frames-1615x1000.png"));
            }

            var narrowView = CreateView();
            var narrowHost = new Border { Background = Brushes.White, Child = narrowView };
            var narrow = Measure(narrowHost, narrowView, NarrowWidth, 900);
            Assert(narrow, narrowView, "narrow 1061 DIP");
            if (writeEvidence)
            {
                Write(Path.Combine(output, "space11-measurements-narrow.txt"), narrow);
                Render(narrowHost, Path.Combine(output, "space11-frames-narrow-1061x900.png"));
            }

            Console.WriteLine("PASS SPACE-11 frame ownership: header chips and totals cards own their frame/shadow; " +
                "inner content starts at padding+border; page header/footer margins own the single page edge at 1615 and 1061 DIP.");
            if (writeEvidence) Console.WriteLine("SPACE-11 evidence: " + output);
        }
        finally
        {
            host.Child = null;
        }
    }

    private static EstimateView CreateView()
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = ".",
            InitialCatalog = "GmcSmetaPilot_E2E_Space11",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
        }.ConnectionString;
        var doc = new DocRow(1, 1, "main", "Договор", "Смета SPACE-11", "Смета SPACE-11",
            "1", "07.12.2026", false, 0m, 0m, 0m, 0);
        using var conn = new SqlConnection(connection);
        var view = new EstimateView(conn, doc, connection);
        // The user profile may have collapsed totals; the frame check needs the cards.
        typeof(EstimateView).GetMethod("SetTotalsHidden", Private)!.Invoke(view, [false]);
        return view;
    }

    private static Measurement Measure(FrameworkElement host, EstimateView view, double width, double height)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            host.Measure(new Size(width, height));
            host.Arrange(new Rect(0, 0, width, height));
            host.UpdateLayout();
        }

        var header = Named<FrameworkElement>(view, "DocumentHeaderLayout");
        var footer = Named<FrameworkElement>(view, "TotalsFooterPanel");
        var cards = Named<Panel>(view, "TotalsCards");
        var chips = new[] { "DocumentKindChip", "CompanyChip", "LockChip" }
            .Select(name => Named<Border>(view, name))
            .Where(chip => chip.Visibility == Visibility.Visible)
            .ToArray();
        var visibleCards = cards.Children.OfType<Border>()
            .Where(card => card.Visibility == Visibility.Visible).ToArray();
        var emptyFrames = EmptyFrames(view);
        return new Measurement(
            header.Margin, footer.Margin,
            Bounds(Named<FrameworkElement>(view, "DocumentIdentityPanel"), view).Left,
            Bounds(cards, view).Left,
            chips.Select(chip => ReadFrame(view, chip, "chip")).ToArray(),
            visibleCards.Select(card => ReadFrame(view, card, "card")).ToArray(),
            emptyFrames);
    }

    private static void Assert(Measurement m, EstimateView view, string scope)
    {
        var headerPadding = (Thickness)view.FindResource("LayoutPageHeaderPadding");
        var footerPadding = (Thickness)view.FindResource("LayoutDocumentFooterPadding");
        Require(m.HeaderMargin == headerPadding,
            $"{scope}: header margin {m.HeaderMargin} must equal LayoutPageHeaderPadding {headerPadding}.");
        Require(m.FooterMargin == footerPadding,
            $"{scope}: footer margin {m.FooterMargin} must equal LayoutDocumentFooterPadding {footerPadding}.");
        Require(Math.Abs(m.HeaderContentLeft - m.HeaderMargin.Left) <= 1,
            $"{scope}: header content starts at {m.HeaderContentLeft:0.#} DIP instead of the page inset {m.HeaderMargin.Left:0.#} DIP.");
        Require(Math.Abs(m.FooterContentLeft - m.FooterMargin.Left) <= 1,
            $"{scope}: totals cards start at {m.FooterContentLeft:0.#} DIP instead of the page inset {m.FooterMargin.Left:0.#} DIP.");

        Require(m.Chips.Length >= 2, $"{scope}: expected at least two visible header chips, got {m.Chips.Length}.");
        foreach (var chip in m.Chips)
        {
            Require(chip.Padding == new Thickness(9, 2, 9, 2),
                $"{scope}: {chip.Name} padding {chip.Padding} differs from the reviewed 9/2 chip inset.");
            Require(chip.BorderThickness == new Thickness(0),
                $"{scope}: {chip.Name} must not add a second border around the chip.");
            Require(chip.ChildLeft == chip.Padding.Left && chip.ChildTop == chip.Padding.Top,
                $"{scope}: {chip.Name} inner content starts at {chip.ChildLeft:0.#}/{chip.ChildTop:0.#} DIP; " +
                $"expected padding {chip.Padding.Left:0.#}/{chip.Padding.Top:0.#} with no duplicate inset.");
            Require(chip.BorderAncestors == 0,
                $"{scope}: {chip.Name} is wrapped by {chip.BorderAncestors} Border ancestor(s) that can repeat the page inset.");
        }

        Require(m.Cards.Length >= 4, $"{scope}: expected four visible totals cards, got {m.Cards.Length}.");
        var tilePadding = (Thickness)view.FindResource("LayoutTilePadding");
        foreach (var card in m.Cards)
        {
            Require(card.Padding == tilePadding,
                $"{scope}: {card.Name} padding {card.Padding} differs from LayoutTilePadding {tilePadding}.");
            var expectedBorder = card.Name == "TotalCard" ? 0 : 1;
            Require(card.BorderThickness == new Thickness(expectedBorder),
                $"{scope}: {card.Name} must own the reviewed {expectedBorder}-DIP frame.");
            Require(card.HasEffect,
                $"{scope}: {card.Name} must own its shadow; the frame and padding belong to the same Border.");
            Require(card.ChildLeft == card.Padding.Left + card.BorderThickness.Left &&
                    card.ChildTop == card.Padding.Top + card.BorderThickness.Top,
                $"{scope}: {card.Name} inner content starts at {card.ChildLeft:0.#}/{card.ChildTop:0.#} DIP; " +
                $"expected padding+border {card.Padding.Left + card.BorderThickness.Left:0.#}/" +
                $"{card.Padding.Top + card.BorderThickness.Top:0.#} with no duplicate inset.");
            Require(card.BorderAncestors == 0,
                $"{scope}: {card.Name} is wrapped by {card.BorderAncestors} Border ancestor(s) that can repeat the page inset.");
        }

        Require(m.EmptyFrames.Count == 0,
            $"{scope}: transparent padding-only frames repeat an outer inset: " + string.Join("; ", m.EmptyFrames));
    }

    private static FrameMetric ReadFrame(FrameworkElement root, Border frame, string role)
    {
        var child = frame.Child as FrameworkElement
            ?? throw new InvalidOperationException($"{role} {frame.Name} has no framework child.");
        // The layout slot is the padded content box, not the child's centered
        // render bounds, so it exposes a duplicated inset directly.
        var slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(child);
        var ancestors = 0;
        for (DependencyObject? current = VisualTreeHelper.GetParent(frame); current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is Border { TemplatedParent: null } && ReferenceEquals(current, root) == false) ancestors++;
            if (ReferenceEquals(current, root)) break;
        }
        return new FrameMetric(frame.Name, role, frame.Padding, frame.BorderThickness,
            slot.Left, slot.Top, frame.Effect is not null, ancestors);
    }

    /// <summary>
    /// A padding-only frame is a Border with no visible chrome that adds an inset
    /// inside another frame that already owns an inset. This is exactly the
    /// duplicated page padding SPACE-11 removes. Template-internal borders are
    /// excluded because their padding is part of the control chrome.
    /// </summary>
    private static List<string> EmptyFrames(EstimateView view)
    {
        var found = new List<string>();
        foreach (var border in Descendants<Border>(view).Where(b => b.TemplatedParent is null))
        {
            var transparent = border.Background is null ||
                border.Background is SolidColorBrush { Color.A: 0 };
            var noChrome = border.BorderThickness == new Thickness(0) && border.CornerRadius == new CornerRadius(0);
            if (!transparent || !noChrome || !HasInset(border.Padding)) continue;
            for (DependencyObject? current = VisualTreeHelper.GetParent(border); current is not null;
                 current = VisualTreeHelper.GetParent(current))
            {
                if (current is Border outer && outer.TemplatedParent is null && HasInset(outer.Padding))
                {
                    found.Add($"{border.Name} inside {outer.Name}");
                    break;
                }
                if (ReferenceEquals(current, view)) break;
            }
        }
        return found;
    }

    private static bool HasInset(Thickness padding) =>
        padding.Left != 0 || padding.Top != 0 || padding.Right != 0 || padding.Bottom != 0;

    private static Rect Bounds(FrameworkElement element, FrameworkElement ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        root.FindName(name) as T ?? throw new InvalidOperationException(name + " was not found.");

    private static void Render(FrameworkElement root, string path)
    {
        foreach (var dpi in new[] { 96, 120, 144 })
        {
            var bitmap = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi / 96d)),
                Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi / 96d)),
                dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var target = dpi == 96 ? path : Path.Combine(
                Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + $"-{dpi}.png");
            using var stream = File.Create(target);
            encoder.Save(stream);
        }
    }

    private static void Write(string path, Measurement m)
    {
        using var writer = new StreamWriter(path);
        writer.WriteLine($"headerMargin\t{m.HeaderMargin}");
        writer.WriteLine($"footerMargin\t{m.FooterMargin}");
        writer.WriteLine($"headerContentLeft\t{m.HeaderContentLeft:0.##}");
        writer.WriteLine($"footerContentLeft\t{m.FooterContentLeft:0.##}");
        writer.WriteLine("role\tname\tpadding\tborder\tchildLeft\tchildTop\teffect\tborderAncestors");
        foreach (var frame in m.Chips.Concat(m.Cards))
            writer.WriteLine($"{frame.Role}\t{frame.Name}\t{frame.Padding}\t{frame.BorderThickness}\t" +
                $"{frame.ChildLeft:0.##}\t{frame.ChildTop:0.##}\t{frame.HasEffect}\t{frame.BorderAncestors}");
        writer.WriteLine("emptyFrames\t" + string.Join("; ", m.EmptyFrames));
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record Measurement(
        Thickness HeaderMargin, Thickness FooterMargin, double HeaderContentLeft, double FooterContentLeft,
        FrameMetric[] Chips, FrameMetric[] Cards,
        List<string> EmptyFrames);

    private sealed record FrameMetric(
        string Name, string Role, Thickness Padding, Thickness BorderThickness,
        double ChildLeft, double ChildTop, bool HasEffect, int BorderAncestors);
}
