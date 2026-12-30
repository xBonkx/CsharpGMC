using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Xml.Linq;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GrandSmetaKs3ReaderTests
{
    private static string Fixture(string ext, [CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "Fixtures", "grand-ks3-summary." + ext);

    [Theory]
    [InlineData("xls")]
    [InlineData("xlsx")]
    public void ReadFile_UsesSavedCurrentPeriodFormulaValues_AndExactRequisites(string ext)
    {
        var p = GrandSmetaKs3Reader.ReadFile(Fixture(ext));
        Assert.Equal("Сводка проверки", p.Sheet);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Fixture(ext)))).ToLowerInvariant(),p.SourceSha256);
        Assert.Equal("0322001", p.FormNumber);
        Assert.Empty(p.ReviewReasons);
        Assert.Equal(new GrandSmetaKs3Identity("17", new DateOnly(2026, 4, 28), new("Объект", "Проверка КС"),
            "1", new(2026, 8, 20), new(2026, 4, 29), new(2026, 8, 20)), p.Identity);
        Assert.Equal(3276376.91m, p.Net.DecimalValue);
        Assert.Equal(720802.92m, p.Vat.DecimalValue);
        Assert.Equal(3997179.83m, p.Total.DecimalValue);
    }

    [Theory]
    [InlineData("xls")]
    [InlineData("xlsx")]
    public void ReadFile_PreservesSeparateCumulativeSourceEvidenceWithoutInferringMissingValues(string ext)
    {
        var preview=GrandSmetaKs3Reader.ReadFile(Fixture(ext));
        Assert.Empty(preview.ReviewReasons);
        var columns=preview.CumulativeColumns;
        Assert.Equal(2,columns.Count);
        var start=Assert.Single(columns.Where(c=>c.Scope==GrandSmetaKs3CumulativeScope.SinceStart));
        Assert.Equal((25,6,29,30,31),(start.HeaderRow,start.Column,start.NetRow,start.VatRow,start.TotalRow));
        Assert.Equal("с начала проведения работ",start.HeaderText);
        Assert.Equal(9876543.21m,decimal.Round(start.Net.DecimalValue!.Value,2));
        if(ext=="xlsx")
        {
            // ExcelDataReader exposes the numeric cell as a double, not its XML lexical token.
            var decoded=double.Parse("9876543.210000001",System.Globalization.CultureInfo.InvariantCulture)
                .ToString("R",System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(decoded,start.Net.Raw);
        }
        if(decimal.Round(start.Net.DecimalValue.Value,2)!=start.Net.DecimalValue.Value)
            Assert.Contains(start.ReviewReasons,x=>x.Contains("доли копейки"));
        Assert.Equal(111.11m,start.Vat.DecimalValue);
        Assert.Equal(9876654.32m,start.Total.DecimalValue);
        var year=Assert.Single(columns.Where(c=>c.Scope==GrandSmetaKs3CumulativeScope.SinceYear));
        Assert.Equal((25,8,29,30,31),(year.HeaderRow,year.Column,year.NetRow,year.VatRow,year.TotalRow));
        Assert.Equal("с начала года",year.HeaderText);
        Assert.Null(year.Net.DecimalValue);
        Assert.Null(year.Vat.DecimalValue);
        Assert.Equal("3\u00a0997\u00a0179.83",year.Total.Raw);
        Assert.Equal(3997179.83m,year.Total.DecimalValue);
        Assert.Equal(2,year.ReviewReasons.Count);
        Assert.Equal(3276376.91m,preview.Net.DecimalValue);
        Assert.Equal(720802.92m,preview.Vat.DecimalValue);
        Assert.Equal(3997179.83m,preview.Total.DecimalValue);
    }

    [Theory]
    [InlineData("100.00", "22.00", "122.00", null)]
    [InlineData("100.00", "22.00", "122.01", "\u043d\u0435 \u0441\u0445\u043e\u0434\u044f\u0442\u0441\u044f")]
    [InlineData("79228162514264337593543950335", "1", "79228162514264337593543950335", "\u0421\u043b\u0438\u0448\u043a\u043e\u043c \u0431\u043e\u043b\u044c\u0448\u0438\u0435")]
    public void ReadFile_ReviewsInconsistentCumulativeTotalsWithoutChangingCurrentPeriodCandidates(
        string net, string vat, string total, string? expectedReview)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gmc-grand-ks3-cumulative-totals-{Guid.NewGuid():N}.xlsx");
        try
        {
            var original = GrandSmetaKs3Reader.ReadFile(Fixture("xlsx"));
            File.Copy(Fixture("xlsx"), path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var old = zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument sheet;
                using (var input = old.Open()) sheet = XDocument.Load(input);
                XNamespace ns = sheet.Root!.Name.Namespace;
                foreach (var (address, value) in new[] { ("F29", net), ("F30", vat), ("F31", total) })
                {
                    var cell = sheet.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == address);
                    // Text values preserve the exact decimal input, including decimal.MaxValue.
                    cell.SetAttributeValue("t", "inlineStr");
                    cell.ReplaceNodes(new XElement(ns + "is", new XElement(ns + "t", value)));
                }
                old.Delete();
                using var output = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                sheet.Save(output);
            }
            var preview = GrandSmetaKs3Reader.ReadFile(path);
            var start = Assert.Single(preview.CumulativeColumns.Where(c => c.Scope == GrandSmetaKs3CumulativeScope.SinceStart));
            Assert.Equal((25, 6, 29, 30, 31), (start.HeaderRow, start.Column, start.NetRow, start.VatRow, start.TotalRow));
            Assert.Equal((net, vat, total), (start.Net.Raw, start.Vat.Raw, start.Total.Raw));
            Assert.Equal((GrandSmetaXmlParser.Scalar(net), GrandSmetaXmlParser.Scalar(vat), GrandSmetaXmlParser.Scalar(total)),
                (start.Net, start.Vat, start.Total));
            if (expectedReview is null) Assert.Empty(start.ReviewReasons);
            else Assert.Contains(expectedReview, Assert.Single(start.ReviewReasons));
            var year = Assert.Single(preview.CumulativeColumns.Where(c => c.Scope == GrandSmetaKs3CumulativeScope.SinceYear));
            var originalYear = Assert.Single(original.CumulativeColumns.Where(c => c.Scope == GrandSmetaKs3CumulativeScope.SinceYear));
            Assert.Equal((originalYear.Net, originalYear.Vat, originalYear.Total), (year.Net, year.Vat, year.Total));
            Assert.Equal(originalYear.ReviewReasons.ToArray(), year.ReviewReasons.ToArray());
            Assert.Equal(original.Identity, preview.Identity);
            Assert.Equal((original.Net, original.Vat, original.Total), (preview.Net, preview.Vat, preview.Total));
            Assert.Empty(preview.ReviewReasons);
            var known = new GrandSmetaKs2SummaryEvidence(1, original.Identity!, 3276376.91m, 720802.92m, 3997179.83m);
            Assert.Same(known, Assert.Single(GrandSmetaKs3Reader.FindCandidates(preview, [known])));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ReadFile_AmbiguousCumulativeHeaderRetainsBothAndDoesNotInventCurrentPeriodMembership()
    {
        var path=Path.Combine(Path.GetTempPath(),$"gmc-grand-ks3-cumulative-{Guid.NewGuid():N}.xlsx");
        try
        {
            File.Copy(Fixture("xlsx"),path);
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))
            {
                var old=zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument sheet;
                using(var input=old.Open()) sheet=XDocument.Load(input);
                XNamespace ns=sheet.Root!.Name.Namespace;
                var h25=sheet.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")=="H25");
                h25.AddBeforeSelf(new XElement(ns+"c",new XAttribute("r","G25"),new XAttribute("t","inlineStr"),
                    new XElement(ns+"is",new XElement(ns+"t","с начала года"))));
                old.Delete();
                using var output=zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                sheet.Save(output);
            }
            var preview=GrandSmetaKs3Reader.ReadFile(path);
            Assert.Empty(preview.ReviewReasons);
            var year=preview.CumulativeColumns.Where(c=>c.Scope==GrandSmetaKs3CumulativeScope.SinceYear).ToArray();
            Assert.Equal(new[]{7,8},year.Select(c=>c.Column));
            Assert.All(year,column=>Assert.Contains(column.ReviewReasons,x=>x.Contains("Повтор заголовка")));
            Assert.Null(year[0].Total.DecimalValue);
            Assert.Equal(3997179.83m,year[1].Total.DecimalValue);
            var original=GrandSmetaKs3Reader.ReadFile(Fixture("xlsx"));
            var known=new GrandSmetaKs2SummaryEvidence(1,original.Identity!,3276376.91m,720802.92m,3997179.83m);
            Assert.Same(known,Assert.Single(GrandSmetaKs3Reader.FindCandidates(preview,[known])));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FindCandidates_RequiresAllEvidence_LeavesOneOrManyAsCandidatesOnly()
    {
        var p = GrandSmetaKs3Reader.ReadFile(Fixture("xlsx"));
        var id = Assert.IsType<GrandSmetaKs3Identity>(p.Identity);
        var match = new GrandSmetaKs2SummaryEvidence(1, id, 3276376.91m, 720802.92m, 3997179.83m);
        var acts = new[]
        {
            match,
            match with { ActId = 2, Identity = id with { ContractNumber = "018" } },
            match with { ActId = 3, Identity = id with { ContractDate = id.ContractDate.AddDays(1) } },
            match with { ActId = 4, Identity = id with { Scope = new("Стройка", id.Scope.Name) } },
            match with { ActId = 5, Identity = id with { Scope = new(id.Scope.Label, "Другой объект") } },
            match with { ActId = 6, Identity = id with { DocumentNumber = "2" } },
            match with { ActId = 7, Identity = id with { DocumentDate = id.DocumentDate.AddDays(-1) } },
            match with { ActId = 8, Identity = id with { PeriodFrom = id.PeriodFrom.AddDays(1) } },
            match with { ActId = 9, Identity = id with { PeriodTo = id.PeriodTo.AddDays(-1) } },
            match with { ActId = 10, Net = match.Net + .01m },
            match with { ActId = 11, Vat = match.Vat + .01m },
            match with { ActId = 12, Total = match.Total + .01m },
            match with { ActId = 13, Net = 100, Vat = 22, Total = 122 }, // no subset-sum inference
            match with { ActId = 14, Net = match.Net - 100, Vat = match.Vat - 22, Total = match.Total - 122 },
            match with { ActId = 0 },
        };
        Assert.Same(match, Assert.Single(GrandSmetaKs3Reader.FindCandidates(p, acts)));
        Assert.Equal(new long[] {1, 15}, GrandSmetaKs3Reader.FindCandidates(p, acts.Append(match with { ActId = 15 }))
            .Select(c => c.ActId));
        Assert.Empty(GrandSmetaKs3Reader.FindCandidates(p, acts.Append(match)));
        Assert.Empty(GrandSmetaKs3Reader.FindCandidates(p, Array.Empty<GrandSmetaKs2SummaryEvidence>()));

        // The printed Object label is evidence even when its value is missing
        // or malformed. Such a marker must never be treated as absent.
        GrandSmetaKs3Preview ReadScopeVariant(string variant)
        {
            var path=Path.Combine(Path.GetTempPath(),$"gmc-grand-ks3-scope-{Guid.NewGuid():N}.xlsx");
            try
            {
                File.Copy(Fixture("xlsx"),path);
                using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))
                {
                    var old=zip.GetEntry("xl/worksheets/sheet1.xml")!;
                    XDocument sheet;
                    using(var input=old.Open()) sheet=XDocument.Load(input);
                    XNamespace ns=sheet.Root!.Name.Namespace;
                    var cell=sheet.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")=="A11");
                    XElement Inline(string address,string value) => new(ns+"c",new XAttribute("r",address),
                        new XAttribute("t","inlineStr"),new XElement(ns+"is",new XElement(ns+"t",value)));
                    if(variant=="duplicate-invalid")
                        cell.Parent!.AddAfterSelf(new XElement(ns+"row",new XAttribute("r","12"),Inline("A12","Объект:")));
                    else if(variant=="duplicate-valid")
                        cell.Parent!.AddAfterSelf(new XElement(ns+"row",new XAttribute("r","12"),Inline("A12","Объект: Other")));
                    else if(variant=="invalid-empty") cell.ReplaceWith(Inline("A11","Объект:"));
                    else if(variant=="invalid-inline") cell.ReplaceWith(Inline("A11","Объект: #ERROR!"));
                    else if(variant=="absent") cell.Remove();
                    else throw new ArgumentOutOfRangeException(nameof(variant));
                    old.Delete();
                    using var output=zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                    sheet.Save(output);
                }
                return GrandSmetaKs3Reader.ReadFile(path);
            }
            finally { File.Delete(path); }
        }
        var construction = match with { ActId=16, Identity=id with { Scope=new("Стройка","Учебная стройка") } };
        foreach(var variant in new[]{"duplicate-invalid","duplicate-valid","invalid-empty","invalid-inline"})
        {
            var invalid=ReadScopeVariant(variant);
            Assert.Null(invalid.Identity);
            Assert.Contains(invalid.ReviewReasons,x=>x.Contains("однозначный объект/стройка"));
            Assert.Equal((p.Net,p.Vat,p.Total),(invalid.Net,invalid.Vat,invalid.Total));
            Assert.Empty(GrandSmetaKs3Reader.FindCandidates(invalid,[match,construction]));
        }
        var absent=ReadScopeVariant("absent");
        Assert.Empty(absent.ReviewReasons);
        Assert.Equal(construction.Identity,absent.Identity);
        Assert.Equal((p.Net,p.Vat,p.Total),(absent.Net,absent.Vat,absent.Total));
        Assert.Same(construction,Assert.Single(GrandSmetaKs3Reader.FindCandidates(absent,[match,construction])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadFile_DuplicateIdentityMarkerInOneRowRequiresReviewButPreservesAmounts(bool reportMarker)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gmc-grand-ks3-identity-marker-{Guid.NewGuid():N}.xlsx");
        try
        {
            var original = GrandSmetaKs3Reader.ReadFile(Fixture("xlsx"));
            File.Copy(Fixture("xlsx"), path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var old = zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument sheet;
                using (var input = old.Open()) sheet = XDocument.Load(input);
                XNamespace ns = sheet.Root!.Name.Namespace;
                XElement Cell(string address) => sheet.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == address);
                XElement Inline(string address, string text) => new(ns + "c", new XAttribute("r", address),
                    new XAttribute("t", "inlineStr"), new XElement(ns + "is", new XElement(ns + "t", text)));
                if (reportMarker)
                {
                    Cell("A21").AddAfterSelf(Inline("B21", "\u0421\u041f\u0420\u0410\u0412\u041a\u0410"));
                    // A header-like note before the report must not displace the
                    // physical report anchor used to locate the actual amounts.
                    Cell("H19").AddAfterSelf(Inline("J19", "\u0437\u0430 \u043e\u0442\u0447\u0435\u0442\u043d\u044b\u0439 \u043f\u0435\u0440\u0438\u043e\u0434"));
                }
                else Cell("A14").AddAfterSelf(Inline("B14", "\u0414\u043e\u0433\u043e\u0432\u043e\u0440 \u043f\u043e\u0434\u0440\u044f\u0434\u0430 (\u043a\u043e\u043d\u0442\u0440\u0430\u043a\u0442)"));
                old.Delete();
                using var output = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                sheet.Save(output);
            }
            var preview = GrandSmetaKs3Reader.ReadFile(path);
            Assert.Null(preview.Identity);
            Assert.Contains(reportMarker ? "\u0437\u0430\u0433\u043e\u043b\u043e\u0432\u043e\u043a" : "\u0440\u0435\u043a\u0432\u0438\u0437\u0438\u0442\u044b \u0434\u043e\u0433\u043e\u0432\u043e\u0440\u0430", Assert.Single(preview.ReviewReasons));
            Assert.Equal((original.Net, original.Vat, original.Total), (preview.Net, preview.Vat, preview.Total));
            Assert.Equal(original.CumulativeColumns.Select(c => c with { ReviewReasons = Array.Empty<string>() }),
                preview.CumulativeColumns.Select(c => c with { ReviewReasons = Array.Empty<string>() }));
            Assert.Equal(original.CumulativeColumns.SelectMany(c => c.ReviewReasons),
                preview.CumulativeColumns.SelectMany(c => c.ReviewReasons));
            var known = new GrandSmetaKs2SummaryEvidence(1, original.Identity!, 3276376.91m, 720802.92m, 3997179.83m);
            Assert.Same(known, Assert.Single(GrandSmetaKs3Reader.FindCandidates(original, [known])));
            Assert.Empty(GrandSmetaKs3Reader.FindCandidates(preview, [known]));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadFile_MissingOrInconsistentFormulaCacheRequiresReview(bool missing)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gmc-grand-ks3-{Guid.NewGuid():N}.xlsx");
        try
        {
            File.Copy(Fixture("xlsx"), path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var old = zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument sheet;
                using (var input = old.Open()) sheet = XDocument.Load(input);
                XNamespace ns = sheet.Root!.Name.Namespace;
                var cell = sheet.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == "J30");
                Assert.NotNull(cell.Element(ns + "f"));
                var cached = cell.Element(ns + "v")!;
                if (missing) cached.Remove();
                else cached.Value = "720802.93"; // formula string remains unchanged
                old.Delete();
                using var output = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                sheet.Save(output);
            }
            var p = GrandSmetaKs3Reader.ReadFile(path);
            Assert.NotEqual(GrandSmetaKs3Reader.ReadFile(Fixture("xlsx")).SourceSha256,p.SourceSha256);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(),p.SourceSha256);
            Assert.NotEmpty(p.ReviewReasons);
            Assert.Equal(missing ? null : 720802.93m, p.Vat.DecimalValue);
            Assert.Contains(p.ReviewReasons, s => s.Contains(missing ? "Пересохраните" : "не сходятся"));
            Assert.Empty(GrandSmetaKs3Reader.FindCandidates(p,
                [new(1, p.Identity!, 3276376.91m, 720802.92m, 3997179.83m)]));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ReadFile_RejectsWrongForm()
    {
        var path = Path.Combine(Path.GetDirectoryName(Fixture("xlsx"))!, "grand-ks2-rows.xlsx");
        Assert.Throws<InvalidDataException>(() => GrandSmetaKs3Reader.ReadFile(path));
    }
}
