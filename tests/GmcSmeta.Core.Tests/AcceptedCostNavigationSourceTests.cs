namespace GmcSmeta.Core.Tests;

public sealed class AcceptedCostNavigationSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }
    [Fact]
    public void AcceptedOwnerRemainsBoundToExactViewDocumentConnectionAndUndo()
    {
        var editor=Source("EstimateView.AcceptedCostWrite.cs");
        foreach(var guard in new[]{"_scopedReadNonce is null","_contractId == contract","_sqlConnectionString == connection","EstimateWriteStateCurrent()",
            "ReferenceEquals(undo, MainWindow.Undo)","_saveClosingHost is MainWindow host","host.OwnsAcceptedCostWrite(this, contract, _objectId)"})
            Assert.Contains(guard,editor);
        var host=Source("MainWindow.AcceptedCostWrite.cs");
        foreach(var guard in new[]{"SqlWritesEnabled && !_startupClosed","_estimateCache.TryGetValue(contract, out var owned)",
            "ReferenceEquals(owned, page)","o.Id == objectId && !o.Archived","d.Id == contract && d.ObjectId == objectId",
            "!d.StageRest && !d.IsKpArchived"})Assert.Contains(guard,host);
        Assert.DoesNotContain("_openDocumentId == contract",host);
    }
    [Fact]
    public void NewAdmissionStillRequiresActivePageAndOwnQueueReadiness()
    {
        Assert.Contains("MaterialsWriteContextCurrent => ActiveEstimateWriter()",Source("EstimateView.Materials.cs"));
        Assert.Contains("_visibleEstimateMode == \"materials\"",Source("EstimateView.Materials.cs"));
        Assert.Contains("MaterialsRevisionReady && CostTabCanQueue(\"materials\")",Source("EstimateView.Materials.Queue.cs"));
        var summary=Source("EstimateView.CostSummary.cs");
        Assert.Contains("SummaryWriteReady => _scopedReadNonce is null && _visibleEstimateMode == \"summary\"",summary);
        Assert.Contains("SummarySnapshotReady && !_summarySupplierDialogOpen && ActiveEstimateWriter()",summary);
        Assert.Contains("EstimateWriteStateCurrent() && ActiveEstimateDeleteWriter()",Source("EstimateView.CommandSelection.cs"));
        var costQueue = Source("EstimateView.CostTabQueue.cs");
        var admission = costQueue.IndexOf("if (!ActiveEstimateWriter() || _visibleEstimateMode != mode || !CostTabCanQueue(mode))", StringComparison.Ordinal);
        var enqueue = costQueue.IndexOf("queue.Enqueue(", StringComparison.Ordinal);
        Assert.True(admission >= 0 && enqueue > admission);
        Assert.Contains("RejectUnsentLegacyInput(recovery);", costQueue[admission..enqueue]);
    }
    [Fact]
    public void DrainsKeepRevisionAndSqlReceiptGuardsWhileUsingAcceptedOwner()
    {
        foreach(var file in new[]{"EstimateView.CostTabQueue.cs","EstimateView.CostSummary.Queue.cs"})
        {
            var code=Source(file);
            Assert.Contains("AcceptedCostWriteCurrent(contract, connection, undo)",code);
            Assert.Contains("_serverRevision != revision",code);
            Assert.Contains("_serverConflict",code);
            Assert.Contains("if (!result.Saved)",code);
            Assert.Contains("undo?.RecordChange(contract, before, after);",code);
            Assert.Contains("ResumeCostViewAfterSave(",code);
        }
    }
    [Fact]
    public void TabChangesNoLongerDeferMaterialsSummaryAndCloseGuardStaysOnWindow()
    {
        var code=Source("EstimateView.xaml.cs");
        Assert.DoesNotContain("if (_summaryCellWorkerActive && mode != \"summary\")",code);
        Assert.Contains("if (_costTabSavingMode is \"totals\")",code);
        var close=Source("EstimateView.QueueSave.cs");
        Assert.Contains("ReferenceWindowOperation.ProtectAncestorClose(host, SaveHost_Closing, includeWindow: true)",close);
        Assert.Contains("_saveAncestorCloseGuard?.Dispose();",close);
        Assert.Contains("if (!force && (HasCellRecovery || HasScopedCloseBarrier)) return;",close);
        Assert.Contains("host.Closed += SaveHost_Closed;",close);
        Assert.Contains("_saveClosingHost.Closed -= SaveHost_Closed;",close);
        var closed=close.IndexOf("private void SaveHost_Closed(",StringComparison.Ordinal);
        var closing=close.IndexOf("private void SaveHost_Closing(",StringComparison.Ordinal);
        Assert.True(closed>=0 && closing>closed);
        Assert.Contains("DetachSaveCloseGuard(force: true);",close[closed..closing]);
        Assert.DoesNotContain("DetachSaveCloseGuard(",close[closing..]);
        var barrier=close.IndexOf("if (HasScopedCloseBarrier)",closing,StringComparison.Ordinal);
        var disposition=close.IndexOf("var disposition = EstimateEditorPolicy.CloseDisposition",closing,StringComparison.Ordinal);
        Assert.True(barrier > closing && disposition > barrier);
        Assert.Contains("e.Cancel = true;",close[barrier..disposition]);
        Assert.Contains("return;",close[barrier..disposition]);
        foreach(var pending in new[]{"_scopedUnresolved is not null","_scopedConfirmedReadback is not null",
            "_scopedCellReadbacks.Count != 0","_scopedStageReadbacks.Count != 0","_saveAwaitingReadback","_stageReadbackRequired"})
            Assert.Contains(pending,close[..close.IndexOf("// Invoked by ContractCellSaveQueue",StringComparison.Ordinal)]);
        Assert.Contains("HasCellRecovery && MessageBox.Show(",close);
        Assert.DoesNotContain("SaveHost_Closing",Source("MainWindow.xaml.cs"));
    }
    [Fact]
    public void ConfirmedCostInputReleasesOnlyTheUnneededRetiredWindowGuard()
    {
        var code=Source("EstimateView.AcceptedCostWrite.cs");
        Assert.Contains("!HasUnsettledCacheWrites && !HasCellRecovery",code);
        Assert.Contains("!HasActiveEstimateEdit() && !HasActiveCostGridEdit()",code);
        Assert.Contains("DetachSaveCloseGuard(force: true);",code);
        foreach(var file in new[]{"EstimateView.CostTabQueue.cs","EstimateView.CostSummary.Queue.cs"})
        {
            var drain=Source(file);
            var cleanup=drain.LastIndexOf("Interlocked.Decrement(ref _pendingWrites)",StringComparison.Ordinal);
            var success=drain.IndexOf("DetachConfirmedCostCloseGuard();",cleanup,StringComparison.Ordinal);
            Assert.True(cleanup>=0 && success>cleanup);
            Assert.Contains("if (failed) RunRequestedRefreshNow();",drain[cleanup..success]);
        }
    }
    [Fact]
    public void MaterialsFinishesOnlyAnIdleRowWithoutClosingTheNextActiveEditor()
    {
        var materials=Source("EstimateView.Materials.cs");
        var start=materials.IndexOf("private void MaterialsGrid_CellEditEnding",StringComparison.Ordinal);
        var end=materials.IndexOf("private void MaterialsFilter_Click",start,StringComparison.Ordinal);
        var handler=materials[start..end];
        Assert.Contains("DispatcherPriority.Loaded",handler);
        Assert.Contains("if(grid is null || visit!=_materialsFeedVisit || !ReferenceEquals(source,grid.ItemsSource))return;",handler);
        Assert.Contains("GridEditInteraction.FinishRowAfterCellEdit(grid, e",handler);
        Assert.Contains("visit == _materialsFeedVisit && ReferenceEquals(grid, MaterialsGrid)",handler);
        Assert.Contains("_ = MaterialsCommitAsync(column, row, ids, text);",handler);
        var shared=Source("GridEditInteraction.cs");
        var defer=shared[shared.IndexOf("internal static void FinishRowAfterCellEdit",StringComparison.Ordinal)..
            shared.IndexOf("internal static bool FinishIdleRowEdit",StringComparison.Ordinal)];
        Assert.Contains("if (Current() && !e.Cancel",defer);
        Assert.Contains("var ending=EndingNativeEditor(grid,e);",defer);
        Assert.Contains("current is null || ending is not null && ReferenceEquals(ending,AcceptedCurrentEditor(grid))",defer);
        Assert.Contains("ReferenceEquals(view.CurrentEditItem,row)",defer);
        Assert.Contains("FinishIdleRowEdit(grid,Current)",defer);
        var finish=shared[shared.IndexOf("internal static bool FinishIdleRowEdit",StringComparison.Ordinal)..];
        Assert.Contains("if(!FinishAcceptedCurrentEditor(grid,ownerCurrent))return false;",finish);
        Assert.Contains("if (EditingCellContent(grid) is not null || HasUnacceptedTrackedEditor(grid)) return false;",finish);
        var accepted=shared[shared.IndexOf("private static NativeEditor? AcceptedCurrentEditor",StringComparison.Ordinal)..
            shared.IndexOf("private static bool HasTrackedEditingCell",StringComparison.Ordinal)];
        Assert.Contains("is not {Accepted:true} ticket",accepted);
        Assert.Contains("!ReferenceEquals(ticket.Element,element) || !ticket.Mounted(grid)",accepted);
        Assert.Contains("if(AcceptedCurrentEditor(grid) is not {} ticket || ownerCurrent?.Invoke()==false)return false;",accepted);
        Assert.Contains("ReferenceEquals(ticket.Source,grid.ItemsSource)",accepted);
        Assert.Contains("ReferenceEquals(ticket.Item,grid.CurrentCell.Item) && ReferenceEquals(ticket.Column,grid.CurrentCell.Column)",accepted);
        Assert.Contains("SameCell() && ReferenceEquals(AcceptedCurrentEditor(grid),ticket)",accepted);
        Assert.Contains("grid.CommitEdit(DataGridEditingUnit.Cell,true) && SameCell() && EditingCellContent(grid) is null",accepted);
    }
}
