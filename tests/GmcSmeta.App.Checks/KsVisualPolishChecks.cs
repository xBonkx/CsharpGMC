using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using GmcSmeta.App;

internal static class KsVisualPolishChecks
{
    internal static void Run()
    {
        var view = new ActsEditorView { Background = System.Windows.Media.Brushes.WhiteSmoke };
        ((FrameworkElement)view.FindName("EditorRoot")).Visibility = Visibility.Visible;
        ((FrameworkElement)view.FindName("EmptyPanel")).Visibility = Visibility.Collapsed;
        ((FrameworkElement)view.FindName("ActLoadingPanel")).Visibility = Visibility.Collapsed;
        ((FrameworkElement)view.FindName("ListToggle")).Visibility = Visibility.Collapsed;
        ((TextBlock)view.FindName("ActCaption")).Text = "КС-2 № 11.3 от 30.11.2026";
        ((TextBlock)view.FindName("ActSub")).Text = "Приложение 3 · период 01.11.2026 — 30.11.2026";
        ((TextBlock)view.FindName("TotalValue")).Text = "2 111 890,14";
        ((TextBlock)view.FindName("MatValue")).Text = "2 111 890,14";
        var grid = (DataGrid)view.FindName("ActGrid");
        grid.Columns[1].Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        grid.ItemsSource = new[]
        {
            new KsRowVm { Name = "Вентиляция", IsSection = true },
            new KsRowVm { Num = "1", Name = "Воздуховод прямоугольный 200×150", Unit = "м", QtyByKp = "60,5", Now = "20", Left = "40,5", Price = "953,62", Amount = "19 072,40" },
            new KsRowVm { Num = "2", Name = "Монтаж воздуховодов из оцинкованной стали", Unit = "м2", QtyByKp = "77,82", Now = "46,68", Left = "31,14", Price = "1 109,17", Amount = "51 776,06" },
        };
        if (view.FindName("SignedProgress") is not null || view.FindName("DoneCaption") is not null)
            throw new Exception("Removed KS progress card returned.");
        var output = Environment.GetEnvironmentVariable("GMC_KS_VISUAL_OUTPUT");
        foreach (var (width, dpi) in new[] { (1280, 96), (900, 144), (620, 192) })
        {
            view.Measure(new Size(width, 660));
            view.Arrange(new Rect(0, 0, width, 660));
            view.UpdateLayout();
            var edit = (Button)view.FindName("PropsButton");
            var header = (Grid)view.FindName("ActHeaderBar");
            var origin = edit.TranslatePoint(new Point(), header);
            if (origin.X < -1 || origin.X + edit.ActualWidth > header.ActualWidth + 1)
                throw new Exception("KS properties button clipped at width " + width);
            if (output is null) continue;
            Directory.CreateDirectory(output);
            var bitmap = new RenderTargetBitmap(width * dpi / 96, 660 * dpi / 96, dpi, dpi,
                System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, $"ks-{width}-{dpi}.png"));
            encoder.Save(stream);
        }
        Console.WriteLine("KS header/footer layout at 1280/900/620 DIP and 96/144/192 rendering DPI OK (synthetic, no SQL).");
    }
}
