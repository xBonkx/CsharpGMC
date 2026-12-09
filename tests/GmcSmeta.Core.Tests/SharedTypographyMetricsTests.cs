using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class SharedTypographyMetricsTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var path = Path.Combine(root!.FullName, "src", "GmcSmeta.App", file);
        return file == "EstimateView.xaml" ? AppResourceSource.Load(path).ToString() : AppResourceSource.ReadAllText(path);
    }

    // Each role has one expected value, checked both at its defining resource
    // and through App.xaml. Keep the Qt point conversion distinct from DIP
    // overrides, without repeating the same numeric expectations in other tests.
    [Theory]
    [InlineData("UiSummaryTitleSize", 19, false)]
    [InlineData("UiSummaryValueSize", 22, false)]
    [InlineData("UiSummaryCaptionSize", 11, false)]
    [InlineData("UiMoneyInputSize", 16, false)]
    [InlineData("UiGrandTotalSize", 18, true)]
    [InlineData("UiTotalDetailSize", 9, true)]
    [InlineData("UiBodySize", 10, true)]
    [InlineData("UiCaptionSize", 8.5, true)]
    [InlineData("UiH1Size", 18, true)]
    [InlineData("UiH2Size", 12, true)]
    [InlineData("UiValueSize", 15, true)]
    [InlineData("UiAppTitleSize", 13, true)]
    public void TypographyRolesHaveOneScaleAndReachableResource(string key, double size, bool qtPoints)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var expected = qtPoints ? size * 96d / 72 : size;
        var owner = key is "UiSummaryTitleSize" or "UiSummaryValueSize" or "UiSummaryCaptionSize"
            or "UiMoneyInputSize" or "UiGrandTotalSize" or "UiTotalDetailSize"
            ? "Theme/TypographyMetrics.xaml" : "Theme/BaseControlStyles.xaml";
        foreach (var file in new[] { owner, "App.xaml" })
        {
            var resource = Assert.Single(XDocument.Parse(Source(file)).Descendants()
                .Where(e => (string?)e.Attribute(x + "Key") == key));
            Assert.Equal(expected, double.Parse(resource.Value,
                System.Globalization.CultureInfo.InvariantCulture), 8);
        }
    }

    [Fact]
    public void SummaryAndMoneyEditorsUseTheirOwnRoles()
    {
        Assert.Contains("Theme/TypographyMetrics.xaml", Source("App.xaml"));
        Assert.Contains("FontSize=\"{StaticResource UiSummaryTitleSize}\"", Source("EstimateSummaryPanel.xaml"));
        Assert.Contains("{StaticResource UiSummaryValueSize}", Source("EstimateSummaryPanel.xaml"));
        Assert.Contains("{StaticResource UiMoneyInputSize}", Source("EstimateView.xaml"));
        Assert.Contains("{StaticResource UiMoneyInputSize}", Source("ActsEditorView.xaml"));
    }
    [Fact]
    public void SecondaryTextInheritsItsContextFontSize()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var metrics = XDocument.Parse(Source("Theme/TypographyMetrics.xaml"));
        Assert.Contains(metrics.Descendants(p + "Style"), style =>
            (string?)style.Attribute(x + "Key") == "UiSecondaryText" &&
            style.Elements(p + "Setter").All(s => (string?)s.Attribute("Property") != "FontSize"));
    }

    [Fact]
    public void ActRowMetaLineUsesBodyMutedInsteadOfCaption()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Parse(Source("AllContractActsWindow.xaml"));
        foreach (var text in new[] { "{Binding Date}", "{Binding Source}" })
        {
            var line = doc.Descendants().Single(e => (string?)e.Attribute("Text") == text);
            Assert.Equal("{StaticResource UiBodySize}", (string?)line.Attribute("FontSize"));
            Assert.Equal("{StaticResource UiMutedTextBrush}", (string?)line.Attribute("Foreground"));
        }
    }

    [Theory]
    [InlineData("EstimateView.xaml", "PythonMoneyEdit")]
    [InlineData("ActsEditorView.xaml", "KsTileInput")]
    public void MoneyEditorsInheritSharedRole(string file, string key)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var style = XDocument.Parse(Source(file)).Descendants().Single(e => (string?)e.Attribute(x + "Key") == key);
        Assert.Equal("{StaticResource UiMoneyTileEditor}", (string?)style.Attribute("BasedOn"));
    }

    [Theory]
    [InlineData("WorkspaceQueryWindows.cs")]
    [InlineData("ProcurementDialogChrome.cs")]
    public void DynamicDialogChromeUsesSemanticTextAndRendering(string file)
    {
        var source = Source(file);
        Assert.Contains("UiHeadingText", source);
        Assert.Contains("UiSecondaryText", source);
        Assert.Contains("SetTextRenderingMode", source);
    }

    [Fact]
    public void ObjectHeadingUsesNaturalWrappingAndNoLocalNavigationFontSizes()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var source = Source("MainWindow.xaml");
        var title = XDocument.Parse(source).Descendants().Single(e => (string?)e.Attribute(x + "Name") == "ObjectTitle");
        Assert.Equal("{StaticResource UiPageHeading}", (string?)title.Attribute("Style"));
        Assert.Equal("None", (string?)title.Attribute("TextTrimming"));
        Assert.DoesNotContain("FontSize=\"11.733333333333333\"", source);

        // FONT-09: wrapped headings keep natural line boxes — no fixed LineHeight or Height
        // that would clip a second line, and MaxHeight stacking so every line measures alike.
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var metrics = XDocument.Parse(Source("Theme/TypographyMetrics.xaml"));
        var wrapped = metrics.Descendants(p + "Style").Single(e => (string?)e.Attribute(x + "Key") == "UiWrappedHeading");
        var setters = wrapped.Elements(p + "Setter").ToDictionary(e => (string)e.Attribute("Property")!, e => (string?)e.Attribute("Value"));
        Assert.Equal("Wrap", setters["TextWrapping"]);
        Assert.Equal("MaxHeight", setters["LineStackingStrategy"]);
        Assert.False(setters.ContainsKey("LineHeight") || setters.ContainsKey("Height"));
        Assert.Contains("Text=\"{Binding DisplayTitle}\" Style=\"{StaticResource UiWrappedHeading}\"", source);
    }

    [Theory]
    [InlineData("UiMutedTextBrush", "FFFFFF")]
    [InlineData("UiMutedTextBrush", "F4F6FA")]
    [InlineData("UiDisabledTextBrush", "FFFFFF")]
    [InlineData("UiDisabledTextBrush", "F4F6FA")]
    [InlineData("UiDisabledTextBrush", "F7F9FC")]
    [InlineData("UiDisabledTextBrush", "E8F0FE")]
    [InlineData("UiMutedTextBrush", "C9DBFB")]
    public void SemanticTextHasReadableContrastOnLightSurfaces(string key, string background)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var metrics = XDocument.Parse(Source("Theme/TypographyMetrics.xaml"));
        var color = (string)metrics.Descendants().Single(e => (string?)e.Attribute(x + "Key") == key).Attribute("Color")!;
        static double Luminance(string rgb)
        {
            rgb = rgb.TrimStart('#');
            double Channel(int offset)
            {
                var value = Convert.ToInt32(rgb.Substring(offset, 2), 16) / 255d;
                return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
            }
            return .2126 * Channel(0) + .7152 * Channel(2) + .0722 * Channel(4);
        }
        var a = Luminance(color);
        var b = Luminance(background);
        Assert.True((Math.Max(a, b) + .05) / (Math.Min(a, b) + .05) >= 4.5);
    }

    [Theory]
    [InlineData("ReportGridReviewText")]
    [InlineData("ReportGridMuted")]
    [InlineData("ReportGridStrongRight")]
    [InlineData("ReportGridCenter")]
    [InlineData("ReportGridRight")]
    public void ReportTextExposesCompleteValue(string key)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var style = XDocument.Parse(Source("App.xaml")).Descendants(w + "Style")
            .Single(e => (string?)e.Attribute(x + "Key") == key);
        Assert.Contains(style.Elements(w + "Setter"), s =>
            (string?)s.Attribute("Property") == "ToolTip" &&
            (string?)s.Attribute("Value") == "{Binding Text, RelativeSource={RelativeSource Self}}");
        if (key is "ReportGridReviewText" or "ReportGridMuted")
            Assert.Contains(style.Descendants(w + "Setter"), s =>
                (string?)s.Attribute("Property") == "Foreground" &&
                (string?)s.Attribute("Value") == "{StaticResource GridSelectionTextBrush}");
    }

}
