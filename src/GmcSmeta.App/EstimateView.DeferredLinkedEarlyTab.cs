using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One retained user's tab choice; only an actual transferred anchor
    // ticket can consume it. Never a writer, reader or extra tab authority.
    private sealed record EarlyLinkedTabRequest(RadioButton Target,string Mode,ScopedCellBurst Burst,
        DeferredFinancialTail Origin,IInputElement? Focus,Func<bool> Owner);
    private EarlyLinkedTabRequest? _earlyLinkedTabRequest;

    internal void CancelEarlyLinkedTabRequest()
    {
        if(_earlyLinkedTabRequest is null)return;
        _earlyLinkedTabRequest=null;
        StartupTrace.Mark("deferred_linked_early_tab_canceled");
    }

    internal void CancelEarlyLinkedTabOnFocus(IInputElement? focus)
    {
        if(_earlyLinkedTabRequest is {} pending&&!ReferenceEquals(pending.Focus,focus))CancelEarlyLinkedTabRequest();
    }

    // Only the explicit tab preview/Checked entry calls this. The ordinary
    // navigation predicate always requires a real transferred ticket.
    private void TryCaptureEarlyLinkedTab(RadioButton target)
    {
        CancelEarlyLinkedTabRequest();
        string? mode=PassiveFinancialMode(target);
        if(mode is not ("materials" or "summary")||target.IsChecked==true||!target.IsVisible||!target.IsEnabled||
            EstimateModeTab.IsChecked!=true||!CanStartDeferredLinkedNavigation(mode,requireTicket:false)||
            _scopedCellBurst is not {Accepted.Count:0,DeferredFinancial:{} origin,LinkedQuantities:{} series,CompanyRows:{Count:1} roots} burst||
            origin.Reservation is not {} head||!roots.Contains(head.Offer.PriorRoot)||
            _estimate is not {} document||_scopedEstimateFinancial is not {} basis||
            _scopedEstimateIdentity is not {} identity||_scopedCursor is not {} cursor||_scopedReadNonce is not {} nonce||
            !ReferenceEquals(basis.LinkedQuantities,series)||!series.HasRestCopy(head.Offer.PriorRoot)||
            head.Offer.PriorRoot is <=0 or >int.MaxValue||!RowViewIndex.ByPositionId.TryGetValue((int)head.Offer.PriorRoot,out var anchor)||
            !LinkedPhysicalRootEditor(anchor)||!series.CanReserve(identity,basis.Original,document,cursor,anchor.Source)||
            Window.GetWindow(this) is not MainWindow shell||!shell.IsActive||!shell.IsCurrentEstimatePage(_contractId,_objectId,this)||
            EditingPendingPercentHeader||new[]{SmrEdit,TransportEdit,PnrEdit}.Any(b=>b.IsVisible&&b.IsKeyboardFocusWithin&&!b.IsReadOnly&&b.IsEnabled)||
            HasCellRecovery||_serverConflict||_saveError is not null||_scopedUnresolved is not null)return;
        var prefix=origin.Ordered().Select(e=>(Entry:e,Token:e.PriceToken)).ToArray();
        if(prefix.Length==0||prefix.Any(p=>p.Token is null||!p.Entry.Row.OwnsPendingNumericEdit(p.Entry.Field,p.Token)))return;
        var focus=Keyboard.FocusedElement;
        var connection=_sqlConnectionString;var contract=_contractId;var obj=_objectId;var session=_scopedSession;
        var visits=(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit,_totalsFeedVisit);
        var source=EstimateGrid.ItemsSource;var anchorSource=anchor.Source;
        var targetGrid=mode=="materials"?MaterialsGrid:SummaryGrid;
        var targetBasis=mode=="materials"?_scopedMaterialsFinancial:_scopedSummaryFinancial;
        var targetCursor=mode=="materials"?_scopedMaterialsCursor:_scopedSummaryCursor;
        object? targetData=mode=="materials"?_materialsData:_costSummaryData;
        var targetRows=targetGrid?.ItemsSource;
        if(targetGrid is null||targetBasis is null||targetCursor is null||targetData is null||targetRows is null)return;
        bool Owner()=>
            !_detached&&IsLoaded&&IsVisible&&IsEnabled&&shell.IsActive&&
            ReferenceEquals(Window.GetWindow(this),shell)&&shell.IsCurrentEstimatePage(contract,obj,this)&&
            _contractId==contract&&_objectId==obj&&_scopedSession==session&&_scopedReadNonce==nonce&&_sqlConnectionString==connection&&
            ReferenceEquals(_estimate,document)&&ReferenceEquals(_scopedEstimateFinancial,basis)&&ReferenceEquals(_scopedEstimateIdentity,identity)&&
            ReferenceEquals(_scopedCursor,cursor)&&ReferenceEquals(_scopedCellBurst,burst)&&ReferenceEquals(burst.DeferredFinancial,origin)&&
            ReferenceEquals(burst.LinkedQuantities,series)&&ReferenceEquals(anchor.Source,anchorSource)&&LinkedPhysicalRootEditor(anchor)&&
            visits==(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit,_totalsFeedVisit)&&
            ReferenceEquals(EstimateGrid.ItemsSource,source)&&ReferenceEquals(Keyboard.FocusedElement,focus)&&
            target.IsVisible&&target.IsEnabled&&target.IsChecked!=true&&EstimateModeTab.IsChecked==true&&
            ReferenceEquals(targetGrid,mode=="materials"?MaterialsGrid:SummaryGrid)&&ReferenceEquals(targetRows,targetGrid.ItemsSource)&&
            ReferenceEquals(targetBasis,mode=="materials"?_scopedMaterialsFinancial:_scopedSummaryFinancial)&&
            ReferenceEquals(targetCursor,mode=="materials"?_scopedMaterialsCursor:_scopedSummaryCursor)&&
            ReferenceEquals(targetData,mode=="materials"?(object?)_materialsData:_costSummaryData)&&
            origin.Ordered().SequenceEqual(prefix.Select(p=>p.Entry))&&
            prefix.All(p=>ReferenceEquals(p.Token,p.Entry.PriceToken)&&p.Token is {} token&&p.Entry.Row.OwnsPendingNumericEdit(p.Entry.Field,token))&&
            !HasCellRecovery&&!_serverConflict&&_saveError is null&&_scopedUnresolved is null&&
            !EditingPendingPercentHeader&&GridEditInteraction.EditingCellContent(EstimateGrid) is null;
        if(!Owner())return;
        _earlyLinkedTabRequest=new(target,mode,burst,origin,focus,Owner);
        StartupTrace.Mark("deferred_linked_early_tab_captured");
    }

    // Called after EnqueueScopedBurstInput has returned true and has already
    // appended the immutable command and invoked its existing native preview.
    // The local cosmetic handoff must never make that writer fail.
    private void CompleteEarlyLinkedTabAfterTicket(ScopedCellBurst burst,SqlWritePreparedCommand prepared)
    {
        if(_earlyLinkedTabRequest is not {} pending)return;
        void CancelOwn(){if(ReferenceEquals(_earlyLinkedTabRequest,pending))CancelEarlyLinkedTabRequest();}
        try
        {
            if(!ReferenceEquals(pending.Burst,burst)||!pending.Owner()||
                burst.Accepted is not [var prior]||!ReferenceEquals(prior.Command,prepared)||
                !DeferredLinkedAnchorTicketCurrent(pending.Origin,burst))
            {CancelOwn();return;}
            _=Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
            {
                if(!ReferenceEquals(_earlyLinkedTabRequest,pending))return;
                try
                {
                    bool Current()=>pending.Owner()&&CanStartDeferredLinkedNavigation(pending.Mode,requireTicket:true)&&
                        DeferredLinkedAnchorTicketCurrent(pending.Origin,burst);
                    // The pinned handler can finish a harmless idle row. It
                    // never cancels a real editor on this exact capture.
                    if(!Current()||PinnedEditorTab(pending.Target) is not null||!Current())
                    {CancelOwn();return;}
                    CancelOwn(); // consume once before changing any visit
                    // Call the exact existing handoff directly (no general
                    // ApplyEstimateMode fallback if a cover cannot be shown).
                    if(!TryBeginDeferredLinkedNavigation(pending.Mode))return;
                    // The native handoff already observed both actual
                    // panels. Sync the radio without simulating input or
                    // re-entering the general navigation handler.
                    _restoringEditorTab=true;
                    try{pending.Target.SetCurrentValue(ToggleButton.IsCheckedProperty,true);}
                    finally{_restoringEditorTab=false;}
                    StartupTrace.Mark("deferred_linked_early_tab_auto_moved");
                }
                catch(Exception ex){CancelOwn();System.Diagnostics.Trace.WriteLine(ex);}
            }));
        }
        catch(Exception ex){CancelOwn();System.Diagnostics.Trace.WriteLine(ex);}
    }
}