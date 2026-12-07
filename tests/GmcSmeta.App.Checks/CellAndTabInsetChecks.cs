using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// SPACE-08/09 acceptance: a grid cell owns exactly one inset in display and
/// edit mode, the header keeps its own 6/8 inset, and the shared tab pane keeps
/// Padding=0 with a single 14/7 header inset. Measured on the real Estimate and
/// shared tab styles without SQL; 96/120/144 DPI evidence is rendered.
/// </summary>
internal static class CellAndTabInsetChecks
{
    private const double Tolerance = 0.6;

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "space08_09"));
        if (writeEvidence) Directory.CreateDirectory(output);

        AuditCells(output, writeEvidence);
        AuditTabs(output, writeEvidence);

        Console.WriteLine("PASS SPACE-08/09: Estimate cells use 4/4 display and zero editor inset, " +
            "headers keep 6/8, the shared tab pane keeps Padding=0, tab headers use one 14/7 inset, " +
            "and the body adds no second margin.");
        if (writeEvidence) Console.WriteLine("SPACE-08/09 evidence: " + output);
    }

    private static void AuditCells(string output, bool writeEvidence)
    {
        var connection = "Data Source=.;Initial Catalog=GmcSmeta_Space08;Integrated Security=true;TrustServerCertificate=true";
        var page = new EstimateView(new SqlConnection(connection),
            new DocRow(1, 1, "kp", "КП", "", "", "", "", false, 0, 0, 0, 0), connection);
        var cellStyle = (Style)page.FindResource("EstimateCell");
        var moneyStyle = (Style)page.FindResource("Money");
        var editorStyle = (Style)page.FindResource("EstimateGridEditor");
        var headerStyle = (Style)page.FindResource(typeof(DataGridColumnHeader));

        var item = new CellRow { Value = 1234.5m };
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            RowHeaderWidth = 0,
            Width = 300,
            Height = 60,
            Background = Brushes.White,
            ColumnHeaderHeight = 36,
            RowHeight = 34,
        };
        var column = new DataGridTextColumn
        {
            Header = "Сумма",
            Binding = new Binding(nameof(CellRow.Value)),
            Width = 180,
            CellStyle = cellStyle,
            ElementStyle = moneyStyle,
            EditingElementStyle = editorStyle,
            HeaderStyle = headerStyle,
        };
        grid.Columns.Add(column);
        grid.ItemsSource = new[] { item };

        var host = new Border { Background = Brushes.White, Child = grid };
        try
        {
            Layout(host, 320, 100);
            grid.UpdateLayout();
            var row = grid.ItemContainerGenerator.ContainerFromIndex(0) as DataGridRow
                ?? throw new InvalidOperationException("SPACE-08: the data row was not generated.");
            row.ApplyTemplate();
            var cell = Descendants<DataGridCell>(row).FirstOrDefault()
                ?? throw new InvalidOperationException("SPACE-08: the cell was not generated.");
            cell.ApplyTemplate();

            Require(cell.Padding == new Thickness(4, 4, 4, 4),
                $"SPACE-08: EstimateCell padding is {cell.Padding}, expected 4/4.");
            var presenter = Descendants<ContentPresenter>(cell).FirstOrDefault()
                ?? throw new InvalidOperationException("SPACE-08: the cell presenter is missing.");
            var content = Bounds(presenter, cell);
            Require(presenter.Margin == new Thickness(0) && Math.Abs(content.Left - 4) <= Tolerance,
                $"SPACE-08: display content starts at {content.Left:0.#} DIP, expected one 4-DIP inset.");
            var text = Descendants<TextBlock>(cell).FirstOrDefault()
                ?? throw new InvalidOperationException("SPACE-08: the money display is missing.");
            Require(text.Margin == new Thickness(0) && text.Padding == new Thickness(0),
                $"SPACE-08: the money TextBlock adds margin {text.Margin} / padding {text.Padding}.");
            Require(text.TextAlignment == TextAlignment.Right && text.HorizontalAlignment == HorizontalAlignment.Stretch,
                $"SPACE-08: the money display uses {text.TextAlignment}/{text.HorizontalAlignment}, expected right/stretch.");
            var available = cell.ActualWidth - 8;
            // A data grid reserves one device pixel for its right hand gridline.
            Require(available > 0 && Math.Abs(content.Width - available) <= 1.1,
                $"SPACE-08: display width is {content.Width:0.#} DIP in a {cell.ActualWidth:0.#}-DIP cell, expected {available:0.#}.");
            var displayText = text.Text;

            grid.CurrentCell = new DataGridCellInfo(item, column);
            Require(grid.BeginEdit(), "SPACE-08: the cell editor did not start.");
            grid.UpdateLayout();
            var editor = Descendants<TextBox>(cell).FirstOrDefault()
                ?? throw new InvalidOperationException("SPACE-08: the editor was not generated.");
            Require(editor.Padding == new Thickness(0) && editor.Margin == new Thickness(0),
                $"SPACE-08: the editor adds padding {editor.Padding} / margin {editor.Margin}.");
            Require(Math.Abs(Bounds(editor, cell).Left - 4) <= Tolerance,
                $"SPACE-08: editor left is {Bounds(editor, cell).Left:0.#} DIP, expected one 4-DIP inset.");
            Require(Math.Abs(Bounds(editor, cell).Width - available) <= 1.1,
                $"SPACE-08: editor width is {Bounds(editor, cell).Width:0.#} DIP, expected {available:0.#}.");
            Require(editor.Text == displayText,
                $"SPACE-08: display text '{displayText}' does not match edit text '{editor.Text}'.");
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);

            // A long note keeps its full value in the model/text block while the
            // shared note style trims it at the cell edge instead of widening.
            var noteStyle = (Style)page.FindResource("EstimateNoteDisplay");
            var note = new TextBlock
            {
                Style = noteStyle,
                Text = "Длинное примечание, которое не помещается в узкую колонку целиком",
            };
            var noteHost = new Border { Width = 70, Height = 24, Child = note, Background = Brushes.White };
            Layout(noteHost, 70, 24);
            Require(note.TextTrimming == TextTrimming.CharacterEllipsis && note.Margin == new Thickness(0),
                $"SPACE-08: the note uses trimming {note.TextTrimming} / margin {note.Margin}.");
            Require(note.ActualWidth <= noteHost.ActualWidth + Tolerance && note.Text.StartsWith("Длинное"),
                "SPACE-08: the note lost its value or overflowed its host.");
            Require(noteStyle.Setters.OfType<Setter>().Any(setter =>
                setter.Property == TextBlock.ForegroundProperty),
                "SPACE-08: the note lost its muted foreground role.");

            var header = Descendants<DataGridColumnHeader>(grid).FirstOrDefault()
                ?? throw new InvalidOperationException("SPACE-08: the column header was not generated.");
            header.ApplyTemplate();
            Require(header.Padding == new Thickness(6, 8, 6, 8),
                $"SPACE-08: header padding is {header.Padding}, expected 6/8.");
            var headerContent = Descendants<ContentPresenter>(header).FirstOrDefault()
                ?? throw new InvalidOperationException("SPACE-08: the header presenter is missing.");
            Require(headerContent.Margin == new Thickness(0) &&
                Math.Abs(Bounds(headerContent, header).Left - 6) <= Tolerance,
                "SPACE-08: the header presenter adds a second inset.");

            Console.WriteLine($"PASS SPACE-08 cells: 4/4 display inset, money margin 0, editor margin/padding 0, header 6/8.");
            if (writeEvidence)
                Render(host, Path.Combine(output, "space08-estimate-cells.png"));
        }
        finally
        {
            host.Child = null;
            grid.ItemsSource = null;
        }
    }

    private static void AuditTabs(string output, bool writeEvidence)
    {
        var tabs = new TabControl
        {
            Style = (Style)Application.Current.FindResource("PythonTabbedPane"),
            Width = 420,
            Height = 180,
            Background = Brushes.White,
        };
        var first = new TabItem { Header = "Основное", Content = new TextBlock { Text = "Содержимое", Margin = new Thickness(12, 10, 12, 10) } };
        var second = new TabItem { Header = "Материалы", Content = new TextBlock { Text = "Второе" } };
        tabs.Items.Add(first);
        tabs.Items.Add(second);
        tabs.SelectedIndex = 0;

        var host = new Border { Background = Brushes.White, Child = tabs };
        try
        {
            Layout(host, 460, 220);
            first.ApplyTemplate();
            first.UpdateLayout();

            Require(tabs.Padding == new Thickness(0),
                $"SPACE-09: TabControl padding is {tabs.Padding}, expected 0.");
            Require(tabs.Margin == new Thickness(0),
                $"SPACE-09: TabControl adds outer margin {tabs.Margin}.");
            Require(first.Padding == new Thickness(14, 7, 14, 7),
                $"SPACE-09: tab header padding is {first.Padding}, expected the shared 14/7.");
            Require(first.Margin == new Thickness(0) && second.Margin == new Thickness(0),
                "SPACE-09: tab headers add a second margin.");

            var panel = Descendants<TabPanel>(tabs).FirstOrDefault()
                ?? throw new InvalidOperationException("SPACE-09: the tab panel is missing.");
            panel.UpdateLayout();
            var firstBounds = Bounds(first, panel);
            var secondBounds = Bounds(second, panel);
            var headerGap = secondBounds.Left - firstBounds.Right;
            Require(Math.Abs(headerGap) <= Tolerance,
                $"SPACE-09: adjacent tab headers add {headerGap:0.#} DIP on top of their padding.");

            var bodyPresenter = (ContentPresenter?)tabs.Template.FindName("PART_SelectedContentHost", tabs)
                ?? throw new InvalidOperationException("SPACE-09: the tab content presenter is missing.");
            var body = VisualTreeHelper.GetParent(bodyPresenter) as Border
                ?? throw new InvalidOperationException("SPACE-09: the tab body border is missing.");
            Require(body.Child == bodyPresenter,
                "SPACE-09: the selected-content presenter is not the body border child.");
            Require(body.Margin == new Thickness(0, -1, 0, 0),
                $"SPACE-09: tab body margin is {body.Margin}, expected the shared -1 overlap.");
            Require(body.Padding == new Thickness(0),
                $"SPACE-09: tab body padding is {body.Padding}, expected 0.");
            Require(bodyPresenter.Margin == new Thickness(0),
                $"SPACE-09: tab content presenter margin is {bodyPresenter.Margin}, expected 0.");
            var bodyBounds = Bounds(body, tabs);
            var panelBounds = Bounds(panel, tabs);
            Require(Math.Abs(bodyBounds.Top - (panelBounds.Bottom - 1)) <= Tolerance,
                $"SPACE-09: body top is {bodyBounds.Top:0.#}, expected one DIP under the headers at {panelBounds.Bottom - 1:0.#}.");
            Require(Math.Abs(bodyBounds.Width - tabs.ActualWidth) <= Tolerance,
                $"SPACE-09: body width {bodyBounds.Width:0.#} does not fill the {tabs.ActualWidth:0.#}-DIP pane.");

            Console.WriteLine($"PASS SPACE-09 tabs: Padding=0, header 14/7 with gap {headerGap:0.#} DIP, body inset 0.");
            if (writeEvidence)
                Render(host, Path.Combine(output, "space09-tab-pane.png"));
        }
        finally
        {
            host.Child = null;
        }
    }

    private static void Layout(FrameworkElement root, double width, double height)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
        }
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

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

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class CellRow
    {
        public decimal Value { get; set; }
    }
}
