using GmcSmeta.Core.Domain;
using static GmcSmeta.Core.Domain.SummaryRoundTrip;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryRoundTripTests
{
    private const string IdentityJson = """[12, 4, "2026-11-29T00:00:00"]""";
    private const string Baseline = """
        {"name":"Материал","unit":"шт","qty":2,"supplier":"Старый","purchase_price":5,
         "price":10,"work_cost":null,"work_sell":3}
        """;

    private static Cell[] Header() => Headers.Select(h => new Cell(Text: h)).ToArray();
    private static Metadata[] MetaRows(string baseline = Baseline) =>
        [new(new Cell(Number: 7), new Cell(Number: 8), new Cell(Text: baseline))];

    private static Cell[] Position()
    {
        var cells = Enumerable.Range(0, IdColumn).Select(_ => new Cell()).ToArray();
        cells[1] = new(Text: "Материал");
        cells[2] = new(Text: "шт");
        cells[3] = new(Number: 2);
        cells[4] = new(Text: "Старый");
        cells[5] = new(Number: 5);
        cells[7] = new(Number: 10);
        cells[9] = new(Formula: ClientTotalFormula("price", 4));
        cells[12] = new(Number: 3);
        cells[14] = new(Formula: ClientTotalFormula("work_sell", 4));
        cells[20] = new(Number: 7);
        return cells;
    }

    private static ReadResult Parse(Cell[] cells, Metadata[]? metadata = null) =>
        Read(Format, IdentityJson, Header(), metadata ?? MetaRows(), [new(4, cells)]);

    [Fact]
    public void UnchangedGeneratedTotalsNeedNoFormulaCacheAndProduceNoEdits()
    {
        var result = Parse(Position());
        Assert.Equal(12, result.Document.ContractId);
        Assert.Equal(4, result.Document.ObjectId);
        Assert.Empty(result.Edits);
    }

    [Fact]
    public void CompactHeadersAreStrictAndLegacyFilesRemainReadable()
    {
        var compact = CompactHeaders.Select(h => new Cell(Text: h)).ToArray();
        Assert.Equal(Headers.Count, compact.Length);
        Assert.Equal(compact.Length, CompactHeaders.Distinct().Count());
        Assert.All(CompactHeaders, h => Assert.InRange(h.Split('\n').Length, 1, 2));
        Assert.Empty(Read(CompactFormat, IdentityJson, compact, MetaRows(), [new(4, Position())]).Edits);
        Assert.Empty(Parse(Position()).Edits);
        Assert.Throws<InvalidDataException>(() =>
            Read(Format, IdentityJson, compact, MetaRows(), [new(4, Position())]));
        (compact[5], compact[6]) = (compact[6], compact[5]);
        Assert.Throws<InvalidDataException>(() =>
            Read(CompactFormat, IdentityJson, compact, MetaRows(), [new(4, Position())]));
    }

    [Fact]
    public void SupplierAndPlannedCostPreserveIdentityAndTypedValues()
    {
        var cells = Position();
        cells[4] = new(Text: "=Поставщик");
        cells[5] = new(Number: 8.25m);
        var result = Parse(cells);
        Assert.Equal(2, result.Edits.Count);
        var supplier = Assert.Single(result.Edits.Where(e => e.Field == "supplier"));
        Assert.Equal(7L, supplier.PositionId);
        Assert.Equal(8L, supplier.SystemId);
        Assert.Equal("Материал", supplier.OriginalName);
        Assert.Equal("Старый", supplier.Old);
        Assert.Equal("=Поставщик", supplier.New);
        Assert.Equal(8.25m, Assert.Single(result.Edits.Where(e => e.Field == "purchase_price")).New);
    }

    [Fact]
    public void ClientTotalChangeUsesQuantityBasis()
    {
        var cells = Position();
        cells[9] = new(Number: 25);
        var edit = Assert.Single(Parse(cells).Edits);
        Assert.Equal("price", edit.Field);
        Assert.Equal(12.5m, edit.New);
        Assert.Equal(2m, edit.QuantityBasis);
    }

    [Fact]
    public void ConflictingUnitPriceAndTotalAreRejected()
    {
        var cells = Position();
        cells[7] = new(Number: 12);
        cells[9] = new(Number: 25);
        Assert.Throws<InvalidDataException>(() => Parse(cells));
    }

    [Fact]
    public void NumericFormulaRequiresSavedResultAndTextFormulasAreRejected()
    {
        var cells = Position();
        cells[5] = new(Formula: "1+2");
        Assert.Throws<InvalidDataException>(() => Parse(cells));
        cells[5] = new(Number: 3, Formula: "1+2");
        Assert.Equal(3m, Assert.Single(Parse(cells).Edits).New);
        cells[4] = new(Text: "Новый", Formula: "A1");
        Assert.Throws<InvalidDataException>(() => Parse(cells));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1000000000001")]
    [InlineData("NaN")]
    [InlineData("")]
    public void InvalidQuantityIsRejected(string input)
    {
        var cells = Position();
        cells[3] = new(Text: input);
        Assert.Throws<InvalidDataException>(() => Parse(cells));
    }

    [Fact]
    public void DuplicateMissingAndForgedIdsAreRejected()
    {
        var cells = Position();
        Assert.Throws<InvalidDataException>(() =>
            Read(Format, IdentityJson, Header(), MetaRows(), [new(4, cells), new(5, cells)]));
        Assert.Throws<InvalidDataException>(() =>
            Read(Format, IdentityJson, Header(), MetaRows(), []));
        cells[20] = new(Number: 7, Formula: "7");
        Assert.Throws<InvalidDataException>(() => Parse(cells));
        cells[20] = new(Number: 8);
        Assert.Throws<InvalidDataException>(() => Parse(cells));
    }

    [Fact]
    public void WrongHeaderAndDuplicateBaselinePropertyAreRejected()
    {
        var header = Header();
        header[4] = new(Text: "Другой");
        Assert.Throws<InvalidDataException>(() =>
            Read(Format, IdentityJson, header, MetaRows(), [new(4, Position())]));
        Assert.Throws<InvalidDataException>(() =>
            Parse(Position(), MetaRows(Baseline.Replace("\"qty\":2", "\"qty\":2,\"qty\":3"))));
    }

    [Fact]
    public void TransportEditsHaveNoPositionIdentity()
    {
        var cells = Enumerable.Range(0, IdColumn).Select(_ => new Cell()).ToArray();
        cells[5] = new(Number: 20);
        cells[7] = new(Number: 30);
        cells[20] = new(Text: "transport");
        Metadata[] metadata = [new(new Cell(Text: "transport"), new Cell(),
            new Cell(Text: """{"transport_cost":10,"transport_amount":30}"""))];
        var edit = Assert.Single(Read(Format, IdentityJson, Header(), metadata, [new(4, cells)]).Edits);
        Assert.Null(edit.PositionId);
        Assert.Null(edit.SystemId);
        Assert.Equal("transport_cost", edit.Field);
        Assert.Equal(20m, edit.New);
    }
}
