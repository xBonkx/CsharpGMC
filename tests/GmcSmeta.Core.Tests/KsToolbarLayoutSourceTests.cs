using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class KsToolbarLayoutSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.App", name);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    [Fact]
    public void TreeOmitsRedundantAgreementCaptionButKeepsCommandsAndErrors()
    {
        var markup = Source("AllContractActsWindow.xaml");
        Assert.DoesNotContain("ScopeTitle", markup);
        Assert.DoesNotContain("ScopeTitle", Source("AllContractActsWindow.xaml.cs"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Parse(markup);
        var actions = Assert.Single(doc.Descendants().Where(e => (string?)e.Attribute(x + "Name") == "TreeActionsPanel"));
        Assert.Single(actions.Descendants().Where(e => (string?)e.Attribute("Click") == "Refresh_Click"));
        Assert.Single(actions.Descendants().Where(e => (string?)e.Attribute("Click") == "MergePreview_Click"));
        Assert.Contains("Ошибка чтения актов:", Source("AllContractActsWindow.xaml.cs"));
    }

    [Fact]
    public void NavigationCreationDocumentActionsAndTableViewHaveSeparateGroups()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        void Group(string file, string name, params string[] children)
        {
            var doc = XDocument.Parse(Source(file));
            var group = Assert.Single(doc.Descendants().Where(e => (string?)e.Attribute(x + "Name") == name));
            foreach (var child in children)
                Assert.Single(group.Descendants().Where(e => (string?)e.Attribute(x + "Name") == child));
        }
        Group("ContractActsWorkspace.xaml", "ModeOptionsPanel", "WorkspaceTreeToggle", "ActsMode", "ProgressMode");
        Group("ContractActsWorkspace.xaml", "WorkspaceActionsPanel", "ActSourceCombo", "NewActButton", "SettingsButton", "SummaryBarPanel");
        Group("ActsEditorView.xaml", "ActIdentityPanel", "ActCaption", "PropsButton");
        Group("ActsEditorView.xaml", "ActActionsPanel", "SignedCheck", "SaveButton", "MoreButton");
        Group("ActsEditorView.xaml", "ActPositionFilters", "CloseVolumesButton", "AllPositionsButton", "OnlyActToggle", "OnlyRestToggle");
        Group("ActsEditorView.xaml", "ActViewOptions", "SearchBox", "TilesToggle", "CompactToggle");
        var layout = Source("KsToolbarLayout.cs");
        Assert.Contains("Grid.SetRow(right, stacked ? 1 : 0);", layout);
        Assert.Contains("Grid.SetColumnSpan(right, stacked ? 2 : 1);", layout);
        Assert.Contains("HorizontalAlignment.Left : HorizontalAlignment.Right", layout);
        Assert.Contains("KsToolbarLayout.Arrange(ModeOptionsPanel, WorkspaceActionsPanel", Source("ContractActsWorkspace.xaml.cs"));
        Assert.Contains("KsToolbarLayout.Arrange(ActIdentityPanel, ActActionsPanel", Source("ActsEditorView.xaml.cs"));
        Assert.Contains("KsToolbarLayout.Arrange(ActPositionFilters, ActViewOptions", Source("ActsEditorView.xaml.cs"));
    }
}
