using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Native WPF tree selection while an actual SQL opening's first rows are shown.
// Use the existing Pilot delayed-read seam (after SQL resources are released).
// No private admission calls and no forced enable flags; not an OS mouse test.
internal static class RuntimeOpeningOverlapChecks
{
    internal static int Run(MainWindow window,string connection,DocRow first,DocRow second)
    {
        if(first.Id==second.Id || first.Kind!="kp" || second.Kind!="kp" ||
            first.IsStage || first.StageRest || second.IsStage || second.StageRest)
            throw new InvalidOperationException("Two distinct ordinary KPs required.");
        const BindingFlags privateFields=BindingFlags.Instance|BindingFlags.NonPublic;
        var tree=(TreeView)window.FindName("NavigationTree");
        var host=(ContentControl)window.FindName("PageHost");
        // Expand the two real objects through their native tree item events, not OpenEstimate.
        ((RadioButton)window.FindName("KpMode")).IsChecked=true;
        var objectNodes=(Dictionary<int,TreeViewItem>)typeof(MainWindow).GetField("_objectNodes",privateFields)!.GetValue(window)!;
        var documentNodes=(Dictionary<int,TreeViewItem>)typeof(MainWindow).GetField("_documentNodes",privateFields)!.GetValue(window)!;
        void Expand(TreeViewItem node)
        {
            for(TreeViewItem? parent=node;parent is not null;
                parent=ItemsControl.ItemsControlFromItemContainer(parent) as TreeViewItem)
                parent.IsExpanded=true;
        }
        foreach(var doc in new[]{first,second})
        {
            if(!objectNodes.TryGetValue(doc.ObjectId,out var owner))
                throw new InvalidOperationException("Target object is not in the real KP tree.");
            Expand(owner);
        }
        Program.PumpUntil(()=>documentNodes.ContainsKey(first.Id)&&documentNodes.ContainsKey(second.Id),"two real tree nodes");
        var firstNode=documentNodes[first.Id];var secondNode=documentNodes[second.Id];
        var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EstimateView? held=null;
        bool searchFocus=Environment.GetEnvironmentVariable("GMC_INPUT_OPENING_SEARCH_FOCUS")=="1";
        // Search focus uses the natural native opening interval; the existing delayed
        // retention seam remains restricted to an explicitly isolated Windows account.
        using var pause=searchFocus?null:EstimateView.InstallDelayedReadCheck(connection,view=>
        {
            if(held is null && view.MatchesDocumentIdentity(first))
            {
                held=view;
                return release.Task;
            }
            return Task.CompletedTask;
        });
        try
        {
            firstNode.IsSelected=true;
            if(searchFocus)
            {
                static bool Physical(EditableEstimateRow row) =>
                    !row.IsSystem && !row.IsVirtual && !row.IsSub && !row.IsAreaSummary;
                Program.PumpUntil(()=>host.Content is EstimateView v && v.MatchesDocumentIdentity(first) &&
                    (v.CanLeaveCleanOpening && v.FindName("EstimateGrid") is DataGrid g && g.IsReadOnly &&
                    GridViewportOffsets.VisibleItems(g).OfType<EditableEstimateRow>().Any(Physical) ||
                    !v.CacheReadOrWriteInProgress && !string.IsNullOrEmpty(v.ServerRevision)),
                    "natural first native-backed read-only viewport or completed publication");
                var searchView=(EstimateView)host.Content;
                var grid=(DataGrid)searchView.FindName("EstimateGrid");
                if(!searchView.CanLeaveCleanOpening || !grid.IsReadOnly)
                {
                    Console.WriteLine("OPENING_SEARCH_FOCUS_NOT_EXERCISED native opening completed before observable prefix");
                    return 2;
                }
                var target=GridViewportOffsets.VisibleItems(grid).OfType<EditableEstimateRow>().First(Physical);
                var source=grid.ItemsSource;
                var initialCount=grid.Items.Count;
                var timer=Stopwatch.StartNew();
                // This is the exact delegated global-search navigation method, not an edit admission call.
                searchView.FocusPositionFromSearch(target.Id);
                var focusElapsed=timer.Elapsed.TotalMilliseconds;
                var nameColumn=grid.Columns.Single(c=>c.SortMemberPath=="name");
                bool Selected()=>ReferenceEquals(grid.ItemsSource,source) &&
                    ReferenceEquals(grid.SelectedItem,target) && ReferenceEquals(grid.CurrentCell.Item,target) &&
                    ReferenceEquals(grid.CurrentCell.Column,nameColumn);
                if(!Selected() || !grid.IsReadOnly || grid.BeginEdit() || searchView.HasUnsettledCacheWrites)
                    throw new InvalidOperationException("Mounted search focus reset the opening or admitted an incomplete editor.");
                Program.PumpUntil(()=>!searchView.CacheReadOrWriteInProgress && !searchView.HasUnsettledCacheWrites,
                    "same KP authoritative publication");
                if(!ReferenceEquals(host.Content,searchView) || !ReferenceEquals(tree.SelectedItem,firstNode) ||
                    !Selected() || !searchView.MatchesDocumentIdentity(first) || string.IsNullOrEmpty(searchView.ServerRevision))
                    throw new InvalidOperationException("Authoritative publication did not preserve the exact mounted search row.");
                Console.WriteLine($"OPENING_SEARCH_FOCUS doc={first.Id} position={target.Id} first_rows={initialCount} same_source=True exact_selection=True readonly_before_publication=True natural_opening=True clean=True focus_ms={focusElapsed:F1}");
                return 0;
            }
            Program.PumpUntil(()=>held is not null,"first real KP snapshot held");
            var firstView=held!;
            var firstGrid=(DataGrid)firstView.FindName("EstimateGrid");
            if(!ReferenceEquals(tree.SelectedItem,firstNode)||!ReferenceEquals(host.Content,firstView)||
                !firstView.CacheReadOrWriteInProgress||!firstView.CanLeaveCleanOpening||firstGrid.Items.Count==0)
                throw new InvalidOperationException("First KP did not expose a passive first viewport before final publication.");
            var rows=firstGrid.Items.Count;
            var oldRevision=firstView.ServerRevision;
            var click=Stopwatch.StartNew();
            secondNode.IsSelected=true; // WPF SelectedItemChanged drives the actual left-panel route.
            Program.PumpUntil(()=>ReferenceEquals(tree.SelectedItem,secondNode)&&
                host.Content is EstimateView d && d.MatchesDocumentIdentity(second)&&
                !d.CacheReadOrWriteInProgress&&!d.HasUnsettledCacheWrites,
                "destination KP published before releasing first");
            var destination=(EstimateView)host.Content;
            string Header()=>((TextBlock)destination.FindName("TitleText")).Text;
            string Total()=>((TextBlock)destination.FindName("TotalText")).Text;
            var title=Header();var total=Total();var revision=destination.ServerRevision;
            if(string.IsNullOrWhiteSpace(title)||string.IsNullOrWhiteSpace(total)||string.IsNullOrWhiteSpace(revision))
                throw new InvalidOperationException("Destination header/totals were not published.");
            var elapsed=click.Elapsed.TotalMilliseconds;
            release.TrySetResult(true);
            Program.PumpUntil(()=>firstView.CanReleaseCachedView,"detached first read settled");
            if(!ReferenceEquals(host.Content,destination)||!ReferenceEquals(tree.SelectedItem,secondNode)||
                !destination.MatchesDocumentIdentity(second)||Header()!=title||Total()!=total||
                destination.ServerRevision!=revision||firstView.ServerRevision!=oldRevision||
                destination.HasUnsettledCacheWrites)
                throw new InvalidOperationException("Late first snapshot replaced destination navigation/header/totals.");
            Console.WriteLine($"OPENING_OVERLAP first={first.Id} early_rows={rows} dest={second.Id} native_tree_selected=True header_and_totals=True stale_rejected=True destination_ms={elapsed:F1} timing_held_not_speed=true");
            return 0;
        }
        finally { release.TrySetResult(true); }
    }
}
