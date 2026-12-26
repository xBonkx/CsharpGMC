using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GrandSmetaKs2ReaderTests
{
    // Both genuine Excel formats contain identical synthetic positions in A:O,
    // a shifted multi-row header, eight section titles, and hidden duplicate columns / sheet.
    private static string Fixture(string ext, [CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "Fixtures", "grand-ks2-rows." + ext);

    private static GrandSmetaXmlEstimate Estimate(Func<List<XElement>, List<XElement>>? change = null)
    {
        var positions = Enumerable.Range(1, 42).Concat([114, 115, 118, 119]).Select(i =>
        {
            var p = new XElement("Position", new XAttribute("Number", i), new XAttribute("Code", "TEST-" + i),
                new XAttribute("Caption", $"Позиция {i}"), new XAttribute("Units", i is 114 or 118 ? "100 м²" : "м²"),
                new XElement("Quantity", new XAttribute("Result", i switch {114 => "0,39", 115 => "39", 118 => "0,04", 119 => "4", _ => "1"})));
            if (i is 114 or 118) p.Element("Quantity")!.Add(new XAttribute("KUnit", "100"));
            return p;
        }).ToList();
        var doc = new XElement("Document", new XElement("Chapters", new XElement("Chapter", change?.Invoke(positions) ?? positions)));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(doc.ToString()));
        return GrandSmetaXmlParser.Parse(stream);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    public void ReadFile_MatchesByB_VerifiesIdentity_SeparatesActualAndXmlVolumes(string ext)
    {
        var xml = Estimate();
        var preview = GrandSmetaKs2Reader.ReadFile(Fixture(ext), xml);
        Assert.Equal("Проверка 42", preview.Sheet);
        Assert.Equal(46, preview.Rows.Count);
        Assert.All(preview.Rows, row =>
        {
            Assert.Empty(row.ReviewReasons);
            Assert.NotNull(row.MatchedPosition);
            Assert.Equal(row.EstimateNumber, row.MatchedPosition.Number);
            Assert.Equal(1234.50m, row.BaseUnitPrice.DecimalValue);
            Assert.Equal("1\u00a0234.50", row.BaseUnitPrice.Raw);
            Assert.Equal(6.43m, row.PriceIndex.DecimalValue);
        });
        var changed = preview.Rows.Where(r => r.ActualQuantity.DecimalValue != r.MatchedPosition!.QuantityResult).ToArray();
        Assert.Equal(new[] { "114", "115", "118", "119" }, changed.Select(r => r.EstimateNumber));
        Assert.Equal(new[] { "43", "44", "45", "46" }, changed.Select(r => r.ActRowNumber));
        Assert.Equal(new decimal?[] { .3388m, 33.88m, .0278m, 2.78m }, changed.Select(r => r.ActualQuantity.DecimalValue));
        Assert.Equal(new decimal?[] { .39m, 39m, .04m, 4m }, changed.Select(r => r.MatchedPosition!.QuantityResult));
        Assert.Equal(33.88m, changed[0].ActualQuantity.DecimalValue * changed[0].MatchedPosition!.UnitCoefficient);
        Assert.Null(changed[0].BaseCoefficients.DecimalValue);
    }

    [Fact]
    public void ReadFile_AmbiguousMissingAndMismatchedSource_AreNeverSilentlyMapped()
    {
        var xml = Estimate(rows =>
        {
            rows.Add(new XElement(rows[0])); // same B
            rows.RemoveAt(1); // missing B, no name fallback
            rows[1].SetAttributeValue("Code", "OTHER");
            rows[2].SetAttributeValue("Caption", "Другое");
            rows[3].SetAttributeValue("Units", "м");
            return rows;
        });
        var result = GrandSmetaKs2Reader.ReadFile(Fixture("xlsx"), xml);
        Assert.Equal(46, result.Rows.Count);
        Assert.All(result.Rows.Take(5), row => { Assert.Null(row.MatchedPosition); Assert.NotEmpty(row.ReviewReasons); });
        Assert.All(result.Rows.Skip(5), row => Assert.NotNull(row.MatchedPosition));
    }

    [Fact]
    public void ReadFile_RejectsBothDuplicateActRowsAndMissingQuantityWithoutAssumingZero()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gmc-grand-{Guid.NewGuid():N}.xlsx");
        try
        {
            File.Copy(Fixture("xlsx"), path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var old = zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument sheet;
                using (var input = old.Open()) sheet = XDocument.Load(input);
                XNamespace ns = sheet.Root!.Name.Namespace;
                XElement Cell(string address) => sheet.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == address);
                Cell("A13").Element(ns + "v")!.Value = "1";
                Cell("B13").Element(ns + "v")!.Value = "1";
                Cell("H14").Remove();
                old.Delete();
                using var output = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                sheet.Save(output);
            }
            var preview = GrandSmetaKs2Reader.ReadFile(path, Estimate());
            Assert.Equal(46, preview.Rows.Count);
            foreach (var duplicate in preview.Rows.Take(2))
            {
                Assert.Null(duplicate.MatchedPosition);
                Assert.Contains(duplicate.ReviewReasons, s => s.Contains("(A)"));
                Assert.Contains(duplicate.ReviewReasons, s => s.Contains("(B)"));
            }
            Assert.Null(preview.Rows[2].ActualQuantity.DecimalValue);
            Assert.Null(preview.Rows[2].MatchedPosition);
            Assert.NotNull(preview.Rows[3].MatchedPosition);
        }
        finally { File.Delete(path); }
    }
}
