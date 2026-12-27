namespace GmcSmeta.Core.Tests;

// Source guard; visibility and SQL cancellation still need WPF/Pilot acceptance.
public sealed class KsActReadLifecycleSourceTests
{
    [Theory]
    [InlineData("position_42_qty",42L,"logical_qty")]
    [InlineData("position_42_formula",42L,"logical_formula")]
    [InlineData("position_42_historical_price",42L,"logical_historical_price")]
    [InlineData("position_42_historical_work_price",42L,"logical_historical_work_price")]
    [InlineData("position_9223372036854775807_qty",long.MaxValue,"logical_qty")]
    public void LogicalReceiptTargetUsesExactInvariantPositionId(string field,long expected,string native)
    {
        Assert.True(GmcSmeta.Core.Db.SqlActReceiptReadback.TryLogicalField(field,out var id,out var mapped));
        Assert.Equal(expected,id);
        Assert.Equal(native,mapped);
    }

    [Theory]
    [InlineData("position_042_qty")]
    [InlineData("position_0_qty")]
    [InlineData("position_-42_qty")]
    [InlineData("position_+42_qty")]
    [InlineData("position_9223372036854775808_qty")]
    [InlineData("position_42_QTY")]
    [InlineData("position_42_extra")]
    [InlineData("position_42")]
    public void MalformedLogicalReceiptTargetIsNotAccepted(string field) =>
        Assert.False(GmcSmeta.Core.Db.SqlActReceiptReadback.TryLogicalField(field,out _,out _));

    [Fact]
    public void CreationWithOpeningOrInitialCostsRequiresProtectedIdentityAndHoldsExactMarkers()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db")))
            root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db","SqlActLifecycleCommand.cs"));
        Assert.Contains("scope.Storage is null || !protectedIdentity",source);
        Assert.Contains("original.Scope.AgreementNumber,default,true,includeGroups:true",source);
        Assert.Contains("RequireCreationMetadata(conn,tx,current);",source);
        Assert.Contains("after.Storage==expectedStorage",source);
        Assert.Contains("!MatchesDeletionOverview(before,after,plan,h.ActId,h.Identity.AgreementId)",source);
        var charge=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlActChargeCommand.cs"));
        Assert.Contains("SqlActChargeOriginal.ReadFinancialStorage(conn,tx,identity.Agreement",source);
        Assert.Contains("token,tx.IsolationLevel==IsolationLevel.ReadCommitted,includeGroups:true",source);
        Assert.Contains("includeGroups:true",charge);
        Assert.Contains("actual.Count==1",charge);
        Assert.Contains("StringComparison.Ordinal",charge);
        var apply=source.IndexOf("var current=ReadCreation(conn,tx,creation.ContractId);",StringComparison.Ordinal);
        var insert=source.IndexOf("SqlServerActs.ApplyCreate",apply,StringComparison.Ordinal);
        var receipt=source.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",insert,StringComparison.Ordinal);
        var terminal=source.IndexOf("captureSignatureFinancialSettings:true,captureSignatureLinkedFinancial:true",receipt,StringComparison.Ordinal);
        var generated=source.IndexOf("VerifyProtectedCreatedId(",terminal,StringComparison.Ordinal);
        Assert.True(apply>=0 && apply<insert && insert<receipt && receipt<terminal && terminal<generated);
        Assert.Contains("RequireCreationMetadata(conn,tx,current with { NativeStorage=projectedNative })",source);
    }

    [Fact]
    public void OrdinaryInitialSignedPeerHasNativeCasAndPostJournalProof()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db")))
            root=root.Parent;
        Assert.NotNull(root);
        var db=Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db");
        var charge=File.ReadAllText(Path.Combine(db,"SqlActChargeCommand.cs"));
        var quantity=File.ReadAllText(Path.Combine(db,"SqlActQuantityCommand.cs"));
        var lifecycle=File.ReadAllText(Path.Combine(db,"SqlActLifecycleCommand.cs"));
        Assert.Contains("AND a.signed=@signed",charge);
        Assert.Contains("p.stage_src IS NOT NULL OR p.out_of_kp IS NULL OR p.out_of_kp<>0",charge);
        Assert.Contains("if(allowOrdinaryInitialOnly)",charge);
        Assert.Contains("OrdinaryInitialSignedActCountSql",charge);
        Assert.Contains("OrdinaryInitialSignedLineCountSql",charge);
        Assert.Contains("SqlActChargeOriginal.OrdinaryInitialSignedActCountSql",lifecycle);
        Assert.Contains("SqlActChargeOriginal.OrdinaryInitialSignedLineCountSql",lifecycle);
        Assert.Contains("agreementId,acts,signedPeersOnly:true",lifecycle);
        Assert.Contains("ORDER BY l.id",lifecycle);
        Assert.Contains("ORDER BY a.id",lifecycle);
        Assert.Contains("signedPeersOnly:true",lifecycle);
        Assert.Contains("ordinary_initial_signed_peer",quantity);
        var baseline=quantity.IndexOf("current.Header.OrdinaryInitialSignedPeer!=header.OrdinaryInitialSignedPeer",StringComparison.Ordinal);
        var receipt=quantity.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent",baseline,StringComparison.Ordinal);
        var terminal=quantity.IndexOf("afterHeader.OrdinaryInitialSignedPeer!=current.Header.OrdinaryInitialSignedPeer",
            receipt,StringComparison.Ordinal);
        Assert.True(baseline>=0 && baseline<receipt && receipt<terminal);
    }

    [Fact]
    public void PropertiesReceiptUsesTerminalNativeAndLegalProofInsideExecutor()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db")))
            root=root.Parent;
        Assert.NotNull(root);
        var db=Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db");
        var executor=File.ReadAllText(Path.Combine(db,"SqlWriteExecutor.cs"));
        var properties=File.ReadAllText(Path.Combine(db,"SqlActPropertiesCommand.cs"));
        Assert.Contains("properties.ApplyAndRecord(conn, tx, intent)",executor);
        var audit=properties.IndexOf("SqlServerActs.LogDraftEdit(conn",StringComparison.Ordinal);
        var journal=properties.IndexOf("SqlWriteReceiptStore.Record(conn",StringComparison.Ordinal);
        var native=properties.IndexOf("var readback=ReadNativeCore",StringComparison.Ordinal);
        var legal=properties.IndexOf("var legalAfter=SqlServerKsContractScope.Read",StringComparison.Ordinal);
        Assert.True(audit>=0 && journal>audit && native>journal && legal>native);
        Assert.Contains("!readback.Identity.SameNative(expectedIdentity)",properties);
        Assert.Contains("!MatchesLinkedPropertiesScope(legal,legalAfter)",properties);
        Assert.Contains("after.Storage==expectedStorage",properties);
        Assert.Contains("KsExplicitGroups.RequireSignedHistoryUnchanged(before,after)",properties);
        Assert.Contains("MatchesLinkedPropertiesScope(original.Scope,current)",properties);
        Assert.Contains("!afterCharges.UnselectedAmounts.SequenceEqual(beforeCharges.UnselectedAmounts)",properties);
    }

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
        Assert.Contains("IsVisibleChanged += (_, _) => { SignalActCellInput(); UpdateActReadVisibility(); };", editor);
        Assert.Contains("Loaded += (_, _) =>\n        {\n            UpdateActReadVisibility();", editor.Replace("\r\n", "\n"));
        Assert.Contains("if (_actLoadRequired || ActWritePending ||", loader);
        Assert.Contains("_resumeActId = _activeReadActId;", loader);
        Assert.Contains("_resumeActId is not long id", loader);
        Assert.Contains("ReloadAsync(id, reuseList: true, requiredReadback: false)", loader);
        Assert.Contains("bool requiredReadback = true", loader);
        Assert.Contains("requiredReadback ? CancellationToken.None : cancellation.Token", loader);
        Assert.Contains("if (_contractId == 0 || ActWritePending || _actLoadRequired ||", loader);
        Assert.Contains("(!requiredReadback && ScopedActReadBlocked)) return null;", loader);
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
        var details = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerActs.Parity.cs"));
        Assert.Contains("expectedContractId:rehearsalSchema==32 ? contractId : null", loader);
        var exactRead = loader.IndexOf("var details=SqlServerActs.ReadDetails", StringComparison.Ordinal);
        var sheetRead = loader.IndexOf("var sheet=SqlServerActs.ActSheet", exactRead, StringComparison.Ordinal);
        Assert.True(exactRead >= 0 && sheetRead > exactRead);
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn,transaction)", details);
        Assert.Contains("a.contract_id=@cid AND NOT (", details);
        Assert.Contains("InvalidActLinesPredicate", details);
        Assert.Contains("parent.object_id=c.object_id", details);
        Assert.Contains("parent.stage_of IS NULL AND ISNULL(parent.stage_rest,0)=0", details);
        Assert.Contains("p.stage_src IS NULL AND sy.stage_sys_src IS NOT NULL AND NOT EXISTS", details);
        Assert.Contains("ss.id=sy.stage_sys_src AND ss.contract_id=c.stage_of", details);
        Assert.Contains("parent.agreement_id=c.agreement_id", details);
        Assert.Contains("ss.contract_id=c.stage_of AND sy.stage_sys_src=ss.id", details);
        Assert.Contains("expectedContractId.HasValue && r.Read()", details);
        Assert.Contains("if(checkpoint.Unchanged)", loader);
        Assert.Contains("loaded.FeedHistoryLost", loader);
        Assert.Contains("var recoveryBasis = SqlFeedSnapshot.RequireRecoveryBasis(displayed, ownerCursor ?? probeCursor);", loader);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(requiredDisplayed, recoveryBasis)", loader);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(launchCursor, recoveryBasis)", loader);
        Assert.Contains("retainedDisplayed: requiredDisplayed", loader);
        Assert.Contains("var publishedCursor = ScopedReadCursor ?? _scopedHistoryCursor;", loader);
        var checkpointSource = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlPositionFeedBootstrap.cs"));
        Assert.Contains("RequireRecoveryBasis(retainedDisplayed, recoveryBasis)", checkpointSource);
        Assert.Contains("ReferenceEquals(recoveryBasis, probeCursor)", checkpointSource);
        Assert.Contains("ReadCompleteWindow(conn, tx, probeCursor, out var probeMinimum, token: token)", checkpointSource);
        Assert.Contains("historyLost |= CannotRetainHistory(page.Cursor, retainedDisplayed, probeMinimum);", checkpointSource);
        Assert.Contains("!historyLost && enabled.SetEquals(probeKinds)", checkpointSource);
        Assert.Contains("CannotRetainHistory(cursor, retainedDisplayed, minimum)", checkpointSource);
        var feedSource = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlWriteNotificationFeed.cs"));
        var readCore = feedSource.IndexOf("private static SqlWriteFeedPage ReadCore", StringComparison.Ordinal);
        var metadata = feedSource.IndexOf("var metadata = ReadMetadata(", readCore, StringComparison.Ordinal);
        var minimum = feedSource.IndexOf("minimum = metadata.Minimum;", metadata, StringComparison.Ordinal);
        var ready = feedSource.IndexOf("if (!metadata.Ready)", minimum, StringComparison.Ordinal);
        Assert.True(readCore >= 0 && metadata > readCore && minimum > metadata && ready > minimum);
        Assert.Contains("displayed: mayReuse ? null : recoveryBasis", loader);
        Assert.Contains("ReferenceEquals(probeCursor, recoveryBasis) && probeKinds is not null", loader);
        Assert.Contains("loaded.ScopedCursor!.IsCompletedContinuationOf(_scopedActFeedCursor)", loader);
        Assert.Contains("loaded = prefetched ??", loader);
        var captureOwner = loader.IndexOf("var ownerCursor = _scopedActFeedCursor ?? ScopedReadCursor ?? _scopedActLaunchCursor;", StringComparison.Ordinal);
        var clearCursor = loader.IndexOf("ScopedReadCursor = null;", captureOwner, StringComparison.Ordinal);
        var read = loader.IndexOf("displayed:ownerCursor,linked:linked", clearCursor, StringComparison.Ordinal);
        var verifyOwner = loader.IndexOf("!next.IsCompletedContinuationOf(ownerCursor)", read, StringComparison.Ordinal);
        // A newly selected ordinary act may retire its disabled predecessor
        // before formatting; that is not the final accepted publication.
        var openingRetire = loader.IndexOf("try { ClearActSheetState(); }", verifyOwner, StringComparison.Ordinal);
        Assert.True(captureOwner >= 0 && clearCursor > captureOwner && read > clearCursor &&
            verifyOwner > read && openingRetire > verifyOwner);
        var openingGuard = loader[verifyOwner..openingRetire];
        Assert.Contains("!loaded.FeedHistoryLost && confirmedReadback is null && historyReadback is null", openingGuard);
        Assert.Contains("var checkedOpening = mayCheckOpening && openingMember.CheckedOwner;", openingGuard);
        Assert.Contains("if (checkedOpening && !requiredReadback && prefetched is null && _sheet is not null &&", openingGuard);
        Assert.Contains("loaded.ActId != _publishedActId && LoadOwnerCurrent() && IsLoaded && IsVisible", openingGuard);
        Assert.Contains("!GridEditInteraction.HasLayoutBlockingEdit(ActGrid)", openingGuard);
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
        var publish = loader.IndexOf("ClearActSheetState();", accepted, StringComparison.Ordinal);
        var loadOwner = loader.IndexOf("if (!LoadOwnerCurrent()) return null;", publish, StringComparison.Ordinal);
        var publishCursor = loader.IndexOf("ScopedReadCursor = loaded.ScopedCursor;", publish, StringComparison.Ordinal);
        Assert.True(accepted > openingRetire && accepted < publish && publish < loadOwner && loadOwner < publishCursor);
        Assert.Contains("if (!ReferenceEquals(observedCursor, _scopedActFeedCursor) || !ReferenceEquals(launchCursor, _scopedActLaunchCursor))",
            loader[openingRetire..accepted]);
        Assert.Contains("scopedNonce != _scopedReadNonce", loader);
        Assert.Contains("!ReferenceEquals(linked, _ownedLinkedAct)", loader);
        Assert.Contains("await PollScopedActFromFeedAsync();", editor);
        Assert.Contains("StopScopedActPolling();", editor);
        var feed = File.ReadAllText(Path.Combine(app, "ActsEditorView.ScopedFeed.cs"));
        Assert.Contains("!HasCacheActivity", feed);
        var activity = editor[editor.IndexOf("internal bool HasCacheActivity", StringComparison.Ordinal)..
            editor.IndexOf("internal bool CanNavigateWorkspace", StringComparison.Ordinal)];
        Assert.Contains("GridEditInteraction.HasLayoutBlockingEdit(ActGrid)", activity);
        Assert.Contains("ScopedChargeHasPendingInput()", activity);
        var tabReturn = editor[editor.IndexOf("internal async void RefreshOnTabReturn()", StringComparison.Ordinal)..
            editor.IndexOf("public void ShowActSelector", StringComparison.Ordinal)];
        var editorFence = tabReturn.IndexOf("if (GridEditInteraction.HasLayoutBlockingEdit(ActGrid)) return;", StringComparison.Ordinal);
        Assert.True(editorFence >= 0 && editorFence < tabReturn.IndexOf("ResumeActReadIfNeeded();", StringComparison.Ordinal) &&
            editorFence < tabReturn.IndexOf("ReloadAsync(null", StringComparison.Ordinal) &&
            editorFence < tabReturn.IndexOf("await PollScopedActFromFeedAsync();", StringComparison.Ordinal) &&
            editorFence < tabReturn.IndexOf("RefreshFromServer();", StringComparison.Ordinal));
        var pollAdmission = feed.IndexOf("!HasCacheActivity", StringComparison.Ordinal);
        Assert.True(pollAdmission >= 0 && pollAdmission < feed.IndexOf("private async Task PollScopedActFromFeedAsync", StringComparison.Ordinal));
        Assert.Contains("bool Current() => !token.IsCancellationRequested && CanPollScopedAct()", feed);
        var pollRead = feed.IndexOf("await ReadOwnedActSnapshotAsync", StringComparison.Ordinal);
        var postReadFence = feed.IndexOf("if (!Current()) return;", pollRead, StringComparison.Ordinal);
        Assert.True(pollRead >= 0 && postReadFence > pollRead &&
            postReadFence < feed.IndexOf("_scopedActFeedCursor = next;", StringComparison.Ordinal) &&
            postReadFence < feed.IndexOf("prefetched: loaded", StringComparison.Ordinal));
        Assert.Contains("generation == _actLoadGeneration", feed);
        Assert.Contains("attachment == _exportAttachmentGeneration", feed);
        Assert.Contains("ReferenceEquals(displayed, ScopedReadCursor)", feed);
        Assert.Contains("if (!Current()) return;", feed);
        Assert.Contains("if (loaded.ReusePublished)", feed);
        Assert.Contains("prefetched: loaded", feed);
        Assert.Contains("var retained = displayed ?? history;", feed);
        Assert.Contains("ReferenceEquals(history, _scopedHistoryCursor)", feed);
        Assert.Contains("ownerCursor: observed ?? displayed ?? launch, requiredDisplayed: retained, launchCursor: launch", feed);
        Assert.Contains("ReferenceEquals(launch, _scopedActLaunchCursor)", feed);
        Assert.Contains("editable == _scopedEditable && expectedAgreementId == _scopedActAgreementId &&", feed);
        Assert.Contains("ReferenceEquals(linked, _ownedLinkedAct);", feed);
        Assert.Contains("!System.Windows.Interop.ComponentDispatcher.IsThreadModal", feed);
        Assert.Contains("Mouse.LeftButton == MouseButtonState.Released && !ActGrid.IsMouseCaptureWithin", feed);
        Assert.Contains("loaded.ScopedCursor is not { IsPartial:false } next", feed);
        Assert.Contains("new ScopedPending(command,input,direction,cursor,_connectionString,nonce,_contractId,_actId,owner,", scoped);
        Assert.Contains("historySource,_scopedHistoryCursor,removal) {DisplayOwner=CaptureActInputOwner()};", scoped);
        Assert.Contains("ScopedHistory? HistorySource,SqlWriteFeedCursor? HistoryCursor", scoped);
        Assert.Contains("var previousHistory=pending.HistoryCursor;", scoped);
        var admission=scoped[scoped.IndexOf("private bool ScopedCommandReady",StringComparison.Ordinal)..
            scoped.IndexOf("private bool ScopedCanSubmit",StringComparison.Ordinal)];
        Assert.Contains("ScopedReadCursor is { IsPartial:false } cursor",admission);
        Assert.Contains("observed.IsCompletedContinuationOf(cursor)",admission);
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedActLaunchCursor)",admission);
        Assert.Contains("(_scopedQueue?.PendingCount ?? 0)==0",admission);
        var begin=scoped[scoped.IndexOf("private Task BeginScopedActWrite",StringComparison.Ordinal)..
            scoped.IndexOf("private void ScopedWriteClosing",StringComparison.Ordinal)];
        Assert.Contains("Window.GetWindow(this) is not { IsLoaded:true } owner",begin);
        Assert.Contains("command.Intent.ClientSessionId!=_scopedSession",begin);
        Assert.Contains("command.Intent.ProtocolEpoch!=cursor.ProtocolEpoch",begin);
        Assert.True(begin.IndexOf("_scopedPending=pending;",StringComparison.Ordinal)<
            begin.IndexOf("RunScopedActWriteAsync(pending,reconcileOnly:false)",StringComparison.Ordinal));
        var inline=scoped[scoped.IndexOf("private void CommitScopedQuantity",StringComparison.Ordinal)..
            scoped.IndexOf("private async Task CommitScopedExtraQuantityAsync",StringComparison.Ordinal)];
        Assert.Contains("Введено: {raw}",inline[inline.IndexOf("catch(Exception ex)",StringComparison.Ordinal)..]);
        Assert.Contains("!pending.Cursor.IsCompletedContinuationOf(previousHistory)", scoped);
        Assert.Contains("!ReferenceEquals(previousHistory,_scopedHistoryCursor)", scoped);
        Assert.Contains("else if(pending.Direction!=0 || result.Receipt!.Changes.Any", scoped);
        Assert.Contains("if(!result.Receipt!.Changes.Any", scoped);
        Assert.Contains("!ScopedHistorySourceCurrent(pending.Direction,pending.HistorySource)", scoped);
        Assert.Contains("!ScopedHistorySourceCurrent(direction,historySource)", scoped);
        Assert.Contains("-1 => source is not null && _scopedUndo.Count!=0 && ReferenceEquals(_scopedUndo[^1],source)", scoped);
        Assert.Contains("1 => source is not null && _scopedRedo.Count!=0 && ReferenceEquals(_scopedRedo[^1],source)", scoped);
        Assert.Contains("redo ? 1 : -1,step);", scoped);
        Assert.Contains("pending.Command.Adapter is not (SqlActChargeCommand or SqlActQuantityCommand or SqlActPropertiesCommand or SqlActExtraCommand)", scoped);
        Assert.DoesNotContain("previousHistory?.IsCompletedContinuationOf(pending.Cursor)", scoped);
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
        var ownerGuard=scoped[scoped.IndexOf("private bool ScopedPendingDocumentCurrent",StringComparison.Ordinal)..
            scoped.IndexOf("private async Task RunScopedActWriteAsync",StringComparison.Ordinal)];
        Assert.Contains("pending.ConnectionString==_connectionString",ownerGuard);
        Assert.Contains("pending.Nonce==_scopedReadNonce",ownerGuard);
        Assert.Contains("pending.ContractId==_contractId && pending.ActId==_actId",ownerGuard);
        Assert.Contains("ReferenceEquals(pending.Owner,Window.GetWindow(this))",ownerGuard);
        Assert.Contains("if(!ScopedPendingOwnerCurrent(pending))",write);
        Assert.Contains("var cs=pending.ConnectionString;",write);
        Assert.Contains("var nonce=pending.Nonce;",write);
        var reserve=write.IndexOf("reservation=_scopedOrder.Reserve();",StringComparison.Ordinal);
        var transfer=write.IndexOf("completion=queue.EnqueueScoped(pending.Command,reservation);",StringComparison.Ordinal);
        var yield=write.IndexOf("await Task.Yield();",StringComparison.Ordinal);
        var disable=write.IndexOf("EditorRoot.IsEnabled=false;",StringComparison.Ordinal);
        Assert.True(reserve>=0 && reserve<transfer && transfer<yield && yield<disable);
        Assert.Contains("AttachScopedWriteCloseGuards(pending.Owner);",write[..reserve]);
        Assert.Contains("try { await RunScopedActWriteCoreAsync(pending,reconcileOnly); }",write[..reserve]);
        Assert.Contains("if(_scopedPending is null) DetachScopedWriteCloseGuards();",write[..reserve]);
        Assert.Contains("(_scopedWriteCloseGuard ??= new(ScopedWriteClosing)).Include(window);",scoped);
        Assert.Contains("_scopedWriteCloseGuard?.Dispose();",scoped);
        var sharedGuard = AppResourceSource.ReadSource("ReferenceWindowOperation.cs");
        Assert.Contains("for (var owner = window; owner is not null; owner = owner.Owner)",sharedGuard);
        Assert.Contains("if (owners.Add(owner)) owner.Closing += guard;",sharedGuard);
        Assert.Contains("foreach (var owner in owners) owner.Closing -= guard;",sharedGuard);
        Assert.DoesNotContain("owner.Closing-=ScopedWriteClosing;",write);
        Assert.Contains("unknown=reservation.HasQueueAdmission;",write[transfer..yield]);
        Assert.Contains("reservation?.DiscardIfUnused();",write[transfer..yield]);
        Assert.Contains("unknown=reservation?.HasQueueAdmission==true;",write[transfer..yield]);
        Assert.Contains("completion.Result is { Saved:false,UnknownCommit:false,ScopedResult:null }",write[transfer..yield]);
        Assert.Contains("dispatchError=ex;",write[transfer..yield]);
        Assert.Contains("if(dispatchError is not null)",write[yield..disable]);
        var reconcile=write.IndexOf("result=await _reconcileScopedAct(pending);",StringComparison.Ordinal);
        Assert.True(reconcile>disable);
        Assert.Contains("if(reconcileOnly || unknown)",write[disable..reconcile]);
        Assert.DoesNotContain("EnqueueScoped",write[reconcile..]);
        Assert.Contains("await queue!.SealScopedAndDrainAsync();",write[transfer..reconcile]);
        Assert.Contains("if(ReferenceEquals(_scopedQueue,queue)) _scopedQueue=null;",write);
        var publication=write.LastIndexOf("if(confirmedReceipt is null && !ScopedPendingOwnerCurrent(pending))",StringComparison.Ordinal);
        var unresolved=write.IndexOf("if(unknown)",publication,StringComparison.Ordinal);
        var readback=write.IndexOf("var matches=await ReloadAsync(reloadId,reuseList:false,requiredReadback:true,confirmedReadback:confirmed,prefetched:ready);",unresolved,StringComparison.Ordinal);
        Assert.True(publication>reconcile && unresolved>publication && readback>unresolved);
        Assert.Contains("ShowActUnavailable(",write[unresolved..readback]);
        Assert.Contains("ScopedReadCursor=null;",write[unresolved..readback]);
        Assert.DoesNotContain("ReloadAsync(",write[unresolved..readback]);
        Assert.Contains("applied=receipt.Saved && !unknown", write);
        Assert.Contains("unknown=receipt.RequiresScopedReconciliation(_scopedSession,pending.Command.Intent)", write);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession,pending.Command.Intent,result,journalOnly:true)",write);
        var confirmed = write.IndexOf("applied=true;", StringComparison.Ordinal);
        Assert.True(confirmed >= 0);
        var retireIntent = write.IndexOf("_scopedPending=null;", confirmed, StringComparison.Ordinal);
        var history = write.IndexOf("_scopedUndo.RemoveAt", StringComparison.Ordinal);
        Assert.True(retireIntent > confirmed && history > retireIntent);
        // An exception may retire only this operation. An uncertain outcome must
        // stay attached to the original intent until explicit journal recovery.
        var catchStart = write.IndexOf("// An error before submission", retireIntent, StringComparison.Ordinal);
        Assert.True(catchStart > retireIntent && publication > catchStart);
        var exceptionPath = write[catchStart..publication];
        var appliedPath = exceptionPath.IndexOf("if(applied)", StringComparison.Ordinal);
        var unappliedPath = exceptionPath.IndexOf("else", appliedPath, StringComparison.Ordinal);
        Assert.True(appliedPath >= 0 && unappliedPath > appliedPath);
        Assert.Contains("if(ReferenceEquals(_scopedPending,pending)) _scopedPending=null;",
            exceptionPath[appliedPath..unappliedPath]);
        var failurePath = exceptionPath[unappliedPath..];
        Assert.Contains("if(!unknown && ReferenceEquals(_scopedPending,pending)) _scopedPending=null;", failurePath);
        Assert.Equal(failurePath.IndexOf("_scopedPending=null;", StringComparison.Ordinal),
            failurePath.LastIndexOf("_scopedPending=null;", StringComparison.Ordinal));
        Assert.Contains("Запись подтверждена SQL. Не повторяйте ввод", write);
        Assert.Contains("SqlActReceiptReadback.Matches(conn,tx,contractId,own.Pending.ActId,",loader);
        Assert.Contains("confirmedReadback:confirmedReadback",loader);
        Assert.Contains("publishedTargetsMatch = loaded.ConfirmedTargetsMatch;",loader);
        Assert.Contains("if(_actLoadGeneration!=readbackGeneration",write[readback..]);
        Assert.Contains("if(applied && matches==false)",write[readback..]);
        Assert.Contains("_scopedUndo.Clear(); _scopedRedo.Clear();",write[readback..]);
        Assert.Contains("selectPosition=0;",write[readback..]);
        Assert.DoesNotContain("EnqueueScoped",write[readback..]);
    }
    [Fact]
    public void ConfirmedReadback_DistinguishesTemporaryAttachmentLossFromChangedOwner()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var scoped = File.ReadAllText(Path.Combine(app, "ActsEditorView.ScopedWrites.cs"));
        var loader = File.ReadAllText(Path.Combine(app, "ActsEditorView.Loading.cs")).Replace("\r\n","\n");
        Assert.Contains("if(!ScopedPendingDocumentCurrent(pending))", scoped);
        Assert.Contains("await WaitForConfirmedActAttachmentAsync(confirmed.Pending.Owner, SameReadbackSelection)", loader);
        Assert.Contains("attachment == _exportAttachmentGeneration", loader);
        Assert.Contains("if (ConfirmedAttachmentCurrent()) break;", loader);
        Assert.Contains("owner.Closed -= OwnerClosed;", loader);
        Assert.Contains("if (IsLoaded) _confirmedActAttachmentWait?.TrySetResult(true);", loader);
        Assert.Contains("if (Window.GetWindow(this) is { } host && !ReferenceEquals(host, owner))", loader);
        Assert.Contains("bool SameReadbackSelection() => LogicalLoadCurrent() && _actId == readbackActId;", loader);
        Assert.Contains("_actId = readbackActId = loaded.ActId;", loader);
        var publication = loader[loader.IndexOf("acceptedCursor = loaded.ScopedCursor;", StringComparison.Ordinal)..];
        foreach (var hook in new[] { "ClearActSheetState();", "ApplyActSnapshot(loaded, LoadOwnerCurrent);",
            "ApplyScopedInputAccess();", "EndActLoadingPresentation();", "RestoreActViewport(generation);" })
            Assert.Contains(hook + "\n            if (RetryAttachmentOnly()) goto ReadAttached;", publication);
        Assert.Contains("if(applied && matches==false)", scoped);
    }

}
