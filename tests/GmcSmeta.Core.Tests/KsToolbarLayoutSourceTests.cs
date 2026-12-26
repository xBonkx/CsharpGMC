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
        // The dedicated recovery control is hidden except for an unsettled owned write.
        var recovery = Assert.Single(actions.Descendants().Where(e => (string?)e.Attribute("Click") == "Refresh_Click"));
        Assert.Equal("RecoverGroupButton", (string?)recovery.Attribute(x + "Name"));
        Assert.Equal("Collapsed", (string?)recovery.Attribute("Visibility"));
        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("RecoverGroupButton.Visibility=HasUnsettledScopedGroup ? Visibility.Visible : Visibility.Collapsed", tree);
        Assert.Contains("RecoverGroupButton.IsEnabled=HasUnsettledScopedGroup && !_loading && !_mutating", tree);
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
        Group("ContractActsWorkspace.xaml", "ModeSwitchSurface", "ActsMode", "ProgressMode");
        Group("ContractActsWorkspace.xaml", "WorkspaceActionsPanel", "ActSourceCombo", "NewActButton", "SettingsButton", "SummaryBarPanel");
        Group("ActsEditorView.xaml", "ActIdentityPanel", "ActCaption", "PropsButton");
        Group("ActsEditorView.xaml", "ActActionsPanel", "SignedCheck", "SaveButton", "MoreButton");
        Group("ActsEditorView.xaml", "ActPositionFilters", "CloseVolumesButton", "AllPositionsButton", "OnlyActToggle", "OnlyRestToggle", "OnlyRestOutsideToggle");
        Group("ActsEditorView.xaml", "ActViewOptions", "SearchBox", "SamePositionsToggle", "WrapNamesToggle", "TilesToggle");
        var layout = Source("KsToolbarLayout.cs");
        Assert.Contains("Grid.SetRow(right, stacked ? 1 : 0);", layout);
        Assert.Contains("Grid.SetColumnSpan(right, stacked ? 2 : 1);", layout);
        Assert.Contains("HorizontalAlignment.Left : HorizontalAlignment.Right", layout);
        Assert.Contains("KsToolbarLayout.Arrange(ModeOptionsPanel, WorkspaceActionsPanel", Source("ContractActsWorkspace.xaml.cs"));
        Assert.Contains("KsToolbarLayout.Arrange(ActIdentityPanel, ActActionsPanel", Source("ActsEditorView.xaml.cs"));
        Assert.Contains("KsToolbarLayout.Arrange(ActPositionFilters, ActViewOptions", Source("ActsEditorView.xaml.cs"));
    }

    [Fact]
    public void TreeUsesOneMarkSetAndContextMergeRatherThanAdditionalMutation()
    {
        var markup = Source("AllContractActsWindow.xaml");
        Assert.Contains("PreviewKeyDown=\"TreeMark_KeyDown\"", markup);
        Assert.Contains("TargetName=\"HeaderBorder\" Property=\"Background\" Value=\"#DBEAFE\"", markup);
        Assert.Contains("Binding Status", markup);
        var code = Source("AllContractActsWindow.MultiSelection.cs");
        Assert.Contains("marked &= row.CanMark;", code);
        Assert.Contains("if (rows[i].CanMark) SetMarked(rows[i], true);", code);
        Assert.Contains("SetEquals(ids)", code);
        Assert.Contains("_ = MergeMarkedAsync(cardCurrent);", code);
        Assert.DoesNotContain("SqlServer", code);
        var actMenus = Source("AllContractActsWindow.ActCommands.cs");
        Assert.Contains("AppendMarkedMergeCommand(menu, StillCurrent);", actMenus);
        var owned = actMenus.Split("private void ShowOwnedActActionsMenu")[1].Split("private void ShowActActionsMenu")[0];
        Assert.Contains("StillCurrent() && row.Marked && HasGroupWriteSnapshot(scope)", owned);
        Assert.Contains("if (CanMergeHere()) AppendMarkedMergeCommand(menu, CanMergeHere, CanMergeHere)", owned);
        Assert.Contains("AppendMarkedMergeCommand(menu, StillCurrent, cardCurrent);", Source("AllContractActsWindow.Groups.cs"));
    }

    [Fact]
    public void ActFooterKeepsOriginalEditorsAndSeparatesTaxAndProgress()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Parse(Source("ActsEditorView.xaml"));
        var panel = Assert.Single(doc.Descendants().Where(e => (string?)e.Attribute(x + "Name") == "TilesPanel"));
        Assert.Equal("Border", panel.Parent!.Name.LocalName);
        Assert.Equal("0", (string?)panel.Attribute("Gap"));
        Assert.Equal("{Binding Visibility, ElementName=TilesPanel}", (string?)panel.Parent.Attribute("Visibility"));
        foreach (var name in new[] { "SmrInput", "TrInput", "PnrInput", "SmrBySystemCheck", "TotalTaxLine" })
            Assert.Single(panel.Descendants().Where(e => (string?)e.Attribute(x + "Name") == name));
        Assert.DoesNotContain("SignedProgress", Source("ActsEditorView.xaml"));
        Assert.DoesNotContain("DoneCaption", Source("ActsEditorView.xaml"));
        Assert.DoesNotContain("FooterDetailsToggle", Source("ActsEditorView.xaml"));
        foreach (var prefix in new[] { "Smr", "Tr", "Pnr" })
        {
            var hint = Assert.Single(panel.Descendants().Where(e => (string?)e.Attribute(x + "Name") == prefix + "Hint"));
            Assert.Equal("Collapsed", (string?)hint.Attribute("Visibility"));
            var input = Assert.Single(panel.Descendants().Where(e => (string?)e.Attribute(x + "Name") == prefix + "Input"));
            Assert.Contains("ElementName=" + prefix + "Hint", (string?)input.Attribute("ToolTip") ?? "");
            Assert.Equal("True", (string?)input.Attribute("ToolTipService.ShowOnDisabled"));
        }
        var tax = Assert.Single(panel.Descendants().Where(e => (string?)e.Attribute(x + "Name") == "TotalTaxLine"));
        Assert.Equal("Wrap", (string?)tax.Attribute("TextWrapping"));
    }

    [Fact]
    public void BatchDragAndContextMenuShareGuardedAtomicTransfer()
    {
        var groups = Source("AllContractActsWindow.Groups.cs");
        var drag = Source("AllContractActsWindow.BatchDrag.cs");
        Assert.Contains("ReferenceEquals(payload.Owner, this)", drag);
        Assert.Contains("ReferenceEquals(payload.Scope, _scope)", drag);
        Assert.Contains("SetEquals(payload.Ids)", drag);
        Assert.Contains("rows.Any(r => !r.CanMark || KsWorkspaceProjection.GroupKey(r.Info) != from)", drag);
        Assert.Contains("payload.Ids.All(id =>", drag);
        Assert.Contains("await ReassignAsync(from, to, ids, false, date, canMove);", drag);
        Assert.Contains("MessageBoxResult.No) != MessageBoxResult.Yes || !canMove()", drag);
        Assert.Contains("ConfirmMarkedTransferAsync(payload.From, target, payload.Ids", groups);
        Assert.Contains("Task Move(string to) => ConfirmMarkedTransferAsync(from, to, ids", groups);
        Assert.DoesNotContain("SqlServerKsExplicitGroups.Reassign", drag);
    }

    [Fact]
    public void KsNavigationHasDistinctActiveModeAndNoRedundantModeTooltips()
    {
        var markup = Source("ContractActsWorkspace.xaml");
        Assert.Contains("x:Key=\"KsWorkspaceModeTab\"", markup);
        Assert.Contains("x:Name=\"ModeSwitchSurface\"", markup);
        Assert.Contains("TargetName=\"ModeSurface\" Property=\"Background\" Value=\"#2563EB\"", markup);
        Assert.Contains("Property=\"Foreground\" Value=\"White\"", markup);
        Assert.Contains("TargetName=\"ModeSurface\" Property=\"Background\" Value=\"#E2E8F0\"", markup);
        Assert.DoesNotContain("ToolTip=\"Акты и справки по договору\"", markup);
        Assert.DoesNotContain("ProgressMode.ToolTip", Source("ContractActsWorkspace.xaml.cs"));
    }
}
