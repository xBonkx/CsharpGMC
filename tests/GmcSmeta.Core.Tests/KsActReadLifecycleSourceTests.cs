namespace GmcSmeta.Core.Tests;

// Source guard; visibility and SQL cancellation still need WPF/Pilot acceptance.
public sealed class KsActReadLifecycleSourceTests
{
    [Fact]
    public void NavigationCancelsOnlyOrdinaryReadsAndResumesRequestedAct()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ActsEditorView.Loading.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var loader = File.ReadAllText(Path.Combine(app, "ActsEditorView.Loading.cs"));
        var editor = File.ReadAllText(Path.Combine(app, "ActsEditorView.xaml.cs"));
        var extra = File.ReadAllText(Path.Combine(app, "ActsEditorView.ExtraMenu.cs"));
        Assert.Contains("IsVisibleChanged += (_, _) => UpdateActReadVisibility();", editor);
        Assert.Contains("Loaded += (_, _) => UpdateActReadVisibility();", editor);
        Assert.Contains("if (_actLoadRequired || ActWritePending ||", loader);
        Assert.Contains("_resumeActId = _activeReadActId;", loader);
        Assert.Contains("_resumeActId is not long id", loader);
        Assert.Contains("ReloadAsync(id, reuseList: true, requiredReadback: false)", loader);
        Assert.Contains("bool requiredReadback = true", loader);
        Assert.Contains("requiredReadback ? CancellationToken.None : cancellation.Token", loader);
        Assert.Contains("if (_contractId == 0 || ActWritePending || _actLoadRequired) return;", loader);
        Assert.Contains("token.IsCancellationRequested || generation != _actLoadGeneration", loader);
        Assert.Contains("token.IsCancellationRequested || generation != _actLoadGeneration", editor);
        Assert.Contains("SqlWriteClientAdmission.ReadLegacyRevision(conn, token)", editor);
        Assert.DoesNotContain("SqlServerDatabase.RevisionAsync(conn, token)", editor);
        Assert.Contains("string Revision() => SqlWriteClientAdmission.ReadLegacyRevision(conn, token);", loader);
        Assert.Contains("if (token.IsCancellationRequested) ResumeActReadIfNeeded();", editor);
        Assert.Contains("if (_contractId == 0 || _building || ActWritePending || _actLoadRequired) return;", editor);
        Assert.Contains("ReloadAsync(actId, reuseList: true, requiredReadback: false)", editor);
        Assert.Contains("await ReloadAsync(actId, reuseList: false);", editor);
        Assert.Contains("await ReloadAsync(actId, reuseList: false);", extra);
        Assert.Contains("ReadActSnapshot(connectionString, contractId,", editor);
        Assert.Contains("actId, null, \"\");", editor);
        var scoped = File.ReadAllText(Path.Combine(app, "ActsEditorView.ScopedWrites.cs"));
        Assert.Contains("if(!sameDocument)", editor);
        Assert.Contains("ResetScopedActHistory();", editor);
        Assert.Contains("Latest(Latest(_scopedActFeedCursor, ScopedReadCursor), _scopedActLaunchCursor)", editor);
        Assert.Contains("_scopedActLaunchCursor = Latest(prior, scopedLaunchCursor)", editor);
        Assert.Contains("first is { IsPartial:true } || second is { IsPartial:true }", editor);
        Assert.Contains("first.IsCompletedContinuationOf(second)", editor);
        Assert.Contains("second.IsCompletedContinuationOf(first)", editor);
        Assert.Contains("_scopedHistoryActId!=loaded.ActId", loader);
        Assert.Contains("loaded.ScopedCursor?.IsCompletedContinuationOf(_scopedHistoryCursor)!=true", loader);
        Assert.Contains("_scopedHistoryCursor = loaded.ScopedCursor;", loader);
        Assert.Contains("SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint", loader);
        Assert.Contains("if(checkpoint.Unchanged)", loader);
        Assert.Contains("loaded.FeedHistoryLost", loader);
        Assert.Contains("loaded.ScopedCursor!.IsCompletedContinuationOf(_scopedActFeedCursor)", loader);
        Assert.Contains("var loaded = prefetched ??", loader);
        var captureOwner = loader.IndexOf("var ownerCursor = _scopedActFeedCursor ?? ScopedReadCursor ?? _scopedActLaunchCursor;", StringComparison.Ordinal);
        var clearCursor = loader.IndexOf("ScopedReadCursor = null;", captureOwner, StringComparison.Ordinal);
        var read = loader.IndexOf("displayed:ownerCursor,linked:linked", clearCursor, StringComparison.Ordinal);
        var verifyOwner = loader.IndexOf("!next.IsCompletedContinuationOf(ownerCursor)", read, StringComparison.Ordinal);
        var publish = loader.IndexOf("ClearActSheetState();", verifyOwner, StringComparison.Ordinal);
        Assert.True(captureOwner >= 0 && clearCursor > captureOwner && read > clearCursor &&
            verifyOwner > read && publish > verifyOwner);
        Assert.Contains("ownerCursor is not null && !cursor.IsCompletedContinuationOf(ownerCursor)", loader);
        var checkpoint = loader.IndexOf("var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint", StringComparison.Ordinal);
        var reuse = loader.IndexOf("if(checkpoint.Unchanged)", checkpoint, StringComparison.Ordinal);
        var fences = loader[checkpoint..reuse];
        Assert.Contains("requiredDisplayed is not null && !cursor.IsCompletedContinuationOf(requiredDisplayed)", fences);
        Assert.Contains("launchCursor is not null && !cursor.IsCompletedContinuationOf(launchCursor)", fences);
        Assert.Contains("requiredDisplayed:publishedCursor,launchCursor:launchCursor", loader);
        Assert.Contains("!next.IsCompletedContinuationOf(publishedCursor)", loader);
        Assert.Contains("!next.IsCompletedContinuationOf(launchCursor)", loader);
        Assert.Contains("!ReferenceEquals(observedCursor, _scopedActFeedCursor)", loader);
        Assert.Contains("!ReferenceEquals(launchCursor, _scopedActLaunchCursor)", loader);
        Assert.Contains("_scopedActFeedCursor = acceptedCursor ?? observedCursor;", loader);
        var accepted = loader.IndexOf("acceptedCursor = loaded.ScopedCursor;", verifyOwner, StringComparison.Ordinal);
        Assert.True(accepted > verifyOwner && accepted < publish);
        Assert.Contains("scopedNonce != _scopedReadNonce", loader);
        Assert.Contains("!ReferenceEquals(linked, _ownedLinkedAct)", loader);
        Assert.Contains("await PollScopedActFromFeedAsync();", editor);
        Assert.Contains("StopScopedActPolling();", editor);
        var feed = File.ReadAllText(Path.Combine(app, "ActsEditorView.ScopedFeed.cs"));
        Assert.Contains("!HasCacheActivity", feed);
        Assert.Contains("generation == _actLoadGeneration", feed);
        Assert.Contains("attachment == _exportAttachmentGeneration", feed);
        Assert.Contains("ReferenceEquals(displayed, ScopedReadCursor)", feed);
        Assert.Contains("if (!Current()) return;", feed);
        Assert.Contains("if (loaded.ReusePublished)", feed);
        Assert.Contains("prefetched: loaded", feed);
        Assert.Contains("ownerCursor: observed ?? displayed ?? launch, requiredDisplayed: displayed, launchCursor: launch", feed);
        Assert.Contains("ReferenceEquals(launch, _scopedActLaunchCursor)", feed);
        Assert.Contains("editable == _scopedEditable && ReferenceEquals(linked, _ownedLinkedAct)", feed);
        Assert.Contains("!System.Windows.Interop.ComponentDispatcher.IsThreadModal", feed);
        Assert.Contains("Mouse.LeftButton == MouseButtonState.Released && !ActGrid.IsMouseCaptureWithin", feed);
        Assert.Contains("loaded.ScopedCursor is not { IsPartial:false } next", feed);
        Assert.Contains("new ScopedPending(command,input,direction,ScopedReadCursor!)", scoped);
        Assert.Contains("previousHistory?.IsCompletedContinuationOf(pending.Cursor)!=true", scoped);
        var historyMethod=scoped[scoped.IndexOf("internal Task ApplyScopedHistoryAsync",StringComparison.Ordinal)..
            scoped.IndexOf("private Task BeginScopedActWrite",StringComparison.Ordinal)];
        Assert.Contains("_scopedHistoryActId!=_actId",historyMethod);
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedHistoryCursor)",historyMethod);
        Assert.Contains("_scopedActFeedCursor.IsCompletedContinuationOf(cursor)",historyMethod);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession,step.Command.Intent,step.Result)",historyMethod);
        Assert.Contains("step.Command.Intent.ProtocolEpoch!=cursor.ProtocolEpoch",historyMethod);
        Assert.Contains("CanRetainScopedActExtraHistory(candidateExtra,result)",scoped);
        Assert.Contains("extra.CreateInverse(_scopedSession,result,Guid.NewGuid())",scoped);
        Assert.Contains("current.IsCompletedContinuationOf(pending.Cursor)", scoped);
        Assert.Contains("current.IsCompletedContinuationOf(previousHistory)", scoped);
        Assert.Contains("if(failure is null && !_loadFailed && !readbackContinuous)", scoped);
        var write = scoped[scoped.IndexOf("private async Task RunScopedActWriteAsync", StringComparison.Ordinal)..];
        Assert.Contains("var unknown=reconcileOnly;", write);
        Assert.Contains("applied=receipt.Saved && !receipt.UnknownCommit", write);
        Assert.Contains("receipt.Saved && !applied", write);
        var confirmed = write.IndexOf("applied=true;", StringComparison.Ordinal);
        Assert.True(confirmed >= 0);
        var retireIntent = write.IndexOf("_scopedPending=null;", confirmed, StringComparison.Ordinal);
        var history = write.IndexOf("_scopedUndo.RemoveAt", StringComparison.Ordinal);
        Assert.True(retireIntent > confirmed && history > retireIntent);
        Assert.Contains("if(applied)", write);
        Assert.Contains("if(!unknown) _scopedPending=null;", write);
        Assert.Contains("Запись подтверждена SQL. Не повторяйте ввод", write);
    }
}
