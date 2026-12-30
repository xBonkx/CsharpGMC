using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using TrashCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    // Only the exact closed populated ordinary KP forward transfer, from a
    // neutral unselected page, can keep the tree's counterpart context route
    // available. Every other operation keeps the existing root lock.
    private sealed class ClosedOrdinaryShellTrash(string connection,string nonce,object server,
        DocRow source,ObjectRow folder,SqlWritePreparedCommand prepared,SqlWriteFeedCursor floor,
        long visit,long generation,long selection)
    {
        internal string Connection{get;}=connection;
        internal string Nonce{get;}=nonce;
        internal object Server{get;}=server;
        internal DocRow Source{get;}=source;
        internal ObjectRow Folder{get;}=folder;
        internal SqlWritePreparedCommand Prepared{get;}=prepared;
        internal SqlWriteFeedCursor Floor{get;}=floor;
        internal long Visit{get;}=visit;
        internal long Generation{get;}=generation;
        internal long Selection{get;}=selection;
        internal bool LayoutActive;
        internal bool NativePending;
    }
    private ClosedOrdinaryShellTrash? _reverseFirstTrash;
    private bool ReverseCopyOnlyActive=>_reverseFirstTrash is {LayoutActive:true} || CopyPairLayoutActive;
    private bool HasForwardTrashToSettle=>_emptyKpTrashBusy||_emptyKpTrashPending is not null;

    private bool ReverseFirstTrashCurrent(ClosedOrdinaryShellTrash first)=>
        !_startupClosed && ReferenceEquals(_reverseFirstTrash,first) &&
        first.Connection==_sqlConnectionString && first.Nonce==ScopedShellNonce &&
        ReferenceEquals(first.Server,_serverConn) &&
        CurrentMode==NavigationMode.Kp && DocumentsWorkspaceSurface.IsVisible &&
        PageHost.Content is null && _openDocumentId is null && NavigationTree.SelectedItem is null &&
        first.Visit==_estimateOpenGeneration && first.Generation==_navigationDataGeneration &&
        first.Selection==_treeSelectionVersion && ScopedShellCursor?.IsCompletedContinuationOf(first.Floor)==true &&
        DocumentLocallyCurrent(first.Source) && _objects.Any(o=>ReferenceEquals(o,first.Folder)) &&
        ClosedOrdinaryOtherShellIdle();

    private ClosedOrdinaryShellTrash? PrepareReverseFirstTrash(DocRow doc,ForwardTrash command,
        SqlWritePreparedCommand prepared,string connection,string nonce,object server)
    {
        if(_reverseFirstTrash is not null || _closedOrdinaryShellCopy is not null ||
            HasKpCopyToSettle || _emptyKpTrashPending is not null || !RootLayout.IsEnabled ||
            !ClosedOrdinaryOtherShellIdle() || _startupClosed || connection!=_sqlConnectionString ||
            nonce!=ScopedShellNonce || !ReferenceEquals(server,_serverConn) ||
            CurrentMode!=NavigationMode.Kp || !DocumentsWorkspaceSurface.IsVisible ||
            PageHost.Content is not null || _openDocumentId is not null || NavigationTree.SelectedItem is not null ||
            !IsKpTrashCandidate(doc) || doc.Positions<=0 || !DocumentLocallyCurrent(doc) ||
            command.Adapter is not TrashCommand {Kind:TrashCommand.PopulatedFixtureKind} ||
            !ReferenceEquals(command.Adapter,prepared.Adapter) || !ReferenceEquals(command.Intent,prepared.Intent) ||
            command.Id!=doc.Id || command.ObjectId!=doc.ObjectId ||
            ScopedShellCursor is not {IsPartial:false} floor || !command.Cursor.IsCompletedContinuationOf(floor) ||
            _objects.SingleOrDefault(o=>o.Id==doc.ObjectId&&!o.Archived) is not {} folder)
            return null;
        return new(connection,nonce,server,doc,folder,prepared,floor,_estimateOpenGeneration,
            _navigationDataGeneration,_treeSelectionVersion);
    }

    private bool CanJoinReverseFirstTrash(DocRow doc)=>
        _reverseFirstTrash is {LayoutActive:true,NativePending:true} first &&
        _closedOrdinaryShellCopy is null && _closedOrdinaryTrashPair is null &&
        _emptyKpTrashPending is {} trash && ReferenceEquals(trash.Command.Adapter,first.Prepared.Adapter) &&
        ReverseFirstTrashCurrent(first) && doc.ObjectId!=first.Source.ObjectId && doc.Id!=first.Source.Id &&
        OrdinaryCopyKp(doc) && IsKpTrashCandidate(doc) && DocumentLocallyCurrent(doc) &&
        _objects.Any(o=>o.Id==doc.ObjectId&&!o.Archived);

    // Keep actual WPF enabled inheritance for the existing header controls,
    // workspace, and splitter. Root is never enabled or toggled by this lease.
    // Only the tree and receipt notices remain interactive, and the tree's
    // context/selection/keyboard entry points are independently restricted.
    private sealed class ReverseCopyOnlyLayoutLease(MainWindow shell,ClosedOrdinaryShellTrash first,
        bool headerEnabled,bool workspaceEnabled,bool splitterEnabled):IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if(disposed)return;disposed=true;
            if(!ReferenceEquals(shell._reverseFirstTrash,first))return;
            first.LayoutActive=false;
            shell._reverseFirstTrash=null;
            if(!shell._startupClosed)
            {
                shell.SidebarHeaderControls.IsEnabled=headerEnabled;
                shell.WorkspaceControls.IsEnabled=workspaceEnabled;
                shell.SidebarSplitter.IsEnabled=splitterEnabled;
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    private IDisposable EnterReverseCopyOnlyLayout(ClosedOrdinaryShellTrash first)
    {
        if(_reverseFirstTrash is not null||!RootLayout.IsEnabled)
            throw new SqlWriteDependencyException("Рабочая область изменилась перед переносом КП.");
        var lease=new ReverseCopyOnlyLayoutLease(this,first,SidebarHeaderControls.IsEnabled,
            WorkspaceControls.IsEnabled,SidebarSplitter.IsEnabled);
        _reverseFirstTrash=first;
        first.LayoutActive=true;
        try
        {
            SidebarHeaderControls.IsEnabled=false;
            WorkspaceControls.IsEnabled=false;
            SidebarSplitter.IsEnabled=false;
            CommandManager.InvalidateRequerySuggested();
            if(!ReverseFirstTrashCurrent(first))
                throw new SqlWriteDependencyException("Рабочая область изменилась перед переносом КП.");
            return lease;
        }
        catch{lease.Dispose();throw;}
    }

    private ContextMenu BuildReverseCopyOnlyMenu(TreeViewItem? target)
    {
        if(CopyPairLayoutActive)return BuildClosedOrdinaryCopyPairMenu();
        var menu=new ContextMenu();
        if(_reverseFirstTrash is not {LayoutActive:true} first || target?.Tag is not DocRow doc)
        {
            menu.Items.Add(new MenuItem{Header="Выполняется перенос КП в корзину",IsEnabled=false});
            return menu;
        }
        bool Current()=>ReferenceEquals(_reverseFirstTrash,first) && CanJoinReverseFirstTrash(doc) &&
            ScopedShellNonce==first.Nonce && _documentNodes.TryGetValue(doc.Id,out var node) &&
            ReferenceEquals(node,target) && ReferenceEquals(node.Tag,doc);
        var item=ContextMenuIcons.Create("Создать копию КП (вариант)…","Duplicate",false);
        item.ToolTip="Независимое копирование этого объекта не подтверждено; дождитесь переноса КП.";
        ToolTipService.SetShowOnDisabled(item,true);
        if(Current()&&CanPrepareOwnedKpCopyFromTree(doc))
            BindOwnedKpCopyFromTree(menu,item,doc,first.Nonce,Current);
        menu.Items.Add(item);
        AddClosedOrdinarySecondTrash(menu,target,doc);
        return menu;
    }

    // The expander is inside HeaderBorder in the real WPF template.
    // Preserve expansion/scrolling, but not header selection/focus.
    private bool ReverseTreeExpander(DependencyObject? hit)
    {
        for(var node=hit;node is not null&&node!=NavigationTree;)
        {
            if(node is ToggleButton{Name:"Expander"})return true;
            if(node is TreeViewItem)return false;
            node=node is Visual || node is System.Windows.Media.Media3D.Visual3D ?
                VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private bool HandleReverseCopyOnlyTreeInput(RoutedEventArgs e)
    {
        if(!ReverseCopyOnlyActive)return false;
        if(e is MouseButtonEventArgs{ChangedButton:MouseButton.Left} mouse &&
            NavigationHeaderFrom(mouse.OriginalSource as DependencyObject) is not null &&
            !ReverseTreeExpander(mouse.OriginalSource as DependencyObject))
            e.Handled=true;
        if(e is KeyboardFocusChangedEventArgs{NewFocus:TreeViewItem})e.Handled=true;
        return true;
    }

    private bool RefuseReverseCopyOnlySelection(TreeViewItem node)
    {
        if(!ReverseCopyOnlyActive)return false;
        // UIA/programmatic selection can bypass PreviewMouseLeftButtonDown.
        // Never navigate. Selection generation already advanced, deliberately
        // invalidating any earlier pair review. Restore neutral selection only
        // if no other user action/page change supersedes this notification.
        var visit=_estimateOpenGeneration;
        var selection=_treeSelectionVersion;
        Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
        {
            if(_startupClosed||visit!=_estimateOpenGeneration||selection!=_treeSelectionVersion||
                PageHost.Content is not null||_openDocumentId is not null||!ReferenceEquals(NavigationTree.SelectedItem,node))return;
            var syncing=_syncingNavigation;_syncingNavigation=true;
            try{node.IsSelected=false;}finally{_syncingNavigation=syncing;}
        }));
        return true;
    }

    private bool RefuseReverseCopyOnlyKeyboard(KeyEventArgs e)
    {
        if(!ReverseCopyOnlyActive)return false;
        if(e.Key==Key.F5&&Keyboard.Modifiers==ModifierKeys.None)
        {
            if(_closedOrdinaryCopyPair is {LayoutActive:true} pair)RenderCopyPairNotice(pair);
            else ShowKpTrashBusyOnRefresh();
        }
        e.Handled=true;
        return true;
    }
}
