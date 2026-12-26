namespace GmcSmeta.Core.Tests;

public sealed class PeopleDocxPlaceholderSourceTests
{
    [Fact]
    public void SharedOrderRendererRejectsSplitUnresolvedLegacyTokenBeforePublication()
    {
        var source = AppResourceSource.ReadSource("PeopleDocuments.cs");
        Assert.Contains("OrderPlaceholder = new(@\"\\{[А-Яа-я_]+\\}\", RegexOptions.Compiled)", source);
        var fill = source.IndexOf("public static void FillDocx(", StringComparison.Ordinal);
        var replace = source.IndexOf("var xml = ReplaceWordXml", fill, StringComparison.Ordinal);
        var legacy = source.IndexOf("OrderPlaceholder.IsMatch(xml)", replace, StringComparison.Ordinal);
        var joined = source.IndexOf("DocxTemplateParity.HasUnresolvedPlaceholder(", legacy, StringComparison.Ordinal);
        var pattern = source.IndexOf("XDocument.Parse(xml), OrderPlaceholder)", joined, StringComparison.Ordinal);
        var reject = source.IndexOf("throw new InvalidDataException(", pattern, StringComparison.Ordinal);
        var publish = source.IndexOf("File.Move(", reject, StringComparison.Ordinal);
        Assert.True(fill >= 0 && replace > fill && legacy > replace && joined > legacy &&
            pattern > joined && reject > pattern && publish > reject);
        Assert.Contains("PeopleDocuments.FillDocx(choice.Path, current, mapping)", AppResourceSource.ReadSource("OrderIssueService.cs"));
        Assert.Contains("PeopleDocuments.FillDocx(choice.Path, current, mapping)", AppResourceSource.ReadSource("ScopedOrderIssueService.cs"));
    }

    [Fact]
    public void PackageVerifierAndOrdinaryOrdersUseSameParagraphMatcherWithOwnTokenPattern()
    {
        var source = AppResourceSource.ReadSource("DocxTemplateParity.cs");
        Assert.Contains("isWordText && requireFilled && HasUnresolvedPlaceholder(xml, Placeholder)", source);
        var helper = source.IndexOf("internal static bool HasUnresolvedPlaceholder(XDocument xml, Regex placeholder)", StringComparison.Ordinal);
        var paragraphs = source.IndexOf("xml.Descendants(Word + \"p\")", helper, StringComparison.Ordinal);
        var text = source.IndexOf("string.Concat(paragraph.Descendants(Word + \"t\").Select(t => t.Value))", paragraphs, StringComparison.Ordinal);
        var matches = source.IndexOf("if (placeholder.IsMatch(text)) return true;", text, StringComparison.Ordinal);
        Assert.True(helper >= 0 && paragraphs > helper && text > paragraphs && matches > text);
    }
}
