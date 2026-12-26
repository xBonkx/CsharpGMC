using System.Globalization;
using System.Xml.Linq;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsGridPresentationTests
{
    [Theory]
    [InlineData("1232.179001", "1232,179001")]
    [InlineData("0.000000000001", "0,000000000001")]
    [InlineData("12.0000", "12")]
    [InlineData("0", "0")]
    public void FullPrecisionEditorRoundTrips(string input, string expected)
    {
        var value = decimal.Parse(input, CultureInfo.InvariantCulture);
        var raw = KsQuantityDisplay.Editor(value, true);
        Assert.Equal(expected, raw);
        Assert.Equal(value, ActQuantityInput.Parse(raw, new Dictionary<long, int>()).Quantity);
        Assert.Equal(value, ActQuantityInput.Parse(KsQuantityDisplay.Display(value), new Dictionary<long, int>()).Quantity);
        Assert.Equal("", KsQuantityDisplay.Editor(value, false));
    }

    [Fact]
    public void DisplayUsesRussianDecimalAndGrouping() =>
        Assert.Equal("-1 232,179001", KsQuantityDisplay.Display(-1232.179001m));

    [Fact]
    public void NavigationUsesCurrentSortAndSurvivingRowsAfterFiltering()
    {
        Assert.Equal<long?>(30L, KsGridNavigation.Next(20, 1, new long[] { 10, 20, 30 }, new long[] { 30, 20, 10 }));
        Assert.Equal<long?>(10L, KsGridNavigation.Next(20, -1, new long[] { 10, 20, 30 }, Array.Empty<long>()));
        Assert.Equal<long?>(40L, KsGridNavigation.Next(20, 1, new long[] { 10, 40 }, new long[] { 10, 20, 30, 40 }));
        Assert.Null(KsGridNavigation.Next(40, 1, new long[] { 10, 40 }, Array.Empty<long>()));
        Assert.Null(KsGridNavigation.Next(99, 1, new long[] { 10, 40 }, Array.Empty<long>()));
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.App", name);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    [Fact]
    public void ActGridRetainsColumnIdentityAndSharedWrap()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var markup = XDocument.Parse(Source("ActsEditorView.xaml"));
        var name = Assert.Single(markup.Descendants().Where(e => (string?)e.Attribute("Header") == "Наименование"));
        Assert.Equal("Name", (string?)name.Attribute("SortMemberPath"));
        Assert.Equal("*", (string?)name.Attribute("Width"));
        Assert.Contains(name.Descendants(), e => e.Name.LocalName == "MultiBinding");
        Assert.Contains(markup.Descendants(), e => (string?)e.Attribute(x + "Name") == "WrapNamesToggle");
        var layout = Source("TableColumnMenu.cs");
        Assert.Contains("prefs.Widths.Remove(flex.Id)", layout);
        Assert.Contains("IsKsNameFlexKey(key) && _entries.FirstOrDefault(e => e.Width.IsStar && !e.Excluded)", layout);
        Assert.Contains("flex.Column.Width = flex.Width;", layout);
        Assert.Contains("if (!Current()) return;", layout);
        var editor = Source("ActsEditorView.xaml.cs");
        Assert.Contains("KsQuantityDisplay.Editor(now, nowText.Length != 0)", editor);
        Assert.Contains("KsQuantityDisplay.Editor(p.LineQty, nowText.Length != 0)", editor);
        Assert.Contains("StepRow(positionId, step, priorOrder);", editor);
    }
}
