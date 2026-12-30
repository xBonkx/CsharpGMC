namespace GmcSmeta.Core.Tests;

public sealed class DeferredLinkedEarlyTabSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }

    [Fact]
    public void EarlyTabStoresOnlyExactUserChoiceAndNeverMovesThePreTicketWriter()
    {
        var nav=Source("EstimateView.DeferredLinkedNavigation.cs");
        Assert.Contains("CanStartDeferredLinkedNavigation(mode,requireTicket:true)",nav);
        Assert.Contains("(requireTicket?DeferredLinkedAnchorTicketCurrent(origin,burst):burst.Accepted.Count==0)",nav);
        var capture=Source("EstimateView.DeferredLinkedEarlyTab.cs");
        var from=capture.IndexOf("private void TryCaptureEarlyLinkedTab",StringComparison.Ordinal);
        var to=capture.IndexOf("private void CompleteEarlyLinkedTabAfterTicket",StringComparison.Ordinal);
        Assert.True(from>=0&&to>from);
        var early=capture[from..to];
        foreach(var fence in new[]{
            "CanStartDeferredLinkedNavigation(mode,requireTicket:false)",
            "Accepted.Count:0,DeferredFinancial:{} origin,LinkedQuantities:{} series,CompanyRows:{Count:1}",
            "roots.Contains(head.Offer.PriorRoot)","series.HasRestCopy(head.Offer.PriorRoot)",
            "series.CanReserve(identity,basis.Original,document,cursor,anchor.Source)",
            "shell.IsCurrentEstimatePage(contract,obj,this)","ReferenceEquals(_estimate,document)",
            "ReferenceEquals(_scopedEstimateIdentity,identity)","ReferenceEquals(_scopedCursor,cursor)",
            "ReferenceEquals(burst.DeferredFinancial,origin)","ReferenceEquals(anchor.Source,anchorSource)",
            "visits==(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit,_totalsFeedVisit)",
            "ReferenceEquals(EstimateGrid.ItemsSource,source)","ReferenceEquals(Keyboard.FocusedElement,focus)",
            "ReferenceEquals(targetRows,targetGrid.ItemsSource)","ReferenceEquals(targetData,mode",
            "origin.Ordered().SequenceEqual(prefix.Select(p=>p.Entry))",
            "ReferenceEquals(p.Token,p.Entry.PriceToken)","p.Entry.Row.OwnsPendingNumericEdit(p.Entry.Field,token)",
            "!HasCellRecovery&&!_serverConflict&&_saveError is null&&_scopedUnresolved is null",
            "_earlyLinkedTabRequest=new(target,mode,burst,origin,focus,Owner)"})
            Assert.Contains(fence,early);
        Assert.DoesNotContain("TryBeginDeferredLinkedNavigation(",early);
        Assert.DoesNotContain("SetCurrentValue(",early);
        Assert.DoesNotContain("EnqueueScopedBurstInput(",early);
        var view=Source("EstimateView.xaml.cs");
        Assert.Contains("System.Windows.Input.MouseButtonEventArgs {ChangedButton:System.Windows.Input.MouseButton.Left}",view);
        Assert.Contains("if (RestorePinnedEditorTab(tab) || tab.IsChecked != true)",view);
        Assert.Contains("if(wasChecked)TryCaptureEarlyLinkedTab(tab);return;",view);
    }

    [Fact]
    public void RetryUsesOnlyTransferredTicketAndExactExistingHandoffThenConsumesOnce()
    {
        var source=Source("EstimateView.CompanyQuantityQueue.cs");
        var enqueue=source.IndexOf("if(!EnqueueScopedBurstInput(burst,id,field,input,name,prepared",StringComparison.Ordinal);
        var complete=source.IndexOf("CompleteEarlyLinkedTabAfterTicket(burst,prepared)",StringComparison.Ordinal);
        Assert.True(enqueue>=0&&complete>enqueue);
        var retry=Source("EstimateView.DeferredLinkedEarlyTab.cs");
        foreach(var fence in new[]{
            "ReferenceEquals(pending.Burst,burst)","burst.Accepted is not [var prior]",
            "ReferenceEquals(prior.Command,prepared)",
            "DeferredLinkedAnchorTicketCurrent(pending.Origin,burst)",
            "Dispatcher.BeginInvoke(DispatcherPriority.Input",
            "if(!ReferenceEquals(_earlyLinkedTabRequest,pending))return",
            "CanStartDeferredLinkedNavigation(pending.Mode,requireTicket:true)",
            "PinnedEditorTab(pending.Target) is not null||!Current()",
            "CancelOwn(); // consume once before changing any visit",
            "if(!TryBeginDeferredLinkedNavigation(pending.Mode))return;",
            "pending.Target.SetCurrentValue(ToggleButton.IsCheckedProperty,true)"
        })Assert.Contains(fence,retry);
        Assert.DoesNotContain("Task.Delay(",retry);
        Assert.DoesNotContain("RaiseEvent(",retry);
        Assert.DoesNotContain("SqlWriteExecutor.",retry);
        Assert.DoesNotContain("ApplyEstimateMode(",retry);
    }

    [Fact]
    public void LaterInputFocusOwnerOrRecoveryCancelsTheOutstandingChoice()
    {
        var shell=Source("MainWindow.DeferredDocumentNavigation.cs");
        foreach(var fence in new[]{"PreviewMouseDown+=(_,_)=>{CancelDeferredDocumentSelection();CancelLinked();}",
            "PreviewKeyDown+=(_,_)=>{CancelDeferredDocumentSelection();CancelLinked();}",
            "PreviewMouseWheel+=(_,_)=>CancelLinked();","PreviewTextInput+=(_,_)=>CancelLinked();",
            "CancelEarlyLinkedTabOnFocus(e.NewFocus)",
            "Deactivated+=(_,_)=>{CancelDeferredDocumentSelection();CancelLinked();}",
            "Closing+=(_,_)=>{CancelDeferredDocumentSelection();CancelLinked();}"})
            Assert.Contains(fence,shell);
        var retry=Source("EstimateView.DeferredLinkedEarlyTab.cs");
        Assert.Contains("!ReferenceEquals(pending.Focus,focus))CancelEarlyLinkedTabRequest()",retry);
        var view=Source("EstimateView.xaml.cs");
        Assert.Contains("if(error)CancelEarlyLinkedTabRequest();",view);
        Assert.Contains("CancelEarlyLinkedTabRequest(); // a later actual selection supersedes",view);
        Assert.Contains("CancelEarlyLinkedTabRequest();",Source("EstimateView.ScopedDiscount.cs"));
    }
}