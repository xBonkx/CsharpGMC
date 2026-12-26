using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class TrashReadLifecycleTests
{
    [Theory]
    [InlineData("SqlStageRestoreCommand", "row.Entry, row.Entry.StageOf!.Value")]
    [InlineData("SqlStandaloneTrashRestoreCommand", "row.Entry")]
    [InlineData("SqlTrashForgetCommand", "row.Entry")]
    public void ActualShownCursorFeedsEverySelectionSnapshot(string command, string entry)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "TrashWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "TrashWindow.xaml.cs")).ReplaceLineEndings("\n");
        var db = Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db");
        var list = File.ReadAllText(Path.Combine(db, "SqlServerTrashRestore.cs")).ReplaceLineEndings("\n");
        var reader = File.ReadAllText(Path.Combine(db, command + ".cs")).ReplaceLineEndings("\n");
        Assert.Contains("return (List(conn, ct, tx, fullId, includeStandalone), cursor);", list);
        Assert.Contains("_scopedDisplayedCursor = snapshot.Cursor;", app);
        Assert.Contains("_scopedDisplayedCursor is not { IsPartial: false } shown", app);
        Assert.Contains(command + ".CaptureOwnedEntryAsync(_connectionString, nonce,\n                    " +
            entry + ", _scopedEpoch, token, shown)", app);
        Assert.Contains("SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, shown)", reader);
        Assert.Contains("ReferenceEquals(_scopedDisplayedCursor, shown)", app);
    }

    [Theory]
    [InlineData("SqlStageRestoreCommand","SqlStageRestoreCommand.Batch.cs","ScopedRestoreBatch=group;")]
    [InlineData("SqlTrashForgetCommand","SqlTrashForgetCommand.cs","ScopedForgetBatch=batch;")]
    public void ActualShownCursorAndExactSelectedSetFeedTheBatchSnapshot(string command,string file,string publication)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","TrashWindow.xaml.cs")))root=root.Parent;
        Assert.NotNull(root);
        var app=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App","TrashWindow.xaml.cs")).ReplaceLineEndings("\n");
        var db=Path.Combine(root.FullName,"src","GmcSmeta.Core","Db");
        var reader=File.ReadAllText(Path.Combine(db,file)).ReplaceLineEndings("\n");
        var selection=app[app.IndexOf("private async Task SelectScopedBatchAsync",StringComparison.Ordinal)..
            app.IndexOf("private async Task ForgetAsync",StringComparison.Ordinal)];
        Assert.Contains("_scopedDisplayedCursor is not { IsPartial:false } shown",selection);
        Assert.Contains("selected.SequenceEqual(TrashGrid.SelectedItems.OfType<Row>().OrderBy(row=>row.Id))",selection);
        Assert.Contains("ReferenceEquals(_scopedDisplayedCursor,shown)",selection);
        Assert.Contains("var entries=selected.Select(row=>row.Entry).ToArray();",selection);
        Assert.Contains(command+".CaptureOwnedEntriesAsync(_connectionString,nonce,entries,_scopedEpoch,token,shown)",selection);
        Assert.Contains("shown.IsPartial || SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,shown).ProtocolEpoch!=epoch",reader);
        Assert.Contains("SqlServerTrash.SameTrashMetadata",reader);
        Assert.Contains("RunOwnedSchema32Async",reader);
        var prompt=selection.IndexOf("MessageBox.Show(this",StringComparison.Ordinal);
        var cleanup=selection.IndexOf("finally",prompt,StringComparison.Ordinal);
        var handoff=selection.IndexOf("if(accepted && (batch is not null||group is not null) && SameSelection())",cleanup,StringComparison.Ordinal);
        var publish=selection.IndexOf(publication,handoff,StringComparison.Ordinal);
        var result=selection.IndexOf("DialogResult=true;",publish,StringComparison.Ordinal);
        Assert.True(prompt>=0&&cleanup>prompt&&handoff>cleanup&&publish>handoff&&result>publish);
        Assert.DoesNotContain("await ",selection[handoff..result]);
    }

    [Fact]
    public void CancelledSnapshotDoesNotOpenSql()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerTrash.ReadSnapshot("invalid connection", cancellation.Token));
    }

    [Fact]
    public void OwnedShellTrashReadKeepsTheOriginalNavigationVisit()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.Trash.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var shell = File.ReadAllText(Path.Combine(app, "MainWindow.Trash.cs")).ReplaceLineEndings("\n");
        var dialog = File.ReadAllText(Path.Combine(app, "TrashWindow.xaml.cs")).ReplaceLineEndings("\n");
        var launch = shell[shell.IndexOf("var source = PageHost.Content;", StringComparison.Ordinal)..
            shell.IndexOf("var operation = Guid.NewGuid();", StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(server, _serverConn)", launch);
        Assert.Contains("generation == _estimateOpenGeneration", launch);
        Assert.Contains("dataGeneration == _navigationDataGeneration", launch);
        Assert.Contains("cursor.IsCompletedContinuationOf(current)", launch);
        Assert.Contains("if (!SelectionCurrent()) return;", launch);
        Assert.Contains("if (!SelectionCurrent())\n                    throw", launch);
        Assert.Contains("scopedReadCurrent: SelectionCurrent, scopedReadFloor: cursor", launch);

        var reload = dialog[dialog.IndexOf("private async Task SafeReloadAsync()", StringComparison.Ordinal)..
            dialog.IndexOf("private long? CurrentId()", StringComparison.Ordinal)];
        Assert.Contains("var floor = _scopedDisplayedCursor ?? _scopedReadFloor;", reload);
        Assert.Contains("includeStandalone: true, displayed: floor", reload);
        Assert.Contains("if (!ScopedReadCurrent) return;\n            TrashGrid.ItemsSource", reload);
        Assert.Contains("if (hasData) TrashGrid.SelectedIndex = 0;\n            if (!ScopedReadCurrent)", reload);
        Assert.Contains("var ready = _canWrite && IsLoaded && ScopedReadCurrent", reload);
        var selection = dialog[dialog.IndexOf("private async Task SelectScopedStageAsync", StringComparison.Ordinal)..
            dialog.IndexOf("private async Task ForgetAsync", StringComparison.Ordinal)];
        Assert.Contains("!ScopedReadCurrent || _loadCancellation is not null", selection);
        Assert.Contains("IsLoaded && ScopedReadCurrent &&\n            ReferenceEquals(TrashGrid.SelectedItem, row)", selection);
        var cleanup = selection.IndexOf("finally", StringComparison.Ordinal);
        var handoff = selection.IndexOf("if (accepted && SameSelection())", StringComparison.Ordinal);
        Assert.True(cleanup >= 0 && handoff > cleanup);
        Assert.Contains("var accepted = false;", selection[..cleanup]);
        Assert.Contains("accepted = SameSelection();", selection[..cleanup]);
        Assert.DoesNotContain("ScopedSelection = original;", selection[..handoff]);
        Assert.DoesNotContain("ScopedForgetSelection = discard;", selection[..handoff]);
        Assert.DoesNotContain("ScopedStandaloneSelection = standalone;", selection[..handoff]);
        Assert.DoesNotContain("await ", selection[handoff..selection.IndexOf("DialogResult = true;", StringComparison.Ordinal)]);

        var core = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerTrashRestore.cs")).ReplaceLineEndings("\n");
        var scopedList = core[core.IndexOf("internal static async Task<IReadOnlyList<TrashEntry>> ReadOwnedStageEntriesAsync", StringComparison.Ordinal)..
            core.IndexOf("private static IReadOnlyList<TrashEntry> List", StringComparison.Ordinal)];
        Assert.Contains("RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>", scopedList);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed);", scopedList);
        Assert.Contains("if (cursor.ProtocolEpoch != epoch)", scopedList);
        Assert.Contains("return (List(conn, ct, tx, fullId, includeStandalone), cursor);", scopedList);
    }

    [Theory]
    [InlineData("SqlTrashForgetCommand", "dialog.ScopedForgetSelection")]
    [InlineData("SqlStandaloneTrashRestoreCommand", "dialog.ScopedStandaloneSelection")]
    [InlineData("SqlStageRestoreCommand", "dialog.ScopedSelection")]
    public void ShellTrashRechecksOwnerForEveryCommandAfterUiCallbacksBeforeFifo(string command, string selection)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.Trash.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var shell = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "MainWindow.Trash.cs")).ReplaceLineEndings("\n");
        int At(string text)
        {
            var index = shell.IndexOf(text, StringComparison.Ordinal);
            Assert.True(index >= 0, text);
            return index;
        }

        var choose = At(selection);
        var prepare = At(command + ".CreateOwnedSchema32(nonce,");
        var disable = At("RootLayout.IsEnabled = false;");
        var saving = At("StatusText.Text = \"Корзина: сохранение…\";");
        var gate = At("if (!SelectionCurrent() || !TargetEditorsIdle())");
        var queue = At("new ContractCellSaveQueue(");
        var pending = At("_shellTrashPending = submitted;");
        var reserve = At("reservation = _shellTrashOrder.Reserve();");
        var enqueue = At("ack = await queue.EnqueueScoped(prepared, reservation)");
        Assert.True(choose < prepare && prepare < disable && disable < saving && saving < gate);
        Assert.True(gate < queue && queue < pending && pending < reserve && reserve < enqueue);
        Assert.DoesNotContain("restoreObject &&", shell[saving..pending]);
        Assert.Contains("throw new SqlWriteDependencyException", shell[gate..pending]);
        Assert.Contains("TrashAffectsContract(prepared.Adapter, pair.Key)", shell);
        Assert.DoesNotContain("await ", shell[gate..enqueue]);
        Assert.DoesNotContain("IsEnabled", shell[gate..enqueue]);

        var receipt = At("SqlWriteReceipt.RequireConfirmed(_shellTrashSession, pending.Command.Intent, confirmed)");
        var proof = At("SqlServerTrash.ReadScopedLifecycleReceipt(conn, tx, pending.Command.Adapter");
        var owner = At("Workspace.ReadScopedObjectNavigation(conn, tx, checked((int)target.ObjectId)");
        var publish = At("PublishScopedTrashNavigation(nonce, restored)");
        Assert.True(enqueue < receipt && receipt < proof && proof < owner && owner < publish);
        Assert.DoesNotContain("EnqueueScoped", shell[receipt..publish]);
    }

    [Theory]
    [InlineData("ScopedRestoreBatch","SqlStageRestoreCommand.CreateOwnedBatchSchema32")]
    [InlineData("ScopedForgetBatch","SqlTrashForgetCommand.CreateOwnedBatchSchema32")]
    public void ShellBatchUsesSameOwnerFenceAndSingleFifoReceipt(string selection,string factory)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","MainWindow.Trash.cs")))root=root.Parent;
        Assert.NotNull(root);
        var shell=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App","MainWindow.Trash.cs")).ReplaceLineEndings("\n");
        int At(string value)
        {
            int index=shell.IndexOf(value,StringComparison.Ordinal);
            Assert.True(index>=0,value);
            return index;
        }
        var choose=At("dialog."+selection);
        var prepare=At(factory+"(nonce,");
        var owner=At("if (!SelectionCurrent() || !TargetEditorsIdle())");
        var enqueue=At("ack = await queue.EnqueueScoped(prepared, reservation)");
        var receipt=At("SqlWriteReceipt.RequireConfirmed(_shellTrashSession, pending.Command.Intent, confirmed)");
        var proof=At("SqlServerTrash.ReadScopedLifecycleReceipt(conn, tx, pending.Command.Adapter");
        var publish=At("PublishScopedTrashNavigation(nonce, restored)");
        Assert.True(choose<prepare&&prepare<owner&&owner<enqueue&&enqueue<receipt&&receipt<proof&&proof<publish);
        Assert.DoesNotContain("await ",shell[owner..enqueue]);
        Assert.DoesNotContain("EnqueueScoped",shell[receipt..publish]);
    }

    [Fact]
    public void ReloadInvalidatesRevisionUntilAuthoritativeReadback()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "TrashWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "TrashWindow.xaml.cs")).ReplaceLineEndings("\n");
        Assert.Contains("Loaded += async", source);
        Assert.Contains("Closed += (_, _) => _loadCancellation?.Cancel()", source);
        Assert.Contains("await Task.Run", source);
        Assert.Contains("SqlServerTrash.ReadSnapshot(_connectionString, token)", source);
        Assert.Contains("if (token.IsCancellationRequested || !IsLoaded) return;", source);
        Assert.Contains("if (!_commitUncertain && _canWrite && (_scopedNonce is not null || LegacyAdmissionCurrent))", source);
        Assert.Contains("if (_scopedNonce is null && !LegacyAdmissionCurrent) return;", source);
        Assert.Contains("LegacyAdmissionCurrent => _scopedNonce is null &&", source);
        Assert.Contains("_legacyAdmission?.Invoke() ?? MainWindow.LegacyServiceAdmissionCurrent(this, _connectionString)", source);
        Assert.Equal(4, source.Split("if (!LegacyAdmissionCurrent || !_canWrite || !IsLoaded", StringSplitOptions.None).Length - 1);
        Assert.Contains("if (!LegacyAdmissionCurrent) return;\n            Restored = await Task.Run", source);
        Assert.Contains("if (!LegacyAdmissionCurrent) return;\n            if (!await Task.Run", source);
        Assert.Contains("_revision = snapshot.Revision;", source);
        Assert.Contains("_mutationBusy || _commitUncertain ||", source);
        Assert.Contains("string.IsNullOrWhiteSpace(_revision) || TrashGrid.SelectedItems.Count != 1", source);
        Assert.Contains("!ReferenceEquals(TrashGrid.SelectedItem, row)", source);
        Assert.Contains("MessageBoxImage.Warning, MessageBoxResult.No", source);
        Assert.Contains("if (_mutationBusy) e.Cancel = true;", source);
        Assert.Contains("await Task.Run(() => SqlServerTrash.Restore(_connectionString, id, revision))", source);
        Assert.Contains("await Task.Run(() => SqlServerTrash.Forget(_connectionString, id, revision))", source);
        Assert.Contains("finally { EndMutation(); }", source);
        Assert.Contains("if (Restored is not null) DialogResult = true;", source);
        Assert.Contains("SqlServerTrash.Restore(_connectionString, id, revision)", source);
        Assert.Contains("SqlServerTrash.Forget(_connectionString, id, revision)", source);
        Assert.Contains("BlockUncertainCommit()", source);
        Assert.Contains("ReadOwnedStageListAsync", source);
        Assert.Contains("await SelectScopedStageAsync(nonce);", source);
        Assert.Contains("await SelectScopedStageAsync(nonce, forget: true);", source);
        Assert.Contains("return; // no legacy fallback", source);
        Assert.Contains("SqlTrashForgetCommand.CaptureOwnedEntryAsync", source);
        Assert.Contains("SqlStageRestoreCommand.CaptureOwnedEntryAsync", source);
        Assert.Contains("ScopedSelection = original;", source);
        Assert.Contains("SqlStandaloneTrashRestoreCommand.CaptureOwnedEntryAsync", source);
        Assert.Contains("if (accepted && SameSelection())", source);
        var main = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml.cs")).ReplaceLineEndings("\n");
        Assert.Contains("PageHost.Content is EstimateView { ScopedNonce: not null } scoped", main);
        Assert.Contains("new TrashWindow(connection, LegacyTrashCurrent)", main);
        Assert.Contains("connection == _sqlConnectionString && ReferenceEquals(server, _serverConn)", main);
        Assert.Contains("dialog.Restored is not { } restored || !LegacyTrashCurrent()", main);
        Assert.Contains("_ = scoped.OpenScopedStageTrashAsync();", main);
        var stages = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedStages.cs")).ReplaceLineEndings("\n");
        Assert.Contains("dialog.ScopedSelection is not { } original", stages);
        Assert.Contains("SqlStageRestoreCommand.CreateOwnedSchema32(nonce, original", stages);
        Assert.Contains("SqlTrashForgetCommand.CreateOwnedSchema32(nonce, discard", stages);
        Assert.Contains("SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(nonce, standalone", stages);
        Assert.Contains("await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(restore.Intent, restore)", stages);
        Assert.Contains("await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(forget.Intent, forget)", stages);
        Assert.Contains("await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command)", stages);
        var structure = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedStructure.cs")).ReplaceLineEndings("\n");
        Assert.Contains("SqlServerTrash.ReadScopedLifecycleReceipt", structure);
        var core = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerTrashRestore.cs")).ReplaceLineEndings("\n");
        Assert.Contains("stageRestore.ReadReceiptValues(conn, tx, token, out var restoredId,expectedGenerated)", core);
        var stageProof=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlStageRestoreCommand.cs")).ReplaceLineEndings("\n");
        Assert.Contains("restoredId = ReadRestoredId(conn, tx, token,expectedGenerated)",stageProof);
        Assert.Contains("SqlWriteGeneratedIds.ReadPayload(conn,tx,Intent,RestoreIdentity.PayloadBytes,token)",stageProof);
        Assert.Contains("RequireRestoredIdentity(payload,emitted)",stageProof);
        var batchProof=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlStageRestoreCommand.Batch.cs")).ReplaceLineEndings("\n");
        Assert.Contains("ReadBatchRestoredIds(conn,tx,family,token,emitted)[0].RootId",stageProof);
        Assert.Contains("VerifyNativeRestoreTargets(conn,tx,expected.Members.Zip(identities",batchProof);
        Assert.Contains("RequireOrdinaryRowsRetired(conn,tx,RetiredStageRows(expected.Members)",batchProof);
        Assert.Contains("restore.ReadReceiptValues(conn, tx, token, out var objectId, out var documentId)", core);
        var scoped = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedDiscount.cs")).ReplaceLineEndings("\n");
        Assert.Contains("ReadScopedObjectNavigation", scoped);
        var view = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.xaml.cs")).ReplaceLineEndings("\n");
        Assert.Contains("main.PublishScopedTrashNavigation(this, restoredNavigation)", view);
        var navigation = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.SqlServer.cs")).ReplaceLineEndings("\n");
        var start = navigation.IndexOf("internal void PublishScopedTrashNavigation(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = navigation.IndexOf("private long _stageNavigationRequest", start, StringComparison.Ordinal);
        var route = navigation[start..end];
        Assert.Contains("source.ScopedCursor != navigation.Cursor ||\n            !ReferenceEquals(PageHost.Content, source) || !source.CanOpenOwnedFiles(connection, nonce)) return;", route);
        Assert.Contains("_sqlConnectionString == connection && _scopedReadNonce == nonce &&\n        _scopedCursor is { IsPartial: false } && IsLoaded && !_detached && CanTransferDocument", scoped);
        var publishRows = route.IndexOf("PublishScopedObjectRows(navigation);", StringComparison.Ordinal);
        var openRestored = route.IndexOf("OpenScopedEstimate(restored, connection, nonce, rebuildTree: true);", StringComparison.Ordinal);
        Assert.True(publishRows >= 0 && openRestored > publishRows);
        Assert.Contains("RetainScopedNavigationCursor(navigation.Cursor);", navigation);
        Assert.Contains("!cursor.IsCompletedContinuationOf(RequireScopedShellCursor())", navigation);
        Assert.Contains("if (_serverConn is null || ScopedShellNonce != nonce || _sqlConnectionString != connection ||", route);
        Assert.Contains("var cursor = RequireScopedShellCursor();", route);

        // Reusing the editor must fence writes before reattach; creating it
        // must seed the owned read with the complete shell cursor.
        Assert.Contains("cached.MatchesDocumentIdentity(restored))", route);
        Assert.Contains("cursor.IsCompletedContinuationOf(cachedCursor) || cachedCursor.IsCompletedContinuationOf(cursor)", route);
        Assert.Contains("page = new EstimateView(_serverConn, restored, connection, nonce, cursor,linkedOpening);", route);
        Assert.Contains("var linkedOpening=restored is {Kind:\"kp\",StageOf:int full,StageRest:false,Locked:false}",route);
        Assert.Contains("_estimateCache.TryGetValue(full,out var parentPage)?parentPage.CaptureLinkedMoneySource(connection,nonce,cursor,navigation:true):null;",route);
        var linkedSource=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.FinancialGraph.cs")).ReplaceLineEndings("\n");
        var linkedRead=linkedSource[linkedSource.IndexOf("internal LinkedStageClientMoney.ReadSource? CaptureLinkedMoneySource(",StringComparison.Ordinal)..
            linkedSource.IndexOf("// Never install the historical single-price proof",StringComparison.Ordinal)];
        Assert.Contains("connection!=_sqlConnectionString || nonce!=_scopedReadNonce",linkedRead);
        Assert.Contains("_doc is not {Kind:\"kp\",IsStage:false,StageRest:false,IsKpArchived:false,Locked:false}",linkedRead);
        Assert.Contains("_scopedWritePending || _scopedCellBurst is not null || _scopedConfirmedReadback is not null",linkedRead);
        Assert.Contains("_scopedUnresolved is not null || HasUnsettledCacheWrites || navigation && !CanTransferDocument",linkedRead);
        Assert.Contains("!floor.IsSameCompletedCheckpoint(cursor) || !(_scopedFeedCursor??cursor).IsSameCompletedCheckpoint(cursor)",linkedRead);
        Assert.Contains("!FinancialBasisCurrent(basis,cursor)",linkedRead);
        Assert.Contains("basis.Original.ClientStageMoney?.Owns(basis.Original.Graph)!=true",linkedRead);
        var refreshOnAttach = route.IndexOf("page.RequireScopedRefreshOnAttach(cursor,linkedOpening);", StringComparison.Ordinal);
        var attach = route.IndexOf("ShowPage(page);", StringComparison.Ordinal);
        Assert.True(refreshOnAttach >= 0 && attach > refreshOnAttach);
        var consumeAttachCheck = view.IndexOf("else if (_checkCachedEstimateOnAttach)", StringComparison.Ordinal);
        Assert.True(consumeAttachCheck >= 0);
        var checkAttach = view.IndexOf("_checkCachedEstimateOnAttach = false;", consumeAttachCheck, StringComparison.Ordinal);
        var reloadAttach = view.IndexOf("_ = ReloadDocumentAsync(allowUnchanged: true);", checkAttach, StringComparison.Ordinal);
        Assert.True(checkAttach > consumeAttachCheck && reloadAttach > checkAttach);
        var invalidate = scoped.IndexOf("internal void RequireScopedRefreshOnAttach(SqlWriteFeedCursor shellCursor,LinkedStageClientMoney.ReadSource? linkedOpening=null)", StringComparison.Ordinal);
        var lifecycle = scoped.IndexOf("internal void OnScopedTrashLifecycleConfirmed()", StringComparison.Ordinal);
        Assert.True(invalidate >= 0 && lifecycle > invalidate);
        Assert.Contains("if (_scopedReadNonce is null || !CanTransferDocument)",scoped[invalidate..lifecycle]);
        Assert.Contains("RetainScopedEstimateReadFloor(shellCursor);", scoped[invalidate..lifecycle]);
        Assert.Contains("_linkedStageOpening=linkedOpening;",scoped[invalidate..lifecycle]);
        Assert.Contains("_checkCachedEstimateOnAttach = true;", scoped[invalidate..lifecycle]);
        Assert.Contains("_publishedEstimateRevision == _serverRevision &&", scoped);
        Assert.Contains("_publishedEstimateRevision = identityChanged ? \"\" : loaded.Revision;", view);
        Assert.Contains("_scopedLaunchCursor = scopedLaunchCursor;", view);
        Assert.Contains("_linkedStageOpening=linkedOpening;",view);
        Assert.Contains("RequireRecoveryBasis(requiredDisplayed, requiredObserved) ?? _scopedLaunchCursor", scoped);
        Assert.DoesNotContain("ReloadAndSelect(", route);
        Assert.DoesNotContain("SqlServerDatabase.Revision(", route);
        Assert.DoesNotContain("OpenEstimate(", route);
        Assert.Contains("SelectObjectFromNavigation(obj, scopedNavigation: navigation)", route);
        var cards = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.ObjectCards.cs")).ReplaceLineEndings("\n");
        Assert.Contains("Workspace.ReadScopedObjectNavigation(conn, tx, o.Id, null, cursor, ct, mode)", cards);
        Assert.Contains("restored is { Cards: not null }", cards);
        var shellTrash = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.Trash.cs")).ReplaceLineEndings("\n");
        var closeStart = shellTrash.IndexOf("private void GuardShellTrashClose(", StringComparison.Ordinal);
        var closeEnd = shellTrash.IndexOf("private async Task OpenOwnedShellTrashAsync", closeStart, StringComparison.Ordinal);
        Assert.True(closeStart >= 0 && closeEnd > closeStart);
        var closeGuard = shellTrash[closeStart..closeEnd];
        Assert.Contains("if (!_shellTrashBusy && _shellTrashPending is null) return;", closeGuard);
        Assert.Contains("e.Cancel = true;", closeGuard);
        Assert.DoesNotContain("MessageBox.Show", closeGuard);
        Assert.DoesNotContain("ReconcileOwnedSchema32", closeGuard);
        Assert.Contains("new TrashWindow(connection, nonce, 0, cursor.ProtocolEpoch,", shellTrash);
        Assert.Contains("reservation = _shellTrashOrder.Reserve();", shellTrash);
        Assert.Contains("queue.EnqueueScoped(prepared, reservation)", shellTrash);
        Assert.Contains("reservation?.DiscardIfUnused();", shellTrash);
        Assert.Contains("if (reservation is null || !reservation.HasQueueAdmission) _shellTrashPending = null;", shellTrash);
        Assert.Contains("ack.RequiresScopedReconciliation(_shellTrashSession, prepared.Intent)", shellTrash);
        Assert.Contains("if (!unknown && !ack.Saved)", shellTrash);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(_shellTrashSession, pending.Command.Intent, confirmed, journalOnly: true)", shellTrash);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, pending.Command.Intent)", shellTrash);
        Assert.Contains("var submitted = new ShellTrashPending(connection, nonce, cursor, prepared);", shellTrash);
        Assert.Contains("unresolved.Connection != connection || unresolved.Nonce != nonce", shellTrash);
        Assert.Contains("!cursor.IsCompletedContinuationOf(pending.Cursor)", shellTrash);
        Assert.Contains("pending.Confirmed ?? await Task.Run", shellTrash);
        var reconcile = shellTrash.IndexOf("ReconcileOwnedSchema32(pending.Connection, pending.Nonce, pending.Command.Intent)", StringComparison.Ordinal);
        var fence = shellTrash.IndexOf("ScopedShellCursor?.IsCompletedContinuationOf(pending.Cursor) != true)", reconcile, StringComparison.Ordinal);
        var nonApp = shellTrash.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(_shellTrashSession, pending.Command.Intent, confirmed, journalOnly: true)", StringComparison.Ordinal);
        Assert.True(reconcile >= 0 && fence > reconcile && nonApp > fence);
        Assert.Contains("_sqlConnectionString == pending.Connection && ScopedShellNonce == pending.Nonce", shellTrash);
        Assert.Contains("if (_shellTrashPending is not null)", main);
        Assert.Contains("Сначала вернитесь к исходному подключению S-01 и сверьте операцию корзины.", main);
        var refresh = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.Navigation.cs")).ReplaceLineEndings("\n");
        Assert.Contains("Сначала вернитесь к исходному подключению S-01 и сверьте операцию корзины.", refresh);
        Assert.Contains("receipt.Changes.All", shellTrash);
        Assert.Contains("SqlServerTrash.ReadScopedLifecycleReceipt", shellTrash);
        Assert.DoesNotContain("SqlServerTrash.Restore(", shellTrash);
        Assert.DoesNotContain("SqlServerTrash.Forget(", shellTrash);
        Assert.Contains("trash.IsEnabled = SqlWritesEnabled || ScopedShellNonce is not null",
            File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.Navigation.cs")).ReplaceLineEndings("\n"));
    }
}
