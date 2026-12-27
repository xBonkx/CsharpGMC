using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class CellAndTabInsetSourceTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument Load(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return AppResourceSource.Load(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    private static XElement? Keyed(XDocument doc, string key) =>
        doc.Descendants(W + "Style").FirstOrDefault(style => (string?)style.Attribute(X + "Key") == key);

    private static XElement RequiredStyle(XDocument doc, string key) =>
        Keyed(doc, key) ?? throw new InvalidOperationException("Missing style " + key);

    private static string? Setter(XElement style, string property) =>
        (string?)style.Elements(W + "Setter")
            .FirstOrDefault(setter => (string?)setter.Attribute("Property") == property)
            ?.Attribute("Value");

    [Fact]
    public void EstimateCellsOwnOneInsetInDisplayAndEdit()
    {
        var doc = Load("EstimateView.xaml");
        var cell = RequiredStyle(doc, "EstimateCell");
        Assert.Equal("4,4", Setter(cell, "Padding"));
        Assert.Contains(RequiredStyle(Load("Theme/GridAndTabStyles.xaml"), "PythonGridCell").Descendants(W + "Border"), border =>
            (string?)border.Attribute("Padding") == "{TemplateBinding Padding}");

        foreach (var key in new[] { "Money", "CenterCell", "EstimateTextCell" })
            Assert.Equal("0", Setter(RequiredStyle(doc, key), "Margin"));
        Assert.Equal("Right", Setter(RequiredStyle(doc, "Money"), "TextAlignment"));
        Assert.Equal("Center", Setter(RequiredStyle(doc, "CenterCell"), "TextAlignment"));
        Assert.Equal("Stretch", Setter(RequiredStyle(doc, "EstimateTextCell"), "HorizontalAlignment"));
        Assert.Equal("CharacterEllipsis", Setter(RequiredStyle(doc, "EstimateNoteDisplay"), "TextTrimming"));
        var editor = RequiredStyle(doc, "EstimateGridEditor");
        Assert.Equal("0", Setter(editor, "Padding"));
        Assert.Equal("0", Setter(editor, "Margin"));
        Assert.Equal("Right", Setter(RequiredStyle(doc, "EstimateMoneyEditor"), "TextAlignment"));
        Assert.Equal("Center", Setter(RequiredStyle(doc, "EstimateCenteredEditor"), "TextAlignment"));

        var headers = doc.Descendants(W + "Style").Where(style =>
            style.Attribute(X + "Key") is null &&
            (string?)style.Attribute("TargetType") == "DataGridColumnHeader").ToArray();
        Assert.NotEmpty(headers);
        Assert.Equal("6,8", Setter(headers[^1], "Padding"));
        Assert.Equal("{StaticResource ReportGridHeader}", (string?)headers[^1].Attribute("BasedOn"));

        // Ordinary cells keep the compact 3/0 inset; EstimateCell overrides it
        // explicitly for the estimate grid instead of stacking a second margin.
        var cells = doc.Descendants(W + "Style").Where(style =>
            style.Attribute(X + "Key") is null &&
            (string?)style.Attribute("TargetType") == "DataGridCell").ToArray();
        Assert.NotEmpty(cells);
        Assert.Equal("3,0", Setter(cells[^1], "Padding"));
        Assert.Equal("{StaticResource PythonGridCell}", (string?)cells[^1].Attribute("BasedOn"));

        // The number cell's chevron icon and the name cell's semantic indent stay
        // inside the one cell inset; neither adds padding or a literal margin.
        var number = doc.Descendants(W + "DataGridTemplateColumn").Single(column =>
            (string?)column.Attribute(X + "Name") == "NumberColumn");
        var toggle = number.Descendants(W + "Button").First();
        Assert.Equal("0", (string?)toggle.Attribute("Padding"));
        Assert.Null(toggle.Attribute("Margin"));
        Assert.Null(number.Descendants(W + "Viewbox").First().Attribute("Margin"));

        var name = doc.Descendants(W + "DataGridTemplateColumn").Single(column =>
            (string?)column.Attribute(X + "Name") == "NameColumn");
        var nameText = name.Descendants(W + "TextBlock").First();
        Assert.Equal("0", (string?)nameText.Attribute("Padding"));
        Assert.StartsWith("{Binding", (string?)nameText.Attribute("Margin"));
    }

    [Fact]
    public void SharedTabPaneOwnsHeaderAndBodyInsets()
    {
        var styles = Load("Theme/GridAndTabStyles.xaml");
        var metrics = Load("Theme/LayoutMetrics.xaml");
        Assert.Equal("14,7", metrics.Descendants(W + "Thickness").Single(e =>
            (string?)e.Attribute(X + "Key") == "LayoutAuxTabHeaderPadding").Value);
        Assert.Equal("0,-1,0,0", metrics.Descendants(W + "Thickness").Single(e =>
            (string?)e.Attribute(X + "Key") == "LayoutAuxTabPaneOverlap").Value);

        var tab = RequiredStyle(styles, "PythonSecondaryTab");
        Assert.Equal("{StaticResource LayoutAuxTabHeaderPadding}", Setter(tab, "Padding"));
        Assert.Null(Setter(tab, "Margin"));
        Assert.Contains(tab.Descendants(W + "Border"), border =>
            (string?)border.Attribute("Padding") == "{TemplateBinding Padding}");
        Assert.All(tab.Descendants(W + "ContentPresenter"), presenter =>
            Assert.Null(presenter.Attribute("Margin")));

        var pane = RequiredStyle(styles, "PythonTabbedPane");
        Assert.Equal("0", Setter(pane, "Padding"));
        Assert.Contains(pane.Descendants(W + "Border"), border =>
            (string?)border.Attribute("Margin") == "{StaticResource LayoutAuxTabPaneOverlap}" &&
            (string?)border.Attribute("Padding") == "{TemplateBinding Padding}");
        var host = pane.Descendants(W + "ContentPresenter").Single(presenter =>
            (string?)presenter.Attribute(X + "Name") == "PART_SelectedContentHost");
        Assert.Null(host.Attribute("Margin"));

        var margins = styles.Descendants(W + "Style")
            .Where(style => (string?)style.Attribute("TargetType") == "TabItem")
            .Select(style => Setter(style, "Margin"))
            .Where(value => value is not null)
            .ToArray();
        Assert.Empty(margins);
    }

    [Fact]
    public void EveryTabControlUsesTheSharedPaneWithoutLocalTabInsets()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var files = Directory.EnumerateFiles(
            Path.Combine(root!.FullName, "src", "GmcSmeta.App"), "*.xaml", SearchOption.AllDirectories);

        var tabControls = 0;
        foreach (var file in files)
        {
            var doc = XDocument.Load(file);
            foreach (var tab in doc.Descendants(W + "TabControl"))
            {
                tabControls++;
                Assert.Contains("PythonTabbedPane", (string?)tab.Attribute("Style"));
            }
            foreach (var item in doc.Descendants(W + "TabItem"))
            {
                Assert.Null(item.Attribute("Margin"));
                Assert.Null(item.Attribute("Padding"));
            }
        }
        Assert.True(tabControls >= 6, $"Only {tabControls} TabControls were found.");
    }
}
