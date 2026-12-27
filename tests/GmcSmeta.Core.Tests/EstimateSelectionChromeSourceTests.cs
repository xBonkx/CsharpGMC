using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateSelectionChromeSourceTests
{
    [Fact]
    public void SelectionKeepsNativeGridLinesAndFocusedEditorFrame()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName,
                   "src", "GmcSmeta.App", "EstimateView.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var doc = AppResourceSource.Load(Path.Combine(root!.FullName,
            "src", "GmcSmeta.App", "EstimateView.xaml"));
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = doc.Descendants(p + "DataGrid")
            .Single(e => (string?)e.Attribute(x + "Name") == "EstimateGrid");
        Assert.Equal("All", (string?)grid.Attribute("GridLinesVisibility"));
        Assert.Null(grid.Attribute("HorizontalGridLinesBrush"));
        Assert.Null(grid.Attribute("VerticalGridLinesBrush"));
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var shared = XDocument.Load(Path.Combine(app, "Theme", "BaseControlStyles.xaml"));
        var materials = XDocument.Load(Path.Combine(app, "EstimateMaterialsPanel.xaml"));
        var materialsGrid = materials.Descendants(p + "DataGrid")
            .Single(e => (string?)e.Attribute(x + "Name") == "MaterialsGrid");
        var gridStyle = shared.Descendants(p + "Style")
            .Single(e => (string?)e.Attribute("TargetType") == "DataGrid" && e.Attribute(x + "Key") is null);
        foreach (var brush in new[] { "HorizontalGridLinesBrush", "VerticalGridLinesBrush" })
            Assert.Equal((string?)materialsGrid.Attribute(brush), (string?)gridStyle.Elements(p + "Setter")
                .Single(e => (string?)e.Attribute("Property") == brush).Attribute("Value"));
        var style = doc.Descendants(p + "Style")
            .Single(e => (string?)e.Attribute(x + "Key") == "EstimateCell");
        Assert.Equal("{StaticResource PythonGridCell}", (string?)style.Attribute("BasedOn"));
        Assert.Empty(style.Descendants(p + "ControlTemplate"));
        Assert.DoesNotContain(style.Descendants(p + "Setter"), s => (string?)s.Attribute("Property") == "BorderBrush");
        var common = XDocument.Load(Path.Combine(app, "Theme", "GridAndTabStyles.xaml"))
            .Descendants(p + "Style").Single(e => (string?)e.Attribute(x + "Key") == "PythonGridCell");
        var cost = XDocument.Load(Path.Combine(app, "Theme", "ReportTableStyles.xaml"))
            .Descendants(p + "Style").Single(e => (string?)e.Attribute(x + "Key") == "CompactCostCell");
        Assert.Equal(style.Attribute("BasedOn")!.Value, cost.Attribute("BasedOn")!.Value);
        foreach (var state in new[] { "IsKeyboardFocusWithin", "IsEditing" })
            Assert.Contains(common.Descendants(p + "Trigger"), trigger =>
                (string?)trigger.Attribute("Property") == state &&
                trigger.Elements(p + "Setter").Any(s =>
                    (string?)s.Attribute("TargetName") == "CurrentCellFrame" &&
                    (string?)s.Attribute("Value") == "{StaticResource GridFocusBrush}"));
        var focus = common.Descendants(p + "Rectangle")
            .Single(e => (string?)e.Attribute(x + "Name") == "CurrentCellFrame");
        Assert.Equal("2", (string?)focus.Attribute("StrokeThickness"));
        Assert.Equal("1", (string?)focus.Attribute("Margin"));
        Assert.Equal("False", (string?)focus.Attribute("IsHitTestVisible"));
        foreach (var key in new[] { "EstimatePriceCell", "EstimateWorkPriceCell" })
            Assert.Contains(doc.Descendants(p + "Style"), e =>
                (string?)e.Attribute(x + "Key") == key &&
                (string?)e.Attribute("BasedOn") == "{StaticResource EstimateCell}");
    }

    [Fact]
    public void SelectionOverridesLocalNoteAreaAndStageColors()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName,
                   "src", "GmcSmeta.App", "EstimateView.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var doc = AppResourceSource.Load(Path.Combine(app, "EstimateView.xaml"));
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        const string selected = "{Binding IsSelected, RelativeSource={RelativeSource AncestorType=DataGridCell}}";
        foreach (var key in new[] { "Price", "WorkPrice", "EstimateNoteDisplay" })
        {
            var style = Assert.Single(doc.Descendants(p + "Style")
                .Where(e => (string?)e.Attribute(x + "Key") == key));
            var trigger = style.Descendants(p + "DataTrigger").Last();
            Assert.Equal(selected, (string?)trigger.Attribute("Binding"));
            Assert.Contains(trigger.Elements(p + "Setter"), setter =>
                (string?)setter.Attribute("Property") == "Foreground" &&
                (string?)setter.Attribute("Value") == "{StaticResource GridSelectionTextBrush}");
        }
        var area = Assert.Single(doc.Descendants(p + "DataGridTemplateColumn")
            .Where(e => (string?)e.Attribute("SortMemberPath") == "areaUnit"));
        var areaSelection = area.Descendants(p + "DataTrigger").Last();
        Assert.Equal(selected, (string?)areaSelection.Attribute("Binding"));
        Assert.Contains(areaSelection.Elements(p + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "Background" &&
            (string?)setter.Attribute("Value") == "Transparent");
        Assert.Contains(areaSelection.Elements(p + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "Foreground" &&
            (string?)setter.Attribute("Value") == "{StaticResource GridSelectionTextBrush}");
        var stages = File.ReadAllText(Path.Combine(app, "EstimateView.InlineStages.cs"));
        Assert.Contains("new Binding(nameof(DataGridCell.IsSelected))", stages);
        Assert.Contains("new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridCell), 1)", stages);
        Assert.Contains("selected.Setters.Add(new Setter(TextBlock.ForegroundProperty, FindResource(\"GridSelectionTextBrush\")))", stages);
        Assert.True(stages.IndexOf("style.Triggers.Add(warning)", StringComparison.Ordinal) <
                    stages.IndexOf("style.Triggers.Add(selected)", StringComparison.Ordinal));
    }
}
