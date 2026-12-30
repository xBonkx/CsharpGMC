using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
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
        Assert.True(preview.HasXmlBasis);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Fixture(ext)))).ToLowerInvariant(),preview.SourceSha256);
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

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    public void ReadFile_WithoutXmlPreservesExactActRowsButRequiresManualMapping(string ext)
    {
        var preview = GrandSmetaKs2Reader.ReadFile(Fixture(ext));
        Assert.False(preview.HasXmlBasis);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Fixture(ext)))).ToLowerInvariant(),preview.SourceSha256);
        Assert.Equal(GrandSmetaKs2Reader.ReadFile(Fixture(ext),Estimate()).SourceSha256,preview.SourceSha256);
        Assert.Equal(46,preview.Rows.Count);
        Assert.All(preview.Rows,row =>
        {
            Assert.Null(row.MatchedPosition);
            Assert.Single(row.ReviewReasons);
            Assert.Contains("ручное сопоставление Code, Caption, Units",row.ReviewReasons[0]);
            Assert.Equal("TEST-"+row.EstimateNumber,row.Code);
            Assert.Equal("Позиция "+row.EstimateNumber,row.Caption);
            Assert.Equal(row.EstimateNumber is "114" or "118" ? "100 м²" : "м²",row.Unit);
            Assert.Equal("1\u00a0234.50",row.BaseUnitPrice.Raw);
        });
        var last = preview.Rows.TakeLast(4).ToArray();
        Assert.Equal(new[]{"114","115","118","119"},last.Select(row=>row.EstimateNumber));
        Assert.Equal(new decimal?[]{.3388m,33.88m,.0278m,2.78m},last.Select(row=>row.ActualQuantity.DecimalValue));
        Assert.Equal(9,preview.NonPositionRows.Count);
        Assert.Equal("Итого по акту",preview.NonPositionRows[^1].Cells[3]);
        Assert.Equal("29578",preview.NonPositionRows[^1].Cells[14]);
    }

    [Fact]
    public void ReadFile_SourceFingerprintIsIndependentOfFilenameButChangesWithCachedSourceBytes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gmc-grand-renamed-{Guid.NewGuid():N}.xlsx");
        try
        {
            var original=GrandSmetaKs2Reader.ReadFile(Fixture("xlsx"));
            File.Copy(Fixture("xlsx"),path);
            Assert.Equal(original.SourceSha256,GrandSmetaKs2Reader.ReadFile(path).SourceSha256);
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))
            {
                var old=zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument sheet;
                using(var input=old.Open()) sheet=XDocument.Load(input);
                XNamespace ns=sheet.Root!.Name.Namespace;
                sheet.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")=="O65").Element(ns+"v")!.Value="29579";
                old.Delete();
                using var output=zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                sheet.Save(output);
            }
            var edited=GrandSmetaKs2Reader.ReadFile(path);
            Assert.NotEqual(original.SourceSha256,edited.SourceSha256);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(),edited.SourceSha256);
            Assert.Equal(original.Rows.Select(r=>r.EstimateNumber),edited.Rows.Select(r=>r.EstimateNumber));
            Assert.Equal("29579",edited.NonPositionRows[^1].Cells[14]);
            Assert.Equal("29578",original.NonPositionRows[^1].Cells[14]);
            Assert.All(edited.Rows,row=>Assert.Null(row.MatchedPosition));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ReadFile_WithoutXmlNeverDiscardsAmbiguousPartialNumberedRow()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gmc-grand-unmatched-{Guid.NewGuid():N}.xlsx");
        try
        {
            File.Copy(Fixture("xlsx"),path);
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))
            {
                var old=zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument sheet;
                using(var input=old.Open()) sheet=XDocument.Load(input);
                XNamespace ns=sheet.Root!.Name.Namespace;
                var value=sheet.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")=="E10").Element(ns+"v")!;
                value.Value="999";
                old.Delete();
                using var output=zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                sheet.Save(output);
            }
            var preview=GrandSmetaKs2Reader.ReadFile(path);
            Assert.False(preview.HasXmlBasis);
            Assert.Equal(47,preview.Rows.Count);
            var ambiguous=preview.Rows[0];
            Assert.Equal(10,ambiguous.SheetRow);
            Assert.Equal("2",ambiguous.EstimateNumber);
            Assert.Equal("3",ambiguous.Code);
            Assert.Equal("4",ambiguous.Caption);
            Assert.Null(ambiguous.MatchedPosition);
            Assert.Contains(ambiguous.ReviewReasons,x=>x.Contains("ручное сопоставление"));
            Assert.Contains(ambiguous.ReviewReasons,x=>x.Contains("(B)"));

            // The same partial number pattern is not a legend merely because
            // the provided XML has no matching Code/Caption at B=2.
            var withXml=GrandSmetaKs2Reader.ReadFile(path, Estimate());
            Assert.True(withXml.HasXmlBasis);
            Assert.Equal(47,withXml.Rows.Count);
            var unresolved=withXml.Rows[0];
            Assert.Equal(10,unresolved.SheetRow);
            Assert.Equal("2",unresolved.EstimateNumber);
            Assert.Equal("3",unresolved.Code);
            Assert.Equal("4",unresolved.Caption);
            Assert.Equal(8m,unresolved.ActualQuantity.DecimalValue);
            Assert.Null(unresolved.MatchedPosition);
            foreach(var field in new[]{"(A)","(B)","Code","Caption","Units"})
                Assert.Contains(unresolved.ReviewReasons,x=>x.Contains(field));
            var duplicate=Assert.Single(withXml.Rows.Skip(1),r=>r.EstimateNumber=="2");
            Assert.Null(duplicate.MatchedPosition);
            Assert.Contains(duplicate.ReviewReasons,x=>x.Contains("(B)"));
            Assert.NotNull(Assert.Single(withXml.Rows,r=>r.EstimateNumber=="3").MatchedPosition);

            // Even a complete ordinal legend must remain evidence if XML
            // identifies its B/C/D as an actual position.
            var numericIdentity=Estimate(rows=>
            {
                var position=rows.Single(x=>(string?)x.Attribute("Number")=="2");
                position.SetAttributeValue("Code","3");
                position.SetAttributeValue("Caption","4");
                position.SetAttributeValue("Units","7");
                return rows;
            });
            var identified=GrandSmetaKs2Reader.ReadFile(Fixture("xlsx"),numericIdentity);
            Assert.Equal(47,identified.Rows.Count);
            Assert.Equal(10,identified.Rows[0].SheetRow);
            Assert.Null(identified.Rows[0].MatchedPosition);
            Assert.Contains(identified.Rows[0].ReviewReasons,x=>x.Contains("(B)"));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    public void ReadFile_RetainsSectionAndTotalEvidenceSeparatelyFromPositions(string ext)
    {
        var preview = GrandSmetaKs2Reader.ReadFile(Fixture(ext), Estimate());
        Assert.Equal(46, preview.Rows.Count);
        var evidence = preview.NonPositionRows;
        Assert.Equal(new[]{11,18,25,32,39,46,53,60,65}, evidence.Select(row => row.SheetRow));
        Assert.All(evidence, row => Assert.Equal(15, row.Cells.Count));
        Assert.Equal(Enumerable.Range(1,8).Select(i=>$"Раздел {i}"), evidence.Take(8).Select(row=>row.Cells[3]));
        Assert.Equal("Итого по акту", evidence[^1].Cells[3]);
        Assert.Equal("29578", evidence[^1].Cells[14]);
        Assert.DoesNotContain(preview.Rows, row => row.SheetRow == evidence[^1].SheetRow);
    }

    [Fact]
    public void ReadFile_EvidenceKeepsRawTotalsAndIgnoresHiddenHelperOnlyRow()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gmc-grand-evidence-{Guid.NewGuid():N}.xlsx");
        try
        {
            File.Copy(Fixture("xlsx"), path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var old = zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument sheet;
                using (var input = old.Open()) sheet = XDocument.Load(input);
                XNamespace ns = sheet.Root!.Name.Namespace;
                XElement Inline(string address,string text) => new(ns+"c",new XAttribute("r",address),
                    new XAttribute("t","inlineStr"),new XElement(ns+"is",new XElement(ns+"t",text)));
                var footer = sheet.Descendants(ns+"row").Single(r=>(string?)r.Attribute("r")=="65");
                const string rawBase = "297\u00a0875,51";
                const string rawCurrent = "3\u00a0508\u00a0029.69";
                var current = footer.Elements(ns+"c").Single(c=>(string?)c.Attribute("r")=="O65");
                current.AddBeforeSelf(Inline("M65",rawBase));
                current.ReplaceWith(Inline("O65",rawCurrent));
                footer.AddAfterSelf(new XElement(ns+"row",new XAttribute("r","66"),Inline("AE66","скрытый дубль")));
                sheet.Root.Element(ns+"dimension")!.SetAttributeValue("ref","A3:AE66");
                old.Delete();
                using var output = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                sheet.Save(output);
            }
            var preview = GrandSmetaKs2Reader.ReadFile(path, Estimate());
            Assert.Equal(46,preview.Rows.Count);
            Assert.Equal(9,preview.NonPositionRows.Count);
            var footerEvidence = preview.NonPositionRows[^1];
            Assert.Equal(65,footerEvidence.SheetRow);
            Assert.Equal("297\u00a0875,51",footerEvidence.Cells[12]);
            Assert.Equal("3\u00a0508\u00a0029.69",footerEvidence.Cells[14]);
            Assert.DoesNotContain(preview.NonPositionRows,r=>r.SheetRow==66);
        }
        finally { File.Delete(path); }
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

    [Theory]
    [InlineData("001", true)]
    [InlineData("002", false)]
    public void ReadFile_ComparesActOrdinalsButPreservesExactXmlNumbersAndFinancialEvidence(string ordinal, bool duplicate)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gmc-grand-act-ordinal-{Guid.NewGuid():N}.xlsx");
        try
        {
            var original = GrandSmetaKs2Reader.ReadFile(Fixture("xlsx"), Estimate());
            File.Copy(Fixture("xlsx"), path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var old = zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XDocument sheet;
                using (var input = old.Open()) sheet = XDocument.Load(input);
                XNamespace ns = sheet.Root!.Name.Namespace;
                foreach (var (address, value) in new[] { ("A13", ordinal), ("B13", "001") })
                {
                    var cell = sheet.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == address);
                    cell.SetAttributeValue("t", "inlineStr");
                    cell.ReplaceNodes(new XElement(ns + "is", new XElement(ns + "t", value)));
                }
                old.Delete();
                using var output = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
                sheet.Save(output);
            }
            // B is an external XML identity, not an act-row ordinal: "1" and "001"
            // can be distinct exact XML identities with separately verified Code/Caption/Units.
            var xml = Estimate(rows =>
            {
                rows.Single(x => (string?)x.Attribute("Number") == "2").SetAttributeValue("Number", "001");
                return rows;
            });
            var preview = GrandSmetaKs2Reader.ReadFile(path, xml);
            var unmatched = GrandSmetaKs2Reader.ReadFile(path);
            foreach (var result in new[] { preview, unmatched })
            {
                Assert.Equal(46, result.Rows.Count);
                Assert.Equal(new[] { "1", ordinal }, result.Rows.Take(2).Select(r => r.ActRowNumber));
                Assert.Equal(new[] { "1", "001" }, result.Rows.Take(2).Select(r => r.EstimateNumber));
                foreach (var row in result.Rows.Take(2))
                {
                    Assert.Equal(duplicate, row.ReviewReasons.Any(x => x.Contains("(A)")));
                    Assert.DoesNotContain(row.ReviewReasons, x => x.Contains("(B)"));
                }
                Assert.Equal(original.Rows.Select(r => r.SheetRow), result.Rows.Select(r => r.SheetRow));
                Assert.Equal(original.Rows.Select(Financial), result.Rows.Select(Financial));
            }
            Assert.All(preview.Rows.Skip(2), row => { Assert.Empty(row.ReviewReasons); Assert.NotNull(row.MatchedPosition); });
            if (duplicate) Assert.All(preview.Rows.Take(2), row => Assert.Null(row.MatchedPosition));
            else Assert.Equal(new[] { "1", "001" }, preview.Rows.Take(2).Select(row => row.MatchedPosition!.Number));
            Assert.All(unmatched.Rows, row => Assert.Null(row.MatchedPosition));
        }
        finally { File.Delete(path); }

        static object Financial(GrandSmetaKs2Row row) => (row.ActualQuantity, row.Coefficient, row.AdjustedQuantity,
            row.BaseUnitPrice, row.BaseCoefficients, row.BaseCost, row.PriceIndex, row.CurrentCost);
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
            var unmatched = GrandSmetaKs2Reader.ReadFile(path);
            Assert.False(unmatched.HasXmlBasis);
            Assert.Equal(46,unmatched.Rows.Count);
            Assert.All(unmatched.Rows,row=>Assert.Null(row.MatchedPosition));
            foreach(var duplicate in unmatched.Rows.Take(2))
            {
                Assert.Contains(duplicate.ReviewReasons,x=>x.Contains("(A)"));
                Assert.Contains(duplicate.ReviewReasons,x=>x.Contains("(B)"));
            }
            Assert.Null(unmatched.Rows[2].ActualQuantity.DecimalValue);
            Assert.Contains(unmatched.Rows[2].ReviewReasons,x=>x.Contains("(H)"));
        }
        finally { File.Delete(path); }
    }
}
