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
