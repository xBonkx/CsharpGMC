using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using GmcSmeta.App;

/// <summary>
/// SPACE-17 acceptance: a shared tile shadow is painted outside the card but
/// never changes its layout slot, its padding or the sibling gap. The equal-gap
/// panel is measured with and without the effect at 96/120/144 DPI, and the
/// rendered white card edge is compared with the layout bounds and with a
/// shadow-free render. Popup/window chrome is not part of this card contract.
/// </summary>
internal static class ShadowLayoutChecks
{
    private const double Tolerance = 0.6;
    private static readonly int[] Dpis = [96, 120, 144];
    private static readonly Color Page = Color.FromRgb(0xF4, 0xF6, 0xFA);

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "space17"));
        if (writeEvidence) Directory.CreateDirectory(output);

        AuditEqualGap(output, writeEvidence);
        AuditRenderedEdges(output, writeEvidence);

        Console.WriteLine("PASS SPACE-17: the production PythonTile shadow is 18/2/270/0.06 on the layout, " +
            "card slots and 10-DIP gaps are identical with and without the effect, and the rendered card edge " +
            "stays on the layout bound while the shadow paints only outside it at 96/120/144 DPI.");
        if (writeEvidence) Console.WriteLine("SPACE-17 evidence: " + output);
    }

    private static Border Tile(Style style) => new() { Style = style };

    private static void AuditEqualGap(string output, bool writeEvidence)
    {
        var style = (Style)Application.Current.FindResource("PythonTile");
        var panel = new EqualGapTilePanel { Columns = 3, Gap = 10 };
        var tiles = Enumerable.Range(0, 3).Select(_ => Tile(style)).ToArray();
        foreach (var tile in tiles) panel.Children.Add(tile);
        var host = new Border { Background = new SolidColorBrush(Page), Child = panel };

        Layout(host, 340, 120);
        var slots = tiles.Select(LayoutInformation.GetLayoutSlot).ToArray();
        Require(Math.Abs(slots[0].Width - slots[1].Width) <= Tolerance &&
            Math.Abs(slots[1].Width - slots[2].Width) <= Tolerance,
            "SPACE-17: visible cards must keep equal widths.");
        Require(Math.Abs(slots[1].Left - slots[0].Right - 10) <= Tolerance &&
            Math.Abs(slots[2].Left - slots[1].Right - 10) <= Tolerance,
            "SPACE-17: sibling gap must stay exactly 10 DIP.");
        Require(Math.Abs(slots[0].Left) <= Tolerance && Math.Abs(slots[2].Right - 340) <= Tolerance,
            "SPACE-17: the panel must align its first and last card to the page edge.");

        foreach (var tile in tiles)
        {
            var shadow = tile.Effect as DropShadowEffect
                ?? throw new InvalidOperationException("SPACE-17: PythonTile lost its DropShadowEffect.");
            Require(shadow.BlurRadius == 18 && shadow.ShadowDepth == 2 &&
                Math.Abs(shadow.Opacity - 0.06) < .001 && shadow.Direction == 270 &&
                shadow.Color == Color.FromRgb(15, 23, 42),
                "SPACE-17: the shared tile shadow must stay 18/2/270/0.06 #0F172A.");
            Require(tile.Padding == new Thickness(16, 11, 16, 11),
                $"SPACE-17: card padding must stay content-only, was {tile.Padding}.");
        }

        foreach (var tile in tiles) tile.Effect = null;
        Layout(host, 340, 120);
        var withoutEffect = tiles.Select(LayoutInformation.GetLayoutSlot).ToArray();
        for (var i = 0; i < tiles.Length; i++)
            Require(Math.Abs(withoutEffect[i].X - slots[i].X) <= Tolerance &&
                Math.Abs(withoutEffect[i].Y - slots[i].Y) <= Tolerance &&
                Math.Abs(withoutEffect[i].Width - slots[i].Width) <= Tolerance &&
                Math.Abs(withoutEffect[i].Height - slots[i].Height) <= Tolerance,
                $"SPACE-17: removing the shadow moved card {i + 1}.");

        foreach (var tile in tiles) tile.ClearValue(UIElement.EffectProperty);
        Layout(host, 340, 120);
        var restored = tiles.Select(LayoutInformation.GetLayoutSlot).ToArray();
        for (var i = 0; i < tiles.Length; i++)
            Require(Math.Abs(restored[i].X - slots[i].X) <= Tolerance &&
                Math.Abs(restored[i].Width - slots[i].Width) <= Tolerance,
                $"SPACE-17: restoring the shadow moved card {i + 1}.");

        if (writeEvidence) Render(host, Path.Combine(output, "space17-equal-gap.png"));
    }

    private static void AuditRenderedEdges(string output, bool writeEvidence)
    {
        var style = (Style)Application.Current.FindResource("PythonTile");
        var tile = Tile(style);
        var host = new Border
        {
            Background = new SolidColorBrush(Page),
            Padding = new Thickness(20),
            Child = tile,
        };
        Layout(host, 140, 110);
        var slot = LayoutInformation.GetLayoutSlot(tile);
        Require(Math.Abs(slot.Width - 100) <= Tolerance && Math.Abs(slot.Height - 70) <= Tolerance,
            $"SPACE-17: card must fill the padded 100x70 slot, was {slot.Width:0.#}x{slot.Height:0.#}.");
        var shadowedWidth = tile.ActualWidth;
        var shadowedHeight = tile.ActualHeight;

        foreach (var dpi in Dpis)
        {
            var (shadowed, width, height) = RenderPixels(host, dpi);
            var white = WhiteBounds(shadowed, width, height);
            var expectedLeft = (20 + 1) * dpi / 96d;
            var expectedTop = (20 + 1) * dpi / 96d;
            var expectedWidth = (100 - 2) * dpi / 96d;
            var expectedHeight = (70 - 2) * dpi / 96d;
            Require(white is not null, $"SPACE-17 {dpi} DPI: white card interior was not rendered.");
            var box = white!.Value;
            Require(Math.Abs(box.Left - expectedLeft) <= 3 && Math.Abs(box.Top - expectedTop) <= 3 &&
                Math.Abs(box.Width - expectedWidth) <= 4 && Math.Abs(box.Height - expectedHeight) <= 4,
                $"SPACE-17 {dpi} DPI: rendered card interior {box} differs from the layout slot " +
                $"({expectedLeft:0.#},{expectedTop:0.#},{expectedWidth:0.#}x{expectedHeight:0.#}).");
            Require(HasShadowBelow(shadowed, width, height, box, dpi),
                $"SPACE-17 {dpi} DPI: the 18-DIP shadow did not paint below the card.");
            if (writeEvidence) Save(shadowed, width, height, dpi, Path.Combine(output, "space17-card-edge.png"));

            tile.Effect = null;
            Layout(host, 140, 110);
            var (plain, plainWidth, plainHeight) = RenderPixels(host, dpi);
            var plainBox = WhiteBounds(plain, plainWidth, plainHeight)!.Value;
            Require(Math.Abs(plainBox.Left - box.Left) <= 2 && Math.Abs(plainBox.Top - box.Top) <= 2 &&
                Math.Abs(plainBox.Width - box.Width) <= 2 && Math.Abs(plainBox.Height - box.Height) <= 2,
                $"SPACE-17 {dpi} DPI: the shadow shifted the card's visible white edge.");
            Require(!HasShadowBelow(plain, plainWidth, plainHeight, plainBox, dpi),
                $"SPACE-17 {dpi} DPI: the shadow-free render still reports shadow pixels.");

            tile.ClearValue(UIElement.EffectProperty);
            Layout(host, 140, 110);
            Require(Math.Abs(tile.ActualWidth - shadowedWidth) <= Tolerance &&
                Math.Abs(tile.ActualHeight - shadowedHeight) <= Tolerance,
                $"SPACE-17 {dpi} DPI: the effect changed the card's actual size.");
        }
    }

    private readonly record struct Box(int Left, int Top, int Width, int Height);

    private static Box? WhiteBounds(byte[] pixels, int width, int height)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = (y * width + x) * 4;
            if (pixels[i] >= 250 && pixels[i + 1] >= 250 && pixels[i + 2] >= 250)
            {
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
        }
        return maxX < 0 ? null : new Box(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static bool HasShadowBelow(byte[] pixels, int width, int height, Box card, int dpi)
    {
        var scale = dpi / 96d;
        var x0 = Math.Max(0, card.Left + (int)Math.Round(6 * scale));
        var x1 = Math.Min(width - 1, card.Left + card.Width - (int)Math.Round(6 * scale));
        var y0 = Math.Min(height - 1, card.Top + card.Height + (int)Math.Round(2 * scale));
        var y1 = Math.Min(height - 1, card.Top + card.Height + (int)Math.Round(9 * scale));
        var baseline = Luminance(pixels, width, 4, height - 5);
        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
            if (Luminance(pixels, width, x, y) < baseline - 1.5) return true;
        return false;
    }

    private static double Luminance(byte[] pixels, int width, int x, int y)
    {
        var i = (y * width + x) * 4;
        return .0722 * pixels[i] + .7152 * pixels[i + 1] + .2126 * pixels[i + 2];
    }

    private static (byte[] Pixels, int Width, int Height) RenderPixels(FrameworkElement root, int dpi)
    {
        var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi / 96d));
        var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi / 96d));
        var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return (pixels, width, height);
    }

    private static void Render(FrameworkElement root, string path)
    {
        foreach (var dpi in Dpis)
        {
            var (pixels, width, height) = RenderPixels(root, dpi);
            Save(pixels, width, height, dpi, path);
        }
    }

    private static void Save(byte[] pixels, int width, int height, int dpi, string path)
    {
        var bitmap = BitmapSource.Create(width, height, dpi, dpi, PixelFormats.Pbgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var target = dpi == 96
            ? path
            : Path.Combine(Path.GetDirectoryName(path)!,
                Path.GetFileNameWithoutExtension(path) + $"-{dpi}.png");
        using var stream = File.Create(target);
        encoder.Save(stream);
    }

    private static void Layout(FrameworkElement root, double width, double height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
