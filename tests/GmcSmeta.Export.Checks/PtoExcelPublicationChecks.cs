using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Isolation;
using GmcSmeta.Core.Domain;

internal static class PtoExcelPublicationChecks
{
    internal static void Run()
    {
        Require(!IsolatedProfile.Active, "The OFFICE publication check must run without DEMO mode.");
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"gmc-pto-export-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(root);
        try
        {
            var package = PtoRules.New(1, "Проверка ПТО", "Учебный адрес");
            package.Fields["number"] = "ОВ-7";
            package.Fields["date"] = "21.11.2026";
            package.Fields["start"] = "10.11.2026";
            package.Fields["finish"] = "19.11.2026";
            package.Fields["works"] = "Монтаж воздуховодов П1";
            package.Attachments.Add(new PtoAttachment { Title = "Исполнительная схема П1",
                Kind = "Исполнительная схема", Pages = 2, Sha256 = new string('b', 64), Order = 10, Systems = ["П1"] });

            var first = PtoExcel.Generate(package, root);
            string[] paths = [first.Aosr, first.Registry, first.SchemesRegistry, first.CertificatesRegistry, first.DeliveryChecklist];
            Require(first.QualityRegistry is null && paths.All(File.Exists), "Incomplete synthetic PTO output.");
            CheckAosr(first.Aosr, "Монтаж воздуховодов П1");
            CheckRegistry(first.Registry, "ОВ-7");
            using (var workbook = new XLWorkbook(first.SchemesRegistry))
                Require(workbook.Worksheet(1).Cell("B5").GetString().Contains("П1"), "Scheme registry lost attachment.");
            Require(PrintArea(first.Registry).EndsWith("!$A$1:$C$11", StringComparison.Ordinal), "Registry print area changed.");
            Require(PrintArea(first.SchemesRegistry).EndsWith("!$A$1:$C$5", StringComparison.Ordinal), "Scheme print area changed.");
            var oldHashes = paths.ToDictionary(path => path, Hash);

            // The common staged file must never replace a destination that
            // Windows currently denies for write/delete, nor leave its sibling.
            package.Fields["works"] = "Новый монтаж воздуховодов П1";
            using (var locked = File.Open(first.Aosr, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                bool refused = false;
                try { PtoExcel.Generate(package, root); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { refused = true; }
                Require(refused, "Locked destination unexpectedly replaced.");
                Require(oldHashes.All(pair => Hash(pair.Key) == pair.Value), "Existing workbook bytes changed on failure.");
                Require(!Directory.EnumerateFiles(root, ".gmc-export-*").Any(), "Staged export leaked after refusal.");
            }
            var second = PtoExcel.Generate(package, root);
            Require(second == first, "Output filenames changed on replacement.");
            Require(Hash(second.Aosr) != oldHashes[first.Aosr], "New workbook was not published.");
            CheckAosr(second.Aosr, "Новый монтаж воздуховодов П1");
            CheckRegistry(second.Registry, "ОВ-7");
            Require(!Directory.EnumerateFiles(root, ".gmc-export-*").Any(), "Staged export leaked after success.");

            string cleaned = Path.Combine(root, "cleaned-template.xlsx");
            var sourceHash = Hash(second.Aosr);
            PtoExcel.CleanCustomTemplate("aosr", second.Aosr, cleaned);
            using (var workbook = new XLWorkbook(cleaned))
            {
                var sheet = workbook.Worksheet(1);
                Require(sheet.Cell("A42").GetString() == "" &&
                    sheet.Cell("A18").GetString() == "освидетельствования скрытых работ",
                    "Template cleanup did not retain original form.");
            }
            Require(Hash(second.Aosr) == sourceHash, "Template source was changed.");
            Require(!Directory.EnumerateFiles(root, ".gmc-export-*").Any(), "Template staged file leaked.");
            Console.WriteLine("PASS PTO OFFICE Excel: 5 original form workbooks reopened, locked destination retained all prior SHA-256, replacement and template copy succeeded, no staged files");
        }
        finally
        {
            // Only our newly created flat directory and its immediate files
            // are eligible for cleanup. Do not follow/remove any subdirectories.
            foreach (var file in Directory.EnumerateFiles(root))
            {
                if (Path.GetDirectoryName(Path.GetFullPath(file)) != root)
                    throw new InvalidOperationException("Unexpected file outside isolated test directory.");
                File.Delete(file);
            }
            Directory.Delete(root);
        }
    }

    private static void CheckAosr(string path, string works)
    {
        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheet(1);
        Require(sheet.Cell("C19").GetString() == "ОВ-7" &&
            sheet.Cell("A42").GetString() == works &&
            sheet.Cell("A18").GetString() == "освидетельствования скрытых работ" &&
            sheet.Cell("AL19").GetString() == "21" &&
            sheet.Cell("AP19").GetString() == "ноября" &&
            sheet.MergedRanges.Any(range => range.RangeAddress.ToString().Contains("A42:BE42", StringComparison.Ordinal)),
            "AOSR value/date/original merge changed.");
    }

    private static void CheckRegistry(string path, string number)
    {
        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheet(1);
        Require(sheet.Cell("A4").GetString() == "№ п/п" &&
            sheet.Cell("B4").GetString() == "Наименование документа" &&
            sheet.Cell("B5").GetString().Contains(number),
            "Registry original headers or AOSR row changed.");
    }

    private static string PrintArea(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        using var xml = archive.GetEntry("xl/workbook.xml")!.Open();
        var doc = XDocument.Load(xml);
        XNamespace ns = doc.Root!.Name.Namespace;
        return doc.Descendants(ns + "definedName")
            .Single(e => (string?)e.Attribute("name") == "_xlnm.Print_Area").Value;
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
