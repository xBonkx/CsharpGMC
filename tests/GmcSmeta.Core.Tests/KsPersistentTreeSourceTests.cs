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
    public void ColdOverviewPrefixIsPassiveAndNeverPublishesAnEditableBasis()
    {
        var ui=Source("AllContractActsWindow.xaml.cs");
        var feed=Source("AllContractActsWindow.ScopedFeed.cs");
        var sql=Source("../GmcSmeta.Core/Db/SqlKsGroupCommand.cs");
        var check=sql.IndexOf("legal.LegalAgreementId!=agreement",StringComparison.Ordinal);
        var ready=sql.IndexOf("displayReady?.Invoke(legal)",check,StringComparison.Ordinal);
        var guard=sql.IndexOf("SqlActChargeCommand.ReadLegalNativeGraph",ready,StringComparison.Ordinal);
        Assert.True(check>=0 && ready>check && guard>ready);
        var tree=Source("AllContractActsWindow.OpeningViewport.cs");
        var open=ui.IndexOf("var paint = OfferOpeningTreeAsync(view,",StringComparison.Ordinal);
        var full=ui.IndexOf("var loaded=await read;",open,StringComparison.Ordinal);
        var edited=ui.IndexOf("_scopedBasis=basis",full,StringComparison.Ordinal);
        Assert.True(open>=0 && full>open && edited>full);
        Assert.Contains("view.Scope.SelectedDocumentId == _contractId && view.Cursor is { IsPartial:false } firstCursor",ui);
        Assert.Contains("firstCursor.IsCompletedContinuationOf(requiredCursor)",ui);
        Assert.Contains("openingVisit == _openingTreeVisit && selection == _selectionVersion",ui);
        Assert.Contains("OpeningViewportRowBudget(viewport.ActualHeight, chrome: 0, rowHeight: 31)",tree);
        Assert.Contains("await Task.WhenAll(capture,projection)",feed);
        Assert.Contains("ActsTree.ItemsSource = opening.Groups;",tree);
        Assert.Contains("OpeningGridRows.AppendPortions(total, () => emitted, Owns, Owns, Append)",tree);
        Assert.Contains("ReferenceEquals(held.Image.Scope, scope) && ReferenceEquals(held.Image.Cursor, cursor)",ui);
        Assert.Contains("ReferenceEquals(held.Image.Views, views)",ui);
        Assert.Contains("views = held.Display;",ui);
        Assert.Contains("if (!keepOpening)",ui);
        Assert.Contains("CanUseTree => !_closed && !_loading && !IsMutating",ui);
        Assert.Contains("if (success && retainedOpening is { Retain: true, Requested: { } requested } held",ui);
        Assert.DoesNotContain("_scopedBasis=",tree);
        Assert.DoesNotContain("_scopedCursor=",tree);
        var markup=Source("AllContractActsWindow.xaml");
        Assert.DoesNotContain("OpeningTreeRows",markup);
        var panel=System.Xml.Linq.XDocument.Parse(markup).Descendants()
            .Single(e=>e.Attributes().Any(a=>a.Name.LocalName=="Name" && a.Value=="ActsTree"));
        Assert.Equal("TreeView",panel.Name.LocalName);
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
        Assert.Contains("RightHost.IsEnabled = !_creatingAct && !_treeCommandPending && _allActs?.IsMutating != true;", code);
        Assert.Contains("overview.CanNavigate = () =>", code);
        Assert.Contains("EmbeddedEditor.ActsSnapshotRevision", code);
        Assert.Contains("overview.SyncEditorSelection(EmbeddedEditor.SelectedActId)", code);
    }

    [Fact]
    public void TreeSplitterAndLocalWidthPreferenceUseExistingWorkspace()
    {
        var markup = System.Xml.Linq.XDocument.Parse(Source("ContractActsWorkspace.xaml"));
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var splitter = Assert.Single(markup.Descendants().Where(e => (string?)e.Attribute(x + "Name") == "TreeSplitter"));
        Assert.Equal("GridSplitter", splitter.Name.LocalName);
        Assert.Equal("PreviousAndNext", (string?)splitter.Attribute("ResizeBehavior"));
        Assert.Equal("TreeSplitter_DragCompleted", (string?)splitter.Attribute("DragCompleted"));
        var code = Source("ContractActsWorkspace.xaml.cs");
        var layout = Source("ContractActsWorkspace.TreeLayout.cs");
        Assert.Contains("ApplyTreeViewportWidth(open);", code);
        Assert.Contains("LeftColumn.Width = new GridLength(effective);", layout);
        Assert.Contains("Math.Min(_uiSettings.KsTreeWidth, cap)", layout);
        Assert.Contains("LeftBox.Visibility = TreeSplitter.Visibility", code);
        Assert.Contains("WorkspaceTreeToggle.IsChecked = open;", code);
        Assert.Contains("EmbeddedEditor.ShowListToggle(false);", code);
        Assert.Contains("if (!_applyingTreeLayout && LeftColumn is not null)", code);
        Assert.Contains("WorkspaceTreeToggle.Visibility = acts ? Visibility.Visible : Visibility.Collapsed;", code);
        Assert.Contains("_uiSettings.KsTreeWidth = Math.Clamp(width, 180, 600);", code);
        var owned = Source("ContractActsWorkspace.OwnedKs2.cs");
        Assert.Contains("ListToggleApply(_uiSettings.KsListOpen, save: false);", code);
        Assert.Contains("ListToggleApply(_uiSettings.KsListOpen, save: false);", owned);
        Assert.DoesNotContain("ListToggleApply(true", owned);
        var settings = Source("EstimateUiSettings.cs");
        Assert.Contains("public double KsTreeWidth { get; set; } = 300;", settings);
        Assert.Contains("Math.Clamp(settings.KsTreeWidth, 180, 600)", settings);
    }

    [Fact]
    public void NewActUsesSelectedLegalDocumentAndExactReadback()
    {
        var markup = System.Xml.Linq.XDocument.Parse(Source("ContractActsWorkspace.xaml"));
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var combo = Assert.Single(markup.Descendants().Where(e => (string?)e.Attribute(x + "Name") == "ActSourceCombo"));
        Assert.Equal("ComboBox", combo.Name.LocalName);
        Assert.Equal("Id", (string?)combo.Attribute("SelectedValuePath"));
        var createPanel = Assert.Single(markup.Descendants().Where(e => (string?)e.Attribute(x + "Name") == "CreateActPanel"));
        Assert.Contains(combo, createPanel.Descendants());
        Assert.Contains(createPanel.Descendants(), e => (string?)e.Attribute(x + "Name") == "NewActButton");
        var workspace = Source("ContractActsWorkspace.CreateAct.cs");
        var selection = Source("AllContractActsWindow.Selection.cs");
        var editor = Source("ActsEditorView.CreateAct.cs");
        Assert.Contains("overview.CaptureCreationTarget(source.Id)", workspace);
        Assert.Contains("overview.IsCurrentCreationTarget(target)", workspace);
        Assert.Contains("target.Scope.Revision!", workspace);
        Assert.Contains("ReferenceEquals(_scope, target.Scope)", selection);
        Assert.Contains("scope.Documents.SingleOrDefault(d => d.Id == documentId)", selection);
        Assert.Contains("!stillCurrent() || !IsLoaded || !IsVisible", editor);
        Assert.Contains("_revision != expectedRevision", editor);
        Assert.Contains("await BindDocument(connectionString, contractId, title", editor);
        Assert.Contains("var baseline = ActBaselineAt(revision);", editor);
        Assert.Contains("RunActWriteAsync(() => SqlServerActs.Create(connectionString, contractId, revision, period,", editor);
        Assert.Contains("baseline, originalScope));", editor);
        Assert.Contains("SqlServerKsContractScope.MatchesGroupWrite(originalScope, current)", editor);
        Assert.Contains("_exactOverviewActId = createdId;", editor);
        Assert.Contains("await ReloadAsync(createdId, reuseList: false, requiredReadback: true)", editor);
        Assert.DoesNotContain("SqlServerActs.Create(", workspace);
        Assert.DoesNotContain("SqlServerActs.Create(", Source("ActsEditorView.xaml.cs"));
    }

    [Fact]
    public void PrefetchedKsOverviewRechecksIdleEditorAroundSynchronousTreeBind()
    {
        var feed = Source("AllContractActsWindow.ScopedFeed.cs");
        Assert.Contains("(publishing || !_loading)", feed);
        Assert.Contains("prefetched: loaded,idleToken:token", feed);
        var overview = Source("AllContractActsWindow.xaml.cs").ReplaceLineEndings("\n");
        var refresh = overview[overview.IndexOf("private async Task RefreshActsAsync", StringComparison.Ordinal)..
            overview.IndexOf("private void PublishTreeRows", StringComparison.Ordinal)];
        Assert.Contains("!idleToken.IsCancellationRequested && CanPollScopedOverview(publishing: true)", refresh);
        Assert.Contains("(prefetched is null || CanPublishIdle())", refresh);
        Assert.Contains("UpdateSelectedButtons();\n            if (!RequestCurrent()) return;", refresh);
        Assert.Contains("else PublishTreeRows(RequestCurrent);", refresh);
        Assert.Contains("if (!RequestCurrent() || incompleteOwnedBind && !ReferenceEquals(_visibleGroups, _groups)) return;", refresh);
        var retry = refresh[refresh.IndexOf("if (incompleteOwnedBind)", StringComparison.Ordinal)..
            refresh.IndexOf("_loading = false;", StringComparison.Ordinal)];
        Assert.Contains("if (prefetched is null)\n                    {\n                        _refreshRequested = true;", retry);
        var bind = overview[overview.IndexOf("private void PublishTreeRows", StringComparison.Ordinal)..
            overview.IndexOf("private static bool SameVisibleGroups", StringComparison.Ordinal)];
        Assert.Contains("CaptureExpansion();\n        if (publicationCurrent?.Invoke() == false) return;", bind);
        Assert.Contains("try { ActsTree.ItemsSource = _treeRows.Groups; }\n            finally { _updatingSelection = false; }\n        }\n        if (publicationCurrent?.Invoke() == false) return;", bind);
        Assert.Contains("if (publicationCurrent?.Invoke() == false) return;\n            row.Marked = true;", bind);
        Assert.Contains("if (publicationCurrent?.Invoke() == true)\n        {\n            PruneMarks();\n            QueueTreeSelection(restoreExpansion: true, idleRefresh: true);", bind);
    }

    [Fact]
    public void ScopedIdleOverviewCannotReplaceTreeDuringMenuOrNativeDrag()
    {
        var feed = Source("AllContractActsWindow.ScopedFeed.cs");
        var groups = Source("AllContractActsWindow.Groups.cs");
        var acts = Source("AllContractActsWindow.ActCommands.cs");
        Assert.Contains("OpenOverviewMenu(menu);", groups);
        Assert.Contains("OpenOverviewMenu(menu);", acts);
        Assert.Contains("menu.Closed +=", feed);
        Assert.Contains("if (ReferenceEquals(_scopedOverviewMenu, menu)) _scopedOverviewMenu = null;", feed);
        Assert.Contains("_scopedOverviewMenu is null && !_treeDragInProgress", feed);
        var opened = feed.IndexOf("_scopedOverviewMenu = menu;", StringComparison.Ordinal);
        var cancel = feed.IndexOf("_scopedOverviewPollCancellation?.Cancel();", opened, StringComparison.Ordinal);
        var show = feed.IndexOf("menu.IsOpen = true;", opened, StringComparison.Ordinal);
        Assert.True(opened >= 0 && cancel > opened && show > cancel);
        var drag = groups.IndexOf("_treeDragInProgress = true;", StringComparison.Ordinal);
        var cancelDrag = groups.IndexOf("_scopedOverviewPollCancellation?.Cancel();", drag, StringComparison.Ordinal);
        var native = groups.IndexOf("DragDrop.DoDragDrop", drag, StringComparison.Ordinal);
        var end = groups.IndexOf("_treeDragInProgress = false;", native, StringComparison.Ordinal);
        Assert.True(drag >= 0 && cancelDrag > drag && native > cancelDrag && end > native);
        Assert.Contains("!token.IsCancellationRequested && CanPollScopedOverview()", feed);
        Assert.Contains("!cursor.IsCompletedContinuationOf(observed ?? displayed)", feed);
        Assert.Contains("!ReferenceEquals(loaded.Basis, basis) || loaded.Editable != _scopedGroupEnabled", feed);
        Assert.Contains("!System.Windows.Interop.ComponentDispatcher.IsThreadModal",feed);
        Assert.Contains("requiredCursor:required",feed);
        Assert.Contains("RequiredOverviewCursor(displayed,observed,launch)",feed);
        Assert.Contains("ReferenceEquals(launch,OwnedLaunchCursor?.Invoke())",feed);
        Assert.Contains("displayed?.IsCompletedContinuationOf(launch)==true",feed);
        Assert.DoesNotContain("_scopedOverviewFeedCursor=null;",feed);
        var overview=Source("AllContractActsWindow.xaml.cs");
        var refresh=overview[overview.IndexOf("private async Task RefreshActsAsync",StringComparison.Ordinal)..];
        Assert.Contains("var requiredCursor = RequiredOverviewCursor(displayedCursor,observedCursor,launchCursor);",refresh);
        Assert.Contains("ReferenceEquals(launchCursor, OwnedLaunchCursor?.Invoke())",refresh);
        Assert.Contains("ReferenceEquals(_readCancellation, cancellation)",refresh);
        Assert.Contains("if (!RequestCurrent()) return;",refresh);
        Assert.Contains("!next.IsCompletedContinuationOf(launchCursor)",refresh);
        Assert.Contains("ReadScopedOverviewAsync(nonce,token,requiredCursor:requiredCursor,opening:opening)",refresh);
        Assert.Contains("!next.IsCompletedContinuationOf(displayedCursor)",refresh);
        Assert.Contains("!next.IsCompletedContinuationOf(observedCursor)",refresh);
        Assert.Contains("!ReferenceEquals(observedCursor,_scopedOverviewFeedCursor)",refresh);
        Assert.Contains("_scopedOverviewFeedCursor=acceptedCursor ?? observedCursor ?? displayedCursor;",refresh);
        var accept=refresh.IndexOf("acceptedCursor = next;",StringComparison.Ordinal);
        var publish=refresh.IndexOf("_scope = scope;",StringComparison.Ordinal);
        Assert.True(accept>=0 && accept<publish);
        Assert.Contains("_scopedCursor is { IsPartial:false } && ReferenceEquals(_scope,_scopedBasis?.Scope)",overview);
        Assert.Contains("CoversOwnedLaunch(_scopedCursor)",overview);
        Assert.Contains("overview.OwnedLaunchCursor = () => _ownedKs2LaunchCursor;",Source("ContractActsWorkspace.OwnedKs2.cs"));
        var core=Source("../GmcSmeta.Core/Db/SqlKsGroupCommand.cs");
        var capture=core[core.IndexOf("CaptureOverviewOwnedSchema32Async(",StringComparison.Ordinal)..
            core.IndexOf("internal static SqlKsGroupCommand CreateOwnedSchema32",StringComparison.Ordinal)];
        Assert.Contains("displayed:mayReuse ? null : requiredCursor",capture);
        var floor=capture.IndexOf("!checkpoint.Cursor.IsCompletedContinuationOf(requiredCursor)",StringComparison.Ordinal);
        var read=capture.IndexOf("var basis=checkpoint.Unchanged ? previous! : Read",StringComparison.Ordinal);
        Assert.True(floor>=0 && floor<read);
    }

    [Fact]
    public void MarkedActsAndNavigationHaveIndependentState()
    {
        var selection = Source("AllContractActsWindow.Selection.cs");
        var multi = Source("AllContractActsWindow.MultiSelection.cs");
        var code = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("_markedIds.Contains(r.Id)", selection);
        Assert.Contains("ReferenceEquals(row, current)", multi);
        Assert.Contains("_markedIds.RemoveWhere(id => !visibleRows.TryGetValue(id, out var row) || !row.CanMark)", code);
        Assert.Contains("SetEquals(ids)", code);
        Assert.Contains("CanUseTree", code);
        Assert.Contains("version == _selectionVersion && IsLoaded && IsVisible && CanRead", selection);
        Assert.Contains("CaptureExpansion()", code);
        Assert.Contains("ReportRequested is not", code);
        Assert.Contains("PreviewMouseLeftButtonUp=\"TreeClickUp\"", Source("AllContractActsWindow.xaml"));
        Assert.Contains("_clickNode = null;", Source("AllContractActsWindow.Groups.cs"));
        Assert.Contains("Mouse.LeftButton == MouseButtonState.Pressed", code);
        Assert.Contains("if (!_mutating) _readCancellation?.Cancel();", code);
    }
}
