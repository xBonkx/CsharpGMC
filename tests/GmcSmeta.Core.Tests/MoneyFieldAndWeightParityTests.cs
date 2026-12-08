using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

/// <summary>FONT-07 / FONT-08: Qt money fields and QFont weights against the final qss().</summary>
public sealed class MoneyFieldAndWeightParityTests
{
    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument Load(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return AppResourceSource.Load(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    private static XElement Style(XDocument doc, string key) =>
        Assert.Single(doc.Descendants(P + "Style").Where(s => (string?)s.Attribute(X + "Key") == key));

    private static string? Setter(XElement style, string property) => (string?)Assert.Single(
        style.Elements(P + "Setter").Where(s => (string?)s.Attribute("Property") == property)).Attribute("Value");

    [Theory]
    [InlineData("EstimateView.xaml", "PythonMoneyEdit")]
    [InlineData("ActsEditorView.xaml", "KsTileInput")]
    public void MoneyFieldsKeepQt12PtWeightAndInset(string file, string key)
    {
        // Python kp_editor._money_edit / ks_view: QLineEdit 12pt (=16 DIP), font-weight 600,
        // right alignment, padding 2px 6px (=2/6 DIP). Both C# money editors use that one contract.
        var style = Style(Load(file), key);
        Assert.Equal("{StaticResource UiMoneyInputSize}", Setter(style, "FontSize"));
        Assert.Equal("SemiBold", Setter(style, "FontWeight"));
        Assert.Equal("Right", Setter(style, "TextAlignment"));
        Assert.Equal("Center", Setter(style, "VerticalContentAlignment"));
        Assert.Equal("6,2", Setter(style, "Padding"));
    }

    [Fact]
    public void QtWeightsMapToSharedWpfRoles()
    {
        var metrics = Load("Theme/TypographyMetrics.xaml");
        var baseStyles = Load("Theme/BaseControlStyles.xaml");
        double Size(XDocument doc, string key) => double.Parse(doc.Descendants()
            .Single(e => (string?)e.Attribute(X + "Key") == key).Value,
            System.Globalization.CultureInfo.InvariantCulture);
        // QSS: #H1 18pt/700, #H2 12pt/600, #SectionTitle 8pt/700, QHeaderView 9pt/600.
        Assert.Equal(18 * 96d / 72, Size(baseStyles, "UiH1Size"), 8);
        Assert.Equal(12 * 96d / 72, Size(baseStyles, "UiH2Size"), 8);
        Assert.Equal(8 * 96d / 72, Size(baseStyles, "UiSectionSize"), 8);
        Assert.Equal(9 * 96d / 72, Size(baseStyles, "UiHeaderSize"), 8);
        Assert.Equal("Bold", (string?)metrics.Descendants(P + "Style")
            .Single(s => (string?)s.Attribute(X + "Key") == "UiPageHeading")
            .Elements(P + "Setter").Single(s => (string?)s.Attribute("Property") == "FontWeight")
            .Attribute("Value"));
        Assert.Equal("SemiBold", (string?)metrics.Descendants(P + "Style")
            .Single(s => (string?)s.Attribute(X + "Key") == "UiHeadingText")
            .Elements(P + "Setter").Single(s => (string?)s.Attribute("Property") == "FontWeight")
            .Attribute("Value"));
        // QSS leaves plain QPushButton at the body weight; primary and tab buttons are 600.
        var actionStyles = Load("Theme/ActionStyles.xaml");
        var plainButton = Assert.Single(actionStyles.Descendants(P + "Style")
            .Where(s => (string?)s.Attribute("TargetType") == "Button" && (string?)s.Attribute(X + "Key") is null));
        Assert.DoesNotContain(plainButton.Elements(P + "Setter"), s => (string?)s.Attribute("Property") == "FontWeight");
        Assert.Equal("SemiBold", Setter(Style(actionStyles, "PrimaryButton"), "FontWeight"));
        Assert.Equal("SemiBold", Setter(Style(actionStyles, "PythonToolbarPrimary"), "FontWeight"));
        // QPushButton[seg=true] 400 / :checked 600.
        var segment = Style(actionStyles, "Segment");
        Assert.Equal("Normal", Setter(segment, "FontWeight"));
        var checkedTrigger = segment.Descendants(P + "Trigger")
            .Single(t => (string?)t.Attribute("Property") == "IsChecked");
        Assert.Equal("SemiBold", (string?)checkedTrigger.Elements(P + "Setter")
            .Single(s => (string?)s.Attribute("Property") == "FontWeight").Attribute("Value"));
        Assert.Equal("SemiBold", Setter(Style(actionStyles, "ObjectTab"), "FontWeight"));
    }

    [Fact]
    public void TableAndNavigationWeightsMatchTheQtDelegate()
    {
        // kp_editor._build_view: QFont.setBold(True) for systems, QFont.Weight.DemiBold for groups.
        var gridStyles = Load("Theme/GridAndTabStyles.xaml");
        var costRow = Style(gridStyles, "MaterialsCostRow");
        string? TriggerWeight(string property) => (string?)costRow.Descendants(P + "DataTrigger")
            .Single(t => (string?)t.Attribute("Binding") == "{Binding " + property + "}")
            .Element(P + "Setter")!.Attribute("Value");
        Assert.Equal("Bold", TriggerWeight("IsSystemHeader"));
        Assert.Equal("SemiBold", TriggerWeight("IsGroup"));
        // cost_summary_view SummaryHeader.paintEvent paints its band captions with setBold(True).
        var bands = File.ReadAllText(Path.Combine(ProjectRoot(), "src", "GmcSmeta.App", "SummaryHeaderBands.cs"));
        Assert.Contains("FontWeights.Bold", bands);
        // QTreeView#Nav::item stays 400; the delegate paints years and objects with DemiBold.
        var nav = Assert.Single(Load("MainWindow.xaml").Descendants(P + "Style")
            .Where(s => (string?)s.Attribute("TargetType") == "TreeViewItem"));
        Assert.Equal("Normal", Setter(nav, "FontWeight"));
        var tree = File.ReadAllText(Path.Combine(ProjectRoot(), "src", "GmcSmeta.App", "MainWindow.NavigationTree.cs"));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(tree, "FontWeight = FontWeights.SemiBold").Count);
    }

    private static string ProjectRoot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return root!.FullName;
    }
}
