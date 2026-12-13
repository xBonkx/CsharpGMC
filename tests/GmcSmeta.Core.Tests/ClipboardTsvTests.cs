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
    public void CapsCellsAndInputLength()
    {
        static string Row(int count) => string.Join("\t", Enumerable.Repeat("x", count));
        Assert.True(ClipboardTsv.TryParse(Row(10000), out var rows));
        Assert.Equal(10000, Assert.Single(rows).Count);
        Assert.False(ClipboardTsv.TryParse(Row(10001), out _));
        Assert.False(ClipboardTsv.TryParse(new string('x', 1_000_001), out _));
    }
}
