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
using ExcelDataReader;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class ExcelScheduleParityChecks
{
    private static bool A1274FileOnly => Environment.GetEnvironmentVariable("GMC_A1274_FORMULA_CACHE") == "1";
    private static bool A1270FileOnly => Environment.GetEnvironmentVariable("GMC_A1270_OPENXML_CACHE") == "1";

    internal static void Run()
    {
        if (A1270FileOnly)
        {
            Check(!A1274FileOnly && Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1" &&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")) &&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_EXCEL_REFERENCE_ORACLE")) &&
                Application.Current.Windows.Count == 0,"A1270 requires its private file-only process, no SQL or external workbook, and no open windows");
            CheckA1270OpenXmlCache(false);
            CheckA1270OpenXmlCache(true);
            Check(Application.Current.Windows.Count==0,"A1270 file-only acceptance unexpectedly opened a window");
            Console.WriteLine("A1270_OPENXML_CACHE_PASS formats=2 valid=2 blank=2 error=2 ref_stale_numeric=2 exact_package=true no_expr=true no_macros=true sql=NONE windows=0");
            return;
        }
        if (A1274FileOnly)
        {
            Check(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1" &&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")) &&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_EXCEL_REFERENCE_ORACLE")) &&
                Application.Current.Windows.Count == 0, "A1274 requires a private process, no SQL or external workbook, and no open windows");
            // File-only exercises deliberately run before the unrelated Excel
            // preview windows (which would reach the real column profile).
            CheckLegacySpecificationFormulaReferences();
            CheckSpecificationFormulaReferences();
            Check(Application.Current.Windows.Count == 0, "A1274 file acceptance unexpectedly opened a window");
            Console.WriteLine("A1274_FILE_CACHE_PASS native_biff8=true native_error_codes=0x1D,0x17 ordinary_blanks=true cached_qty=6,3 shared_xlsx=true detached_append_refusal=true sql=NONE windows=0");
            return;
        }
        CheckEquipmentTotalsAndWarnings();
        CheckSpecificationFormulaReferences();
        CheckLegacySpecificationFormulaReferences();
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
                // Helpers in the header are outside the selected block. Its quantity
                // still depends on both caches and ultimately on the new source row.
                sheet.Cell(1,8).FormulaA1="D4";sheet.Cell(1,9).FormulaA1="H1";
                sheet.Cell(3,4).FormulaA1="I1*2";
                sheet.Cell(3,5).Value=10;sheet.Cell(3,6).FormulaA1="D3*E3";
                sheet.Cell(4,1).Value=2;sheet.Cell(4,2).Value="Отвод";sheet.Cell(4,3).Value="м";
                sheet.Cell(4,4).Value=3;sheet.Cell(4,5).Value=4;sheet.Cell(4,6).FormulaA1="D4*E4";
                sheet.Cell(5,2).Value="Итого";sheet.Cell(5,6).FormulaA1="SUM(F3:F4)";
                using var output=File.Create(path);
                workbook.SaveAs(output,new SaveOptions{EvaluateFormulasBeforeSaving=true});
            }
            var valid=ExcelWorkbookReader.Read(path,CancellationToken.None);
            var block=valid.Blocks.Single();
            CheckCachedReferenceAppend(block);
            Check(block.FormulaReview.Contains("5"),"Unverified aggregate formula must remain visible for manual review");
            var pristine=File.ReadAllBytes(path);
            foreach(string issue in new[]{"reference","stale","error","upstream","cycle","manual","unrelated"})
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
                    System.Xml.Linq.XElement Cell(string address)=>xml.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")==address);
                    var cell=Cell("D3");
                    if(issue=="stale")cell.Element(ns+"v")!.Value="9";
                    else if(issue=="reference")cell.Element(ns+"f")!.Value="#REF!*2";
                    else if(issue is "upstream" or "unrelated")
                    {
                        Cell("H1").Element(ns+"f")!.Value="99"; // cached as 3, not 99
                        if(issue=="unrelated")cell.Element(ns+"f")!.Value="D4*2";
                    }
                    else if(issue=="cycle")Cell("H1").Element(ns+"f")!.Value="I1"; // H1 and I1 both have a cache of 3
                    else if(issue=="manual")Cell("H1").Element(ns+"f")!.Value="SUM(D4:D4)";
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
                Check(invalid.FirstRow>1,"Header helper unexpectedly belongs to the selected block");
                if(issue is "manual" or "unrelated")
                {
                    Check(!invalid.HasUnusableFormulaCache && (issue!="manual" ||
                        System.Text.RegularExpressions.Regex.IsMatch(invalid.FormulaReview,@"\b3\b")),
                        "Manual verification did not follow only the referenced helpers: "+issue);
                    continue;
                }
                Check(invalid.HasUnusableFormulaCache && broken.Notes.Any(n=>n.Contains("ошибкой расчёта или ссылки")) &&
                    invalid.Checks.Any(c=>!c.Passed && c.Description.Contains("ошибкой расчёта или ссылки")),
                    "Invalid XLSX formula result was not detected: "+issue);
                if (A1274FileOnly) CheckBlockedReferenceAppend(invalid, "xlsx-"+issue);
            }
        }
        finally{File.Delete(path);}
    }

    // A genuine Open XML file in each supported format, with the physical
    // quantity D3 referring to the independent new source row D4. Conversion
    // to macro-enabled workbook format is performed by Open XML SDK; no macro
    // part is created, and the actual package type is independently verified.
    private static void CheckA1270OpenXmlCache(bool macroEnabled)
    {
        string format=macroEnabled?"xlsm":"xlsx";
        string workbookType=macroEnabled?"application/vnd.ms-excel.sheet.macroEnabled.main+xml":
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
        string? sheetPart=null;
        var path=Path.Combine(Path.GetTempPath(),"gmc-a1270-"+Guid.NewGuid().ToString("N")+"."+format);
        try
        {
            using(var workbook=new XLWorkbook())
            {
                var sheet=workbook.AddWorksheet("\u0421\u043f\u0435\u0446\u0438\u0444\u0438\u043a\u0430\u0446\u0438\u044f");
                var headers=new[]{"\u2116","\u041d\u0430\u0438\u043c\u0435\u043d\u043e\u0432\u0430\u043d\u0438\u0435","\u0415\u0434.","\u041a\u043e\u043b\u0438\u0447\u0435\u0441\u0442\u0432\u043e","\u0426\u0435\u043d\u0430","\u0412\u0441\u0435\u0433\u043e"};
                for(int c=0;c<headers.Length;c++)sheet.Cell(1,c+1).Value=headers[c];
                sheet.Cell(2,2).Value="\u041f1";
                sheet.Cell(3,1).Value=1;sheet.Cell(3,2).Value="\u0422\u0440\u0443\u0431\u0430";sheet.Cell(3,3).Value="\u043c";
                sheet.Cell(3,4).FormulaA1="D4*2";
                sheet.Cell(3,5).Value=10;sheet.Cell(3,6).FormulaA1="D3*E3";
                sheet.Cell(4,1).Value=2;sheet.Cell(4,2).Value="\u041e\u0442\u0432\u043e\u0434";sheet.Cell(4,3).Value="\u043c";
                sheet.Cell(4,4).Value=3;sheet.Cell(4,5).Value=4;sheet.Cell(4,6).FormulaA1="D4*E4";
                sheet.Cell(5,2).Value="\u0418\u0442\u043e\u0433\u043e";sheet.Cell(5,6).FormulaA1="SUM(F3:F4)";
                using var output=File.Create(path);
                workbook.SaveAs(output,new SaveOptions{EvaluateFormulasBeforeSaving=true});
            }
            if(macroEnabled)
            {
                using var document=DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(path,true);
                document.ChangeDocumentType(DocumentFormat.OpenXml.SpreadsheetDocumentType.MacroEnabledWorkbook);
            }
            System.Xml.Linq.XDocument ReadPart(System.IO.Compression.ZipArchive archive,string part)
            {
                using var input=archive.GetEntry(part)!.Open();
                return System.Xml.Linq.XDocument.Load(input);
            }
            System.Xml.Linq.XElement Cell(System.Xml.Linq.XDocument xml,string address)
            {
                var ns=xml.Root!.Name.Namespace;
                return xml.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")==address);
            }
            string ResolvePart(string owner,System.Xml.Linq.XElement relationship)
            {
                var target=(string?)relationship.Attribute("Target");
                Check((string?)relationship.Attribute("TargetMode") is null or "Internal" &&
                    !string.IsNullOrWhiteSpace(target) && !target.Contains(':') && !target.Contains('\\') &&
                    !target.StartsWith("//",StringComparison.Ordinal),"Expected an internal synthetic package relationship");
                // URI resolution is purely within this ZIP; never access the
                // placeholder host or extract a relationship target to disk.
                var part=new Uri(new Uri("https://gmc-package.invalid/"+owner),target!);
                Check(part.Host=="gmc-package.invalid" && part.Query.Length==0 && part.Fragment.Length==0,
                    "Unexpected package relationship target");
                return Uri.UnescapeDataString(part.AbsolutePath.TrimStart('/'));
            }
            void VerifyPhysical(string issue)
            {
                using var archive=System.IO.Compression.ZipFile.OpenRead(path);
                var content=ReadPart(archive,"[Content_Types].xml");
                var rootRelationships=ReadPart(archive,"_rels/.rels");
                var office=rootRelationships.Root!.Elements().Single(e=>((string?)e.Attribute("Type"))?.EndsWith("/officeDocument",StringComparison.Ordinal)==true);
                var workbookPart=ResolvePart("",office);
                // OPC permits either an exact Override or an extension Default
                // for this part. Resolve the real officeDocument relationship,
                // don't assume the writer emits a redundant workbook Override.
                var declared=content.Root!.Elements().SingleOrDefault(e=>(string?)e.Attribute("PartName")=="/"+workbookPart);
                var declarationKind="Override";
                if(declared is null)
                {
                    var extension=Path.GetExtension(workbookPart).TrimStart('.');
                    declared=content.Root.Elements().Single(e=>string.Equals((string?)e.Attribute("Extension"),extension,StringComparison.OrdinalIgnoreCase));
                    declarationKind="Default";
                }
                Check((string?)declared.Attribute("ContentType")==workbookType && archive.GetEntry(workbookPart) is not null &&
                    !archive.Entries.Any(e=>e.FullName.Contains("vbaProject",StringComparison.OrdinalIgnoreCase)) &&
                    !content.Root.Elements().Any(e=>((string?)e.Attribute("ContentType"))?.Contains("vbaProject",StringComparison.OrdinalIgnoreCase)==true),
                    "Invalid actual Open XML workbook format or an unexpected macro part: "+format);
                var workbookXml=ReadPart(archive,workbookPart);var workbookNs=workbookXml.Root!.Name.Namespace;
                var sheet=workbookXml.Root.Element(workbookNs+"sheets")!.Elements(workbookNs+"sheet").Single();
                var sheetId=sheet.Attributes().Single(a=>a.Name.LocalName=="id").Value;
                var slash=workbookPart.LastIndexOf('/');
                var workbookRels=(slash>=0?workbookPart[..(slash+1)]:"")+"_rels/"+workbookPart[(slash+1)..]+".rels";
                var relations=ReadPart(archive,workbookRels);
                var sheetRelation=relations.Root!.Elements().Single(e=>(string?)e.Attribute("Id")==sheetId &&
                    ((string?)e.Attribute("Type"))?.EndsWith("/worksheet",StringComparison.Ordinal)==true);
                var actualSheet=ResolvePart(workbookPart,sheetRelation);
                Check(sheetPart is null || sheetPart==actualSheet,"Worksheet relationship changed unexpectedly during one-cell corruption");
                sheetPart=actualSheet;
                if(issue=="valid")Console.WriteLine($"A1270_PACKAGE_TYPE format={format} workbook_part={workbookPart} declaration={declarationKind} mime={(string?)declared.Attribute("ContentType")} sheet_part={sheetPart}");
                var xml=ReadPart(archive,sheetPart);var cell=Cell(xml,"D3");var ns=cell.Name.Namespace;
                var formula=(string?)cell.Element(ns+"f");var cache=(string?)cell.Element(ns+"v");var type=(string?)cell.Attribute("t");
                Check(formula==(issue=="reference"?"#REF!*2":"D4*2") &&
                    (string?)Cell(xml,"D4").Element(ns+"v")=="3" &&
                    (issue switch
                    {
                        "blank"=>cell.Element(ns+"v") is null,
                        "error"=>type=="e" && cache=="#REF!",
                        _=>type!="e" && cache=="6"
                    }),"Physical D3 formula/cache or referenced D4 changed unexpectedly: "+format+"/"+issue);
            }
            VerifyPhysical("valid");
            var (fingerprint,valid)=ExcelWorkbookReader.ReadWithFingerprint(path,CancellationToken.None);
            var block=valid.Blocks.Single();
            var append=CheckCachedReferenceAppend(block,fingerprint,"A1270");
            var kept=append.Kept.Single();var added=append.Added.Sections.SelectMany(s=>s.Positions).Single();
            var flattened=GmcSmeta.Core.Db.ExcelExistingUpdatePlan.Flatten([block]);
            Check(kept.Existing.Id==120 && kept.Existing.Quantity==6m && kept.Source.SourceRow==3 && kept.Source.Quantity==6m &&
                kept.Source.ParentOrdinal is null && added.SourceRow==4 && added.Quantity==3m && added.Price==4m &&
                append.ExistingSections.SequenceEqual([14L]) && append.ChangedOrdinals is not {Length:>0} &&
                flattened.Count==2 && flattened.Select(r=>r.SourceRow).SequenceEqual([3,4]) &&
                flattened.All(r=>r.ParentOrdinal is null && r.Basis.Length==0 && r.ExtraJson.Length==0 && r.Note.Length==0) &&
                block.Sections.SelectMany(s=>s.Positions).All(p=>p.Children.Count==0 && p.Extra.Count==0 && p.Note.Length==0) &&
                added.Children.Count==0 && added.Extra.Count==0 && added.Note.Length==0 &&
                block.FormulaReview.Contains("5"),"Valid cache did not stay a literal kept/new atomic package, or an expression acquired persistence/deep-family meaning");
            Console.WriteLine($"A1270_PHYSICAL_VALID_PASS format={format} formula=D3=D4*2 cached_qty=6 added_source4_qty=3 kept_id=120 package_exact=true physical_type=true no_macro=true no_expr=true");
            var pristine=File.ReadAllBytes(path);
            foreach(var issue in new[]{"blank","error","reference"})
            {
                File.WriteAllBytes(path,pristine);
                using(var archive=System.IO.Compression.ZipFile.Open(path,System.IO.Compression.ZipArchiveMode.Update))
                {
                    var xml=ReadPart(archive,sheetPart!);var cell=Cell(xml,"D3");var ns=cell.Name.Namespace;
                    if(issue=="blank")cell.Element(ns+"v")!.Remove();
                    else if(issue=="error") { cell.SetAttributeValue("t","e");cell.Element(ns+"v")!.Value="#REF!"; }
                    else cell.Element(ns+"f")!.Value="#REF!*2"; // keep the stale native numeric cache 6
                    archive.GetEntry(sheetPart!)!.Delete();
                    using var output=archive.CreateEntry(sheetPart!).Open();xml.Save(output);
                }
                VerifyPhysical(issue);
                var (badFingerprint,invalid)=ExcelWorkbookReader.ReadWithFingerprint(path,CancellationToken.None);
                var damaged=invalid.Blocks.Single();
                Check(badFingerprint!=fingerprint && damaged.HasUnusableFormulaCache &&
                    invalid.Notes.Any(n=>n.Contains("\u043e\u0448\u0438\u0431\u043a\u043e\u0439 \u0440\u0430\u0441\u0447\u0451\u0442\u0430 \u0438\u043b\u0438 \u0441\u0441\u044b\u043b\u043a\u0438")) &&
                    damaged.Checks.Any(c=>!c.Passed && c.Description.Contains("\u043e\u0448\u0438\u0431\u043a\u043e\u0439 \u0440\u0430\u0441\u0447\u0451\u0442\u0430 \u0438\u043b\u0438 \u0441\u0441\u044b\u043b\u043a\u0438")),
                    "Actual Open XML reader admitted a damaged physical formula cache: "+format+"/"+issue);
                CheckBlockedReferenceAppend(damaged,format+"-"+issue,"A1270",badFingerprint);
                Console.WriteLine($"A1270_PHYSICAL_BLOCK_PASS format={format} case={issue} exact_xml=true distinct_file=true read_only=true");
            }
        }
        finally { File.Delete(path); }
    }

    private static GmcSmeta.Core.Db.ExcelExistingUpdatePlan ReferenceAppendPlan(ExcelImportBlock block,string? fingerprint=null)
    {
        var source=GmcSmeta.Core.Db.ExcelExistingUpdatePlan.Flatten([block]);
        var old=new GmcSmeta.Core.Db.ExcelExistingDbRow(120,14,null,"П1","","1","Труба","м",6m,10m,null,null,"","",3,
            GmcSmeta.Core.Db.ExcelSourceIdentity.Initial("{}","Труба",6m),false,false,true);
        return GmcSmeta.Core.Db.ExcelExistingUpdatePlan.Build(42,"shown",fingerprint??new string('A',64),[old],source,["П1"]);
    }

    private static GmcSmeta.Core.Db.SqlExcelAppendCommand.SectionSelection CheckCachedReferenceAppend(
        ExcelImportBlock block,string? fingerprint=null,string acceptance="A1274")
    {
        var positions=block.Sections.SelectMany(s=>s.Positions).ToArray();
        Check(!block.HasUnusableFormulaCache && positions.Select(p=>p.Quantity).SequenceEqual(new[]{6m,3m}) &&
            positions.Select(p=>p.SourceRow).SequenceEqual(new[]{3,4}),
            "Valid cached formula lost its exact source row or referenced quantity");
        var plan=ReferenceAppendPlan(block,fingerprint);
        GmcSmeta.Core.Db.SqlExcelAppendCommand.SectionSelection? Select() =>
            GmcSmeta.Core.Db.SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,[new(14,null,"П1",null)]);
        static bool Accepted(GmcSmeta.Core.Db.SqlExcelAppendCommand.SectionSelection? candidate) =>
            candidate is { Added.PositionCount:1 } && candidate.Kept.Single().Existing.Id==120;
        var append=Select();
        Check(Accepted(append) && (fingerprint is null || plan.FileSha256==fingerprint),"Valid cached formula reference prevented exact independent append");
        if (!A1274FileOnly && !A1270FileOnly) return append!;
        // Independent guard-only control: retain the exact positive detached
        // package and every ordinary check; only present its unusable-cache bit.
        try
        {
            block.HasUnusableFormulaCache=true;
            Check(GmcSmeta.Core.Db.SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,[new(14,null,"П1",null)]) is null &&
                GmcSmeta.Core.Db.SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,[new(14,null,"П1",null)],includeQuantity:true) is null,
                "Otherwise admissible detached append/combined selection ignored the cache flag");
        }
        finally { block.HasUnusableFormulaCache=false; }
        Check(Accepted(Select()),"Guard-only control did not restore the exact valid detached package");
        Console.WriteLine($"{acceptance}_VALID_CACHE_PASS sheet={block.Sheet} qty=6,3 source_rows=3,4 kept=120 added=1 flag_only_refused=true restored=true");
        return append!;
    }

    private static void CheckBlockedReferenceAppend(ExcelImportBlock block,string label,string acceptance="A1274",string? fingerprint=null)
    {
        Check(block.HasUnusableFormulaCache && block.Checks.Any(c=>!c.Passed),"Missing actual reader refusal: "+label);
        var plan=ReferenceAppendPlan(block,fingerprint);
        Check(fingerprint is null || plan.FileSha256==fingerprint,"Damaged read-only comparison lost its exact file fingerprint");
        Check(GmcSmeta.Core.Db.SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,[new(14,null,"П1",null)]) is null &&
            GmcSmeta.Core.Db.SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,[new(14,null,"П1",null)],includeQuantity:true) is null,
            "The actual damaged workbook block offered a detached write package: "+label);
        Console.WriteLine($"{acceptance}_BLOCKED_CACHE_PASS case={label} sheet={block.Sheet} append=false combined=false native_sql=NONE");
    }

    private static void CheckNativeBiffCache(string path,int expectedError=0x1D)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        using var reader=ExcelReaderFactory.CreateBinaryReader(stream);
        var valid=false; var invalid=false; int ordinaryBlanks=0;
        do
        {
            int row=0;
            while (reader.Read())
            {
                row++;
                if (reader.Name=="Valid" && row>=2 && row<=4)
                {
                    for(int c=0;c<reader.FieldCount;c++)
                        if(reader.GetValue(c) is null && reader.GetCellError(c) is null) ordinaryBlanks++;
                    if(row==3)
                    {
                        Check(reader.GetValue(3) is double value && value==6d && reader.GetCellError(3) is null,
                            "Native BIFF D3 valid numeric cache is not exactly 6");
                        valid=true;
                    }
                }
                else if(reader.Name=="Broken" && row==3)
                {
                    var error=reader.GetCellError(3);
                    // The BIFF FORMULA special-result bytes distinguish
                    // the original 0x1D (#NAME?) and explicit 0x17 (#REF!)
                    // using the cache discriminant, not the formula text.
                    Check(reader.GetValue(3) is null && error is not null && Convert.ToInt32(error)==expectedError,
                        "Native BIFF D3 error cache was not distinct from an ordinary blank");
                    invalid=true;
                }
            }
        } while(reader.NextResult());
        Check(valid && invalid && ordinaryBlanks>0,"Native BIFF fixture lacks distinct valid, error and ordinary blank cells");
        Console.WriteLine($"A1274_NATIVE_BIFF_PASS valid_d3=6 broken_d3=null error_code=0x{expectedError:X2} ordinary_blanks={ordinaryBlanks}");
    }

    // Synthetic Excel 97 BIFF8 fixture, exported as .xls (not a renamed .xlsx).
    // Both sheets have ordinary rows 3/4, one valid D3=D4*2 with cache 6,
    // the other D3=#REF!*2 with native cached CellError.Ref (0x1D).
    private const string LegacyReferenceFixture="""
        H4sIAAAAAAACA+1YXWxURRQ+c+/c7d12KdtCS2mhLEWgtEttKYUitF1aEEhQDCIaQwJL2cLapW2WmsCDuoi8QaKpiT6QGBIe
        TExQY6IPYtw+yYNGX3jQaFJ40uDDaiSGRLp+c+7c7W1tm25Bo7Kz+e7MOfNzZs6cc2Zmv/m6bOzyh9U3aUraSiaNZ/3k8/AE
        UOISQSJD88az2azLzhbSfyrd07naQ4n9swC150WADfiBYr3HAZ0X0v8n7adB/IYpRDtpAHmSzlA+qRIW4x1vLn3G59hurqkg
        f/7yVfxWcdwEZvN/FfeV/y8ASoGFzhFAZUA5sAhYDFSwTRAtAaqApUA1UAMsA5YDtcAKIASsBOqAVcAjwGpgDbAWqAfWAQ1A
        IxAG1gNNwKNAs17LBp0rtKG8CdiseVuQP1aIWzMmv41d9Fn06YIv1Zbz3t+ERXwgR9kubgGHaEjZRk800Rv6p1I3zyEq1BzS
        MNIOIWGrBl0CSul95l/jbwfbH1KEQu3app8zIjz7i/yt428pvoI+4T7fMacFlvg92/nr7AaCikQPRSlBcTqKSBhHi2q6rjzs
        FW6h/ENs5xrV6n5qa2WArigv2xUbiCWjiTH2nit0JxvyeGo6pPiqO/N/mxvfyJNPDx3/CnQ3nZ4bnfaZqfx1M/DDM/AbZuD7
        /8IfMeBZKcqqPJgyOS9L+TgvT0nOF6WKOF+csrJH2H7PIw5XWGxTdDCaiB87D/N+03YcuDs52B8buEDKYQSNChsgOnBR0G2Y
        NQJ35nkW7suwCmwn+Bs0caEXnnIrlWSUg32OhjadFTgQ7LSI4Buh2l+CzpFg42iwEfLt33Eq/EEjHPpLeARRuTJAYrlslu1y
        m2yTHbJTbgDVAbpNmiQq5EbZhDNGVKNmK7i7wN8uu9GqU2INa7hTs7RIlIPfJlvBhyuvkC1YvaiTEdkjW9AAsrapVrW670ZF
        VIHo5C5ZyCihw9I5x3rtCmDCAip0bqjDzgmKwUlBMQCNHIP2VBApY+0EoY/1Pctu39pU3XWY+SmaGHG12lgKi7OoGZUN3KOR
        v69yW/ewPMe81/i7Jtf/x661nnJ9rpzpWucpX0Zo82NWrGeMEBZhURXwnRs9Mtbl5oKeQY1NL/GySVy1F+qVljpBidwV2kZQ
        l8NOwBILmeeO7eUZ07Qzp+EpG/Ty7vFlwrk+kKYEKJGjDNaxS5mgzBwlQckcZYGyNCV4FLWKl7GDBkvw6TqD64pylJJg81xX
        oGzqueC6EnFyP+0wyUzXGmQ5gymxDdyhBpSV6/BkxNYqFIp9TVbweJZFRgntxZ0jjU82zaOYPKViPQmTp+TPUe6UPsNZZvKU
        nDtWOS9ayTU9cusny1VDSB6wmCe5CtRE4/16VQtgkWqUtJVein3+mZ5Sis7sdgw5Y2t3V/qFyjPNLF9m6pnvzwSnuUcaVMz9
        VB+1EZ1GOX3sc45iom1smOrG52yhKwDpOGLFcds7kHDvrgX3e3jcr067n8GvAvdNEqAlFq1KxvpWzuaBbp9/tQdOXtgsHhjy
        eqA9Dw+0PR5I9++Bc08CLyuz2HmDBm3DudU4VY+rN98T8d7k4KnBvuHQztO9sURoy+b1B6JHY4lEjA2kO97X134/b1/h3FTm
        ncazxP41zbg0dv6dX+/uOxF87w2bGtd+9K3akbf121hoHSt/2K3fyYe09k7oy8+wfjOn9Lv5gr5W/XTPeQOrPoNDsYGhM6cT
        pN/Fhn7XRjxzmVpOFX9xJznyg/CWH/T6+Tp446sbl5pqgiNvYf3hu1d3KIufwjuk3/nutTHoWeNe/b8C6be+qm/X9RHPNVPp
        avvQ0MFY8lR8cGCyjpR+W5taqJD+nvQg///j/Z8SA6bro2wi7Rx/9CykJ6kfDxM1j/6851/OJ4pjJ9k8/lerDLh+3gO5J2mI
        9mEOL8xLvun5D24ufZQ178nFmX2UoNi890+djvn+/9eq/6tzTrCn6UWs/yRFee/3wAr6eE8UZ5jiKA/MMla9lm/lof+NwPWc
        /B2Q0MtziLEF5jef9nmsX8Wgdwv//3L6E/+4WKYAHAAA
        """;

    private static void CheckLegacySpecificationFormulaReferences()
    {
        var path=Path.Combine(Path.GetTempPath(),"gmc-spec-legacy-formula-"+Guid.NewGuid().ToString("N")+".xls");
        try
        {
            using(var packed=new MemoryStream(Convert.FromBase64String(LegacyReferenceFixture)))
            using(var gzip=new System.IO.Compression.GZipStream(packed,System.IO.Compression.CompressionMode.Decompress))
            using(var output=File.Create(path))gzip.CopyTo(output);
            if (A1274FileOnly) CheckNativeBiffCache(path);
            var parsed=ExcelWorkbookReader.Read(path,CancellationToken.None);
            CheckCachedReferenceAppend(parsed.Blocks.Single(b=>b.Sheet=="Valid"));
            var broken=parsed.Blocks.Single(b=>b.Sheet=="Broken");
            Check(broken.HasUnusableFormulaCache && broken.Checks.Any(c=>!c.Passed && c.Description.Contains("ошибкой расчёта или ссылки")) &&
                parsed.Notes.Any(n=>n.Contains("ошибкой расчёта или ссылки")),
                "BIFF8 native error cache was treated as a blank/zero rather than a blocked source reference");
            if (A1274FileOnly) CheckBlockedReferenceAppend(broken,"xls-native-error");
            // Ordinary blank cells in the valid sheet must never be treated as errors.
            Check(!parsed.Blocks.Single(b=>b.Sheet=="Valid").HasUnusableFormulaCache,
                "A legacy error in another sheet leaked to a valid source block");
            var bytes=File.ReadAllBytes(path);
            if (A1274FileOnly)
            {
                // The original broken formula has the 0x1D cache. Also exercise
                // a true native #REF! (0x17) cache: change just its one error
                // discriminant in the same private workbook, leaving formula
                // tokens, row/column and the valid sibling sheet byte-identical.
                byte[] brokenPattern=Convert.FromHexString("06002200020003000F0002001D000000FFFF");
                int brokenIndex=bytes.AsSpan().IndexOf(brokenPattern);
                Check(brokenIndex>=0 && bytes.AsSpan(brokenIndex+1).IndexOf(brokenPattern)<0,
                    "Missing or ambiguous native Broken D3 BIFF cache");
                var trueRef=bytes.ToArray();
                trueRef[brokenIndex+12]=0x17;
                Check(trueRef.Zip(bytes).Count(pair=>pair.First!=pair.Second)==1,"Native #REF cache control modified another byte");
                File.WriteAllBytes(path,trueRef);
                CheckNativeBiffCache(path,0x17);
                var refParsed=ExcelWorkbookReader.Read(path,CancellationToken.None);
                var refBroken=refParsed.Blocks.Single(b=>b.Sheet=="Broken");
                Check(!refParsed.Blocks.Single(b=>b.Sheet=="Valid").HasUnusableFormulaCache &&
                    refBroken.HasUnusableFormulaCache && refBroken.Checks.Any(c=>!c.Passed),"Native #REF cache or sibling-sheet isolation was lost");
                CheckBlockedReferenceAppend(refBroken,"xls-native-ref-error");
                File.WriteAllBytes(path,bytes);
            }
            // D3 FORMULA header and its original cache (6.0) in this synthetic BIFF8 book.
            byte[] pattern=Convert.FromHexString("06001F00020003000F000000000000001840");
            var index=bytes.AsSpan().IndexOf(pattern);
            Check(index>=0,"Missing BIFF8 D3 fixture");
            var refError=bytes.ToArray();
            int firstToken=index+26; // BIFF record header + fixed FORMULA fields
            Check((refError[firstToken]&0x1F)==4,"Missing BIFF8 D4 operand");
            refError[firstToken]+=6; // ptgRef -> ptgRefErr, keep numeric cache 6 unchanged
            File.WriteAllBytes(path,refError);
            var deletedReference=ExcelWorkbookReader.Read(path,CancellationToken.None).Blocks.Single(b=>b.Sheet=="Valid");
            Check(deletedReference.HasUnusableFormulaCache,"Deleted BIFF8 reference with a numeric cache was offered for writing");
            if (A1274FileOnly) CheckBlockedReferenceAppend(deletedReference,"xls-deleted-reference");
            foreach(string value in new[]{"0000000000002240","030000000000FFFF"})
            {
                Convert.FromHexString(value).CopyTo(bytes,index+10);
                File.WriteAllBytes(path,bytes);
                var invalid=ExcelWorkbookReader.Read(path,CancellationToken.None).Blocks.Single(b=>b.Sheet=="Valid");
                Check(invalid.HasUnusableFormulaCache,"Unchanged formula with stale or blank BIFF8 cache was admitted");
                if (A1274FileOnly) CheckBlockedReferenceAppend(invalid,value=="0000000000002240"?"xls-stale-cache":"xls-blank-cache");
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
            Preview(noCache, "без сохранённого результата", false);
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
