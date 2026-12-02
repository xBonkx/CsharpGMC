using System.Text;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GrandSmetaXmlParserTests
{
    private const string Fixture = """
        <?xml version="1.0" encoding="utf-8"?>
        <Document ProgramVersion="14.2.5.49208" Generator="GrandSmeta" DocumentType="sample">
          <Properties Object="Тестовый объект" Description="Монтаж вентиляции" />
          <DocDates BasePriceDate="01.01.2001" CurrPriceDate="01.01.2026" />
          <RegionInfo RegionName="ГЭСН-2020, ФЕР-2020" AdmRegionCode="25" />
          <FRSN_Info BaseType="GSN" BaseName="Тестовая методика">
            <Overhd_Info RegNumber="377" />
            <Profit_Info RegNumber="376" />
          </FRSN_Info>
          <RegionalK Options="Percent Base" />
          <Parameters MatDigits="4" BlockRoundMode="Smart">
            <CommonNK ActiveItems="Vk Ck Mk" />
            <CommonPK ActiveItems="Vk Ck Mk" />
            <MtsnNPZpm />
          </Parameters>
          <Indexes IndexesMode="PosOne" IndexesLinkMode="Vrs">
            <IndexesPos>
              <Index Code="SMR" Caption="Индекс СМР" OZ="61,16" EM="18,01" ZM="61,16" MT="11,03" />
              <Index Code="EQUIP" Caption="Индекс оборудования" MT="6,43" />
            </IndexesPos>
            <CommonIndexB20 Caption="Понижающий к-т" Formula="0,93396499" />
          </Indexes>
          <AddZatrats>
            <AddZatrGlava Glava="8">
              <AddZatr Caption="НДС" Value="22" Options="Percent HideZero" Level="1" />
            </AddZatrGlava>
          </AddZatrats>
          <Chapters>
            <Chapter Caption="Воздуховоды" SysID="77">
              <Position Number="114" Code="ФЕР20-01-001-02" Caption="Прокладка воздуховодов" Units="100 м2" SysID="1336" PriceLevel="2001" IndexCode="SMR" Quantity="ОКР(39 / 100; 7)">
                <Quantity Fx="=39" KUnit="100" Precision="7" Result="0,39" />
                <PriceBase PZ="1898,04" OZ="1345,96" EM="117,43" ZM="14,83" MT="434,65" />
                <Resources>
                  <Tzr Caption="Затраты труда рабочих" Code="1-3-2" Units="чел.-ч" Quantity="154" />
                </Resources>
                <WorksList><Work Caption="Монтаж воздуховодов" /></WorksList>
              </Position>
              <Position Number="115" Code="Коммерческое предложение" Caption="Воздуховод из оцинкованной стали" Units="м2" SysID="1464" PriceLevel="2001" IndexCode="SMR" Quantity="ОКР(39; 7)">
                <Quantity Fx="39" Precision="7" Result="39" />
                <PriceBase PZ="89,18" MT="89,18">
                  <Fx MT="1200/1,22/11,03" />
                </PriceBase>
              </Position>
            </Chapter>
          </Chapters>
        </Document>
        """;

    [Fact]
    public void ReadsSourceStructureAndPreservesFinancialExpressionsWithoutCalculatingThem()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Fixture));

        var estimate = GrandSmetaXmlParser.Parse(stream, "sanitized.xml");

        Assert.Equal("GrandSmeta", estimate.Generator);
        Assert.Equal("14.2.5.49208", estimate.ProgramVersion);
        Assert.Equal("sanitized.xml", estimate.SourceName);
        Assert.Equal(64, estimate.SourceSha256.Length);
        Assert.Equal(1, estimate.Chapters.Count);
        Assert.Equal(2, estimate.PositionCount);
        Assert.Equal(2, estimate.Indexes.Count);
        Assert.Equal("PosOne", estimate.IndexSettings["IndexesMode"]);
        var methods = estimate.CalculationSections.Single(x => x.Name == "FRSN_Info");
        Assert.Equal("377", methods.Children.Single(x => x.Name == "Overhd_Info").Attributes["RegNumber"]);
        Assert.Equal("376", methods.Children.Single(x => x.Name == "Profit_Info").Attributes["RegNumber"]);
        Assert.Equal("Percent Base", estimate.CalculationSections.Single(x => x.Name == "RegionalK").Attributes["Options"]);
        Assert.Equal("Vk Ck Mk", estimate.ParameterSections.Single(x => x.Name == "CommonNK").Attributes["ActiveItems"]);
        Assert.Equal(3, estimate.ParameterSections.Count);
        Assert.Equal(61.16m, estimate.Indexes[0].Components["OZ"].DecimalValue);
        Assert.Equal(18.01m, estimate.Indexes[0].Components["EM"].DecimalValue);
        Assert.Equal(6.43m, estimate.Indexes[1].Components["MT"].DecimalValue);
        Assert.Equal(0.93396499m, estimate.CommonIndex?.Formula.DecimalValue);
        Assert.Equal("22", estimate.AdditionalCharges.Single().Charge.Attributes["Value"]);
        Assert.Equal(22m, estimate.AdditionalCharges.Single().Charge.ScalarAttributes["Value"].DecimalValue);

        var normative = estimate.Chapters[0].Positions[0];
        Assert.Equal("114", normative.Number);
        Assert.Equal("ФЕР20-01-001-02", normative.Code);
        Assert.Equal("ОКР(39 / 100; 7)", normative.SourceQuantityExpression);
        Assert.Equal("=39", normative.QuantityFormula);
        Assert.Equal(0.39m, normative.QuantityResult);
        Assert.Equal(100m, normative.UnitCoefficient);
        Assert.Equal(7, normative.QuantityPrecision);
        Assert.Equal(1898.04m, normative.BasePriceComponents["PZ"].DecimalValue);
        Assert.Equal(1345.96m, normative.BasePriceComponents["OZ"].DecimalValue);
        Assert.Equal("154", normative.Resources.Single().Attributes["Quantity"]);
        Assert.Equal(154m, normative.Resources.Single().ScalarAttributes["Quantity"].DecimalValue);
        Assert.Equal("Монтаж воздуховодов", normative.Works.Single().Attributes["Caption"]);
        Assert.Equal(4, normative.SourceChildren.Count);

        var commercial = estimate.Chapters[0].Positions[1];
        Assert.Equal(89.18m, commercial.BasePriceComponents["PZ"].DecimalValue);
        Assert.Equal("1200/1,22/11,03", commercial.BasePriceExpressions.Single().Attributes["MT"]);
    }

    [Fact]
    public void ReadsWindows1251DeclaredGrandSmetaXml()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var xml = Fixture.Replace("encoding=\"utf-8\"", "encoding=\"windows-1251\"", StringComparison.Ordinal);
        using var stream = new MemoryStream(Encoding.GetEncoding(1251).GetBytes(xml));

        var estimate = GrandSmetaXmlParser.Parse(stream);

        Assert.Equal("Тестовый объект", estimate.Properties["Object"]);
        Assert.Equal(2, estimate.PositionCount);
    }

    [Fact]
    public void RejectsExternalDtdAndEntityExpansion()
    {
        const string xml = """
            <!DOCTYPE Document [<!ENTITY x SYSTEM "file:///etc/passwd">]>
            <Document Generator="GrandSmeta"><Chapters><Chapter Caption="x"><Position Number="1" />&x;</Chapter></Chapters></Document>
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));

        Assert.Throws<System.Xml.XmlException>(() => GrandSmetaXmlParser.Parse(stream));
    }

    [Fact]
    public void RejectsWrongRootAndEmptyInput()
    {
        using var wrongRoot = new MemoryStream(Encoding.UTF8.GetBytes("<NotGrandSmeta />"));
        using var empty = new MemoryStream(Array.Empty<byte>());

        Assert.Throws<InvalidDataException>(() => GrandSmetaXmlParser.Parse(wrongRoot));
        Assert.Throws<InvalidDataException>(() => GrandSmetaXmlParser.Parse(empty));
    }
}
