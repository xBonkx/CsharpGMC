namespace GmcSmeta.Core.Tests;

public sealed class ClipboardTsvTests
{
    [Fact]
    public void ReadsQuotedTabsNewlinesEscapedQuotesAndEmptyCells()
    {
        Assert.True(ClipboardTsv.TryParse("\"А\tБ\"\t\"строка\r\n2\"\r\n\"цитата \"\"да\"\"\"\t\"\"\r\n", out var rows));
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "А\tБ", "строка\r\n2" }, rows[0]);
        Assert.Equal(new[] { "цитата \"да\"", "" }, rows[1]);
    }

    [Fact]
    public void PreservesTrailingEmptyCellsAndDoesNotInventRowAfterLineEnding()
    {
        Assert.True(ClipboardTsv.TryParse("a\t\nb\t\n", out var rows));
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "a", "" }, rows[0]);
        Assert.Equal(new[] { "b", "" }, rows[1]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a\tb\r\nc")]
    [InlineData("\"unterminated")]
    [InlineData("\"closed\"garbage")]
    public void RejectsInvalidRange(string input) => Assert.False(ClipboardTsv.TryParse(input, out _));

    [Fact]
    public void StructuralAndRangeTokenizerAgreeOnValidRectangles()
    {
        const string input = "\"А\tБ\"\t\"строка\r\n2\"\r\n\"цитата \"\"да\"\"\"\t\"\"\r\n";
        Assert.True(ClipboardTsv.TryParse(input, out var range));
        var structural = ClipboardTsv.ReadStructuralRows(input).ToArray();
        Assert.Equal(range.Count, structural.Length);
        for (int i = 0; i < range.Count; i++)
            Assert.Equal(range[i].ToArray(), structural[i].ToArray());
    }

    [Fact]
    public void StructuralModeKeepsLegacyRaggedRowsAndQuotePolicy()
    {
        const string input = "\"A\"suffix\tшт\r\nB";
        Assert.False(ClipboardTsv.TryParse(input, out _));
        var rows = ClipboardTsv.ReadStructuralRows(input).ToArray();
        Assert.Equal(new[] { "Asuffix", "шт" }, rows[0]);
        Assert.Equal(new[] { "B" }, rows[1]);
        Assert.Empty(ClipboardTsv.ReadStructuralRows("\"\""));
        Assert.True(ClipboardTsv.TryParse("\"\"", out var emptyCell));
        Assert.Equal("", Assert.Single(Assert.Single(emptyCell)));
    }

    [Theory]
    [InlineData("a\tb\r\nc")]
    [InlineData("a\tb\r\n\"unterminated")]
    [InlineData("a\tb\r\n\"closed\"garbage\tc")]
    public void RejectedSuffixDoesNotExposeAValidPrefix(string input)
    {
        Assert.False(ClipboardTsv.TryParse(input, out var rows));
        Assert.Empty(rows);
    }

    [Fact]
    public void RejectedCellBudgetDoesNotExposeEarlierRows()
    {
        var row = string.Join("\t", Enumerable.Repeat("x", 5_000));
        Assert.False(ClipboardTsv.TryParse(row + "\n" + row + "\n" + row, out var rows));
        Assert.Empty(rows);
    }

    [Fact]
    public void CapsCellsAndInputLength()
    {
        static string Row(int count) => string.Join("\t", Enumerable.Repeat("x", count));
        Assert.True(ClipboardTsv.TryParse(Row(10000), out var rows));
        Assert.Equal(10000, Assert.Single(rows).Count);
        Assert.False(ClipboardTsv.TryParse(Row(10001), out _));
        Assert.False(ClipboardTsv.TryParse(new string('x', 1_000_001), out _));
    }
}
