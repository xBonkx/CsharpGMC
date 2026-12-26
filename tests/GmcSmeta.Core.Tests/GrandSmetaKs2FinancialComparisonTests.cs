using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GrandSmetaKs2FinancialComparisonTests
{
    private static GrandSmetaXmlEstimate Estimate(string components = "", string additionalIndex = "", string resources = "")
    {
        const string prefix = """
            <Document Generator="GrandSmeta">
              <Indexes><IndexesPos><Index Code="EQUIP" MT="6,43" />
            """;
        const string body = """
            </IndexesPos></Indexes><Chapters><Chapter>
              <Position Number="1" Code="TEST-1" Caption="Позиция 1" Units="м²" IndexCode="EQUIP">
                <Quantity Result="10" />
                <PriceBase PZ="10,05" MT="10,05"
            """;
        const string end = """
            </Position></Chapter></Chapters></Document>
            """;
        var xml = prefix + additionalIndex + body + " " + components +
            "><Fx MT=\"не вычислять\" /></PriceBase>" + resources + end;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return GrandSmetaXmlParser.Parse(stream);
    }

    private static GrandSmetaXmlScalar Scalar(string raw) => GrandSmetaXmlParser.Scalar(raw);
    private static GrandSmetaKs2Row Row(GrandSmetaXmlEstimate estimate) =>
        new(12, "1", "1", "TEST-1", "Позиция 1", "м²",
            Scalar("0,05"), Scalar("2"), Scalar("0,1"), Scalar("10,05"),
            Scalar("1"), Scalar("1,01"), Scalar("6,43"), Scalar("6,49"),
            estimate.Chapters[0].Positions[0], Array.Empty<string>());

    private static string Fixture([CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "Fixtures", "grand-ks2-rows.xlsx");

    [Fact]
    public void ReadFileThenCompare_UsesTwoRoundings_NotExecutedFormulaOrRawActQuantity()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gmc-grand-price-{Guid.NewGuid():N}.xlsx");
        try
        {
            File.Copy(Fixture(), path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var old = zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument sheet;
                using (var input = old.Open()) sheet = XDocument.Load(input);
                XNamespace ns = sheet.Root!.Name.Namespace;
                var row = sheet.Descendants(ns + "row").Single(e => (string?)e.Attribute("r") == "12");
                foreach (var (column, value) in new (string, string)[]
                {
                    ("H", "0.05"), ("I", "2"), ("J", "0.1"), ("K", "10.05"),
                    ("L", "1"), ("M", "1.01"), ("N", "6.43"), ("O", "6.49")
                })
                {
                    string address = column + "12";
                    var cell = new XElement(ns + "c", new XAttribute("r", address),
                        new XAttribute("t", "n"), new XElement(ns + "v", value));
                    var existing = row.Elements(ns + "c").SingleOrDefault(e => (string?)e.Attribute("r") == address);
                    if (existing is {} e) e.ReplaceWith(cell);
                    else row.Elements(ns + "c").Single(e => (string?)e.Attribute("r") == "K12").AddAfterSelf(cell);
                }
                old.Delete();
                using var output = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                sheet.Save(output);
            }
            var xml = Estimate();
            var act = GrandSmetaKs2Reader.ReadFile(path, xml);
            var result = GrandSmetaKs2FinancialComparison.Compare(xml, act.Rows[0]);
            Assert.Equal(GrandSmetaKs2ComparisonStatus.MatchesCachedArithmetic, result.Status);
            Assert.Empty(result.ReviewReasons);
            Assert.Equal(1.01m, result.ExpectedBaseCost);
            Assert.Equal(6.49m, result.ExpectedCurrentCost);
            // 10.05 × .1 × 6.43 = 6.46215, one round gives 6.46, not the two-step 6.49.
            Assert.Equal(6.46m, decimal.Round(10.05m * .1m * 6.43m, 2, MidpointRounding.AwayFromZero));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("K")]
    [InlineData("N")]
    [InlineData("M")]
    [InlineData("O")]
    public void Compare_RejectsEachDifferentSavedValue(string field)
    {
        var xml = Estimate();
        var row = Row(xml);
        row = field switch
        {
            "K" => row with { BaseUnitPrice = Scalar("10,06") },
            "N" => row with { PriceIndex = Scalar("6,44") },
            "M" => row with { BaseCost = Scalar("1,00") },
            _ => row with { CurrentCost = Scalar("6,46") },
        };
        var r = GrandSmetaKs2FinancialComparison.Compare(xml, row);
        Assert.Equal(GrandSmetaKs2ComparisonStatus.CacheMismatch, r.Status);
        Assert.Contains(r.ReviewReasons, s => s.Contains(field));
    }

    [Theory]
    [InlineData("K")]
    [InlineData("N")]
    [InlineData("J")]
    [InlineData("M")]
    [InlineData("O")]
    [InlineData("L")]
    public void Compare_RejectsMissingInputsRatherThanDerivingThem(string field)
    {
        var xml = Estimate();
        var row = Row(xml);
        var blank = Scalar("");
        row = field switch
        {
            "K" => row with { BaseUnitPrice = blank },
            "N" => row with { PriceIndex = blank },
            "J" => row with { AdjustedQuantity = blank },
            "M" => row with { BaseCost = blank },
            "O" => row with { CurrentCost = blank },
            _ => row with { BaseCoefficients = blank },
        };
        var r = GrandSmetaKs2FinancialComparison.Compare(xml, row);
        Assert.Equal(GrandSmetaKs2ComparisonStatus.NotProved, r.Status);
        Assert.Null(r.ExpectedBaseCost);
        Assert.Null(r.ExpectedCurrentCost);
    }

    [Fact]
    public void Compare_RejectsNonMaterialAmbiguousIndexAndUnprovenSnapshot()
    {
        foreach (var xml in new[]
        {
            Estimate(components: "OZ=\"1\""),
            Estimate(components: "EM=\"формула\""),
            Estimate(resources: "<Resources><Tzr Quantity=\"1\" /></Resources>"),
            Estimate(additionalIndex: "<Index Code=\"EQUIP\" MT=\"6,43\" />"),
            Estimate(resources: "<WorksList><Work Caption=\"Монтаж\" /></WorksList>")
        })
        {
            var r = GrandSmetaKs2FinancialComparison.Compare(xml, Row(xml));
            Assert.Equal(GrandSmetaKs2ComparisonStatus.NotProved, r.Status);
            Assert.Null(r.ExpectedCurrentCost);
        }
        var a = Estimate();
        var b = Estimate();
        Assert.Equal(GrandSmetaKs2ComparisonStatus.NotProved, GrandSmetaKs2FinancialComparison.Compare(b, Row(a)).Status);
        Assert.Equal(GrandSmetaKs2ComparisonStatus.NotProved, GrandSmetaKs2FinancialComparison.Compare(a,
            Row(a) with { BaseCoefficients = Scalar("1+0") }).Status);
    }
}
