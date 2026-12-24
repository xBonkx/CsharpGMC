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
        CheckEquipmentTotalsAndWarnings();
        CheckSpecificationFormulaReferences();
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
            var (fingerprint, parsed) = ExcelWorkbookReader.ReadWithFingerprint(file, CancellationToken.None);
            Check(fingerprint == GmcSmeta.Core.Db.SqlServerExcelExistingUpdate.FileFingerprint(file),
                "Fingerprint differs from the workbook used by the parser");
            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                try
                {
                    ExcelWorkbookReader.ReadWithFingerprint(file, canceled.Token);
                    throw new InvalidOperationException("Canceled workbook read returned a result");
                }
                catch (OperationCanceledException) { }
            }
            Check(parsed.Blocks.Count == 1 && parsed.Blocks[0].VolumesOnly && parsed.Blocks[0].Ok,
                "Headered XLSX did not open as quantities-only schedule");
            Check(parsed.Blocks[0].PositionCount == 238 && parsed.Blocks[0].Sections.Count == 39,
                "XLSX reader lost schedule rows or systems");
            // A successful parse must release the source handle, and a later
            // file version must not share the fingerprint of the displayed rows.
            using (var workbook = new XLWorkbook(file))
            {
                workbook.Worksheet(1).Cell(4, 7).Value = 3.5;
                workbook.Save();
            }
            var (changedFingerprint, changed) = ExcelWorkbookReader.ReadWithFingerprint(file, CancellationToken.None);
            Check(changedFingerprint != fingerprint &&
                changed.Blocks.Single().Sections.SelectMany(s => s.Positions).First().Quantity == 3.5m,
                "Changed workbook did not produce its own fingerprint and rows");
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
                Check(mode.Items.Count == 5 && mode.SelectedIndex == 0, "Area choices/default differ from Python");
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
                mode.SelectedIndex = 3;
                Check(preview.Choices[0].M2Mode == "sys_rect", "Rectangular per-system option not applied");
                mode.SelectedIndex = 4;
                Check(preview.Choices[0].M2Mode == "all_rect", "Rectangular whole-KP option not applied");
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

    private static void CheckSpecificationFormulaReferences()
    {
        var path=Path.Combine(Path.GetTempPath(),"gmc-spec-formula-"+Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            using(var workbook=new XLWorkbook())
            {
                var sheet=workbook.AddWorksheet("Спецификация");
                var headers=new[]{"№","Наименование","Ед.","Количество","Цена","Всего"};
                for(int c=0;c<headers.Length;c++)sheet.Cell(1,c+1).Value=headers[c];
                sheet.Cell(2,2).Value="П1";
                sheet.Cell(3,1).Value=1;sheet.Cell(3,2).Value="Труба";sheet.Cell(3,3).Value="м";
                sheet.Cell(3,4).FormulaA1="D4*2"; // existing source depends on the new source row
                sheet.Cell(3,5).Value=10;sheet.Cell(3,6).FormulaA1="D3*E3";
                sheet.Cell(4,1).Value=2;sheet.Cell(4,2).Value="Отвод";sheet.Cell(4,3).Value="м";
                sheet.Cell(4,4).Value=3;sheet.Cell(4,5).Value=4;sheet.Cell(4,6).FormulaA1="D4*E4";
                sheet.Cell(5,2).Value="Итого";sheet.Cell(5,6).FormulaA1="SUM(F3:F4)";
                using var output=File.Create(path);
                workbook.SaveAs(output,new SaveOptions{EvaluateFormulasBeforeSaving=true});
            }
            var valid=ExcelWorkbookReader.Read(path,CancellationToken.None);
            var block=valid.Blocks.Single();
            var positions=block.Sections.SelectMany(s=>s.Positions).ToArray();
            Check(!block.HasUnusableFormulaCache && positions.Select(p=>p.Quantity).SequenceEqual(new[]{6m,3m}) &&
                positions.Select(p=>p.SourceRow).SequenceEqual(new[]{3,4}),
                "Valid cached formula lost its exact source row or referenced quantity");
            var source=GmcSmeta.Core.Db.ExcelExistingUpdatePlan.Flatten([block]);
            var old=new GmcSmeta.Core.Db.ExcelExistingDbRow(120,14,null,"П1","","1","Труба","м",6m,10m,null,null,"","",3,
                GmcSmeta.Core.Db.ExcelSourceIdentity.Initial("{}","Труба",6m),false,false,true);
            var plan=GmcSmeta.Core.Db.ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),[old],source,["П1"]);
            var append=GmcSmeta.Core.Db.SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,[new(14,null,"П1",null)]);
            Check(append is not null && append.Added.PositionCount==1 && append.Kept.Single().Existing.Id==old.Id,
                "Valid cached formula reference prevented exact independent append");
            var pristine=File.ReadAllBytes(path);
            foreach(bool staleNumber in new[]{true,false})
            {
                File.WriteAllBytes(path,pristine);
                // Simulate a real saved XLSX error and a broken reference whose
                // old numeric cache survived an external workbook edit.
                using(var archive=System.IO.Compression.ZipFile.Open(path,System.IO.Compression.ZipArchiveMode.Update))
                {
                    const string part="xl/worksheets/sheet1.xml";
                    var entry=archive.GetEntry(part)!;
                    System.Xml.Linq.XDocument xml;
                    using(var input=entry.Open())xml=System.Xml.Linq.XDocument.Load(input);
                    var ns=xml.Root!.Name.Namespace;
                    var cell=xml.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")=="D3");
                    if(staleNumber)cell.Element(ns+"f")!.Value="#REF!*2";
                    else
                    {
                        cell.SetAttributeValue("t","e");
                        cell.Element(ns+"v")!.Value="#REF!";
                    }
                    entry.Delete();
                    using var output=archive.CreateEntry(part).Open();
                    xml.Save(output);
                }
                var broken=ExcelWorkbookReader.Read(path,CancellationToken.None);
                var invalid=broken.Blocks.Single();
                Check(invalid.HasUnusableFormulaCache && broken.Notes.Any(n=>n.Contains("ошибкой расчёта или ссылки")) &&
                    invalid.Checks.Any(c=>!c.Passed && c.Description.Contains("ошибкой расчёта или ссылки")),
                    "A broken reference with "+(staleNumber?"numeric cache":"error cache")+" was not detected");
            }
        }
        finally{File.Delete(path);}
    }

    private static void CheckEquipmentTotalsAndWarnings()
    {
        var path = Path.Combine(Path.GetTempPath(), "gmc-equipment-" + Guid.NewGuid().ToString("N") + ".xlsx");
        var owner = new Window { Width = 400, Height = 200, ShowInTaskbar = false };
        try
        {
            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.AddWorksheet("Вариант 1");
                object?[][] rows = [
                    ["Поз.", "Наименование", "Ед.", "Количество", "Цена", "Всего"],
                    [1, "Вентилятор", "шт", 2, 100, 200],
                    [null, "ИТОГО за оборудование:", null, null, null, 200],
                    [null, "Транспорт:", null, null, null, 20],
                    [null, "СМР:", null, null, null, 40],
                    [null, "Всего:", null, null, null, 260]
                ];
                for (var r = 0; r < rows.Length; r++)
                    for (var c = 0; c < rows[r].Length; c++)
                        if (rows[r][c] is { } value) sheet.Cell(r + 1, c + 1).Value = XLCellValue.FromObject(value);
                workbook.SaveAs(path);
            }
            owner.Show();
            ExcelImportResult Read() => ExcelWorkbookReader.Read(path, CancellationToken.None);
            void Preview(ExcelImportResult parsed, string? reason, bool accept)
            {
                var preview = new ExcelImportPreviewWindow(owner, parsed, [], [], null,
                    new Dictionary<long, IReadOnlySet<string>>(), []);
                preview.Loaded += (_, _) => preview.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var row = Field<DataGrid>(preview, "_table").Items[0];
                    var selected = row.GetType().GetProperty("Selected")!;
                    Check((bool)selected.GetValue(row)! == parsed.Blocks[0].Ok,
                        "Default selection does not reflect amount validation");
                    selected.SetValue(row, true);
                    void Import() => Field<Button>(preview, "_confirm").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (reason is not null)
                    {
                        CheckPrompt(Import, reason, 7, expectDefaultNo: true);
                        Check(preview.IsVisible, "No on a warning closed the preview");
                        if (accept) CheckPrompt(Import, "Всё равно загрузить?", 6, expectDefaultNo: true);
                        else preview.DialogResult = false;
                    }
                    else Import();
                }));
                Check(preview.ShowDialog() == accept, "Unexpected preview acceptance result");
            }
            var valid = Read();
            var block = valid.Blocks.Single();
            Check(block.Ok && block.CalculatedTotal == 260 && block.Smr == 40 && block.Transport == 20,
                "Real XLSX lost equipment/transport/work totals");
            Preview(valid, null, true);
            using (var workbook = new XLWorkbook(path))
            {
                workbook.Worksheet(1).Cell(6, 6).Value = 270;
                workbook.Save();
            }
            Preview(Read(), "Итого", true); // Both No and explicit Yes are tested.
            using (var workbook = new XLWorkbook(path))
            {
                workbook.Worksheet(1).Cell(6, 6).Value = 260;
                workbook.Worksheet(1).Cell(2, 6).Value = 210;
                workbook.Save();
            }
            Preview(Read(), "количество × цена", false);
            using (var workbook = new XLWorkbook(path))
            {
                workbook.Worksheet(1).Cell(2, 6).FormulaA1 = "D2*E2";
                workbook.Save(); // Intentionally do not evaluate or cache the formula.
            }
            var noCache = Read();
            Check(noCache.Notes.Any(n => n.Contains("без сохранённого результата")), "Missing formula cache was not detected");
            Check(noCache.Blocks.Single().Checks.Any(c => !c.Passed && c.Description.Contains("формулы")),
                "Missing formula cache is only informational");
            Preview(noCache, "формулы без сохранённого результата", false);
            Console.WriteLine("PASS Equipment totals XLSX and actual WPF warnings: valid direct acceptance, totals/row/cache mismatches, sheet and reason, default No, No keeps preview, explicit Yes accepts");
        }
        finally { owner.Close(); File.Delete(path); }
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
    private static void CheckPrompt(Action open, string expected, int response, bool expectDefaultNo = false)
    {
        Console.WriteLine("Checking import prompt: " + expected);
        var thread = GetCurrentThreadId();
        var seen = false;
        var text = "";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        timer.Tick += (_, _) =>
        {
            // Current application dialogs use the shared WPF theme; early
            // startup/fallback dialogs can still be native message boxes.
            var dialog = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.IsVisible && w.Owner is ExcelImportPreviewWindow);
            if (dialog is not null)
            {
                text = string.Join("\n", Descendants<TextBlock>(dialog).Select(label => label.Text));
                var buttons = Descendants<Button>(dialog).ToArray();
                if (expectDefaultNo)
                    Check(buttons.Single(b => b.IsDefault).Content?.ToString() == "Нет",
                        "An import warning does not default to No");
                var caption = response switch { 6 => "Да", 7 => "Нет", _ => "ОК" };
                seen = true;
                timer.Stop();
                Console.WriteLine("Answering themed import prompt: " + text.Replace("\n", " / "));
                buttons.Single(b => b.Content?.ToString() == caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
            EnumThreadWindows(thread, (window, _) =>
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
            if (expectDefaultNo)
                Check((SendMessage(window, 0x400, 0, 0).ToInt64() & 0xffff) == 7,
                    "An import warning does not default to No");
            Console.WriteLine("Answering import prompt: " + text.Replace(Environment.NewLine, " / "));
            seen = true;
            timer.Stop();
            EndDialog(window, response);
            return false;
            }, 0);
        };
        timer.Start();
        try { open(); Check(seen && text.Contains(expected), "Unexpected import prompt: " + text); }
        finally { timer.Stop(); }
    }
    private delegate bool Visitor(nint window, nint state);
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, uint message, nint wparam, nint lparam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, Visitor visitor, nint state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, Visitor visitor, nint state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder value, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder value, int capacity);
    [DllImport("user32.dll")] private static extern bool EndDialog(nint window, nint result);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
}
