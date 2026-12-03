using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class ExcelScheduleParityChecks
{
    internal static void Run()
    {
        CheckReferenceFiles();
        var file = Path.Combine(Path.GetTempPath(), "gmc-synthetic-schedule-" + Guid.NewGuid().ToString("N") + ".xlsx");
        var owner = new Window { Width = 400, Height = 200, ShowInTaskbar = false };
        try
        {
            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.AddWorksheet("Спецификация");
                sheet.Cell(1, 1).Value = "Спецификация материалов и оборудования";
                var headers = new[] { "Поз.", "Наименование", "Тип, марка", "Код", "Завод", "Ед.", "Кол-во" };
                for (var index = 0; index < headers.Length; index++) sheet.Cell(2, index + 1).Value = headers[index];
                var row = 3;
                for (var system = 0; system < 39; system++)
                {
                    sheet.Cell(row++, 1).Value = "П" + (system + 1);
                    for (var index = 0; index < (system < 4 ? 7 : 6); index++)
                    {
                        sheet.Cell(row, 1).Value = "-";
                        sheet.Cell(row, 2).Value = "Воздуховод";
                        sheet.Cell(row, 3).Value = "450x900";
                        sheet.Cell(row, 6).Value = "м";
                        sheet.Cell(row++, 7).Value = 2.5;
                    }
                }
                workbook.SaveAs(file);
            }
            var parsed = ExcelWorkbookReader.Read(file, CancellationToken.None);
            Check(parsed.Blocks.Count == 1 && parsed.Blocks[0].VolumesOnly && parsed.Blocks[0].Ok,
                "Headered XLSX did not open as quantities-only schedule");
            Check(parsed.Blocks[0].PositionCount == 238 && parsed.Blocks[0].Sections.Count == 39,
                "XLSX reader lost schedule rows or systems");
            var reference = Environment.GetEnvironmentVariable("GMC_EXCEL_REFERENCE_ORACLE");
            if (!string.IsNullOrEmpty(reference))
            {
                using var localFiles = JsonDocument.Parse(File.ReadAllText(reference));
                parsed = ExcelWorkbookReader.Read(localFiles.RootElement[0].GetProperty("path").GetString()!, CancellationToken.None);
            }
            owner.Show();
            var preview = new ExcelImportPreviewWindow(owner, parsed, [], [], null,
                new Dictionary<long, IReadOnlySet<string>>(), []);
            preview.Loaded += (_, _) => preview.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var options = Field<WrapPanel>(preview, "_documentOptions");
                var mode = Field<ComboBox>(preview, "_m2Mode");
                Check(options.Visibility == Visibility.Collapsed, "KP shows irrelevant annex/legal fields");
                Check(mode.Items.Count == 3 && mode.SelectedIndex == 0, "Area choices/default differ from Python");
                Check(preview.Choices.Count == 1 && preview.Choices[0].M2Mode == "", "Valid schedule is not selected by default");
                var button = Field<Button>(preview, "_confirm");
                void Import() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var name = Field<TextBox>(preview, "_newName");
                var originalName = name.Text;
                name.Text = "";
                CheckPrompt(Import, "Укажите название нового объекта.", 1);
                name.Text = originalName;
                var row = Field<DataGrid>(preview, "_table").Items[0];
                var selected = row.GetType().GetProperty("Selected")!;
                selected.SetValue(row, false);
                CheckPrompt(Import, "Не отмечено ни одного КП для загрузки.", 1);
                selected.SetValue(row, true);
                var checks = parsed.Blocks[0].Checks.ToArray();
                parsed.Blocks[0].Checks.Clear();
                parsed.Blocks[0].Checks.Add(new(false, "Synthetic mismatch"));
                CheckPrompt(Import, "Всё равно загрузить?", 7);
                Check(preview.IsVisible, "No on a totals mismatch closed the preview");
                parsed.Blocks[0].Checks.Clear();
                parsed.Blocks[0].Checks.AddRange(checks);
                mode.SelectedIndex = 1;
                Check(preview.Choices[0].M2Mode == "sys", "Per-system option not applied");
                mode.SelectedIndex = 2;
                Check(preview.Choices[0].M2Mode == "all", "Whole-KP option not applied");
                preview.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)preview.ActualWidth, (int)preview.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(preview);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                Directory.CreateDirectory("outputs");
                using (var output = File.Create("outputs/excel-schedule-preview.png")) encoder.Save(output);
                Import();
            }));
            Check(preview.ShowDialog() == true, "Valid schedule was not accepted directly");
            var cancel = new ExcelImportPreviewWindow(owner, parsed, [], [], null,
                new Dictionary<long, IReadOnlySet<string>>(), []);
            cancel.Loaded += (_, _) => cancel.Dispatcher.BeginInvoke(new Action(() => cancel.DialogResult = false));
            Check(cancel.ShowDialog() == false, "Cancel did not close the preview");
            Console.WriteLine("PASS Excel schedule: real XLSX 238 rows / 39 systems; WPF preview, empty name/selection, totals No, three area options, accept and cancel");
        }
        finally { owner.Close(); File.Delete(file); }
    }

    private static T Field<T>(object instance, string name) => (T)instance.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    private static void Check(bool success, string detail)
    { if (!success) throw new InvalidOperationException(detail); }

    private static void CheckReferenceFiles()
    {
        var oracle = Environment.GetEnvironmentVariable("GMC_EXCEL_REFERENCE_ORACLE");
        if (string.IsNullOrEmpty(oracle)) return;
        using var json = JsonDocument.Parse(File.ReadAllText(oracle));
        foreach (var file in json.RootElement.EnumerateArray())
        {
            var parsed = ExcelWorkbookReader.Read(file.GetProperty("path").GetString()!, CancellationToken.None);
            var block = parsed.Blocks.Single(b => b.Sheet == file.GetProperty("sheet").GetString() && b.VolumesOnly);
            var expected = file.GetProperty("positions").EnumerateArray().ToArray();
            var positions = block.Sections.SelectMany(s => s.Positions.Select(p => (Section: s.Name, Position: p))).ToArray();
            Check(block.Ok && positions.Length == expected.Length, "Local schedule count/check differs from Python");
            Check(block.Sections.Count == file.GetProperty("systems").GetInt32(), "Local system count differs from Python");
            for (var index = 0; index < positions.Length; index++)
            {
                var (section, position) = positions[index];
                var item = expected[index];
                Check(section == item.GetProperty("system").GetString() && position.Name == item.GetProperty("name").GetString() &&
                    position.Unit == item.GetProperty("unit").GetString() && position.Quantity == item.GetProperty("qty").GetDecimal() &&
                    position.SourceRow == item.GetProperty("row").GetInt32(), "Local schedule row differs from Python: " + index);
                var area = Area.RowArea(position.Name, position.Unit, (double)position.Quantity, null);
                var reference = item.GetProperty("area");
                Check(reference.ValueKind == JsonValueKind.Null ? area is null : area.HasValue && Math.Abs(area.Value - reference.GetDouble()) < 1e-9,
                    "Local schedule area differs from Python: " + index);
            }
            Console.WriteLine($"PASS local reference {Path.GetFileName(parsed.FileName)}: {positions.Length} positions / {block.Sections.Count} systems; names, units, quantities, rows and Python areas");
        }
    }

    // This runner is launched on an isolated desktop. Only native dialogs of
    // its own UI thread are inspected and answered; user windows are untouched.
    private static void CheckPrompt(Action open, string expected, int response)
    {
        Console.WriteLine("Checking import prompt: " + expected);
        var thread = GetCurrentThreadId();
        var seen = false;
        var text = "";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        timer.Tick += (_, _) => EnumThreadWindows(thread, (window, _) =>
        {
            var type = new StringBuilder(32);
            GetClassName(window, type, type.Capacity);
            if (!IsWindowVisible(window) || type.ToString() != "#32770") return true;
            var content = new StringBuilder();
            EnumChildWindows(window, (child, _) =>
            {
                var label = new StringBuilder(2048);
                GetWindowText(child, label, label.Capacity);
                content.AppendLine(label.ToString());
                return true;
            }, 0);
            text = content.ToString();
            Console.WriteLine("Answering import prompt: " + text.Replace(Environment.NewLine, " / "));
            seen = true;
            timer.Stop();
            EndDialog(window, response);
            return false;
        }, 0);
        timer.Start();
        try { open(); Check(seen && text.Contains(expected), "Unexpected import prompt: " + text); }
        finally { timer.Stop(); }
    }
    private delegate bool Visitor(nint window, nint state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, Visitor visitor, nint state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, Visitor visitor, nint state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder value, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder value, int capacity);
    [DllImport("user32.dll")] private static extern bool EndDialog(nint window, nint result);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
}
