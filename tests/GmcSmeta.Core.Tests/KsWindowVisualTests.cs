using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class KsWindowVisualTests
{
    private static string Source(string file) => AppResourceSource.ReadSource(file);

    [Fact]
    public void KsTablesUseSharedGridBrushesAndCompactModeKeepsNavigation()
    {
        foreach (var file in new[] { "ActsEditorView.xaml", "ContractActsWorkspace.xaml",
            "KsGroupReportWindow.xaml" })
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
        // The settings menu still uses legacy routes; the admitted owner must not expose it.
        Assert.Contains("SettingsButton.Visibility = _ownedKs2Nonce is null || acts ? Visibility.Visible : Visibility.Collapsed;", workspace);
        Assert.Contains("CreateActPanel.Visibility = acts ? Visibility.Visible : Visibility.Collapsed;", workspace);
        var tree = Source("AllContractActsWindow.xaml");
        Assert.DoesNotContain("ToolTip=\"{Binding Caption}\"", tree);
        Assert.Contains("Converter={StaticResource NonBlankToolTip}", tree);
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
        Assert.Contains("GridSearchDebounce.ClearAndFocus(SearchBox);", handlers);
        Assert.DoesNotContain("ActsSearch", handlers);
        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("var groups = _groups;", tree);
        Assert.Contains("Details => $", tree);
        Assert.Contains("CellRenderBrushes.Signed : CellRenderBrushes.Text", tree);
        Assert.Contains("public bool CanMark => !Info.Signed;", tree);
    }

    [Fact]
    public void ActSearchCoalescesTypingWithoutRebindingHiddenOrEditingGrids()
    {
        var source = Source("ActsEditorView.xaml.cs");
        Assert.Contains("GridSearchDebounce.Create(() => FilterRows(ActSearchActive),", source);
        Assert.Contains("ActSearchActive, ActSearchBlocked);", source);
        Assert.Contains("ActSearchActive() => IsLoaded && IsVisible && ActGrid.IsVisible", source);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource, _rows)", source);
        Assert.Contains("ActSearchBlocked() => _building || _loadFailed || _actLoadRequired || HasCacheActivity", source);
        Assert.Contains("if (!ActSearchActive()) _actSearchDebounce?.Stop();", source);
        Assert.Contains("else if (_actSearchPending) _actSearchDebounce?.Schedule(SearchBox.Text);", source);
        var typing = source.Split("private void Search_Changed(")[1].Split("private void ListToggle_Changed(")[0];
        Assert.Contains("SearchHint.Visibility =", typing);
        Assert.Contains("GridSearchQuery.EquivalentQueries(previous, query)", typing);
        Assert.Contains("_actSearchDebounce?.Schedule(query);", typing);
        Assert.DoesNotContain("FilterRows(", typing);
        Assert.Contains("if (ActSearchActive() && !ActSearchBlocked()) FilterRows(ActSearchActive);", source);
        var menu = source.Split("private void ActGrid_ContextMenuOpening(")[1];
        var hit = menu.IndexOf("SelectCellRow<KsRowVm>", StringComparison.Ordinal);
        Assert.True(hit >= 0);
        Assert.Matches(@"if \(_actSearchPending\)[\s\S]*e\.Handled = true;\s*_actSearchDebounce\?\.FlushPending\(\);\s*return;", menu[..hit]);
        var actions = source.Split("private void ActMoreMenu_Opened(")[1].Split("var current = Current;")[0];
        Assert.Contains("ReferenceEquals(menuWithPendingSearch, CloseVolumesButton.ContextMenu)", actions);
        Assert.Matches(@"menuWithPendingSearch\.IsOpen = false;\s*_actSearchDebounce\?\.FlushPending\(\);\s*return;", actions);
    }

    [Fact]
    public void WorkspaceSelectionAndRequisitesRemainReadable()
    {
        Assert.Contains("KsTreeText", Source("AllContractActsWindow.xaml"));
        Assert.Contains("VerticalScrollBarVisibility=\"Auto\"", Source("KsRequisitesWindow.xaml"));
        Assert.Contains("Click=\"Save_Click\"", Source("KsRequisitesWindow.xaml"));
    }
}
