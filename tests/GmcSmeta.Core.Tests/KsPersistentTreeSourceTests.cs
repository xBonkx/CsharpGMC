namespace GmcSmeta.Core.Tests;

public sealed class KsPersistentTreeSourceTests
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
    public void ExistingEditorAndTreeAreInOnePageWithoutOverviewNavigation()
    {
        var markup = System.Xml.Linq.XDocument.Parse(Source("ContractActsWorkspace.xaml"));
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var acts = markup.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "ActsPage");
        Assert.Contains(acts.Descendants(), e => (string?)e.Attribute(x + "Name") == "AllActsHost");
        Assert.Contains(acts.Descendants(), e => (string?)e.Attribute(x + "Name") == "EmbeddedEditor");
        Assert.Contains(acts.Descendants(), e => (string?)e.Attribute(x + "Name") == "EditorGroupHost");
        Assert.DoesNotContain(markup.Descendants(), e => (string?)e.Attribute("Click") == "ContractActs_Click");
        Assert.DoesNotContain(acts.Descendants(), e => e.Name.LocalName == "ListBox");
        var code = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("RightHost.IsEnabled = _allActs?.IsMutating != true;", code);
        Assert.Contains("overview.CanNavigate = () =>", code);
        Assert.Contains("EmbeddedEditor.ActsSnapshotRevision", code);
        Assert.Contains("overview.SyncEditorSelection(EmbeddedEditor.SelectedActId)", code);
    }

    [Fact]
    public void MarkedActsAndNavigationHaveIndependentState()
    {
        var selection = Source("AllContractActsWindow.Selection.cs");
        var code = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("_markedIds.Contains(r.Id)", selection);
        Assert.Contains("ReferenceEquals(row, current)", selection);
        Assert.Contains("_markedIds.IntersectWith", code);
        Assert.Contains("SetEquals(ids)", code);
        Assert.Contains("CanUseTree", code);
        Assert.Contains("version != _selectionVersion", selection);
        Assert.Contains("CaptureExpansion()", code);
        Assert.Contains("ReportRequested is not", code);
        Assert.Contains("PreviewMouseLeftButtonUp=\"TreeClickUp\"", Source("AllContractActsWindow.xaml"));
        Assert.Contains("_clickNode = null;", Source("AllContractActsWindow.Groups.cs"));
        Assert.Contains("Mouse.LeftButton == MouseButtonState.Pressed", code);
        Assert.Contains("if (!_mutating) _readCancellation?.Cancel();", code);
    }
}
