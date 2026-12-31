using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateReloadSchedulingSourceTests
{
    [Fact]
    public void OwnSingleEstimateNoteCanUseExistingExactSparseReadback()
    {
        var source = ReadApp("EstimateView.ScopedCells.cs");
        var capture = source.Split("private CellReadback? CaptureCellReadback()")[1]
            .Split("private ScopedCells? ReadCellOriginals")[0];
        Assert.Contains("IsDirectEstimateTextReadback: true", capture);
        Assert.Contains("note.Intent.Changes[0].Target.Field == \"note\"", capture);
        Assert.Contains("single.Command.Intent.ProtocolEpoch == cursor.ProtocolEpoch", capture);
        Assert.Contains("[(single.Command.Adapter,single.Receipt)]", capture);
        Assert.Contains("basis.Cells.Notes.ContainsKey(target.Id)", source);
        Assert.Contains("fresh.MatchesReceipt(w.Adapter, w.Receipt)", source);
    }

    [Fact]
    public void Audit2500ReusesStageRowsRestoresEscapeAndPreparesGroupsOffDispatcher()
    {
        var grid = ReadApp("EstimateView.xaml.cs");
        Assert.Contains("Reconcile(previousRows, est.Rows, allowReuse: true,\n                    ordinarySale:OrdinarySalePublication<EstimateRow>.OpeningAccessor(est),\n                    retainedPrice:CaptureDeferredPriceOverlay(est,scopedInsert,request), insertedSlot:insertedSlot,removedSlot:removedSlot)", grid);
        Assert.Contains("var insertedSlot = ConfirmedSectionSlot(est,previousRows.Count);",grid);
        var deferred=ReadApp("EstimateView.DeferredFinancialCell.cs");
        Assert.Contains("!ReferenceEquals(read.Estimate,document)",deferred);
        Assert.Contains("!ReferenceEquals(read.ScopedCursor,_scopedCursor)",deferred);
        Assert.Contains("!ReferenceEquals(read.Financial,_scopedEstimateFinancial)",deferred);
        Assert.Contains("handoff.Request==request&&ReferenceEquals(handoff.Loaded,read)",deferred);
        Assert.Contains("!tail.Row.OwnsPendingNumericEdit(tail.Field,token)",deferred);
        Assert.Contains("!tail.MatchesRebase(basis,read.IdentityCells,document,document.Rows[index],prior)",deferred);
        Assert.Contains("!tail.MatchesUnchanged(basis,read.IdentityCells,document,document.Rows[index])",deferred);
        Assert.Contains("drain.Active.MatchesReceipt(before,drain.BeforeIdentity,pending.Command,pending.Receipt,_scopedSession)",deferred);
        Assert.Contains("ReferenceEquals(_scopedUndo[^1].Command,pending.Command)",deferred);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession,pending.Command.Intent,_scopedUndo[^1].Result)",deferred);
        Assert.Contains("drain.Active.MatchesReadback(before,basis,pending.Command)",deferred);
        Assert.Contains("!retained.TryAdd(index,new(tail.Row,document.Rows[index],token,tail.Field))",deferred);
        Assert.Contains("Reservation!.MatchesRebase(current.Original,document,row,prior)",deferred);
        Assert.Contains("Reservation!.MatchesUnchangedTarget(current.Original,document,row)",deferred);
        Assert.Contains("Reservation!.MatchesPrepared(before.Original,writer)",deferred);
        Assert.Contains("writer.MatchesReadback(after.Original)",deferred);
        var index=ReadApp("EstimateRowViewIndex.cs");
        Assert.Contains("!ReferenceEquals(exact.Row,previous[i])||!ReferenceEquals(exact.Next,sources[i])",index);
        Assert.Contains("previous[i].TryReuseAuthoritative(sources[i],ordinarySale?.Invoke(sources[i]),exact?.Edit,exact?.Field??\"price\")",index);
        var row=ReadApp("EditableEstimateRow.cs");
        Assert.Contains("retainedPrice is not null&&!OwnsPendingNumericEdit(retainedField,retainedPrice)",row);
        Assert.Contains("_pricePreview?.OwnsPaint(token,false)==true",row);
        Assert.Contains("(retainedField!=\"price\"||retainedPrice is null||!OwnsPendingPriceEdit(retainedPrice))&&_pricePreview?.Clear() == true",row);
        Assert.Contains("if(field!=retainedField||retainedPrice is null||!slot.OwnsPaint(retainedPrice,false))cleared |= slot.Clear();",row);
        Assert.DoesNotContain("_inlineStagesOn && !deleteReadback", grid);
        Assert.Contains("cancelled.TryReuseAuthoritative(cancelled.Source)", ReadApp("EstimateView.Cells.cs"));
        var graph = ReadApp("EstimateView.FinancialGraph.cs");
        var groupWorker=graph.IndexOf("var prepared = await Task.Run",StringComparison.Ordinal);
        var groupPrepare=graph.IndexOf("var groupedCommand = PrepareScopedNumeric(field, inputs, cells!, nonce!, session, key, formulaCreationFromEstimateEditor: true);",groupWorker,StringComparison.Ordinal);
        var groupReturn=graph.IndexOf("return groupProof is null ? WithFinancialDisplay(groupedCommand) : groupedCommand;",groupPrepare,StringComparison.Ordinal);
        var workerComplete=graph.IndexOf("_scopedWritePending = false;",groupReturn,StringComparison.Ordinal);
        Assert.True(groupWorker>=0&&groupPrepare>groupWorker&&groupReturn>groupPrepare&&workerComplete>groupReturn);
        Assert.Contains("if (!displayedMembers.SequenceEqual(ids)) throw new SqlWriteDependencyException",graph[groupPrepare..groupReturn]);
        Assert.Contains("await Task.Run(() => clipboardPrice", ReadApp("EstimateView.Work.cs"));
    }

    private static string ReadEditor()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null &&
            !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.xaml.cs"))
            .Replace("\r\n", "\n");
    }

    [Fact]
    public void ReattachFloorRejectsIntermediateVersionWithoutAdvancingDisplayedHistory()
    {
        var epoch = Guid.NewGuid();
        SqlWriteFeedCursor At(long version) => new(epoch, version, 2, 123);
        var displayed = At(90);
        var observed = At(95);
        var shell = At(130);
        var floor = SqlFeedSnapshot.RequireRecoveryBasis(At(60), shell);
        Assert.Same(shell, SqlFeedSnapshot.RequireRecoveryBasis(floor, At(100)));
        var basis = SqlFeedSnapshot.RequireRecoveryBasis(floor,
            SqlFeedSnapshot.RequireRecoveryBasis(displayed, observed));
        Assert.Same(shell, basis);
        Assert.NotSame(observed, basis);
        Assert.False(At(100).IsCompletedContinuationOf(basis));
        Assert.True(At(130).IsCompletedContinuationOf(basis));
        Assert.True(At(135).IsCompletedContinuationOf(basis));
        var unfinished = new SqlWriteFeedCursor(epoch, 130, 2, 123, 140, 135, Guid.NewGuid());
        Assert.False(unfinished.IsCompletedContinuationOf(basis));
        Assert.False(new SqlWriteFeedCursor(epoch, 140, 2, 456).IsCompletedContinuationOf(basis));
        Assert.False(SqlFeedSnapshot.CannotRetainHistory(shell, displayed, 90));
        Assert.True(SqlFeedSnapshot.CannotRetainHistory(shell, displayed, 91));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFeedSnapshot.RequireRecoveryBasis(floor,
            new SqlWriteFeedCursor(Guid.NewGuid(), 135, 2, 123)));
    }

    [Fact]
    public void CachedEstimateReattachCarriesShellFloorButNeverUsesItAsEvidenceOfDisplayedRows()
    {
        var route = ReadApp("MainWindow.SqlServer.cs");
        var attach = route.IndexOf("page.RequireScopedRefreshOnAttach(cursor,linkedOpening);", StringComparison.Ordinal);
        Assert.True(attach > route.IndexOf("var cursor = RequireScopedShellCursor();", StringComparison.Ordinal));
        var owned = ReadApp("EstimateView.ScopedDiscount.cs");
        Assert.Contains("RequireRecoveryBasis(_scopedAttachFloor ?? _scopedLaunchCursor, shellCursor)", owned);
        // The shell's newer watermark is a publication floor, not the
        // origin of a feed proving that this editor's old rows are unchanged.
        var basis = owned.IndexOf("RequireRecoveryBasis(requiredDisplayed, requiredObserved)", StringComparison.Ordinal);
        var floor = owned.IndexOf("RequireRecoveryBasis(attachFloor, cachedBasis)", StringComparison.Ordinal);
        var probe = owned.IndexOf("ReferenceEquals(probeCursor, cachedBasis)", StringComparison.Ordinal);
        var query = owned.IndexOf("probeCursor: checkCells || checkMarkup || checkWorkHistory || checkOrdinaryWork || checkGroupLabel ? requiredDisplayed : mayReuse ? probeCursor : null", StringComparison.Ordinal);
        var verifyFloor = owned.IndexOf("!cursor.IsCompletedContinuationOf(recoveryBasis)", StringComparison.Ordinal);
        var noChange = owned.IndexOf("if (mayReuse && checkpoint.Unchanged)", StringComparison.Ordinal);
        Assert.True(basis >= 0 && floor > basis && probe > floor && query > probe &&
            verifyFloor > query && noChange > verifyFloor);
        Assert.Contains("var checkWorkHistory=capturedWorkHistory is not null && requiredDisplayed is not null &&\n                requiredDisplayed.IsCompletedContinuationOf(recoveryBasis);",owned[probe..query]);
        Assert.Contains("var checkOrdinaryWork=capturedOrdinaryWork is not null && requiredDisplayed is not null &&\n                requiredDisplayed.IsCompletedContinuationOf(recoveryBasis);",owned[probe..query]);
        Assert.Contains("retainedDisplayed: requiredDisplayed", owned[probe..]);
        var read = ReadEditor();
        var verify = read.IndexOf("!ReferenceEquals(attachFloor, _scopedAttachFloor)", StringComparison.Ordinal);
        Assert.True(verify >= 0 && read.IndexOf("_scopedFeedCursor = loaded.ScopedCursor;", verify, StringComparison.Ordinal) > verify);
        var idle = ReadApp("EstimateView.ScopedFeed.cs");
        Assert.Contains("ReferenceEquals(attachFloor, _scopedAttachFloor)", idle);
        Assert.Contains("attachFloor: attachFloor", idle);
        Assert.Contains("attachFloor: attachFloor", read);
    }

    [Fact]
    public void F5OnSameOpenKpCarriesNavigationFloorThroughTreeAndRowCallbacks()
    {
        var route = ReadApp("MainWindow.Navigation.cs").Split("private async void RefreshWorkspaceNavigation()")[1]
            .Split("private async Task ReloadNavigationDataAsync(")[0];
        var retain = route.IndexOf("RetainScopedNavigationCursor(loaded.Cursor)", StringComparison.Ordinal);
        var handoff = route.IndexOf("estimate.RetainScopedEstimateReadFloor(kpFloor);", StringComparison.Ordinal);
        var tree = route.IndexOf("SynchronizeNavigation(doc, rebuildTree: true)", StringComparison.Ordinal);
        var refresh = route.IndexOf("estimate.RequestRefresh();", StringComparison.Ordinal);
        Assert.True(retain >= 0 && retain < handoff && handoff < tree && tree < refresh);
        Assert.Contains("!estimate.MatchesDocumentIdentity(doc)", route[retain..handoff]);
        Assert.Contains("estimate.ScopedNonce == nonce", route[retain..handoff]);
        Assert.Contains("!IsCurrent() || !ReferenceEquals(estimate, PageHost.Content)", route[tree..refresh]);
        var read = ReadEditor();
        var settled = read.Split("bool PublicationCurrent()")[1].Split("bool rowsPublished;")[0];
        Assert.Contains("MeetsScopedEstimateReadFloor(loaded.ScopedCursor)", settled);
        var focus = read.Split("bool FocusOwnerCurrent()")[1].Split("if (selected is not null")[0];
        Assert.Contains("MeetsScopedEstimateReadFloor(focusCursor)", focus);
    }

    [Fact]
    public void OrdinaryRefreshPostsOneBackgroundTurnInsteadOfWaitingOnTheBlockedRetryTimer()
    {
        var scheduler = ReadApp("EstimateRefreshScheduler.cs");
        var start = scheduler.Split("internal void Start()", StringSplitOptions.None)[1]
            .Split("internal void Defer(", StringSplitOptions.None)[0];
        Assert.Contains("if (_dispatch is not null) return;", start);
        Assert.Contains("_retry.Stop();", start);
        Assert.Contains("DispatcherPriority.Background", start);
        Assert.DoesNotContain("_retry.Start()", start);
        var defer = scheduler.Split("internal void Defer(", StringSplitOptions.None)[1]
            .Split("internal void Wake()", StringSplitOptions.None)[0];
        Assert.Contains("_retry.Start();", defer);
        Assert.Contains("internal bool IsEnabled => _dispatch is not null || _retry.IsEnabled;", scheduler);
        Assert.DoesNotContain("FromMilliseconds(650)", ReadEditor());
    }

    [Fact]
    public void RepeatedRequestsKeepThePostedReadbackButDetachedCleanPagesStillStopIt()
    {
        var source = ReadEditor();
        var request = source.Split("internal void RequestRefresh()")[1]
            .Split("private void RetryEstimatePublication()")[0];
        // Stop is still necessary when detaching a clean editor. In any
        // attached/mandatory-write case, allow the scheduler to coalesce.
        Assert.Matches(@"CancelEarlyLinkedTabRequest\(\);\s*if \(_detached && !HasUnsettledCacheWrites\)\s*\{\s*_reloadTimer\.Stop\(\);\s*_reloadAfterAttach = true;\s*return;\s*\}", request);
        var afterDetached = request.Split("return;")[1];
        Assert.DoesNotContain("_reloadTimer.Stop()", afterDetached);
        Assert.Contains("_reloadTimer.Start();", afterDetached);
        var scheduler = ReadApp("EstimateRefreshScheduler.cs");
        var start = scheduler.Split("internal void Start()")[1].Split("internal void Defer(")[0];
        Assert.Matches(@"if \(_dispatch is not null\) return;\s*_retry\.Stop\(\);", start);
        // The pending callback is argument-free and takes the latest state at
        // dispatch. Once it executes, a later request must be able to post again.
        Assert.Matches(@"_dispatch = null;\s*_refresh\(\);", start);
        Assert.Contains("new EstimateRefreshScheduler(Dispatcher, () => RefreshAfterSave(this, EventArgs.Empty))", source);
        Assert.Contains("await ReloadDocumentAsync();", source.Split("private async void RefreshAfterSave(")[1].Split("private async Task ReloadDocumentAsync(")[0]);
    }

    [Fact]
    public void ABlockedRefreshStaysPendingWithoutRepostingAndWakesWhenReadOrEditorFinishes()
    {
        var source = ReadEditor();
        var start = source.IndexOf("private async void RefreshAfterSave(", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task ReloadDocumentAsync(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var refresh = source[start..end];
        var busy = refresh.IndexOf("if (_refreshing || _reloadCancellation is not null || Volatile.Read(ref _pendingWrites) > 0", StringComparison.Ordinal);
        var retry = refresh.IndexOf("_reloadTimer.Defer();", busy, StringComparison.Ordinal);
        var exit = refresh.IndexOf("return;", busy, StringComparison.Ordinal);
        Assert.True(busy >= 0 && retry > busy && exit > retry);
        Assert.Contains("DraftDeleteConfirmationOpen || _stageCellConfirmation is not null || _moveOwnedReadback", refresh);
        Assert.Contains("!TryFinishScopedCostEditorForReadback()", refresh);
        Assert.DoesNotContain("_reloadTimer.Start();", refresh);
        Assert.True(refresh.IndexOf("await ReloadDocumentAsync();", StringComparison.Ordinal) > exit);
        Assert.Contains("if (acquired) _reloadLock.Release();\n            FinishDeferredFinancialReadback(request,token);\n            FinishDeferredLinkedNoteReadback(request,token);\n            CompleteDeferredLinkedNavigation();\n            if (_reloadCancellation is null) _reloadTimer.Wake();", source);
        var continuation=ReadApp("EstimateView.DeferredFinancialCell.cs");
        Assert.Contains("handoff.Request!=request",continuation);
        Assert.Contains("if(!handoff.Published)return Refuse(\"not_published\");",continuation);
        Assert.Contains("if(!Current()||_scopedWritePending||_reloadCancellation is not null||_refreshing)",continuation);
        Assert.Contains("if(!ScopedIdentityHandoffReady())return Refuse(\"not_own_dispatch\");",continuation);
        Assert.Matches(@"grid\.RowEditEnding \+= \(_, _\) =>\s*\{\s*_reloadTimer\.Wake\(\);", source);
    }

    [Fact]
    public void DirectReloadConsumesPendingTimerAndForcesAuthoritativeReadback()
    {
        var source = ReadEditor();
        var start = source.IndexOf("private async Task ReloadDocumentAsync(", StringComparison.Ordinal);
        var request = source.IndexOf("var request = _reloadGate.NextRequest();", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && request > start);
        var entry = source[start..request];
        Assert.Contains("if (_reloadTimer.IsEnabled)", entry);
        Assert.Contains("allowUnchanged = false;", entry);
        Assert.Contains("_reloadTimer.Stop();", entry);
    }

    [Fact]
    public void RequestedRefreshNowUsesTheSameGuardedRefreshAndLeavesDetachedPagesAlone()
    {
        var editor = ReadEditor();
        var start = editor.IndexOf("private void RunRequestedRefreshNow()", StringComparison.Ordinal);
        var end = editor.IndexOf("private void UpdateAddToolbarVisibility()", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var body = editor[start..end];
        var detached = body.IndexOf("if (_detached || !_reloadTimer.IsEnabled) return;", StringComparison.Ordinal);
        var tick = body.IndexOf("RefreshAfterSave(this, EventArgs.Empty);", StringComparison.Ordinal);
        Assert.True(detached >= 0 && tick > detached);
        // A direct request uses the same guarded callback, not a second reload route.
        Assert.DoesNotContain("ReloadDocumentAsync", body);
        Assert.DoesNotContain("_reloadTimer.Interval", editor);
    }

    [Theory]
    [InlineData("EstimateView.CostSummary.Queue.cs", "ApplyEstimateMode(mode);")]
    [InlineData("EstimateView.CostTabQueue.cs", "ApplyEstimateMode(nextMode);")]
    public void FailedCostTabBatchStartsItsMandatoryRefreshBeforeTheSaveDebounce(string file, string applyMode)
    {
        var source = ReadApp(file);
        var refresh = source.IndexOf("if (failed) RequestRefresh();", StringComparison.Ordinal);
        Assert.True(refresh >= 0);
        var tail = source[refresh..];
        var deferredTab = tail.IndexOf(applyMode, StringComparison.Ordinal);
        var now = tail.IndexOf("if (failed) RunRequestedRefreshNow();", StringComparison.Ordinal);
        // The refresh is still requested first; the deferred tab switch keeps its
        // place, and only then is the pending tick run without waiting on the blocked retry.
        Assert.True(deferredTab > 0 && now > deferredTab);
        Assert.Equal(-1, tail.IndexOf("if (failed) RunRequestedRefreshNow();", now + 1, StringComparison.Ordinal));
    }

    [Fact]
    public void ExplicitRefreshAndCompletedCellQueuesUseGuardedImmediateTick()
    {
        Assert.Matches(@"RequestRefresh\(\);\s+RunRequestedRefreshNow\(\);", ReadEditor());
        Assert.Contains("RunRequestedRefreshNow();", ReadApp("EstimateView.QueueSave.cs"));
        var queue = ReadApp("../GmcSmeta.Core/Db/ContractCellSaveQueue.cs");
        Assert.Contains("_debounce = debounce ?? TimeSpan.Zero;", queue);
        Assert.Contains("if (_debounce > TimeSpan.Zero)", queue);
        var stages = ReadApp("EstimateView.InlineStages.Queue.cs");
        Assert.Contains("RunRequestedRefreshNow();", stages);
        Assert.DoesNotContain("Task.Delay(60)", stages);
        var buy = ReadApp("ProcurementPane.CellQueue.cs");
        Assert.DoesNotContain("Task.Delay(60)", buy);
        Assert.Contains("await Task.Delay(180); // only while an editor actually blocks publication", buy);
    }

    [Fact]
    public void ActReadbackWaitsOnlyForActualEditorAndRetainsQuantityBatching()
    {
        var act = ReadApp("ActsEditorView.QuantityQueue.cs");
        Assert.DoesNotContain("Task.Delay(60)",act);
        Assert.Equal(2,act.Split("Dispatcher.Yield(DispatcherPriority.Background)").Length-1);
        Assert.Contains("if (session.PlanningEnded is { } planning) { await planning.Task; continue; }",act);
        Assert.Contains("finally { session.PlanningEnded=null; planning.TrySetResult(); }",act);
        var drain = act.IndexOf("private async Task DrainQuantityQueueAsync", StringComparison.Ordinal);
        var readback = act.IndexOf("var confirmedCount = session.Confirmed;", drain, StringComparison.Ordinal);
        Assert.True(drain >= 0 && readback > drain);
        var body = act[drain..readback];
        Assert.Contains("Take(SqlServerActs.QuantityWriteBatchLimit - 1)", body);
        Assert.Contains("if (session.Confirmed < session.Edits.Count) continue;", body);
        Assert.Contains("await Task.Delay(180); // blocked editor; no busy-spin", body);
        var guard = body.IndexOf("if (session.Planning || _qtyEditor is not null", StringComparison.Ordinal);
        var wait = body.IndexOf("await Task.Delay(180)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && wait > guard);
        Assert.Equal(1, body.Split("Task.Delay(180)", StringSplitOptions.None).Length - 1);
        Assert.Contains("session.Edits.Count != confirmedCount", act);
    }

    [Fact]
    public void AllThreeSearchEditorsShareOneDebounce()
    {
        var estimate = ReadEditor();
        var materials = ReadApp("EstimateView.Materials.cs");
        var summary = ReadApp("EstimateView.CostSummary.cs");
        Assert.Contains("GridSearchDebounce.Create(ApplyPendingSearch,", estimate);
        Assert.Contains("EstimateSearchIsActive, HasActiveEstimateEdit", estimate);
        Assert.Contains("_estimateSearchTimer.Schedule(EstimateSearch.Text)", estimate);
        Assert.Contains("GridSearchDebounce.Create(", materials);
        Assert.Contains("_materialsSearchDebounce.Schedule(MaterialsSearch.Text)", materials);
        Assert.Contains("GridSearchDebounce.Create(", summary);
        Assert.Contains("_summarySearchDebounce.Schedule(SummarySearch.Text)", summary);
        Assert.Contains("GridSearchDebounce.ClearAndFocus(search)", ReadApp("GridSearchChrome.cs"));
        var helper = ReadApp("GridSearchDebounce.cs");
        Assert.Contains("int delayMs = 150", helper);
        Assert.Contains("new(apply, active, blocked, delayMs)", helper);
        Assert.Contains("TimeSpan.FromMilliseconds(delayMs)", helper);
        Assert.Contains("if (_blocked?.Invoke() == true) return;", helper);
        Assert.Contains("if (_active?.Invoke() == false)", helper);
    }

    [Fact]
    public void SearchDebounceKeepsTheNewestTimerDecisionAcrossReentrantGuards()
    {
        var helper = ReadApp("GridSearchDebounce.cs");
        var restart = helper.Split("internal void Restart()", StringSplitOptions.None)[1]
            .Split("internal void FlushPending()", StringSplitOptions.None)[0];
        var apply = helper.Split("private void TryApply()", StringSplitOptions.None)[1]
            .Split("internal void Schedule(", StringSplitOptions.None)[0];
        var schedule = helper.Split("internal void Schedule(", StringSplitOptions.None)[1]
            .Split("internal static void ClearAndFocus(", StringSplitOptions.None)[0];

        Assert.Contains("version == _scheduleVersion", restart);
        Assert.Contains("if (version == _scheduleVersion) Stop();", apply);
        var blocked = apply.IndexOf("if (_blocked?.Invoke() == true) return;", StringComparison.Ordinal);
        var guarded = apply.LastIndexOf("if (version != _scheduleVersion) return;", StringComparison.Ordinal);
        Assert.True(blocked >= 0 && guarded > blocked && apply.IndexOf("_apply();", StringComparison.Ordinal) > guarded);
        var blank = schedule.IndexOf("var blocked = _blocked?.Invoke() == true;", StringComparison.Ordinal);
        var checkedVersion = schedule.LastIndexOf("if (version != _scheduleVersion) return;", StringComparison.Ordinal);
        Assert.True(blank >= 0 && checkedVersion > blank);
        Assert.Contains("++_scheduleVersion;", helper);
    }

    [Fact]
    public void EstimateSearchWorkerUsesDetachedIndexAndLatestRequestBeforePublication()
    {
        var editor = ReadEditor();
        var search = ReadApp("EstimateView.SearchIndex.cs");
        Assert.Contains("GridSearchRequestSlot _estimateSearchRequest", search);
        Assert.Contains("var prepared = index.ForkForWorker();", search);
        Assert.Contains("Task.Run(() => prepared.Match(query, token), token)", search);
        var guard = search.IndexOf("if (!request.IsCurrent", StringComparison.Ordinal);
        var publish = search.IndexOf("_estimateSearchIndex = prepared;", StringComparison.Ordinal);
        Assert.True(guard >= 0 && publish > guard);
        Assert.Contains("ReferenceEquals(display, _deletePreview ?? _movePreview ?? _estimate)", search[guard..publish]);
        Assert.Contains("HasActiveEstimateEdit()", search[guard..publish]);
        Assert.Contains("EstimateSearch.Text", search[guard..publish]);
        // The exact passive financial cover pauses search as well; ordinary
        // active-tab changes still pass the real mode and clearing the cover
        // resumes only the actually visible estimate.
        Assert.Contains("UpdateEstimateSearchActivity(retainedFinancialMode is null?active:\"\");", editor);
        Assert.Contains("retainedFinancialMode:_financialRootPassive is {Active:true} sourceFinancial", editor);
        Assert.Contains("(passive || mode==_visibleEstimateMode) ? sourceFinancial.Target.Mode:null", editor);
        Assert.Contains("UpdateEstimateSearchActivity(_visibleEstimateMode);", editor);
        Assert.Contains("_estimateSearchRequest.Cancel();", editor);
        Assert.Contains("_estimateSearchRequest.Cancel();", search);
    }

    [Fact]
    public void ScopedIdleFeedKeepsCancellationAndContextThroughPublication()
    {
        var feed = ReadApp("EstimateView.ScopedFeed.cs");
        var source = ReadEditor();
        var start = source.IndexOf("private async Task ReloadDocumentAsync(", StringComparison.Ordinal);
        var end = source.IndexOf("private bool CanReusePublishedEstimate(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var reload = source[start..end];
        Assert.Contains("Unloaded += (_, _) =>\n        {\n            ++_scopedEstimateVisit;", feed);
        Assert.Contains("EstimateTablePanel.IsVisibleChanged += (_, _) =>\n        {\n            ++_scopedEstimateVisit;", feed);
        Assert.Contains("var visit = _scopedEstimateVisit;", feed);
        Assert.Contains("visit == _scopedEstimateVisit &&", feed);
        Assert.Contains("_scopedEstimatePollCancellation?.Cancel();", feed);
        Assert.Contains("CanReadSettledEstimate && ScopedEstimateFeedContextCurrent()", feed);
        Assert.Contains("HasDocumentSwitchInput => HasHistoryInput || HasUnsettledCacheWrites", source);
        Assert.Contains("CanTransferDocument => !HasHistoryInput && CanReadSettledEstimate && !HasCellRecovery;", source);
        Assert.Contains("CanReadSettledEstimate => IsSettledForRead(allowHiddenMaterialsPrewarm: false);", source);
        var settled = source.Split("private bool IsSettledForRead(bool allowHiddenMaterialsPrewarm) =>")[1].Split(';')[0];
        Assert.Contains("!CacheReadOrWriteInProgress", settled);
        Assert.Contains("!HasUnsettledCacheWrites && !HasActiveEstimateEdit() && !HasNestedCacheActivityFor(allowHiddenMaterialsPrewarm)", settled);
        var idleContext = feed.Split("private bool ScopedEstimateFeedContextCurrent() =>")[1].Split(';')[0];
        Assert.Contains("ScopedPeerRecoveryReadReady()", idleContext);
        var peerRecovery = feed.Split("private bool ScopedPeerRecoveryReadReady() =>")[1].Split(';')[0];
        Assert.Contains("!_cellRecoveryDialogOpen", peerRecovery);
        Assert.Contains("(!HasCellRecovery || (_isKp && !_doc.IsStage && !_doc.StageRest && !_inlineStagesOn &&", peerRecovery);
        Assert.Contains("!HasScopedCloseBarrier && _cellRecovery.ReportVersion == _lastPresentedCellRecovery", peerRecovery);
        Assert.Contains("!_cellRecovery.Snapshot().Any(f=>f.UnknownCommit)", peerRecovery);
        foreach(var (file,gate,next,grid) in new[]{
            ("EstimateView.ScopedSummaryFeed.cs","private bool CanPollScopedSummary(","private async Task PollScopedSummaryAsync(","!HasGridEdit(SummaryGrid)"),
            ("EstimateView.ScopedMaterialsFeed.cs","private bool CanPollScopedMaterials(","private async Task PollScopedMaterialsAsync(","!HasGridEdit(MaterialsGrid)"),
            ("EstimateView.CostTotals.cs","private bool CanPollScopedTotals(","private async Task PollScopedTotalsAsync(","!HasGridEdit(grid)")})
        {
            var cost=ReadApp(file);var guard=cost[cost.IndexOf(gate,StringComparison.Ordinal)..cost.IndexOf(next,StringComparison.Ordinal)];
            Assert.Contains("CanReadSettledEstimate && ScopedPeerRecoveryReadReady()", guard);
            Assert.DoesNotContain("CanTransferDocument", guard);
            Assert.Contains("ScopedEstimateReady(estimate)", guard);
            Assert.Contains("Window.GetWindow(this) is { IsActive: true }", guard);
            Assert.Contains("!System.Windows.Interop.ComponentDispatcher.IsThreadModal", guard);
            Assert.Contains(grid, guard);
            Assert.DoesNotContain("_cellRecovery.Acknowledge(", guard);
        }
        var report = ReadApp("EstimateView.CellRecovery.cs");
        Assert.Contains("dialog.ShowDialog();\n            _lastPresentedCellRecovery = shownVersion;", report);
        Assert.DoesNotContain("_cellRecovery.Acknowledge(", report.Split("dialog.ShowDialog();")[1]);
        Assert.DoesNotContain("_cellRecovery.Acknowledge(", feed);
        Assert.DoesNotContain("_cellRecovery.Acknowledge(", reload);
        Assert.Contains("prefetchedScoped: loaded, prefetchedCancellation: token", feed);
        Assert.Contains("!prefetchedCancellation.CanBeCanceled", reload);
        Assert.Contains("prefetchedScoped is null\n            ? new CancellationTokenSource()\n            : CancellationTokenSource.CreateLinkedTokenSource(prefetchedCancellation)", reload);
        var acquired = reload.IndexOf("await _reloadLock.WaitAsync(token);", StringComparison.Ordinal);
        var afterGate = reload.IndexOf("prefetchedScoped is not null && !ScopedEstimateFeedContextCurrent()", acquired, StringComparison.Ordinal);
        var delayed = reload.IndexOf("await pause(this);", StringComparison.Ordinal);
        var cancel = reload.IndexOf("token.ThrowIfCancellationRequested();", delayed, StringComparison.Ordinal);
        var context = reload.IndexOf("!ScopedEstimateFeedContextCurrent() ||", cancel, StringComparison.Ordinal);
        var publish = reload.IndexOf("_scopedCursor = loaded.ScopedCursor;", StringComparison.Ordinal);
        Assert.True(acquired >= 0 && afterGate > acquired && delayed > afterGate &&
            cancel > delayed && context > cancel && publish > context);
        Assert.Contains("HasNestedCacheActivity || HasActiveEstimateEdit() || HasActiveCostGridEdit()", reload[context..publish]);
        Assert.Contains("prefetchedScoped is not null && visit != _scopedEstimateVisit", reload[afterGate..delayed]);
        Assert.Contains("visit != _scopedEstimateVisit ||", reload[context..publish]);
        Assert.Contains("requiredDisplayed: displayed, requiredObserved: observed", feed);
        Assert.Contains("_scopedReadNonce == nonce && _scopedSession == owner && _sqlConnectionString == connection", feed);
        Assert.Contains("_contractId == contract && ReferenceEquals(document, _estimate)", feed);
        Assert.Contains("!cursor.IsCompletedContinuationOf(displayed)", feed);
        Assert.Contains("!cursor.IsCompletedContinuationOf(observed)", feed);
        Assert.Contains("requiredDisplayed: scopedDisplayed", reload);
        Assert.Contains("requiredObserved: scopedObserved", reload);
        Assert.Contains("!ReferenceEquals(scopedDisplayed, _scopedCursor)", reload[context..publish]);
        Assert.Contains("!ReferenceEquals(scopedObserved, _scopedFeedCursor)", reload[context..publish]);
        Assert.Contains("!candidate.IsCompletedContinuationOf(scopedDisplayed)", reload[context..publish]);
        Assert.Contains("!candidate.IsCompletedContinuationOf(scopedObserved)", reload[context..publish]);
        var read = ReadApp("EstimateView.ScopedDiscount.cs");
        var checkpoint = read.IndexOf("var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint", StringComparison.Ordinal);
        var required = read.IndexOf("!cursor.IsCompletedContinuationOf(requiredObserved)", checkpoint, StringComparison.Ordinal);
        var reuse = read.IndexOf("if (mayReuse && checkpoint.Unchanged)", checkpoint, StringComparison.Ordinal);
        var full = read.IndexOf("EstimateReader.ReadSqlDocumentAsync", checkpoint, StringComparison.Ordinal);
        Assert.True(checkpoint >= 0 && required > checkpoint && reuse > required && full > reuse);
        Assert.Contains("var cachedBasis = SqlFeedSnapshot.RequireRecoveryBasis(requiredDisplayed, requiredObserved) ?? _scopedLaunchCursor;", read[..checkpoint]);
        Assert.Contains("ReferenceEquals(probeCursor, cachedBasis) && probeKinds is not null", read[..checkpoint]);
        Assert.Contains("displayed: mayReuse || checkCells || checkMarkup || checkWorkHistory || checkOrdinaryWork || checkGroupLabel ? null : recoveryBasis", read[checkpoint..reuse]);
        Assert.Contains("probeCursor: checkCells || checkMarkup || checkWorkHistory || checkOrdinaryWork || checkGroupLabel ? requiredDisplayed : mayReuse ? probeCursor : null", read[checkpoint..reuse]);
        Assert.Contains("requiredDisplayed.IsCompletedContinuationOf(recoveryBasis)", read[..checkpoint]);
        Assert.Contains("!checkpoint.HistoryLost && enabled.SetEquals", read[reuse..full]);
        Assert.Contains("checkpoint.Window?.ProvesCellWrites", read[reuse..full]);
        Assert.Contains("ReadSparseSqlAsync(conn, _contractId, sparse.Document, ids, ct, tx,saleRead)", read[reuse..full]);
        Assert.Contains("sparseCells ?? ReadScopedCells", read[full..]);
        Assert.Contains("probeKinds: checkOrdinaryWork ? capturedOrdinaryWork!.Kinds : checkWorkHistory ? capturedWorkHistory!.Kinds : checkMarkup ? markupReadbackKinds : mayReuse || checkCells || checkGroupLabel ? probeKinds : null", read[checkpoint..reuse]);
        Assert.Contains("retainedDisplayed: requiredDisplayed", read[checkpoint..required]);
        Assert.Contains("!cursor.IsCompletedContinuationOf(requiredDisplayed)", read[checkpoint..reuse]);
        Assert.Contains("!cursor.IsCompletedContinuationOf(_scopedLaunchCursor)", read[checkpoint..reuse]);
        Assert.Contains("cursor.IsPartial", read[checkpoint..reuse]);
        Assert.Contains("_stageEditSession is null && !_stageReadbackRequired", feed);
        Assert.Contains("stageVersion == _inlineStagesVersion", feed);
        Assert.Contains("ReferenceEquals(stages, _inlineStagesData)", feed);
        Assert.Contains("stages.ScopedCursor?.IsCompletedContinuationOf(displayed) == true", feed);
        Assert.Contains("CanReusePublishedEstimate(publishedRevision, allowInlineStages: stagesOn)", feed);
        Assert.Contains("bool allowInlineStages = false", source);
        var stages = ReadApp("EstimateView.InlineStages.cs");
        Assert.Equal(2, stages.Split("ReferenceEquals(_scopedEstimatePollOwner, EstimateTablePanel)").Length - 1);
        var scopedStages = ReadApp("EstimateView.ScopedStages.cs");
        var stageRead = scopedStages[scopedStages.IndexOf("private async Task<InlineStagesSnapshot> ReadScopedInlineStagesAsync(", StringComparison.Ordinal)..
            scopedStages.IndexOf("private bool ScopedStageReady(", StringComparison.Ordinal)];
        var current = stageRead.IndexOf("bool Current() => !token.IsCancellationRequested", StringComparison.Ordinal);
        var acquire = stageRead.IndexOf("await _inlineStagesReadGate.WaitAsync(token)", StringComparison.Ordinal);
        Assert.True(current >= 0 && acquire > current);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(observed, _scopedStageObservedCursor) &&", stageRead[current..acquire]);
        Assert.Contains("ReferenceEquals(feed, _scopedFeedCursor)", stageRead[current..acquire]);
        var beforeRead = stageRead.IndexOf("if (!Current()) throw", acquire, StringComparison.Ordinal);
        var query = stageRead.IndexOf("CaptureOwnedStageDistributionAsync(", StringComparison.Ordinal);
        var release = stageRead.IndexOf("finally { _inlineStagesReadGate.Release(); }", StringComparison.Ordinal);
        var project = stageRead.IndexOf("var snapshot = await Task.Run(", StringComparison.Ordinal);
        Assert.True(beforeRead > acquire && query > beforeRead && release > query && project > release);
        var beforeReturn = stageRead.LastIndexOf("if (!Current())", StringComparison.Ordinal);
        var stagePublish = stageRead.IndexOf("return snapshot;", StringComparison.Ordinal);
        Assert.True(beforeReturn > project && stagePublish > beforeReturn);
        Assert.Contains("throw new SqlWriteDependencyException", stageRead[beforeReturn..stagePublish]);
    }

    [Fact]
    public void ScopedReloadDoesNotSettleAStalePublicationOrFocusAReusedRow()
    {
        var source = ReadEditor();
        var reload = source[source.IndexOf("private async Task ReloadDocumentAsync(", StringComparison.Ordinal)..];
        reload = reload[..reload.IndexOf("private bool CanReusePublishedEstimate(", StringComparison.Ordinal)];
        var guard = reload.IndexOf("bool PublicationCurrent()", StringComparison.Ordinal);
        var bind = reload.IndexOf("SetDocument(loaded.Estimate, metadata, loaded.StageParent,", guard, StringComparison.Ordinal);
        var bindCheck = reload.IndexOf("if (!PublicationCurrent()) return;", bind, StringComparison.Ordinal);
        var stage = reload.IndexOf("var stageReadback = await RefreshInlineStagesAsync();", bindCheck, StringComparison.Ordinal);
        var stageCheck = reload.IndexOf("if (!PublicationCurrent()) return;", stage, StringComparison.Ordinal);
        var stageClear = reload.IndexOf("_stageReadbackRequired = false;", stageCheck, StringComparison.Ordinal);
        var receipt = reload.IndexOf("!VerifyScopedFinancialReadback(loaded, scopedContinuation)", stageClear, StringComparison.Ordinal);
        var receiptCheck = reload.IndexOf("if (!PublicationCurrent()) return;", receipt, StringComparison.Ordinal);
        var clear = reload.IndexOf("_saveAwaitingReadback = false;", receiptCheck, StringComparison.Ordinal);
        var search = reload.IndexOf("SelectPositionFromSearch();", clear, StringComparison.Ordinal);
        var finalCheck = reload.IndexOf("if (!PublicationCurrent()) return;", search, StringComparison.Ordinal);
        var ready = reload.IndexOf("_publishedEstimateRevision = identityChanged", finalCheck, StringComparison.Ordinal);
        Assert.True(guard >= 0 && bind > guard && bindCheck > bind && stage > bindCheck &&
            stageCheck > stage && stageClear > stageCheck && receipt > stageClear && receiptCheck > receipt &&
            clear > receiptCheck && search > clear && finalCheck > search && ready > finalCheck);
        Assert.Contains("if (scopedNonce is null) return true;", reload[guard..bind]);
        Assert.Contains("!ReferenceEquals(loaded.Estimate, _estimate)", reload[guard..bind]);
        Assert.Contains("!ReferenceEquals(loaded.ScopedCursor, _scopedCursor)", reload[guard..bind]);
        Assert.Contains("_reloadGate.IsLatest(request) && !token.IsCancellationRequested", reload[guard..bind]);
        Assert.Contains("(prefetchedScoped is null || visit == _scopedEstimateVisit)", reload[guard..bind]);
        Assert.Contains("if (_reloadGate.IsLatest(request)) RetryEstimatePublication();", reload[guard..bind]);

        var document = source[source.IndexOf("private bool SetDocument(", StringComparison.Ordinal)..
            source.IndexOf("private void PublishEstimateMoney(", StringComparison.Ordinal)];
        Assert.Contains("var focusCursor = _scopedCursor;", document);
        Assert.Contains("if (!ApplyFilter(deleteReadback: deleteReadback, moveReadback: moveReadback, bulkReadback: bulkReadback,", document);
        Assert.Contains("initialProjection: initialOwnerCurrent ? initialProjection : null)) return false;", document);
        var publicationBlocked = reload.IndexOf("if (!rowsPublished)", bind, StringComparison.Ordinal);
        Assert.True(publicationBlocked > bind && publicationBlocked < bindCheck);
        Assert.Contains("RetryEstimatePublication();", reload[publicationBlocked..bindCheck]);
        Assert.Contains("return;", reload[publicationBlocked..bindCheck]);
        var readbackFence = reload.IndexOf("_estimateReadbackPublicationPending = true;", StringComparison.Ordinal);
        Assert.True(readbackFence >= 0 && readbackFence < bind);
        Assert.Contains("_publishedEstimateRevision = \"\";", reload[readbackFence..bind]);
        Assert.DoesNotContain("_estimateReadbackPublicationPending = false;", reload[readbackFence..bindCheck]);
        Assert.DoesNotContain("_cellCommittedImage = null;", reload[readbackFence..bindCheck]);
        Assert.Contains("_estimateReadbackPublicationPending = false;", reload[bindCheck..stage]);
        Assert.Contains("_cellCommittedImage = null;", reload[bindCheck..stage]);
        Assert.Contains("bool FocusOwnerCurrent() => _scopedReadNonce is null || (_reloadGate.IsLatest(request)", document);
        Assert.Contains("!token.IsCancellationRequested && visit == _scopedEstimateVisit", document);
        Assert.Contains("ReferenceEquals(est, _estimate) && ReferenceEquals(focusCursor, _scopedCursor)", document);
        Assert.Contains("EstimateGrid.Items.Contains(selected) && FocusOwnerCurrent()", document);
        Assert.Contains("if (!FocusCurrent()) return;\n                    EstimateGrid.ScrollIntoView(selected);", document);
        Assert.Contains("editAfterReload && FocusCurrent()", document);
        Assert.Contains("if (FocusCurrent()) EstimateGrid.BeginEdit();", document);
    }

    [Fact]
    public void DelayedReloadFocusDoesNotOverrideANewerCellOrLiveEditorOnTheSameRow()
    {
        var source = ReadEditor();
        var document = source[source.IndexOf("private bool SetDocument(", StringComparison.Ordinal)..
            source.IndexOf("private void PublishEstimateMoney(", StringComparison.Ordinal)];
        var queued = document.IndexOf("Dispatcher.BeginInvoke", StringComparison.Ordinal);
        var pin = document.IndexOf("var focusCell = EstimateGrid.CurrentCell;", StringComparison.Ordinal);
        Assert.True(pin >= 0 && pin < queued);
        var route = document[queued..].Replace("\r\n", "\n");
        Assert.Contains("!HasActiveEstimateEdit()", route);
        Assert.Contains("EstimateGrid.CurrentCell.Equals(focusCell)", route);
        Assert.Contains("EstimateGrid.Columns.Contains(focusCell.Column)", route);
        Assert.Contains("if (!FocusCurrent()) return;\n                    EstimateGrid.ScrollIntoView(selected);", route);
        Assert.Contains("editAfterReload && FocusCurrent()", route);
        Assert.Contains("EstimateGrid.Columns.Contains(editColumn)", route);
        Assert.Contains("EstimateGrid.CurrentCell = focusCell;\n                        if (FocusCurrent()) EstimateGrid.BeginEdit();", route);
    }

    private static string ReadApp(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null &&
            !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file))
            .Replace("\r\n", "\n");
    }
}
