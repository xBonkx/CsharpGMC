using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private sealed record DeferredDocumentSelection(EstimateView Editor,DocRow Source,DocRow Destination,
        TreeViewItem Target,WorkspaceNavigationPolicy.TreeSelectionOwner Owner,IInputElement? Focus,Func<bool> Confirmed);
    private DeferredDocumentSelection? _deferredDocumentSelection;
    private const string DeferredDocumentSelectionHint="Выбранное КП откроется после сверки сохранения.";

    private void InitializeDeferredDocumentSelection()
    {
        // Any subsequent explicit user action cancels the last click before the
        // navigation tree can replace it with a new eligible header click.
        PreviewMouseDown+=(_,_)=>CancelDeferredDocumentSelection();
        PreviewKeyDown+=(_,_)=>CancelDeferredDocumentSelection();
        PreviewGotKeyboardFocus+=(_,e)=>
        {
            if(_deferredDocumentSelection is {} pending&&!ReferenceEquals(e.NewFocus,pending.Focus))
                CancelDeferredDocumentSelection();
        };
        Deactivated+=(_,_)=>CancelDeferredDocumentSelection();
        Closing+=(_,_)=>CancelDeferredDocumentSelection();
    }

    private void CancelDeferredDocumentSelection(EstimateView? editor=null)
    {
        if(_deferredDocumentSelection is not {} pending || editor is not null&&!ReferenceEquals(editor,pending.Editor))return;
        _deferredDocumentSelection=null;
        if(StatusText.Text==DeferredDocumentSelectionHint)StatusText.Text="";
        if(NavigationRefusal.Text==DeferredDocumentSelectionHint)
        {
            NavigationRefusal.Text="";
            NavigationRefusal.Visibility=Visibility.Collapsed;
        }
    }

    internal void CancelDeferredDocumentSelectionFromEditor(EstimateView editor)=>CancelDeferredDocumentSelection(editor);

    private static bool DeferredOrdinaryKp(DocRow doc)=>doc is {Kind:"kp",IsStage:false,StageRest:false,
        IsKpArchived:false,Locked:false,BaseContractId:null};

    private bool TryRetireCleanSidebarRead(EstimateView editor,DocRow destination)
    {
        if(!DeferredOrdinaryKp(destination)||editor.HasUnsettledCacheWrites||editor.HasCellRecovery||
            ScopedShellNonce is not {} nonce||_sqlConnectionString is not {} connection)return false;
        return editor.TryRetireHiddenMaterialsPrewarmForDocumentDeparture(connection,nonce);
    }

    private bool TryDeferDocumentSelection(EstimateView editor,DocRow source,DocRow destination,TreeViewItem target)
    {
        if(!DeferredOrdinaryKp(source)||!DeferredOrdinaryKp(destination)||source.Id==destination.Id||
            editor.CaptureConfirmedNumericDeparture() is not {} confirmed ||
            _documentNodes.GetValueOrDefault(source.Id) is not {} from||!from.IsSelected||
            !ReferenceEquals(NavigationTree.SelectedItem,from)||!ReferenceEquals(target.Tag,destination)||
            !IsEnabled||Application.Current.Windows.OfType<Window>().Any(w=>w.IsVisible&&ReferenceEquals(w.Owner,this)))return false;
        _deferredDocumentSelection=new(editor,source,destination,target,CaptureTreeSelectionOwner(),Keyboard.FocusedElement,confirmed);
        ShowNavigationRefusal(DeferredDocumentSelectionHint);
        return true;
    }

    // Only the existing terminal native estimate readback calls this handoff.
    // No timer, polling, background writer, detached edit owner or write retry.
    internal void CompleteDeferredDocumentSelection(EstimateView editor)
    {
        if(_deferredDocumentSelection is not {} pending||!ReferenceEquals(pending.Editor,editor))return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
        {
            if(!ReferenceEquals(_deferredDocumentSelection,pending))return;
            bool Current()=>!_startupClosed&&_ready&&!_syncingNavigation&&IsEnabled&&
                ReferenceEquals(PageHost.Content,editor)&&_openDocumentId==pending.Source.Id&&
                pending.Owner.Matches(CaptureTreeSelectionOwner())&&editor.MatchesDocumentIdentity(pending.Source)&&
                _documentNodes.TryGetValue(pending.Destination.Id,out var target)&&ReferenceEquals(target,pending.Target)&&
                ReferenceEquals(target.Tag,pending.Destination)&&ReferenceEquals(Keyboard.FocusedElement,pending.Focus)&&
                !Application.Current.Windows.OfType<Window>().Any(w=>w.IsVisible&&ReferenceEquals(w.Owner,this));
            if(!Current()||!pending.Confirmed())
            {CancelDeferredDocumentSelection(editor);return;}
            if(!editor.CanTransferDocument)TryRetireCleanSidebarRead(editor,pending.Destination);
            if(!Current()||!pending.Confirmed()||!editor.CanTransferDocument||!CanLeaveScopedEstimate())
            {CancelDeferredDocumentSelection(editor);return;}
            CancelDeferredDocumentSelection(editor);
            OpenEstimate(pending.Destination.Id);
        }));
    }
}
