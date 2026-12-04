using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class KsWindowVisualTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void KsTablesUseSharedGridBrushesAndCompactModeKeepsNavigation()
    {
        foreach (var file in new[] { "ActsEditorView.xaml", "ContractActsWorkspace.xaml",
            "KsGroupReportWindow.xaml", "Ks3ReportWindow.xaml" })
        {
            var doc = XDocument.Parse(Source(file));
            foreach (var grid in doc.Descendants().Where(e => e.Name.LocalName == "DataGrid"))
            {
                Assert.Null(grid.Attribute("HorizontalGridLinesBrush"));
                Assert.Null(grid.Attribute("VerticalGridLinesBrush"));
                Assert.Equal("All", (string?)grid.Attribute("GridLinesVisibility"));
            }
        }
        var workspace = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("ModeOptionsPanel.Visibility = Visibility.Visible;", workspace);
        Assert.Contains("SettingsButton.Visibility = Visibility.Visible;", workspace);
        Assert.Contains("CreateActPanel.Visibility = acts ? Visibility.Visible : Visibility.Collapsed;", workspace);
        var tree = Source("AllContractActsWindow.xaml");
        Assert.DoesNotContain("ToolTip=\"{Binding Caption}\"", tree);
        Assert.Contains("Converter={StaticResource NonBlankToolTip}", tree);
    }

    [Theory]
    [InlineData("ActsEditorView.xaml", "ActGrid")]
    [InlineData("ContractActsWorkspace.xaml", "SummaryGrid")]
    [InlineData("ContractActsWorkspace.xaml", "ExtraGrid")]
    [InlineData("Ks3ReportWindow.xaml", "PreviousGrid")]
    [InlineData("KsGroupReportWindow.xaml", "ActGrid")]
    [InlineData("KsGroupReportWindow.xaml", "PreviousGrid")]
    public void TablesKeepCompactReadableRowsAndVirtualization(string file, string name)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = XDocument.Parse(Source(file)).Descendants()
            .Single(e => e.Name.LocalName == "DataGrid" && (string?)e.Attribute(x + "Name") == name);
        if (file is "ActsEditorView.xaml" or "ContractActsWorkspace.xaml")
            Assert.Equal("True", (string?)grid.Attribute(XName.Get("AdaptiveGridRowHeight.Enabled", "clr-namespace:GmcSmeta.App")));
        else Assert.Equal("27", (string?)grid.Attribute("MinRowHeight"));
        Assert.Equal("True", (string?)grid.Attribute("EnableRowVirtualization"));
    }

    [Fact]
    public void AllActsTreeIsEmbeddedAndSupportsExactMarkedSelection()
    {
        var overview = XDocument.Parse(Source("AllContractActsWindow.xaml"));
        Assert.Equal("UserControl", overview.Root!.Name.LocalName);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        Assert.DoesNotContain(overview.Descendants(), e => e.Name.LocalName == "DataGrid");
        var tree = overview.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "ActsTree");
        Assert.Equal("Disabled", (string?)tree.Attribute("ScrollViewer.HorizontalScrollBarVisibility"));
        Assert.Equal("True", (string?)tree.Attribute("AllowDrop"));
        Assert.DoesNotContain(overview.Descendants(), e => e.Name.LocalName == "CheckBox");
        Assert.Contains("Binding=\"{Binding Marked}\" Value=\"True\"", Source("AllContractActsWindow.xaml"));
        Assert.Contains("Property=\"Background\" Value=\"#BFDBFE\"", Source("AllContractActsWindow.xaml"));
        Assert.Contains("Binding Info.Signed", Source("AllContractActsWindow.xaml"));
        Assert.Contains("PreviewKeyDown=\"TreeMark_KeyDown\"", Source("AllContractActsWindow.xaml"));
        Assert.DoesNotContain("Mark_Changed", Source("AllContractActsWindow.Selection.cs"));
        Assert.Contains("TryMarkFromMouse(markRow, e)", Source("AllContractActsWindow.Groups.cs"));
        var workspace = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("AllActsHost.Content = overview;", workspace);
        Assert.Contains("overview.Dispose();", workspace);
        Assert.Contains("overview.ActRequested +=", workspace);
        Assert.Contains("overview.ReportRequested +=", workspace);
        Assert.DoesNotContain("CloseAllActs(refresh:", workspace);
        var code = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("SqlServerKsExplicitGroups.Save(", code);
        Assert.Contains("var groupNumber = dialog.GroupNumber;", code);
        Assert.Contains("ids, groupNumber, scope.Revision", code);
        Assert.DoesNotContain("ids, dialog.GroupNumber, scope.Revision", code);
        Assert.Contains("SqlServerKsExplicitGroups.Dissolve(", code);
        Assert.Contains("MarkedActs().Select(r => r.Id).ToHashSet().SetEquals(ids)", code);
    }

    [Fact]
    public void SearchClearUsesExistingTextChangedHandlers()
    {
        var editor = Source("ActsEditorView.xaml");
        var all = Source("AllContractActsWindow.xaml");
        Assert.Contains("TextChanged=\"Search_Changed\"", editor);
        Assert.DoesNotContain("ActsSearch", all);
        Assert.DoesNotContain("ActsStatusFilter", all);
        Assert.Contains("Click=\"ClearPositionSearch_Click\"", editor);
        Assert.DoesNotContain("ClearActsSearch_Click", all);
        var handlers = Source("KsSearchUi.cs");
        Assert.Contains("SearchBox.Clear();", handlers);
        Assert.DoesNotContain("ActsSearch", handlers);
        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("var groups = _groups;", tree);
        Assert.Contains("Details => $", tree);
        Assert.Contains("CellRenderBrushes.Signed : CellRenderBrushes.Text", tree);
        Assert.Contains("public bool CanMark => !Info.Signed;", tree);
    }

    [Fact]
    public void WorkspaceSelectionAndRequisitesRemainReadable()
    {
        Assert.Contains("KsTreeText", Source("AllContractActsWindow.xaml"));
        Assert.Contains("VerticalScrollBarVisibility=\"Auto\"", Source("KsRequisitesWindow.xaml"));
        Assert.Contains("Click=\"Save_Click\"", Source("KsRequisitesWindow.xaml"));
    }
}
