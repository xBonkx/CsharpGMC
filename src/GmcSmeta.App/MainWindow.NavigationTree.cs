using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Microsoft.Data.SqlClient;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Dictionary<NavigationMode, HashSet<string>> _knownNavigationNodes = new();
    private Dictionary<int, NavigationObject> _navigationGroups = new();
    private readonly Dictionary<NavigationMode,IReadOnlyDictionary<int,int>> _navigationOrders = new();
    private NavigationUse[] _navigationActivity = [];
    private string? _navigationProfile;
    private bool _navigationActivityChanged;
    private sealed record NavigationVisit(int ObjectId,NavigationMode Mode,FrameworkElement Page,long Started);
    private NavigationVisit? _navigationVisit;

    private void RestoreNavigationActivity(WpfSettings settings)
    {
        if (_sqlConnectionString is null) return;
        try
        {
            var connection=new SqlConnectionStringBuilder(_sqlConnectionString);
            if(string.IsNullOrWhiteSpace(connection.DataSource)||string.IsNullOrWhiteSpace(connection.InitialCatalog)) return;
            _navigationProfile=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                connection.DataSource.Trim().ToUpperInvariant()+"\0"+connection.InitialCatalog)));
            _navigationActivity=settings.NavigationActivity?.Where(u=>u.Profile==_navigationProfile).ToArray() ?? [];
        }
        catch(ArgumentException) { /* navigation preference never blocks opening SQL */ }
    }

    private void BeginNavigationVisit(int objectId,NavigationMode mode,FrameworkElement page)
    {
        if(_navigationProfile is null || mode==NavigationMode.Archive || !ReferenceEquals(PageHost.Content,page)) return;
        if(_navigationVisit is {} current && current.ObjectId==objectId && current.Mode==mode && ReferenceEquals(current.Page,page)) return;
        EndNavigationVisit();
        _navigationVisit=new(objectId,mode,page,Stopwatch.GetTimestamp());
    }

    private void EndNavigationVisit()
    {
        if(_navigationVisit is not {} visit || _navigationProfile is null) return;
        _navigationVisit=null;
        var next=NavigationRelevance.Complete(_navigationActivity,_navigationProfile,visit.Mode,visit.ObjectId,
            Stopwatch.GetElapsedTime(visit.Started),DateOnly.FromDateTime(DateTime.UtcNow).DayNumber);
        _navigationActivityChanged|=!ReferenceEquals(next,_navigationActivity);
        _navigationActivity=next;
    }

    private WpfSettings RetainNavigationActivity(WpfSettings settings) =>
        !_navigationActivityChanged || _navigationProfile is null ? settings : settings with
        {
            NavigationActivity=(settings.NavigationActivity ?? []).Where(u=>u.Profile!=_navigationProfile)
                .Concat(_navigationActivity).ToArray()
        };

    private long _treeSelectionVersion;

    private WorkspaceNavigationPolicy.TreeSelectionOwner CaptureTreeSelectionOwner() =>
        new(_treeSelectionVersion, _estimateOpenGeneration, _navigationDataGeneration, CurrentMode,
            _openDocumentId, PageHost.Content, NavigationTree.SelectedItem, ScopedShellNonce, _sqlConnectionString);

    private long _recoveryNavigationRequest;

    private void ShowNavigationRefusal(string message)
    {
        StatusText.Text = NavigationRefusal.Text = message;
        NavigationRefusal.Visibility = Visibility.Visible;
    }

    private const string NavigationInputHint =
        "Завершите ввод в ячейке (Enter) или отмените его (Esc), затем выберите другой документ.";

    // Ordinary pending work is not an error. Keep the transfer fence and the
    // actionable recovery report, but do not publish a persistent waiting banner.
    private void ReportScopedNavigationBlocked(EstimateView editor)
    {
        StartupTrace.Sample("scoped_navigation_blocked",
            (editor.HasUnsettledCacheWrites ? 1 : 0) | (editor.HasDocumentSwitchInput ? 2 : 0) |
            (editor.HasNestedCacheActivity ? 4 : 0) | (editor.CacheReadOrWriteInProgress ? 8 : 0) |
            (editor.HasCellRecovery ? 16 : 0));
        if (editor.HasCellRecovery)
            ShowNavigationRefusal("Есть несохранённые правки. После сверки откройте «Несохранённые правки…» в меню строки.");
        else if (editor.HasUnsettledCacheWrites && NavigationRefusal.Text == NavigationInputHint)
        {
            NavigationRefusal.Visibility = Visibility.Collapsed;
            if (StatusText.Text == NavigationInputHint) StatusText.Text = "";
        }
    }

    // Only the explicit document-header click enters this route. Never show a
    // modal from a background recovery or from WPF selection/focus notifications.
    private void QueueDocumentSwitchRecovery(EstimateView editor, DocRow source, DocRow destination, TreeViewItem target)
    {
        var request = ++_recoveryNavigationRequest;
        var owner = CaptureTreeSelectionOwner();
        var version = editor.DocumentSwitchRecoveryVersion;
        var cursor = editor.ScopedCursor;
        var shellCursor = ScopedShellCursor;
        bool Current() => request == _recoveryNavigationRequest && !_startupClosed && _ready && !_syncingNavigation &&
            owner.Matches(CaptureTreeSelectionOwner()) && ReferenceEquals(PageHost.Content, editor) &&
            editor.ScopedNonce == ScopedShellNonce && cursor is not null && ReferenceEquals(cursor, editor.ScopedCursor) &&
            shellCursor is not null && ReferenceEquals(shellCursor, ScopedShellCursor) &&
            _openDocumentId == source.Id && _documentNodes.TryGetValue(source.Id, out var from) &&
            ReferenceEquals(from, owner.Node) && from.IsSelected && from.Tag is DocRow row && editor.MatchesDocumentIdentity(row) &&
            _documentNodes.TryGetValue(destination.Id, out var to) && ReferenceEquals(to, target) &&
            ReferenceEquals(target.Tag, destination);

        ShowNavigationRefusal("В текущем документе есть несохранённые правки.");
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!Current() || editor.DocumentSwitchRecoveryVersion != version || !editor.CanOfferDocumentSwitchRecovery)
                return;
            editor.ShowCellRecoveryReport(this);
            // The modal pumps the dispatcher. A later visit, replacement node,
            // additional recovery or a new operation must cancel this old click.
            if (!Current() || editor.DocumentSwitchRecoveryVersion != version || !editor.DocumentSwitchRecoverySettled ||
                !editor.CanTransferDocument || !CanLeaveScopedEstimate()) return;
            NavigationRefusal.Visibility = Visibility.Collapsed;
            OpenEstimate(destination.Id);
            if (ReferenceEquals(PageHost.Content, editor)) ShowNavigationRefusal(StatusText.Text);
        }));
    }

    private void QueueBlockedNavigationSelection(WorkspaceNavigationPolicy.TreeSelectionOwner owner)
    {
        // Do not change TreeView selection inside SelectedItemChanged. WPF
        // raises selection and automation notifications while that stack is live.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_startupClosed || !_ready || _syncingNavigation || !owner.Matches(CaptureTreeSelectionOwner()) ||
                owner.Node is not TreeViewItem rejected || !rejected.IsSelected) return;

            // OldValue can itself be another rejected destination. Restore
            // the document that actually owns the editor, not a stale node.
            var wasSyncing = _syncingNavigation;
            _syncingNavigation = true;
            try
            {
                if (owner.DocumentId is int id && _documentNodes.TryGetValue(id, out var retained))
                {
                    if (!ReferenceEquals(retained, rejected) && !retained.IsSelected)
                        retained.IsSelected = true;
                }
                else rejected.IsSelected = false;
            }
            finally { _syncingNavigation = wasSyncing; }
        }));
    }

    private void RefreshNavigation()
    {
        using var treeTiming = StartupTrace.Measure("navigation_tree_rebuild");
        UpdateNavigationCaptions();
        _navigationSearchTimer?.Stop();
        RestoreNavigationSearchExpansion();
        var mode = CurrentMode;
        var sameMode = _shownMode == mode;
        if (_shownMode is { } previous)
        {
            if (!_expanded.TryGetValue(previous, out var savedOpen))
                _expanded[previous] = savedOpen = new HashSet<string>();
            if (!_knownNavigationNodes.TryGetValue(previous, out var savedKnown))
                _knownNavigationNodes[previous] = savedKnown = new HashSet<string>();
            // Keep the remembered state of branches that have not yet been
            // materialized in this mode. Update only actually observed nodes.
            foreach (var node in Descendants(NavigationTree.Items))
            {
                var key = NodeKey(node);
                savedKnown.Add(key);
                if (node.IsExpanded) savedOpen.Add(key);
                else savedOpen.Remove(key);
            }
        }

        IReadOnlyList<NavigationYear> years;
        using (StartupTrace.Measure("navigation_tree_projection"))
        {
            years = NavigationRelevance.Order(Navigation.Years(_objects, _docs, mode, DateTime.Today.Year),
                _navigationOrders.GetValueOrDefault(mode), _navigationActivity, _navigationProfile,mode,
                rankNow:!sameMode, DateOnly.FromDateTime(DateTime.UtcNow).DayNumber);
            _navigationOrders[mode]=years.SelectMany(year=>year.Objects).Select((group,index)=>(group.Object.Id,index))
                .ToDictionary(item=>item.Id,item=>item.index);
        }
        using (StartupTrace.Measure("navigation_search_index"))
            _navigationSearchIndex = new NavigationSearchIndex(years.SelectMany(y => y.Objects));
        _expanded.TryGetValue(mode, out var opened);
        _knownNavigationNodes.TryGetValue(mode, out var known);
        var visibleKeys = new HashSet<string>(years.Select(y => "year:" + y.Year));
        foreach (var group in years.SelectMany(y => y.Objects))
        {
            visibleKeys.Add("obj:" + group.Object.Id);
            foreach (var doc in group.Documents) visibleKeys.Add("doc:" + doc.Id);
        }
        opened?.IntersectWith(visibleKeys);
        known?.IntersectWith(visibleKeys);

        var selectedKey = sameMode && NavigationTree.SelectedItem is TreeViewItem selected
            ? NodeKey(selected) : null;
        var oldYears = sameMode
            ? NavigationTree.Items.OfType<TreeViewItem>().ToDictionary(n => (string)n.Tag)
            : new Dictionary<string, TreeViewItem>();
        var oldObjects = new Dictionary<int, TreeViewItem>(_objectNodes);
        var oldPending = new Dictionary<int, PendingNavigationDocuments>(_pendingNavigationDocuments);
        var oldGroups = _navigationGroups;
        _navigationGroups = new Dictionary<int, NavigationObject>();
        _documentNodes.Clear();
        _objectNodes.Clear();
        _pendingNavigationDocuments.Clear();

        var wasSyncing = _syncingNavigation;
        _syncingNavigation = true;
        var reused = 0;
        var rebuilt = 0;
        try
        {
            var desiredYears = new List<TreeViewItem>();
            foreach (var year in years)
            {
                var yearNode = oldYears.GetValueOrDefault(year.Year) ?? new TreeViewItem
                {
                    Header = year.Year, Tag = year.Year, FontWeight = FontWeights.SemiBold,
                    Padding = NavigationRowPadding(0),
                    HeaderTemplate = (DataTemplate)FindResource("YearNavigationTemplate"),
                    IsExpanded = NavigationReusePolicy.Expanded("year:" + year.Year,
                        mode == NavigationMode.Archive || year == years[0], opened, known)
                };
                var desiredObjects = new List<TreeViewItem>();
                foreach (var group in year.Objects)
                {
                    var id = group.Object.Id;
                    _navigationGroups.Add(id, group);
                    TreeViewItem node;
                    if (sameMode && oldObjects.TryGetValue(id, out var existing) &&
                        yearNode.Items.Contains(existing) && oldGroups.TryGetValue(id, out var oldGroup) &&
                        NavigationReusePolicy.SameBranch(oldGroup, group))
                    {
                        node = existing;
                        node.Tag = group.Object;
                        reused++;
                        if (oldPending.TryGetValue(id, out _))
                            _pendingNavigationDocuments[id] = new(group.Documents, opened, known);
                        else
                            foreach (var child in Descendants(node.Items))
                                if (child.Tag is DocRow doc) _documentNodes.Add(doc.Id, child);
                    }
                    else
                    {
                        rebuilt++;
                        node = new TreeViewItem
                        {
                            Header = group.Object.Name, Tag = group.Object,
                            Padding = NavigationRowPadding(1),
                            HeaderTemplate = (DataTemplate)FindResource("ObjectNavigationTemplate"),
                            FontWeight = FontWeights.SemiBold, ToolTip = group.Object.Name
                        };
                        if (group.Documents.Count > 0)
                        {
                            _pendingNavigationDocuments[id] = new(group.Documents, opened, known);
                            node.Items.Add(new TreeViewItem
                            {
                                Tag = NavigationPlaceholder, Visibility = Visibility.Collapsed,
                                Focusable = false, IsEnabled = false
                            });
                            node.Expanded += ObjectNavigation_Expanded;
                        }
                        // Assign after publication in _objectNodes below.
                    }
                    _objectNodes.Add(id, node);
                    desiredObjects.Add(node);
                }
                ReconcileNavigationItems(yearNode.Items, desiredObjects);
                foreach (var node in desiredObjects)
                {
                    if (node.Tag is not ObjectRow obj) continue;
                    if (!oldObjects.TryGetValue(obj.Id, out var oldNode) || !ReferenceEquals(oldNode, node))
                        node.IsExpanded = NavigationReusePolicy.Expanded(NodeKey(node), false, opened, known);
                    if (node.IsExpanded) EnsureObjectDocuments(node);
                }
                desiredYears.Add(yearNode);
            }
            ReconcileNavigationItems(NavigationTree.Items, desiredYears);
            foreach (var oldNode in oldObjects.Values)
                if (oldNode.Tag is ObjectRow obj &&
                    (!_objectNodes.TryGetValue(obj.Id, out var current) || !ReferenceEquals(oldNode, current)))
                    oldNode.Expanded -= ObjectNavigation_Expanded;

            _shownMode = mode;
            ApplyNavigationFilter();
            if (selectedKey is not null && visibleKeys.Contains(selectedKey))
            {
                TreeViewItem? target = null;
                if (selectedKey.StartsWith("obj:", StringComparison.Ordinal) &&
                    int.TryParse(selectedKey.AsSpan(4), out var objectId))
                    _objectNodes.TryGetValue(objectId, out target);
                else if (selectedKey.StartsWith("doc:", StringComparison.Ordinal) &&
                    int.TryParse(selectedKey.AsSpan(4), out var docId))
                {
                    if (!_documentNodes.TryGetValue(docId, out target) &&
                        _docs.FirstOrDefault(d => d.Id == docId) is { } doc &&
                        _objectNodes.TryGetValue(doc.ObjectId, out var parent))
                    {
                        EnsureObjectDocuments(parent);
                        _documentNodes.TryGetValue(docId, out target);
                    }
                }
                else if (selectedKey.StartsWith("year:", StringComparison.Ordinal))
                    target = desiredYears.FirstOrDefault(n => NodeKey(n) == selectedKey);
                if (target is not null && !target.IsSelected) target.IsSelected = true;
            }
        }
        finally { _syncingNavigation = wasSyncing; }
        StartupTrace.Sample("navigation_tree_nodes", _objectNodes.Count, _documentNodes.Count);
        StartupTrace.Sample("navigation_tree_branch_reuse", reused, rebuilt);
    }

    private static void ReconcileNavigationItems(ItemCollection items, IReadOnlyList<TreeViewItem> desired)
    {
        var retained = desired.ToHashSet();
        for (var i = items.Count - 1; i >= 0; i--)
            if (items[i] is not TreeViewItem node || !retained.Contains(node)) items.RemoveAt(i);
        for (var i = 0; i < desired.Count; i++)
        {
            var node = desired[i];
            if (i < items.Count && ReferenceEquals(items[i], node)) continue;
            var oldIndex = items.IndexOf(node);
            if (oldIndex >= 0) items.RemoveAt(oldIndex);
            items.Insert(i, node);
        }
    }

    private void ObjectNavigation_Expanded(object sender, RoutedEventArgs e)
    {
        // Expanded is a bubbling event; child document expansion is unrelated.
        if (sender is TreeViewItem node && ReferenceEquals(e.OriginalSource, node))
            EnsureObjectDocuments(node);
    }

    private void EnsureObjectDocuments(TreeViewItem node)
    {
        if (node.Tag is not ObjectRow obj ||
            !_pendingNavigationDocuments.TryGetValue(obj.Id, out var pending) ||
            !_objectNodes.TryGetValue(obj.Id, out var current) || !ReferenceEquals(node, current))
            return;

        // Build locally before replacing the placeholder. The existing
        // Navigation.Documents projection retains stage hierarchy and order.
        using var timing = StartupTrace.Measure("navigation_lazy_documents");
        var opened = pending.Opened;
        var shortTitle = CurrentMode != NavigationMode.Kp &&
            AgreementPresentation.Resolve(pending.Documents) is not null;
        var children = Navigation.Documents(pending.Documents)
            .Select(doc => DocumentNode(doc, opened, pending.Known, 2, shortTitle)).ToList();
        _pendingNavigationDocuments.Remove(obj.Id);
        node.Expanded -= ObjectNavigation_Expanded;
        node.Items.Clear();
        foreach (var child in children) node.Items.Add(child);
    }

    private TreeViewItem DocumentNode(NavigationDocument entry, HashSet<string>? opened, HashSet<string>? known, int depth, bool shortTitle = false, DocRow? stageParent = null)
    {
        var header = new NavigationDocumentHeader(entry.Document, depth > 2, entry.Children.Count > 0)
            { ShortAgreementTitle = shortTitle, StageParent = stageParent };
        var node = new TreeViewItem
        {
            Header = header, Tag = entry.Document,
            Padding = NavigationRowPadding(depth),
            HeaderTemplate = (DataTemplate)FindResource("DocumentNavigationTemplate"),
            ToolTip = entry.Document.NavigationTip,
            FontStyle = header.IsItalic ? FontStyles.Italic : FontStyles.Normal
        };
        System.Windows.Automation.AutomationProperties.SetName(node, header.DisplayName);
        node.IsExpanded = NavigationReusePolicy.Expanded(NodeKey(node), entry.Children.Count > 0, opened, known);
        _documentNodes[entry.Document.Id] = node;
        // A collapsed object's documents may first be created by search.
        // Capture their initial state before any search-time user expansion.
        _searchExpansionSnapshot?.TryAdd(node, node.IsExpanded);
        foreach (var child in entry.Children) node.Items.Add(DocumentNode(child, opened, known, depth + 1, shortTitle, entry.Document));
        return node;
    }

}
