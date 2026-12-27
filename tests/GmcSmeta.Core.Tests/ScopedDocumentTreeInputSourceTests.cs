using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedDocumentTreeInputSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.App", name));
    }

    [Theory]
    [InlineData("PreviewMouseLeftButtonDown")]
    [InlineData("PreviewGotKeyboardFocus")]
    public void TreeInterceptsTheGestureBeforeThePriceEditorCanCommit(string hook)
    {
        var tree = XDocument.Parse(Source("MainWindow.xaml")).Descendants()
            .Single(e => (string?)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "NavigationTree");
        Assert.Equal("NavigationTree_PreviewDocumentInput", (string?)tree.Attribute(hook));
        Assert.Equal("NavigationTree_SelectedItemChanged", (string?)tree.Attribute("SelectedItemChanged"));
        Assert.Contains("PriceText, Mode=TwoWay, UpdateSourceTrigger=Explicit", Source("EstimateView.xaml"));
    }

    [Fact]
    public void PreviewDoesNotActivateOrWriteEitherDocument()
    {
        var code = Source("MainWindow.xaml.cs");
        var start = code.IndexOf("private void NavigationTree_PreviewDocumentInput", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var preview = code[start..code.IndexOf("private void NavigationTree_SelectedItemChanged", start, StringComparison.Ordinal)];
        Assert.Contains("NavigationNodeUnderMouse()", preview);
        Assert.Contains("NewFocus: TreeViewItem", preview);
        Assert.Contains("editing.MatchesDocumentIdentity", preview);
        Assert.Contains("editing.HasUnsettledCacheWrites", preview);
        Assert.Contains("editing.HasDocumentSwitchInput", preview);
        Assert.DoesNotContain("editing.EstimateGrid", preview);
        Assert.Contains("e.Handled = true", preview);
        foreach (var action in new[] { "Focus()", "CommitEdit(", "CancelEdit(", "OpenEstimate(", "IsSelected =", "BeginInvoke(", "RequestRefresh(" })
            Assert.DoesNotContain(action, preview);
    }

    [Fact]
    public void PreviewCoversOrdinaryContractsAndEveryCostTab()
    {
        var code = Source("MainWindow.xaml.cs");
        var preview = code[code.IndexOf("private void NavigationTree_PreviewDocumentInput", StringComparison.Ordinal)..];
        preview = preview[..preview.IndexOf("private void NavigationTree_SelectedItemChanged", StringComparison.Ordinal)];
        Assert.DoesNotContain("CurrentMode != NavigationMode.Kp", preview);
        Assert.Contains("doc.Kind is \"kp\" or \"main\" or \"dop\"", preview);
        Assert.Contains("IsStage: false, StageRest: false, IsKpArchived: false", preview);
        Assert.Contains("ShowNavigationRefusal(NavigationInputHint)", preview);
        Assert.Contains("if (pending || editing.HasCellRecovery) ReportScopedNavigationBlocked(editing);", preview);
        var navigation = Source("MainWindow.NavigationTree.cs");
        var hint = navigation[navigation.IndexOf("private const string NavigationInputHint", StringComparison.Ordinal)..
            navigation.IndexOf("private void ReportScopedNavigationBlocked", StringComparison.Ordinal)];
        Assert.Contains("затем выберите другой документ.", hint);
        Assert.DoesNotContain("затем выберите другой КП.", preview + hint);

        var editor = Source("EstimateView.xaml.cs");
        var helper = editor.IndexOf("internal bool HasDocumentSwitchInput", StringComparison.Ordinal);
        Assert.True(helper >= 0);
        var body = editor[helper..];
        body = body[..body.IndexOf(";", StringComparison.Ordinal)];
        Assert.Contains("HasUnsettledCacheWrites", body);
        foreach (var grid in new[] { "EstimateGrid", "MaterialsGrid", "SummaryGrid", "TotalsGrid" })
            Assert.Contains(grid, body);
        Assert.Contains("GridEditInteraction.EditingCellContent(grid) is not null", body);
        Assert.Contains("is { IsVisible: true } grid", body);
    }
}
