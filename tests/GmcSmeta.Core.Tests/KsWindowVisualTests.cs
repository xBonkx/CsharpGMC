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

    [Theory]
    [InlineData("ActsEditorView.xaml", "ActGrid")]
    [InlineData("AllContractActsWindow.xaml", "ActListGrid")]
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
        Assert.Equal("27", (string?)grid.Attribute("MinRowHeight"));
        Assert.Equal("True", (string?)grid.Attribute("EnableRowVirtualization"));
    }

    [Fact]
    public void AllActsIsEmbeddedAndSupportsExactMultiRowSelection()
    {
        var overview = XDocument.Parse(Source("AllContractActsWindow.xaml"));
        Assert.Equal("UserControl", overview.Root!.Name.LocalName);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = overview.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "ActListGrid");
        Assert.Equal("Extended", (string?)grid.Attribute("SelectionMode"));
        Assert.Equal("FullRow", (string?)grid.Attribute("SelectionUnit"));
        var tree = overview.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "ActsTree");
        Assert.Equal("Disabled", (string?)tree.Attribute("ScrollViewer.HorizontalScrollBarVisibility"));
        Assert.All(grid.Descendants().Where(e => e.Name.LocalName == "DataGridTextColumn"),
            c => Assert.EndsWith("*", (string?)c.Attribute("Width")));
        var workspace = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("AllActsHost.Content = overview;", workspace);
        Assert.Contains("overview.Dispose();", workspace);
        Assert.Contains("overview.BackRequested +=", workspace);
        Assert.Contains("overview.LocalActRequested +=", workspace);
        var code = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("SqlServerKsExplicitGroups.Save(", code);
        Assert.Contains("var groupNumber = dialog.GroupNumber;", code);
        Assert.Contains("ids, groupNumber, scope.Revision", code);
        Assert.DoesNotContain("ids, dialog.GroupNumber, scope.Revision", code);
        Assert.Contains("SqlServerKsExplicitGroups.Dissolve(", code);
        Assert.Contains("SetEquals(ids)", code);
    }

    [Fact]
    public void SearchClearUsesExistingTextChangedHandlers()
    {
        var editor = Source("ActsEditorView.xaml");
        var all = Source("AllContractActsWindow.xaml");
        Assert.Contains("TextChanged=\"Search_Changed\"", editor);
        Assert.Contains("TextChanged=\"ActsSearch_Changed\"", all);
        Assert.Contains("Click=\"ClearPositionSearch_Click\"", editor);
        Assert.Contains("Click=\"ClearActsSearch_Click\"", all);
        var handlers = Source("KsSearchUi.cs");
        Assert.Contains("SearchBox.Clear();", handlers);
        Assert.Contains("ActsSearch.Clear();", handlers);
    }

    [Fact]
    public void WorkspaceSelectionAndRequisitesRemainReadable()
    {
        Assert.Contains("KsActListText", Source("ContractActsWorkspace.xaml"));
        Assert.Contains("SystemColors.HighlightTextBrushKey", Source("ContractActsWorkspace.xaml"));
        Assert.Contains("VerticalScrollBarVisibility=\"Auto\"", Source("KsRequisitesWindow.xaml"));
        Assert.Contains("Click=\"Save_Click\"", Source("KsRequisitesWindow.xaml"));
    }
}
