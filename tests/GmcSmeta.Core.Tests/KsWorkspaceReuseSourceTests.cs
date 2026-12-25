namespace GmcSmeta.Core.Tests;

public sealed class KsWorkspaceReuseSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.App", name);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    [Fact]
    public void ScopedDraftIsPassiveAndCannotReplaceTreeOrPrintSnapshot()
    {
        var src=Source("AllContractActsWindow.ScopedWrites.cs");
        var ui=src[src.IndexOf("private Action? ShowGroupDraft",StringComparison.Ordinal)..
            src.IndexOf("private async Task RunGroupWriteAsync",StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(scope,_scope)",ui);
        Assert.Contains("TreeActionsPanel.Children.Remove(panel)",ui);
        Assert.Contains("Unloaded+=UnloadedDraft",ui);
        Assert.Contains("IsVisibleChanged+=VisibilityChanged",ui);
        Assert.DoesNotContain("ActsTree.ItemsSource=",ui);
        Assert.DoesNotContain("ReportRequested",ui);
        var enqueue=src.IndexOf("var receipt=queue.EnqueueScoped(",StringComparison.Ordinal);
        var admitted=src.IndexOf("reservation.HasQueueAdmission",enqueue,StringComparison.Ordinal);
        var draft=src.IndexOf("ShowGroupDraft(scope,owner,draft)",admitted,StringComparison.Ordinal);
        Assert.InRange(draft,admitted,src.IndexOf("var ack=await receipt",draft,StringComparison.Ordinal));
        Assert.Contains("if(_confirmedGroupReadback is null) dismissDraft?.Invoke()",src);
    }

    [Fact]
    public void RepeatedColdOverviewNotificationKeepsItsActiveLaunchRead()
    {
        var tree = Source("AllContractActsWindow.xaml.cs");
        var request = tree[tree.IndexOf("internal void RequestRefresh(", StringComparison.Ordinal)..
            tree.IndexOf("internal Func<bool>? IsGroupHostReleased", StringComparison.Ordinal)];
        Assert.Contains("if (!force && _scopedNonce is not null && OwnedLaunchCursor is not null)", request);
        Assert.Contains("_readCancellation is { IsCancellationRequested:false }", request);
        Assert.Contains("_readingLaunchCursor is { IsPartial:false } active", request);
        Assert.Contains("? !ReferenceEquals(active, OwnedLaunchCursor())", request);
        Assert.Contains("if (force || !string.IsNullOrEmpty(revision) || _readCancellation?.IsCancellationRequested == true)", request);
        Assert.Contains("_readingLaunchCursor = prefetched is null ? launchCursor : null;", tree);
        Assert.Contains("ReferenceEquals(launchCursor, OwnedLaunchCursor?.Invoke())", tree);
    }

    [Fact]
    public void SameDocumentReusesReadContextButStillChecksRevisionAndAccess()
    {
        var editor = Source("ActsEditorView.xaml.cs");
        var load = Source("ActsEditorView.Loading.cs");
        Assert.Contains("var sameDocument = _contractId == contractId && _connectionString == connectionString &&\n" +
            "            _scopedReadNonce == scopedReadNonce && _scopedEditable == scopedEditable;", editor.Replace("\r\n", "\n"));
        Assert.Contains("reuseList: sameDocument, requiredReadback: false", editor);
        Assert.Contains("KsReadRevisionPolicy.IsStable(cachedRevision, before)", load);
        Assert.Contains("ReadContractWriteAccess(conn, contractId, token)", load);
        Assert.Contains("if (exactRequested && !acts.Any(a => a.Id == requestedId))", load);
        Assert.Contains("cachedActs = null;", load);
    }

    [Fact]
    public void TreeRevisionHitPreservesModelsAndMandatoryReadbackBypassesCache()
    {
        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("allowRevisionHit: !force", tree);
        Assert.Contains("await RefreshActsAsync(allowRevisionHit: false)", tree);
        Assert.Contains("RequestRefresh(force: true)", tree);
        Assert.Contains("_forceRefreshRequested |= force;", tree);
        Assert.Contains("force |= _forceRefreshRequested || _confirmedGroupReadback is not null;", tree);
        Assert.Contains("RequestRefresh(force: _forceRefreshRequested);", tree);
        Assert.Contains("if (CanReadOverview is null || _scope is null || _readCancellation?.IsCancellationRequested == true)", tree);
        Assert.Contains("KsReadRevisionPolicy.IsStable(cachedScope.Revision, observed)", tree);
        var hit = tree.IndexOf("if (ReferenceEquals(scope, cachedScope) && groups is null)", StringComparison.Ordinal);
        var replace = tree.IndexOf("_scope = scope;", hit, StringComparison.Ordinal);
        Assert.True(hit >= 0 && replace > hit);
        Assert.Contains("completed = true;", tree[hit..replace]);
        Assert.Contains("return;", tree[hit..replace]);
        Assert.Contains("token.IsCancellationRequested || _closed || version != _requestVersion", tree);
        Assert.Contains("if (!force && _scopedNonce is not null && _scope is not null)", tree);
        Assert.Contains("var read = prefetched is not null ? Task.FromResult(prefetched) : Task.Run", tree);
        Assert.Contains("var loaded=await read;", tree);
        Assert.Contains("StopScopedOverviewPolling();", tree);
        var feed = Source("AllContractActsWindow.ScopedFeed.cs");
        Assert.Contains("CanNavigate?.Invoke() != false", feed);
        Assert.Contains("selection == _selectionVersion", feed);
        Assert.Contains("ReferenceEquals(basis, _scopedBasis)", feed);
        Assert.Contains("if (!Current()) return;", feed);
        Assert.Contains("if (loaded.Groups is null)", feed);
        Assert.Contains("prefetched: loaded", feed);
        Assert.Contains("ReplayRefreshRequest();", feed);

        var scoped = Source("AllContractActsWindow.ScopedWrites.cs");
        var attach = scoped.IndexOf("ReferenceWindowOperation.ProtectAncestorClose(owner,ProtectGroupWrite,includeWindow:true)", StringComparison.Ordinal);
        var prepare = scoped.IndexOf("var (command,prepared,draft)=await Task.Run(()=>", StringComparison.Ordinal);
        var dispatch = scoped.IndexOf("_pendingScopedGroup=prepared;", StringComparison.Ordinal);
        Assert.True(attach >= 0 && prepare > attach && dispatch > prepare);
        Assert.Contains("Window.GetWindow(this) is not { } owner", scoped[..attach]);
        Assert.Contains("!IsLoaded || !CanRead || !_mutating || !ReferenceEquals(Window.GetWindow(this),owner)", scoped[prepare..dispatch]);
        Assert.Contains("!ReferenceEquals(scope,_scope) || !ReferenceEquals(basis,_scopedBasis)", scoped[prepare..dispatch]);
        Assert.Contains("!ReferenceEquals(displayed,_scopedCursor) || !ReferenceEquals(observed,_scopedOverviewFeedCursor)", scoped[prepare..dispatch]);
        Assert.Contains("prepared.Intent.ClientSessionId!=_groupSession", scoped[prepare..dispatch]);
        Assert.Contains("prepared.Intent.ProtocolEpoch!=displayed.ProtocolEpoch", scoped[prepare..dispatch]);
        Assert.Contains("SqlWriteExecutor.Prepare(built.Intent,built)", scoped[prepare..dispatch]);
        Assert.Contains("_scopedCursor is { IsPartial:false } displayed && displayed.ProtocolEpoch==basis.Epoch", scoped[..attach]);
        Assert.Contains("_scopedOverviewFeedCursor.IsCompletedContinuationOf(displayed)", scoped[..attach]);
        var reserve = scoped.IndexOf("reservation=_groupOrder.Reserve();", dispatch, StringComparison.Ordinal);
        var enqueue = scoped.IndexOf("queue.EnqueueScoped(prepared,reservation)", reserve, StringComparison.Ordinal);
        var drain = scoped.IndexOf("finally { await queue.SealScopedAndDrainAsync(); }", enqueue, StringComparison.Ordinal);
        Assert.True(dispatch < reserve && reserve < enqueue && enqueue < drain);
        Assert.Contains("if(reservation is null || !reservation.HasQueueAdmission)", scoped[enqueue..drain]);
        Assert.Contains("reservation?.DiscardIfUnused();", scoped[enqueue..drain]);
        var refused = scoped.IndexOf("else if(!ack.Saved && result is null)", StringComparison.Ordinal);
        var reconcile = scoped.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32", StringComparison.Ordinal);
        Assert.True(refused >= 0 && reconcile > refused);
        Assert.Contains("_pendingScopedGroup=null;", scoped[refused..reconcile]);
        Assert.Contains("throw new InvalidOperationException", scoped[refused..reconcile]);
        Assert.Contains("if(ack.RequiresScopedReconciliation(_groupSession,command.Intent)) result=null;", scoped);
        Assert.True(scoped.IndexOf("reservation?.DiscardIfUnused();", enqueue, StringComparison.Ordinal) <
            scoped.IndexOf("if(reservation is null || !reservation.HasQueueAdmission)", enqueue, StringComparison.Ordinal));
        var immediateRecovery = scoped[drain..scoped.IndexOf("private void RememberConfirmedGroup(", drain, StringComparison.Ordinal)];
        Assert.Contains("var queriedJournal=!SqlWriteReceipt.IsConfirmed(_groupSession,command.Intent,result)", immediateRecovery);
        Assert.Contains("!SqlWriteReceipt.IsConfirmed(_groupSession,command.Intent,result)", immediateRecovery);
        Assert.Contains("if(queriedJournal)", immediateRecovery);
        Assert.Contains("if(SqlWriteReceipt.IsConfirmedNonApplication(_groupSession,command.Intent,result,journalOnly:queriedJournal))", immediateRecovery);
        Assert.Contains("!SqlWriteReceipt.IsConfirmedNonApplication(_groupSession,command.Intent,result,journalOnly:false)", immediateRecovery);
        var retry = scoped[scoped.IndexOf("private async Task RecoverScopedGroupAsync()", StringComparison.Ordinal)..];
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(_groupSession,pending.Intent,result,journalOnly:true)", retry);
        var retryReconcile=retry.IndexOf("ReconcileOwnedSchema32",StringComparison.Ordinal);
        var retryGuard=retry.IndexOf("if(_closed || !ReferenceEquals(_pendingScopedGroup,pending)) return;",retryReconcile,StringComparison.Ordinal);
        var retryConfirm=retry.IndexOf("SqlWriteReceipt.IsConfirmed(_groupSession,pending.Intent,result)",StringComparison.Ordinal);
        Assert.True(retryReconcile>=0 && retryGuard>retryReconcile && retryConfirm>retryGuard);
        Assert.DoesNotContain("SqlWriteExecutionState.Rejected", retry);
        Assert.DoesNotContain("EnqueueScoped", retry);
        Assert.Contains("!ReferenceEquals(previousBasis,_scopedBasis)", scoped);
        Assert.Contains("RememberConfirmedGroup(command,result)", scoped);
        Assert.Contains("RememberConfirmedGroup((SqlKsGroupCommand)pending.Adapter,result)", scoped);
        Assert.Contains("cursor?.IsCompletedContinuationOf(pending.Cursor)==true", scoped);
        Assert.Contains("pending.Command.MatchesReadback(_groupSession,pending.Result,basis)", scoped);
        Assert.Contains("_mutationResult=null;", scoped);
        Assert.Contains("_confirmedGroupReadback is null", tree);
        Assert.Contains("private bool HasUnsettledScopedGroup => _pendingScopedGroup is not null || _confirmedGroupReadback is not null;", scoped);
        Assert.Contains("internal bool IsMutating => _mutating || HasUnsettledScopedGroup;", tree);
        var release = scoped.IndexOf("private void ReleaseGroupWriteOwner()",StringComparison.Ordinal);
        var releaseGuard = scoped.IndexOf("if(HasUnsettledScopedGroup) return;",release,StringComparison.Ordinal);
        var releaseAncestors = scoped.IndexOf("_groupAncestorCloseGuard?.Dispose();",release,StringComparison.Ordinal);
        Assert.True(release >= 0 && releaseGuard > release && releaseAncestors > releaseGuard);
        Assert.Contains("RecoverGroupButton.Visibility=HasUnsettledScopedGroup ? Visibility.Visible : Visibility.Collapsed;", tree);
        Assert.Contains("RecoverGroupButton.IsEnabled=HasUnsettledScopedGroup && !_loading && !_mutating;", tree);
        Assert.Contains("force |= _forceRefreshRequested || _confirmedGroupReadback is not null;", tree);
        var completion = scoped.IndexOf("private string? CompleteConfirmedGroupReadback(", StringComparison.Ordinal);
        var guard = scoped.IndexOf("private void ProtectGroupWrite(", completion, StringComparison.Ordinal);
        Assert.True(completion >= 0 && guard > completion);
        var publication = scoped[completion..guard];
        Assert.Contains("_confirmedGroupReadback=null;", publication);
        Assert.True(publication.IndexOf("ReleaseGroupWriteOwner();", StringComparison.Ordinal) >
            publication.IndexOf("_confirmedGroupReadback=null;", StringComparison.Ordinal));
        var publish = tree.IndexOf("PublishTreeRows();", replace, StringComparison.Ordinal);
        var verify = tree.IndexOf("CompleteConfirmedGroupReadback(basis,cursor)", replace, StringComparison.Ordinal);
        Assert.True(publish >= replace && verify > publish);
        var bind = tree.IndexOf("incompleteOwnedBind = true;", hit, StringComparison.Ordinal);
        var revoke = tree.IndexOf("_scopedBasis=null; _scopedCursor=null; _scopedGroupEnabled=false;", bind, StringComparison.Ordinal);
        var publishCursor = tree.IndexOf("_scopedOverviewFeedCursor=cursor; _scopedOverviewFeedKinds=kinds;", publish, StringComparison.Ordinal);
        var publishGuard = tree.IndexOf("if (!RequestCurrent() || incompleteOwnedBind && !ReferenceEquals(_visibleGroups, _groups)) return;", publish, StringComparison.Ordinal);
        Assert.True(bind >= 0 && revoke > bind && publish > revoke && publishGuard > publish &&
            publishCursor > publishGuard && verify > publishCursor);
        Assert.Contains("_scopedOverviewFeedCursor=observedCursor ?? displayedCursor;", tree[revoke..publish]);
        Assert.Contains("if (incompleteOwnedBind)", tree);
        Assert.Contains("_forceRefreshRequested = true;", tree[tree.IndexOf("if (incompleteOwnedBind)", StringComparison.Ordinal)..]);
        Assert.Contains("else if (completed is bool success && !token.IsCancellationRequested", tree);
        Assert.Contains("Запись КС-3 подтверждена SQL. Обновите список, не повторяйте операцию", tree);
    }

    [Fact]
    public void SameActPositionsReuseSharedIdentityAndNeverReplaceNativeRows()
    {
        var groups=Source("ActsEditorView.SameGroups.cs");
        var editor=Source("ActsEditorView.xaml.cs");
        var markup=Source("ActsEditorView.xaml");
        Assert.Contains("CostViewGroups.InFirstSeenOrder",groups);
        Assert.Contains("MaterialsMerge.IdentityKey(native[row.PositionId].Name, native[row.PositionId].Unit)",groups);
        Assert.Contains("!row.IsSection && (filter is null || filter(row))",groups);
        Assert.Contains("ActSameGroupHeader : INotifyPropertyChanged",groups);
        Assert.Contains("GroupDescription",groups);
        Assert.DoesNotContain("ActGrid.ItemsSource =",groups);
        Assert.Contains("GridSelectionScope.Rows(ActGrid).OfType<KsRowVm>().Where(row => !ActSameGroupRowCollapsed(row))",groups);
        Assert.Contains("ActSameGroupRowCollapsed(groupRow)",editor);
        Assert.Contains("VirtualizingPanel.IsVirtualizingWhenGrouping=\"True\"",markup);
        Assert.Contains("TargetName=\"GroupRows\" Property=\"Visibility\" Value=\"Collapsed\"",markup);
    }

    [Fact]
    public void ViewportRestoresOnlyExactActAndSurvivingUniqueRows()
    {
        var editor = Source("ActsEditorView.xaml.cs");
        var load = Source("ActsEditorView.Loading.cs");
        var view = Source("ActsEditorView.Viewport.cs");
        Assert.Contains("RememberActViewport();", editor);
        Assert.Contains("if (_connectionString != connectionString) ClearActViewports();", editor);
        Assert.Contains("if (!keptOpeningView) RestoreActViewport(generation);", load);
        Assert.Contains("opening.Retain && opening.Interacted", view);
        Assert.Contains("ViewportKey(string Connection, int Document, long Act)", view);
        Assert.Contains("GridRestoreIdentity.FindUnique(ActGrid.Items.OfType<KsRowVm>().Where(row => !ActSameGroupRowCollapsed(row)), wanted,", view);
        Assert.Contains("GridSelectionScope.TryReplaceResolvedCellsAndCurrent(ActGrid,", view);
        Assert.Contains("GridViewportOffsets.CaptureReferenceAnchors(ActGrid,", view);
        Assert.Contains("RestoreReferenceAnchorDeferred(ActGrid,", view);
        Assert.Contains("_publishedActId == key.Act && ReferenceEquals(_sheet, sheet) && ReferenceEquals(_rows, source)", view);
        Assert.Contains("GridEditInteraction.EditingCellContent(ActGrid) is null", view);
        Assert.Contains("GridSelectionScope.CaptureVisibleCells<KsRowVm>(ActGrid)", view);
        Assert.Contains("current, IsCurrent)) return", view);
        Assert.Contains("!GridEditInteraction.HasPendingEdit(ActGrid)", view);
        Assert.Contains("generation == _actLoadGeneration", view);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource, source)", view);
        Assert.Contains("ActGrid.SelectedCells.Count <= SelectionCapacity", view);
        Assert.Contains("ViewportCapacity = 8", view);
        Assert.Contains("if (!IsCurrent()) return;", view);
        Assert.Contains("ActGrid.IsVisible && SameFilter()", view);
    }
    [Fact]
    public void ColdActNavigationRemembersOnlyTheCurrentlyOwnedNativePrefix()
    {
        var view = Source("ActsEditorView.Viewport.cs");
        Assert.Contains("opening.Generation == _actLoadGeneration && opening.ContractId == _contractId && opening.VisitCurrent()", view);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource, opening.Source) && ActGrid.IsReadOnly", view);
        Assert.Contains("opening.Cursor is { IsPartial: false } && opening.Sheet.NativeOwner == ((long)_contractId, opening.ActId)", view);
        Assert.Contains("act = opening.ActId;", view);
        Assert.Contains("new ViewportKey(_connectionString, _contractId, act)", view);
        Assert.Contains("mounted: source => opening.Source = source", view);
        var load = Source("ActsEditorView.Loading.cs");
        Assert.Contains("ReferenceEquals(observedCursor, _scopedActFeedCursor) && ReferenceEquals(launchCursor, _scopedActLaunchCursor)", load);
        Assert.Contains("MayShowPrefix, SameVisit, () => preparation", load);
        Assert.Contains("_actViewports.TryGetValue(new ViewportKey(connectionString, contractId, loaded.ActId), out var saved)", load);
        Assert.Contains("saved!.TopAnchor?.Row", load);
        Assert.Contains("PrepareOpeningActView(formatted, sheet, words, filterState.OnlyAct, filterState.OnlyRest,", load);
        Assert.Contains("opening.Cursor is null && _scopedReadNonce is null && !string.IsNullOrEmpty(opening.Revision)", view);
        var grid = Source("OpeningGridRows.cs");
        Assert.Contains("visible.Insert(next, rows[next]);", grid);
        Assert.True(grid.IndexOf("mounted?.Invoke(visible);", StringComparison.Ordinal) <
            grid.IndexOf("grid.ItemsSource = visible;", StringComparison.Ordinal));
    }

}
