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
    public void TreeInterceptsTheGestureBeforeThePriceEditorLosesFocus(string hook)
    {
        var tree = XDocument.Parse(Source("MainWindow.xaml")).Descendants()
            .Single(e => (string?)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "NavigationTree");
        Assert.Equal("NavigationTree_PreviewDocumentInput", (string?)tree.Attribute(hook));
        Assert.Equal("NavigationTree_SelectedItemChanged", (string?)tree.Attribute("SelectedItemChanged"));
        Assert.Contains("PriceText, Mode=TwoWay, UpdateSourceTrigger=LostFocus", Source("EstimateView.xaml"));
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
        Assert.Contains("GridEditInteraction.EditingCellContent(editing.EstimateGrid)", preview);
        Assert.Contains("e.Handled = true", preview);
        foreach (var action in new[] { "Focus()", "CommitEdit(", "CancelEdit(", "OpenEstimate(", "IsSelected =", "BeginInvoke(", "RequestRefresh(" })
            Assert.DoesNotContain(action, preview);
    }
}
