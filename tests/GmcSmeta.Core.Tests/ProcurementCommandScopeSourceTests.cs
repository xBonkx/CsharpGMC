using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementCommandScopeSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file)).ReplaceLineEndings("\n");
    }

    [Fact]
    public void InvoiceNumberUsesTheSameExactGuardFromContextMenuAndMoreThroughConfirmation()
    {
        var nav = Source("GmcSmeta.App/ProcurementPane.Navigation.cs").ReplaceLineEndings("\n");
        var context = nav[nav.IndexOf("private bool PopulateScopedBulkStatusMenu", StringComparison.Ordinal)..
            nav.IndexOf("private void AddScopedBuyInvoiceAction", StringComparison.Ordinal)];
        var helper = nav[nav.IndexOf("private void AddScopedBuyInvoiceAction", StringComparison.Ordinal)..
            nav.IndexOf("private void ProcurementMore_Click", StringComparison.Ordinal)];
        var more = nav[nav.IndexOf("private void ProcurementMore_Click", StringComparison.Ordinal)..];
        Assert.Contains("var hasInvoice = includeSupplier && selection is [var row]", context);
        Assert.Contains("&& !canRequest && !hasInvoice) return false;", context);
        Assert.Contains("if (includeSupplier)", context);
        Assert.Contains("AddScopedBuyInvoiceAction(menu, selection);", context);
        Assert.Contains("AddScopedBuyInvoiceAction(menu, selected);", more);
        Assert.Contains("var row = selected is [var only] ? only : null;", helper);
        Assert.Contains("enabled: offered", helper);
        Assert.Contains("ReferenceEquals(row, SelectedHistoryRow())", helper);
        Assert.Contains("visit == _controlExportVisibilityGeneration", helper);
        Assert.Contains("owner is { IsLoaded: true } && ReferenceEquals(owner, Window.GetWindow(this))", helper);
        Assert.Contains("ReferenceEquals(exact, current))\n                EditScopedBuyInvoice();", helper);
        Assert.DoesNotContain("SqlWriteExecutor", helper);
        var pane = Source("GmcSmeta.App/ProcurementPane.ScopedCells.cs");
        var modal = pane[pane.IndexOf("private void EditScopedBuyInvoice()", StringComparison.Ordinal)..
            pane.IndexOf("// Only adapters with the existing explicit inverse route", StringComparison.Ordinal)];
        Assert.Contains("visit != _controlExportVisibilityGeneration", modal);
        Assert.Contains("ReferenceEquals(exact, current)", modal);
        Assert.Contains("TryPrepareScopedBuyCell(exact, dialog.Value", modal);
    }

    [Fact]
    public void LeaseRetainsOriginalRevisionAndSelectionAndIsSingleUse()
    {
        var ui = Source("GmcSmeta.App/ProcurementPane.xaml.cs");
        Assert.Contains("_generation == _owner._reloadGeneration", ui);
        Assert.Contains("ReferenceEquals(_rows, _owner._allRows) && _owner._revision == Revision", ui);
        Assert.Contains("ReferenceEquals(_primary, GridSelectionScope.Primary(_owner.BuyGrid))", ui);
        Assert.Contains("!IsCurrent() || !_owner._snapshotCanWrite", ui);
        Assert.Contains("_writeStarted = true;", ui);
        Assert.Contains("MessageBoxImage.Warning, MessageBoxResult.No", ui);
        Assert.Contains("CurrentHistoryTarget(row, movement, operation.Revision)", ui);
        var load = Source("GmcSmeta.App/ProcurementPane.Loading.cs");
        Assert.Contains("_snapshotCanWrite = _scopedBuyNonce is null && accepted.CanWrite;", load);
        Assert.Contains("BuyGrid.IsReadOnly = !_snapshotCanWrite;", load);
        var sql = Source("GmcSmeta.Core/Db/SqlServerProcurement.cs");
        Assert.Contains("(includeProcurementIdentity ? OwnedSystemChoicesQuery : SystemChoicesQuery) + \";\\n\"", sql);
        Assert.Contains("(includeProcurementIdentity ? OwnedBuyWriteScope : BuyWriteScope), conn, tx)", sql);
        Assert.Contains("var canWrite = snapshot.CanWrite && SqlSchemaCompatibility.IsWritablePilot", sql);
        Assert.Contains("CanWrite = canWrite, WriteBaseline = baseline", sql);
        Assert.Contains("captureWriteBaseline: true", load);
    }

    [Fact]
    public void OwnedExtraDefaultDestinationUsesOnlyTheNativeMatchInTheDisplayedSnapshot()
    {
        var projection = Source("GmcSmeta.Core/Db/SqlServerProcurement.cs");
        var owned = Source("GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraCreate.cs");
        var legacy = Source("GmcSmeta.Core/Db/SqlServerProcurement.Extras.cs");
        Assert.Contains("DefaultExtraSystemNameSql = \"name=N'Вне КП'\"", projection);
        Assert.Contains("CONVERT(bit,CASE WHEN ", projection);
        Assert.Contains("DefaultExtraSystemNameSql + \" THEN 1 ELSE 0 END) AS is_default_extra\"", projection);
        Assert.Contains("includeProcurementIdentity ? OwnedSystemChoicesQuery : SystemChoicesQuery", projection);
        Assert.Contains("DefaultExtraSystemId = defaultExtraSystemId", projection);
        Assert.Contains("RequireDisplayedExtraDestination(displayed.Snapshot, selectedSystem, destination);", owned);
        Assert.Contains("selectedSystem ?? displayed.DefaultExtraSystemId", owned);
        Assert.Contains("destination.System != expected || expectedId.HasValue && expected is null", owned);
        Assert.Contains("DefaultExtraSystemNameSql", owned);
        Assert.Contains("DefaultExtraSystemNameSql", legacy);
        Assert.Contains("ApplyAddExtra(conn, tx, contract, destination.System?.Id,", owned);
        Assert.DoesNotContain("s.Name == \"Вне КП\"", owned);
    }

    [Fact]
    public void MovementAndExtraCommandsRejectMixedOrChangedSelection()
    {
        var selection = Source("GmcSmeta.App/ProcurementPane.CommandScope.cs");
        Assert.Contains("selected.Count > 0 && GridSelectionScope.MatchesRows(BuyGrid, selected)", selection);
        Assert.Contains("selected.All(CurrentBuyingSourceRow)", selection);
        Assert.Contains("!row.Work && row.PositionId > 0 && GridRowSequence.ContainsIndexedReference(_allRows,", selection);
        Assert.Contains("GridSelectionScope.IsCurrentRow(BuyGrid, row)", selection);
        var movement = Source("GmcSmeta.App/ProcurementPane.MovementFlows.cs");
        Assert.Contains("items.Any(item => !allowed.Contains(item.PositionId))", movement);
        Assert.Contains("CurrentHistoryTarget(position, movement, operation.Revision)", movement);
        Assert.Contains("date, document, note, revision", movement);
        var extras = Source("GmcSmeta.App/ProcurementPane.BulkExtras.cs");
        Assert.Contains("selected.Any(row => !row.OutOfKp || row.IsSub)", extras);
        Assert.Contains("!preview.Decisions.Select(x => x.PositionId).SequenceEqual(ids)", extras);
        Assert.Contains("MessageBoxImage.Warning, MessageBoxResult.No", extras);
        var menu = Source("GmcSmeta.App/ProcurementPane.Navigation.cs");
        Assert.Contains("Guard(ProcurementDeleteExtra_Click)", menu);
        Assert.Contains("selected.All(row => row.OutOfKp && !row.IsSub)", menu);
    }

    [Fact]
    public void LegacyBuyingContextMenuUsesOneValidatedSelectionAndRechecksOnClick()
    {
        var pane = Source("GmcSmeta.App/ProcurementPane.xaml.cs");
        var start = pane.IndexOf("private void BuyGrid_ContextMenuOpening(", StringComparison.Ordinal);
        var end = pane.IndexOf("private void SetStatus(", start, StringComparison.Ordinal);
        var menu = pane[start..end];
        var capture = menu[menu.IndexOf("var selection =", StringComparison.Ordinal)..
            menu.IndexOf("bool CanExecute()", StringComparison.Ordinal)];
        var project = "GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray()";
        Assert.Equal(1, capture.Split(project).Length - 1);
        Assert.Contains("if (!CurrentBuyingSelection(selection)) { e.Handled = true; return; }", capture);
        Assert.Contains("var ids = selection.Select(item => item.PositionId).Distinct().OrderBy(id => id).ToArray();", capture);
        Assert.True(capture.IndexOf("CurrentBuyingSelection(selection)", StringComparison.Ordinal) <
            capture.IndexOf("var ids = selection.", StringComparison.Ordinal));
        Assert.DoesNotContain("SelectedBuyingIds()", capture);
        var click = menu[menu.IndexOf("bool CanExecute()", StringComparison.Ordinal)..];
        Assert.Contains("CanStartOperation && _revision == revision", click);
        Assert.Contains("attachment == _attachmentGeneration && generation == _reloadGeneration", click);
        Assert.Contains("CurrentBuyingRow(row) && CurrentBuyingSelection(selection)", click);
        Assert.Contains("ids.Contains(row.PositionId) && SelectedBuyingIds().OrderBy(id => id).SequenceEqual(ids)", click);
        Assert.Contains("if (CanExecute()) _ = OpenMovementDialogAsync", click);
        Assert.Contains("if (CanExecute()) handler(sender, args)", click);
        Assert.Contains("!PopulateScopedBulkStatusMenu(MovementMenu, selected, includeSupplier: true)", menu);
    }

    [Fact]
    public void SqlChecksActiveScopeAndExactSupplementRoots()
    {
        foreach (var file in new[] { "SqlServerProcurement.cs", "SqlServerProcurement.Movements.cs",
            "SqlServerProcurement.Extras.cs", "SqlServerProcurement.BulkExtras.cs", "SqlServerProcurement.SheetImport.cs" })
        {
            var sql = Source("GmcSmeta.Core/Db/" + file);
            Assert.Contains("ISNULL(o.archived,0)=0", sql);
            Assert.Contains("ISNULL(c.stage_rest,0)=0", sql);
        }
        var extra = Source("GmcSmeta.Core/Db/SqlServerProcurement.Extras.cs");
        Assert.Contains(".SequenceEqual(expectedRoots.OrderBy(id => id))", extra);
        Assert.Contains("IsolationLevel.Serializable", extra);
    }

    [Fact]
    public void OwnedProcurementGridUsesDisplayedOriginalAndConfirmedFifoWithoutLegacyFallback()
    {
        var pane = Source("GmcSmeta.App/ProcurementPane.xaml.cs");
        var load = Source("GmcSmeta.App/ProcurementPane.Loading.cs");
        var owner = Source("GmcSmeta.App/ProcurementPane.ScopedCells.cs");
        Assert.Contains("SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, scopedNonce)", pane);
        Assert.Contains("CanStartReadOperation => LegacyBuyAdmissionCurrent", pane);
        Assert.Contains("TrySubmitScopedBuyCell(exact, rawInput)", pane);
        Assert.Contains("await RecoverScopedBuyAsync()", pane);
        Assert.Contains("SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async", load);
        Assert.Contains("scoped?.Cursor.IsCompletedContinuationOf(_scopedBuyHistoryCursor)", load);
        Assert.Contains("scoped!.Cursor.IsCompletedContinuationOf(pending.Cursor)", load);
        Assert.Contains("CompleteScopedBuyReadback(pending, pendingContinuation && !scoped!.HistoryLost, matches);", load);
        Assert.Contains("if (scoped is not null && (!scopedContinuation || scoped.HistoryLost))", load);
        Assert.Contains("_scopedBuyFullCursor = _scopedBuyHistoryCursor = scoped?.Cursor;", load);
        Assert.Contains("var fullCursor = _scopedBuyFullCursor;", load);
        Assert.Contains("historyBasis: fullCursor", load);
        Assert.Contains("ReferenceEquals(fullCursor, _scopedBuyFullCursor)", load);
        Assert.DoesNotContain("_scopedBuyFullCursor = null", load);
        Assert.Contains("pendingContinuation && RequireScopedBuyReadback(pending, scoped!", load);
        Assert.Contains("_pendingScopedBuy is { Result: null }", load);
        Assert.Contains("_scopedBuySnapshot = scoped;", load);
        Assert.Contains("ClearScopedBuyPending();", owner);
        var submit = owner[owner.IndexOf("private bool SubmitScopedBuyPrepared(", StringComparison.Ordinal)..
            owner.IndexOf("private static string[] ScopedSupplierNames", StringComparison.Ordinal)];
        var guard = submit.IndexOf("!observed.IsCompletedContinuationOf(basis.Cursor)", StringComparison.Ordinal);
        var pending = submit.IndexOf("_pendingScopedBuy = pending;", StringComparison.Ordinal);
        var reserve = submit.IndexOf("reservation = _scopedBuyOrder.Reserve();", StringComparison.Ordinal);
        var enqueue = submit.IndexOf("queue.EnqueueScoped(pending.Command, reservation)", StringComparison.Ordinal);
        var finish = submit.IndexOf("CompleteScopedBuyAsync(pending, FinishScopedBuyQueueAsync", StringComparison.Ordinal);
        Assert.True(guard >= 0 && pending > guard && reserve > pending && enqueue > reserve && finish > enqueue);
        Assert.Contains("ReferenceWindowOperation.ProtectAncestorClose(owner, ScopedBuyOwnerClosing,", submit[pending..reserve]);
        Assert.Contains("includeWindow: true", submit[pending..reserve]);
        var clear = owner.IndexOf("private void ClearScopedBuyPending()",StringComparison.Ordinal);
        var release = owner.IndexOf("_scopedBuyAncestorCloseGuard?.Dispose();",clear,StringComparison.Ordinal);
        var retire = owner.IndexOf("_pendingScopedBuy = null;",clear,StringComparison.Ordinal);
        Assert.True(clear >= 0 && release > clear && retire > release);
        Assert.Contains("reservation?.DiscardIfUnused()", submit);
        Assert.Contains("reservation is null || !reservation.HasQueueAdmission", submit);
        Assert.Contains("completion.IsCompletedSuccessfully", submit);
        Assert.Contains("Saved: false, UnknownCommit: false, ScopedResult: null", submit);
        Assert.Contains("!refusal.RequiresScopedReconciliation(_scopedBuySession, pending.Command.Intent)", submit);
        Assert.Contains("await queue.SealScopedAndDrainAsync().ConfigureAwait(false)", submit);
        var recovery = owner[owner.IndexOf("private Task RecoverScopedBuyAsync()", StringComparison.Ordinal)..];
        Assert.Contains("CompleteScopedBuyAsync(pending) : Task.CompletedTask", recovery);
        Assert.Contains("var ack = await dispatch;", recovery);
        Assert.DoesNotContain("EnqueueScoped(", recovery);
        Assert.DoesNotContain("_scopedBuyOrder.Reserve()", recovery);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32", owner);
        Assert.Contains("pending.Result", owner);
        Assert.Contains("command.AdvanceConfirmed(_scopedBuySession", owner);
        Assert.Contains("SameEvidence", owner);
        Assert.Contains("_pendingScopedBuy is not null) e.Cancel = true;", owner);
        Assert.Contains("internal bool HasPendingScopedBuyOutcome => _pendingScopedBuy is not null;", owner);
        var standalone = Source("GmcSmeta.App/ProcurementWindow.xaml.cs");
        Assert.Contains("Closing += (_, e) => { if (!pane.TryAllowStandaloneClose()) e.Cancel = true; };", standalone);
        Assert.Contains("ReferenceWindowOperation.ProtectOwnerCloseWhile(this, () => !pane.TryAllowStandaloneClose())", standalone);
        Assert.DoesNotContain("if (scopedNonce is not null)", standalone);
        var close = pane[pane.IndexOf("internal bool TryAllowStandaloneClose()", StringComparison.Ordinal)..
            pane.IndexOf("private sealed class OperationLease", StringComparison.Ordinal)];
        Assert.Contains("if (HasPendingScopedBuyOutcome)", close);
        Assert.Contains("HasCacheActivity || _buyCellSession is not null || _buyEditSnapshot is not null", close);
        Assert.Contains("HasUnsubmittedBuyDetails()", close);
        Assert.Contains("Сверить запись закупок", close);
        Assert.DoesNotContain("TryCommitEditor", close);
        Assert.DoesNotContain("Enqueue", close);
        Assert.DoesNotContain("RecoverScopedBuyAsync", close);
        Assert.DoesNotContain("SqlServerDatabase.Revision", owner);
        Assert.DoesNotContain("LockRevision", owner);
    }

    [Fact]
    public void OwnedProcurementHistoryMenuCannotReviveAfterHiddenVisit()
    {
        var menu = Source("GmcSmeta.App/ProcurementPane.Navigation.cs");
        var load = Source("GmcSmeta.App/ProcurementPane.Loading.cs");
        var pane = Source("GmcSmeta.App/ProcurementPane.xaml.cs");
        var reports = Source("GmcSmeta.App/ProcurementPane.Exports.cs");
        Assert.Contains("else SuspendBuyReads();", pane);
        Assert.Contains("private void SuspendBuyReads()\n    {\n        InvalidateBuyReportVisit();", load);
        Assert.Contains("private void InvalidateBuyReportVisit() => ++_controlExportVisibilityGeneration;", reports);

        var start = menu.IndexOf("private void ProcurementMore_Click", StringComparison.Ordinal);
        var end = menu.IndexOf("MenuChoice(menu, ", start, StringComparison.Ordinal);
        var history = menu[start..end];
        Assert.Contains("var generation = _reloadGeneration;\n        var menuVisit = _controlExportVisibilityGeneration;", history);
        Assert.Contains("bool HistoryMenuCurrent() => menuVisit == _controlExportVisibilityGeneration &&", history);
        Assert.Contains("attachment == _attachmentGeneration && generation == _reloadGeneration;", history);
        Assert.Contains("if (HistoryMenuCurrent())\n                    RunScopedBuyHistory(true, undoStep);", history);
        Assert.Contains("if (HistoryMenuCurrent())\n                    RunScopedBuyHistory(false, redoStep);", history);
        Assert.Contains("enabled: HistoryMenuCurrent() && CanScopedBuyHistory(true)", history);
        Assert.Contains("enabled: HistoryMenuCurrent() && CanScopedBuyHistory(false)", history);
        Assert.DoesNotContain("ClearScopedBuyHistory", history);
    }

    [Fact]
    public void OwnedProcurementSupplierAndHistoryUseExactCapturedEvidence()
    {
        var owner = Source("GmcSmeta.App/ProcurementPane.ScopedCells.cs");
        var pane = Source("GmcSmeta.App/ProcurementPane.xaml.cs");
        var load = Source("GmcSmeta.App/ProcurementPane.Loading.cs");
        var sql = Source("GmcSmeta.Core/Db/SqlServerProcurement.cs");
        Assert.Contains("SqlSupplierChoice.ReadDirectory(conn, tx, cursor.ProtocolEpoch, ct)", sql);
        Assert.Contains("AssignOwnedSchema32Supplier", owner);
        Assert.Contains("TryResolveDirectoryName", owner);
        Assert.Contains("ReferenceEquals(basis, _scopedBuySnapshot)", owner);
        Assert.Contains("CurrentBuyingSelection(selected)", owner);
        Assert.Contains("dialog.EnableSupplierCompletion(ScopedSupplierNames(basis), initialRows: 32)", owner);
        Assert.Contains("SupplierCompletion.AttachDeferredNames(e.EditingElement, ScopedSupplierNames(basis), 32, CancellationToken.None)", pane);
        Assert.Contains("command.CreateInverse(_scopedBuySession, previous.Result, Guid.NewGuid())", owner);
        Assert.Contains("RecordScopedBuyHistory(pending);", owner);
        Assert.Contains("var historyRetained = continuation && matches;", owner);
        Assert.Contains("var irreversible = !HasScopedBuyInverse(pending.Command.Adapter);", owner);
        Assert.Contains("HasScopedBuyInverse(step.Command.Adapter)", owner);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedBuySession, step.Command.Intent, step.Result)", owner);
        Assert.Contains("if (!ScopedBuyReportReady ||", owner);
        Assert.Contains("step.Command.Adapter is SqlServerProcurement.OwnedExtraEdit or SqlServerProcurement.OwnedFirstReceipt", owner);
        Assert.Contains("? CanStartScopedExtraDeletion : CanStartScopedBuyCell", owner);
        Assert.Contains("observed.IsCompletedContinuationOf(step.Cursor)", owner);
        Assert.Contains("basis.ContractId != _contractId", owner);
        Assert.Contains("!ReferenceEquals(ScopedBuyHistoryTop(undo), previous)", owner);
        Assert.Contains("!ReferenceEquals(ScopedBuyHistoryTop(direction < 0), historySource)", owner);
        Assert.Contains("HistorySource: historySource", owner);
        Assert.Contains("!ReferenceEquals(source[^1], pending.HistorySource)", owner);
        Assert.Contains("!observed.IsCompletedContinuationOf(pending.Cursor)", owner);
        Assert.Contains("new ScopedBuyHistory(pending.Command, result, observed, historyRows, firstReceipt)", owner);
        Assert.Contains("SubmitScopedBuyPrepared(inverse, basis, undo ? -1 : 1, previous)", owner);
        var run = owner.IndexOf("private void RunScopedBuyHistory", StringComparison.Ordinal);
        var prepare = owner.IndexOf("command.CreateInverse(_scopedBuySession, previous.Result, Guid.NewGuid())", run, StringComparison.Ordinal);
        var invalidInverse = owner.IndexOf("ClearScopedBuyHistory();", prepare, StringComparison.Ordinal);
        var dispatch = owner.IndexOf("SubmitScopedBuyPrepared(inverse, basis, undo ? -1 : 1, previous)", prepare, StringComparison.Ordinal);
        Assert.True(run >= 0 && prepare > run && invalidInverse > prepare && dispatch > invalidInverse);
        Assert.Contains("if (inverse.Intent.Changes.All(c => c.Expected.Equals(c.Desired)))", owner[prepare..dispatch]);
        var menu = Source("GmcSmeta.App/ProcurementPane.Navigation.cs");
        Assert.Contains("var undoStep = ScopedBuyHistoryTop(true);", menu);
        Assert.Contains("var redoStep = ScopedBuyHistoryTop(false);", menu);
        Assert.Contains("RunScopedBuyHistory(true, undoStep)", menu);
        Assert.Contains("RunScopedBuyHistory(false, redoStep)", menu);
        var report = Source("GmcSmeta.App/ProcurementPane.Exports.cs");
        Assert.Contains("!HasUnsubmittedBuyDetails()", report);
        Assert.Contains("observed.IsCompletedContinuationOf(basis.Cursor)", report);
        var inverseStart = owner.IndexOf("private static bool HasScopedBuyInverse(", StringComparison.Ordinal);
        var inverseEnd = owner.IndexOf("private bool CanScopedBuyHistory", inverseStart, StringComparison.Ordinal);
        var inversePolicy = owner[inverseStart..inverseEnd];
        Assert.Contains("SqlProcurementFieldCommand or", inversePolicy);
        Assert.Contains("SqlMixedCellWriteCommand or", inversePolicy);
        Assert.Contains("SqlMaterialSupplierCreateCommand { IsProcurementAssignment: true }", inversePolicy);
        Assert.Contains("SqlServerProcurement.OwnedSheetInvoiceWrite", inversePolicy);
        Assert.Contains("SqlServerProcurement.OwnedExtraEdit", inversePolicy);
        Assert.DoesNotContain("OwnedExtraCreate", inversePolicy);
        Assert.DoesNotContain("OwnedExtraDelete", inversePolicy);
        Assert.Contains("catch (InvalidOperationException) { historyRetained = false; }", owner);
        var settle = owner.IndexOf("private void CompleteScopedBuyReadback(", StringComparison.Ordinal);
        var clearHistory = owner.IndexOf("if (!historyRetained || irreversible)", settle, StringComparison.Ordinal);
        var clearPending = owner.IndexOf("ClearScopedBuyPending();", settle, StringComparison.Ordinal);
        Assert.True(settle >= 0 && clearHistory > settle && clearPending > clearHistory);
        Assert.Contains("ClearScopedBuyHistory();", owner[clearHistory..clearPending]);
        var barrier = owner.IndexOf("private void ClearScopedBuyHistory()", StringComparison.Ordinal);
        var record = owner.IndexOf("private void RecordScopedBuyHistory", barrier, StringComparison.Ordinal);
        Assert.True(barrier >= 0 && record > barrier);
        Assert.Contains("_scopedBuyUndo.Clear();", owner[barrier..record]);
        Assert.Contains("_scopedBuyRedo.Clear();", owner[barrier..record]);
        Assert.Contains("ClearScopedBuyHistory();", load);
        Assert.Contains("CompleteScopedBuyReadback(pending, continuation: false, matches: false);", Source("GmcSmeta.App/ProcurementPane.Incremental.cs"));
        Assert.Contains("SqlWriteReceipt.RequireConfirmed", owner);
        Assert.Contains("pending.Direction < 0 ? _scopedBuyUndo : _scopedBuyRedo", owner);
        Assert.Contains("if (_scopedBuyNonce is not null)", pane);
    }

    [Fact]
    public void OwnedProcurementInverseConflictInvalidatesHistoryBeforeReload()
    {
        var owner = Source("GmcSmeta.App/ProcurementPane.ScopedCells.cs");
        var rejected = owner.IndexOf("else if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedBuySession, pending.Command.Intent, result,", StringComparison.Ordinal);
        Assert.True(rejected >= 0);
        var reload = owner.IndexOf("await TryReloadAsync(preserveStatus: true);", rejected, StringComparison.Ordinal);
        Assert.True(reload > rejected);
        var branch = owner[rejected..reload];
        Assert.Contains("journalOnly: dispatch is null || queriedJournal", branch);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(_scopedBuySession, pending.Command.Intent, result,", branch);
        var reconciliation = owner.IndexOf("var queriedJournal = !SqlWriteReceipt.IsConfirmed(_scopedBuySession, pending.Command.Intent, result)", StringComparison.Ordinal);
        Assert.True(reconciliation >= 0 && reconciliation < rejected);
        Assert.Contains("if (queriedJournal)", owner[reconciliation..rejected]);
        Assert.Contains("!SqlWriteReceipt.IsConfirmed(_scopedBuySession, pending.Command.Intent, result)", owner[reconciliation..rejected]);
        Assert.Contains("pending.Direction != 0", branch);
        Assert.Contains("result.State == SqlWriteExecutionState.Rejected", branch);
        Assert.Contains("result.Conflict?.MatchesIntent(pending.Command.Intent) == true", branch);
        Assert.Contains("if (inverseConflict) ClearScopedBuyHistory();", branch);
    }

    [Fact]
    public void ConfirmedProcurementInverseFallsBackAfterSparseSqlReadFailure()
    {
        var owner = Source("GmcSmeta.App/ProcurementPane.ScopedCells.cs");
        var retained = owner.IndexOf("_pendingScopedBuy = confirmed;", StringComparison.Ordinal);
        Assert.True(retained >= 0);
        var rejected = owner.IndexOf("else if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedBuySession, pending.Command.Intent, result,", retained, StringComparison.Ordinal);
        Assert.True(rejected > retained);
        var branch = owner[retained..rejected];
        Assert.Contains("catch (SqlException) when (confirmed.Direction != 0 &&", branch);
        Assert.Contains("ReferenceEquals(confirmed, _pendingScopedBuy) && ReferenceEquals(beforePatch, _scopedBuySnapshot)", branch);
        var sparse = branch.IndexOf("await TryPatchScopedBuyRowsAsync(confirmed)", StringComparison.Ordinal);
        var fallback = branch.IndexOf("await ReloadAsync(preserveStatus: true)", StringComparison.Ordinal);
        Assert.True(sparse >= 0 && fallback > sparse);
        Assert.DoesNotContain("ClearScopedBuyPending()", branch);
        Assert.DoesNotContain("SubmitScopedBuy", branch);
        var loader = Source("GmcSmeta.App/ProcurementPane.Loading.cs");
        var reload = loader.IndexOf("private async Task<bool> ReloadAsync(", StringComparison.Ordinal);
        var fullRead = loader[reload..];
        Assert.Contains("bool allowUnchanged = false,\n        bool requiredReadback = true, SqlServerProcurement.ScopedBuyRefresh? prefetched = null", fullRead);
        Assert.Contains("var cachedScoped = allowUnchanged && !requiredReadback && !_batchBusy && pending is null &&", fullRead);
        Assert.Contains("var fullCursor = _scopedBuyFullCursor;", fullRead);
        Assert.Contains("var displayed = observed ?? _scopedBuyLaunchCursor;", fullRead);
        Assert.Contains("ReferenceEquals(fullCursor, _scopedBuyFullCursor)", fullRead);
        Assert.Contains("token, displayed: displayed, historyBasis: fullCursor, reviewedRows: reviewedRows)", fullRead);
        Assert.Contains("scoped!.Cursor.IsCompletedContinuationOf(pending.Cursor)", fullRead);
        Assert.Contains("if (scoped is not null && (!scopedContinuation || scoped.HistoryLost))", fullRead);
        Assert.Contains("CompleteScopedBuyReadback(pending, pendingContinuation && !scoped!.HistoryLost, matches);", fullRead);

        var incremental = Source("GmcSmeta.App/ProcurementPane.Incremental.cs");
        var sparseRead = incremental.IndexOf("private async Task<bool> TryPatchScopedBuyRowsAsync(", StringComparison.Ordinal);
        var sparsePath = incremental[sparseRead..incremental.IndexOf("CompleteScopedBuyReadback(pending, continuation: true, matches: matches);", sparseRead, StringComparison.Ordinal)];
        Assert.Contains("_scopedBuyHistoryCursor = delta.ObservedCursor;", sparsePath);
        Assert.DoesNotContain("_scopedBuyFullCursor =", sparsePath);

        var sql = Source("GmcSmeta.Core/Db/SqlServerProcurement.cs");
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(displayed, historyBasis)", sql);
        Assert.Contains("SqlFeedSnapshot.CannotRetainHistory(cursor, displayed, minimum) ||\n            SqlFeedSnapshot.CannotRetainHistory(cursor, historyBasis, minimum)", sql);
    }

    [Fact]
    public void ProcurementHistoryRejectsKnownNativeMismatchBeforePreparingInverse()
    {
        var owner = Source("GmcSmeta.App/ProcurementPane.ScopedCells.cs");
        var run = owner.IndexOf("private void RunScopedBuyHistory", StringComparison.Ordinal);
        Assert.True(run >= 0);
        var prepare = owner.IndexOf("command.CreateInverse(", run, StringComparison.Ordinal);
        Assert.True(prepare > run);
        var guard = owner[run..prepare];
        Assert.Contains("ReferenceEquals(basis.Cursor, _scopedBuyHistoryCursor)", guard);
        Assert.Contains("!ScopedBuyFieldsMatch(previous.Command, previous.Result, basis, requireAll: false)", guard);
        Assert.Contains("ClearScopedBuyHistory();", guard);
        var proof = owner.IndexOf("private bool ScopedBuyFieldsMatch(", StringComparison.Ordinal);
        Assert.True(proof > prepare);
        Assert.Contains("o.SameEvidence(actual) : !requireAll", owner[proof..]);
        Assert.Contains("return ScopedBuyFieldsMatch(pending.Command, result, current, requireAll: true);", owner);
    }

    [Fact]
    public void OwnedRightClickSupplierReusesExactPickerAndFencesSelectionChanges()
    {
        var navigation = Source("GmcSmeta.App/ProcurementPane.Navigation.cs");
        var pane = Source("GmcSmeta.App/ProcurementPane.xaml.cs");
        var owner = Source("GmcSmeta.App/ProcurementPane.ScopedCells.cs");
        Assert.Contains("PopulateScopedBulkStatusMenu(MovementMenu, selected, includeSupplier: true)", pane);
        Assert.Contains("includeSupplier && TryGetScopedSupplierSelection(selection, out suppliers)", navigation);
        Assert.Contains("selectionVersion == _scopedBuySelectionVersion", navigation);
        Assert.Contains("AssignScopedBuySupplier(selection)", navigation);
        var eventStart = pane.IndexOf("private void BuyGrid_SelectionChanged", StringComparison.Ordinal);
        var bump = pane.IndexOf("++_scopedBuySelectionVersion", eventStart, StringComparison.Ordinal);
        var coalesce = pane.IndexOf("if (_restoringBuySelection || _buySelectionQueued)", eventStart, StringComparison.Ordinal);
        Assert.True(bump >= eventStart && bump < coalesce);
        Assert.Contains("selectionVersion != _scopedBuySelectionVersion", owner);
        Assert.Contains("!originals.SequenceEqual(current)", owner);
        var requests = Source("GmcSmeta.App/ProcurementPane.Requests.cs");
        Assert.Contains("selectionVersion == _scopedBuySelectionVersion", requests);
        Assert.Equal(2, requests.Split("var selectionVersion = _scopedBuySelectionVersion;", StringSplitOptions.None).Length - 1);
        Assert.Equal(2, requests.Split("IsScopedOrderCurrent(basis, selected, originals, attachment, generation, selectionVersion)", StringSplitOptions.None).Length - 1);
        var loading = Source("GmcSmeta.App/ProcurementPane.Loading.cs");
        var suspend = loading.IndexOf("private void SuspendBuyReads()", StringComparison.Ordinal);
        var invalidation = loading.IndexOf("if (_scopedBuyNonce is not null) ++_scopedBuySelectionVersion;", suspend, StringComparison.Ordinal);
        var stop = loading.IndexOf("_scopedBuyPollTimer?.Stop();", suspend, StringComparison.Ordinal);
        Assert.True(suspend >= 0 && invalidation > suspend && invalidation < stop);
    }

    [Fact]
    public void DirectoryNameResolutionRejectsAmbiguousAndIncompleteChoices()
    {
        var epoch = Guid.NewGuid();
        var a = new SqlSupplierChoice(1, "Цех Альфа", epoch);
        var b = new SqlSupplierChoice(2, "ЦЕХ АЛЬФА", epoch);
        Assert.True(SqlSupplierChoice.TryResolveDirectoryName(new[] { a }, "цех альфа", out var selected));
        Assert.Same(a, selected);
        Assert.False(SqlSupplierChoice.TryResolveDirectoryName(new[] { a, b }, "Цех Альфа", out _));
        Assert.False(SqlSupplierChoice.TryResolveDirectoryName(null, "Цех Альфа", out _));
        Assert.False(SqlSupplierChoice.TryResolveDirectoryName(new[] { a }, "Новый", out _));
        Assert.True(SqlSupplierChoice.TryResolveDirectoryName(null, "", out var cleared));
        Assert.Null(cleared);
    }

    [Fact]
    public void DetailsAndInvoiceUseScopedOwnerAndAtomicMixedReceipt()
    {
        var owner = Source("GmcSmeta.App/ProcurementPane.ScopedCells.cs");
        var nav = Source("GmcSmeta.App/ProcurementPane.Navigation.cs");
        Assert.Contains("if (_scopedBuyNonce is not null) { SaveScopedBuyDetails(); return; }", nav);
        Assert.Contains("SqlMixedCellWriteCommand.CreateOwnedSchema32", owner);
        Assert.Contains("mixed.AdvanceOwnedLogical(_scopedBuySession, result).Procurements", owner);
        Assert.Contains("mixed.CreateInverse(_scopedBuySession, previous.Result, Guid.NewGuid())", owner);
        Assert.Contains("CurrentDetailTarget(row)", owner);
        Assert.Contains("ReferenceEquals(exact, current)", owner);
        Assert.Contains("EditScopedBuyInvoice", nav);
        var detailPane = Source("GmcSmeta.App/ProcurementPane.xaml.cs");
        Assert.Contains("_publishedBuyDetailInput = row is null ? null : ReadBuyDetailInput();", detailPane);
        Assert.Contains("ReferenceEquals(row, _detailTarget) && HasUnsubmittedBuyDetails()", detailPane);
        Assert.Contains("if (!retainDetailInput)", detailPane);
        Assert.Contains("ReadBuyDetailInput() != published", Source("GmcSmeta.App/ProcurementPane.Loading.cs"));
        Assert.Contains("SqlProcurementFieldPolicy.HasChangedScreenInput", owner);
        Assert.Contains("displayedInputs[e.Index], inputs[e.Index], _snapshotDay", owner);
        var invoiceStart = owner.IndexOf("private void EditScopedBuyInvoice()", StringComparison.Ordinal);
        var invoiceEnd = owner.IndexOf("private bool CanScopedBuyHistory", invoiceStart, StringComparison.Ordinal);
        var invoice = owner[invoiceStart..invoiceEnd];
        Assert.Contains("selectionVersion != _scopedBuySelectionVersion", invoice);
        Assert.Contains("attachment != _attachmentGeneration", invoice);
        Assert.Contains("generation != _reloadGeneration", invoice);
        Assert.Contains("if (dialog.Value == exact.InputText.Trim())", invoice);
        Assert.Contains("invoiceSelection == _scopedBuySelectionVersion", nav);
        Assert.Contains("ReferenceEquals(invoiceBasis, _scopedBuySnapshot)", nav);
        // R32: toolbar and context menu use the same exact captured group;
        // the modal due-date prompt cannot silently acquire a new baseline.
        var pane = Source("GmcSmeta.App/ProcurementPane.xaml.cs");
        Assert.Contains("PopulateScopedBulkStatusMenu(MovementMenu, selected, includeSupplier: true)", pane);
        Assert.Contains("PopulateScopedBulkStatusMenu(scopedMenu,", nav);
        Assert.Contains("selected.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions", nav);
        Assert.Contains("original.ProtocolEpoch != basis.Cursor.ProtocolEpoch", nav);
        Assert.Contains("originals.SequenceEqual(current)", nav);
        Assert.Contains("ReferenceEquals(basis, _scopedBuySnapshot) && attachment == _attachmentGeneration", nav);
        Assert.Contains("SqlProcurementFieldCommand.CreateOwnedSchema32Group", nav);
        Assert.Contains("SubmitScopedBuyCommand(command, basis)", nav);
        Assert.Contains("Submit(SqlProcurementField.DueDate, dates, prompt.Value)", nav);
        Assert.Contains("TryGetScopedBulkField(selected, SqlProcurementField.Stage, out _)", owner);
        var requests = Source("GmcSmeta.App/ProcurementPane.Requests.cs");
        Assert.Contains("TryGetScopedOrderOriginals(selected, out var originals)", requests);
        Assert.Contains("originals.All(p => p.Value.SequenceEqual(current[p.Key]))", requests);
        Assert.Contains("SqlMixedCellWriteCommand.CreateOwnedOrder", requests);
        Assert.Contains("SubmitScopedBuyPrepared(command, basis)", requests);
        Assert.Contains("OpenScopedBuyOrder(scopedSelection)", pane);
        Assert.Contains("OpenScopedBuyOrder(selection)", nav);
        Assert.Contains("OpenScopedBuyShop(selection)", nav);
        Assert.Contains("SqlSupplierChoice.TryResolveDirectoryName(basis.Suppliers, SqlServerProcurement.ShopSupplier, out supplier)", requests);
        Assert.Contains("supplier, \"shop_queued\"", requests);
    }
    [Fact]
    public void MoreMenuBulkPaymentCannotOpenWithARetiredSelectionOrVisit()
    {
        var nav = Source("GmcSmeta.App/ProcurementPane.Navigation.cs");
        var more = nav.IndexOf("private void ProcurementMore_Click(", StringComparison.Ordinal);
        Assert.True(more >= 0);
        var open = nav.IndexOf("OpenScopedBuyOrder(selected);", more, StringComparison.Ordinal);
        Assert.True(open > more);
        var action = nav.LastIndexOf("var basis = _scopedBuySnapshot;", open, StringComparison.Ordinal);
        Assert.True(action > more);
        Assert.Contains("var menuVisit = _controlExportVisibilityGeneration;", nav[more..action]);
        Assert.Contains("var orderSelection = _scopedBuySelectionVersion;", nav[action..open]);
        Assert.Contains("menuVisit == _controlExportVisibilityGeneration", nav[action..open]);
        Assert.Contains("orderSelection == _scopedBuySelectionVersion", nav[action..open]);
        Assert.Contains("CurrentBuyingSelection(selected))", nav[action..open]);
    }

    [Fact]
    public void OwnedProcurementAckUsesSparseReadbackBeforeFullRecovery()
    {
        var owner = Source("GmcSmeta.App/ProcurementPane.ScopedCells.cs");
        var incremental = Source("GmcSmeta.App/ProcurementPane.Incremental.cs");
        var sql = Source("GmcSmeta.Core/Db/SqlServerProcurement.cs");
        Assert.Contains("await TryPatchScopedBuyRowsAsync(confirmed)", owner);
        Assert.Contains("ReadBuyDeltaOwnedSchema32Async", incremental);
        Assert.Contains("_scopedBuyHistoryCursor is not { } observed", incremental);
        Assert.Contains("_contractId, ids, observed, _snapshotDay", incremental);
        const string discontinuity = "if (delta.HistoryDiscontinuity || !delta.ObservedCursor.IsCompletedContinuationOf(pending.Cursor))";
        var start = incremental.IndexOf(discontinuity, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = incremental.IndexOf("if (!TryPrepareBuyReplacements(delta.Rows,", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var incompatibleDelta = incremental[start..end];
        Assert.Contains("_scopedBuySnapshot = null;", incompatibleDelta);
        Assert.Contains("_needsReloadAfterAttach = true;", incompatibleDelta);
        Assert.Contains("CompleteScopedBuyReadback(pending, continuation: false, matches: false);", incompatibleDelta);
        Assert.DoesNotContain("_scopedBuyHistoryCursor =", incompatibleDelta);
        Assert.DoesNotContain("PublishBuyReplacements(", incompatibleDelta);
        Assert.Contains("return true;", incompatibleDelta);
        Assert.DoesNotContain("return false;", incompatibleDelta);
        Assert.Contains("_scopedBuyHistoryCursor = delta.ObservedCursor;", incremental);
        Assert.Contains("!current.IsCompletedContinuationOf(displayed)", sql);
        Assert.Contains("HistoryDiscontinuity: true", sql);
        Assert.Contains("delta.HistoryDiscontinuity || !delta.ObservedCursor.IsCompletedContinuationOf(basis.Cursor)", sql);
        Assert.Contains("RequireScopedBuyReadback(pending, merged)", incremental);
        Assert.Contains("PublishBuyReplacements(replacements)", incremental);
        Assert.Contains("CompleteScopedBuyReadback(pending, continuation: true, matches: matches);", incremental);
        Assert.Contains("basis.Originals.SetItems", sql);
        Assert.Contains("ids.Chunk(MaxIncrementalBuyRows)", sql);
        var extras = Source("GmcSmeta.App/ProcurementPane.BulkExtras.cs");
        var navigation = Source("GmcSmeta.App/ProcurementPane.Navigation.cs");
        var deletion = Source("GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraDelete.cs");
        Assert.Contains("CaptureOwnedExtraDeleteAsync(_connectionString, nonce, basis", extras);
        Assert.Contains("!Current() || !SubmitScopedBuyPrepared(prepared, basis)", extras);
        Assert.Contains("MessageBoxImage.Warning, MessageBoxResult.No", extras);
        Assert.Contains("deleteSelection == _scopedBuySelectionVersion", navigation);
        Assert.Contains("await DeleteScopedExtrasAsync(selected)", navigation);
        Assert.Contains("if (pending.Command.Adapter is SqlServerProcurement.OwnedExtraDelete or SqlServerProcurement.OwnedExtraCreate", incremental);
        Assert.Contains("or SqlServerProcurement.OwnedLinkedNoteCreate or SqlServerProcurement.OwnedFirstReceipt) return false;", incremental);
        Assert.Contains("deletion.MatchesReadback(current, _scopedBuySession, result)", owner);
        Assert.Contains("if (!historyRetained || irreversible)", owner);
        Assert.Contains("ReadExtraDeleteProof(conn, tx, contract, plan, default, procurementIds).Digest != proof", deletion);
        Assert.Contains("SequenceEqual(originalOrders)", deletion);
        Assert.Contains("SequenceEqual(expectedOrders)", deletion);
        Assert.Contains("ApplyExtraDeletion(conn, tx, contract, plan, procurementIds)", deletion);
        Assert.DoesNotContain("LockRevision", deletion);
        Assert.DoesNotContain("BumpPositionRevision", deletion);
        Assert.DoesNotContain("tx.Commit()", deletion);
        var createUi = Source("GmcSmeta.App/ProcurementPane.Extras.cs");
        var creation = Source("GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraCreate.cs");
        var legacyCreate = Source("GmcSmeta.Core/Db/SqlServerProcurement.Extras.cs");
        var load = Source("GmcSmeta.App/ProcurementPane.Loading.cs");
        Assert.Contains("PrepareOwnedExtraCreateAsync(_connectionString, nonce, basis", createUi);
        Assert.Contains("!Current() || !SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis)", createUi);
        Assert.Contains("createSelection == _scopedBuySelectionVersion", navigation);
        Assert.Contains("await AddScopedExtraAsync(selected)", navigation);
        Assert.Contains("creation.MatchesReadback(current, _scopedBuySession, result)", owner);
        Assert.Contains("ReadOwnedExtraCreationAsync(_connectionString, nonce, _contractId, creation, confirmed, token, displayed, fullCursor)", load);
        Assert.Contains("ReadOwnedExtraDeletionAsync(_connectionString, nonce, _contractId, deletion, deleted, token, displayed, fullCursor)", load);
        Assert.Contains("scoped?.ConfirmedExtraCreation is { PositionId: long id }", load);
        Assert.Contains("CaptureOwnedBuySnapshot(conn, tx, contract, ct, displayed, historyBasis)", creation);
        Assert.Contains("ReadExtraDestination(conn, tx, contract, selectedSystem, default) != destination", creation);
        Assert.Contains("ReadCreatedId(conn, tx, default, result.CreatedSystemId, result.CreatedProcurementId) != result.Id", creation);
        Assert.Contains("result.CreatedSystemId is not > 0", creation);
        Assert.Contains("(@created_system IS NULL OR sy.id=@created_system)", creation);
        Assert.Contains("sy.parent_id=@system_parent OR sy.parent_id IS NULL AND @system_parent IS NULL", creation);
        Assert.Contains("sy.[order]=@existing_system_order", creation);
        Assert.Contains("CONVERT(varbinary(max),sy.name)=CONVERT(varbinary(max),@system_name)", creation);
        Assert.Contains("CONVERT(varbinary(max),pr.source)=CONVERT(varbinary(max),N'buy')", creation);
        Assert.Contains("systemId = ReadExtraInsertedId(create);", legacyCreate);
        Assert.Contains("id = ReadExtraInsertedId(insert);", legacyCreate);
        var created = creation.IndexOf("ReadCreatedId(conn, tx, default, result.CreatedSystemId, result.CreatedProcurementId)", StringComparison.Ordinal);
        var ownerAfterCreate = creation.IndexOf("ReadExtraDeleteOwner(conn, tx, contract, default) != identity", created, StringComparison.Ordinal);
        var deleted = deletion.IndexOf("ApplyExtraDeletion(conn, tx, contract, plan, procurementIds)", StringComparison.Ordinal);
        var ownerAfterDelete = deletion.IndexOf("ReadIndependentExtraDeleteOwner(conn, tx, contract, default) != owner", deleted, StringComparison.Ordinal);
        Assert.True(created >= 0 && ownerAfterCreate > created);
        Assert.True(deleted >= 0 && ownerAfterDelete > deleted);
        Assert.Contains("COUNT_BIG(*) OVER() AS witnesses", creation);
        Assert.Contains("evidence.OperationId == Intent.OperationId", creation);
        Assert.Contains("OUTPUT INSERTED.id INTO @created", legacyCreate);
        Assert.Contains("ApplyAddExtra(conn, tx, contractId, targetSystemId", legacyCreate);
        Assert.DoesNotContain("LockRevision", creation);
        Assert.DoesNotContain("BumpPositionRevision", creation);
        Assert.DoesNotContain("tx.Commit()", creation);
        var edit = Source("GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraEdit.cs");
        Assert.Contains("CaptureOwnedExtraEditAsync(_connectionString, nonce, basis, row.PositionId)", createUi);
        Assert.Contains("new ProcurementExtraDialog(row, original.Values.Name)", createUi);
        Assert.Contains("await EditScopedExtraAsync(selected)", navigation);
        Assert.Contains("editSelection == _scopedBuySelectionVersion", navigation);
        Assert.Contains("SqlServerProcurement.OwnedExtraEdit edit => new[] { edit.PositionId }", incremental);
        Assert.Contains("edit.MatchesReadback(current, _scopedBuySession, result)", owner);
        Assert.Contains("edit.CreateInverse(_scopedBuySession, previous.Result, Guid.NewGuid())", owner);
        Assert.Contains("NativeExtraQuantity = r.FieldCount > 29", sql);
        Assert.Contains("quantity == displayedQuantity ? original.Values.Quantity", edit);
        Assert.Contains("new ExtraEditOriginal(displayed.Cursor, identity, position, row.SystemId, expected)", edit);
        Assert.Contains("before.Values != original.Values || before.Side is null", edit);
        Assert.Contains("after.Values != desired || after.Side != before", edit);
        Assert.Contains("ApplyEditExtra(conn, tx, contract, PositionId", edit);
        Assert.Contains("original with { Values = desired }, original.Values", edit);
        Assert.Contains("SqlDmlCount.Execute(cmd) != 1", legacyCreate);
        Assert.DoesNotContain("LockRevision", edit);
        Assert.DoesNotContain("BumpPositionRevision", edit);
        Assert.DoesNotContain("tx.Commit()", edit);
    }

    [Fact]
    public void OwnedProcurementTerminalProofRunsAfterTheOuterJournal()
    {
        var executor = Source("GmcSmeta.Core/Db/SqlWriteExecutor.cs");
        var apply = executor.IndexOf("using (StartupTrace.LiveMeasure(\"s01_sql_adapter_apply\")) receipt = adapter.Apply(conn, tx, intent);", StringComparison.Ordinal);
        var record = executor.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", apply, StringComparison.Ordinal);
        var scalar = executor.IndexOf("procurement.VerifyTerminalOwnedFields(conn, tx);", record, StringComparison.Ordinal);
        var mixed = executor.IndexOf("mixedProcurement.VerifyTerminalOwnedProcurement(conn, tx);", record, StringComparison.Ordinal);
        var result = executor.IndexOf("return (SqlWriteJournalResult.Recorded(receipt), false);", record, StringComparison.Ordinal);
        Assert.True(apply >= 0 && record > apply && scalar > record && mixed > scalar && result > mixed);
        var command = Source("GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs");
        var start = command.IndexOf("internal void VerifyTerminalOwnedFields(", StringComparison.Ordinal);
        var end = command.IndexOf("private SqlWriteReceipt ApplyCore(", start, StringComparison.Ordinal);
        var proof = command[start..end];
        Assert.Contains("FixtureNonce is null || materialSupplier || materialInvoiceFact", proof);
        Assert.Contains("SqlProcurementFieldOriginal.ReadCurrent(connection, transaction,", proof);
        Assert.Contains("current.Count != originals.Length", proof);
        Assert.Contains("i < originals.Length", proof);
        Assert.Contains("!before.SameOwnership(now)", proof);
        Assert.Contains("!change.Desired.Equals(now.Value)", proof);
        Assert.Contains("!companion.Desired.Equals(now.Companion)", proof);
        Assert.Contains("SqlSupplierChoice.RequireCurrent(connection, transaction, supplierChoices)", proof);
        Assert.Contains("SqlSupplierRequestProof.RequireCurrent(connection,transaction", proof);
        Assert.DoesNotContain("ApplyCore(", proof);
        var composer = Source("GmcSmeta.Core/Db/SqlMixedCellWriteCommand.cs");
        var begin = composer.IndexOf("internal void VerifyTerminalOwnedProcurement(", StringComparison.Ordinal);
        var finish = composer.IndexOf("public SqlMixedCellWriteCommand CreateInverse(", begin, StringComparison.Ordinal);
        Assert.Contains("foreach (var part in parts)", composer[begin..finish]);
        Assert.Contains("procurement.VerifyTerminalOwnedFields(connection, transaction);", composer[begin..finish]);
    }

    [Fact]
    public void ProcurementReceiptUsesFinalNativeValuesAfterAllOrderParts()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlProcurementFieldSql.cs");
        var audit = sql.IndexOf("INSERT dbo.change_log", StringComparison.Ordinal);
        var final = sql.IndexOf("SELECT a.id,a.b,p.[", StringComparison.Ordinal);
        var receipt = sql.IndexOf("return new SqlWriteReceipt(intent, Actual())", StringComparison.Ordinal);
        Assert.True(audit >= 0 && final > audit && receipt > final);
        Assert.Contains("JOIN dbo.procurement p ON p.id=a.id AND p.position_id=r.position_id", sql);
        Assert.DoesNotContain("SELECT id,b,a,bs,as_ FROM @actual", sql);
        var mixed = Source("GmcSmeta.Core/Db/SqlMixedCellWriteCommand.cs");
        var start = mixed.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var apply = mixed.IndexOf("part.Adapter.Apply", start, StringComparison.Ordinal);
        var verify = mixed.IndexOf("SqlProcurementFieldSql.RequireOrderReadback(", apply, StringComparison.Ordinal);
        var outer = mixed.IndexOf("return new(intent, actual);", verify, StringComparison.Ordinal);
        Assert.True(start >= 0 && apply > start && verify > apply && outer > verify);
        Assert.Contains("if (orderContractId is not null)", mixed[start..outer]);
        Assert.Contains("intent.Changes.ToDictionary(c => c.Target, c => c.Desired)", sql);
        Assert.Contains("p.id=r.id AND p.position_id=r.position_id", sql);
        Assert.Contains("expected.Remove(target, out var desired)", sql);
        Assert.Contains("!witness.Matches(reader, i + 1, desired)", sql);
        Assert.Contains("rows != batch.Length || reader.NextResult()", sql);
        Assert.Contains("if (expected.Count != 0)", sql);
        Assert.Contains("keys.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)", sql);
    }


    [Fact]
    public void SupplierRequestReusesOwnedOrderWriterAndRejectsChangedSource()
    {
        var requests=Source("GmcSmeta.App/ProcurementPane.Requests.cs");
        var nav=Source("GmcSmeta.App/ProcurementPane.Navigation.cs");
        Assert.Contains("var canRequest = includeSupplier && !_controlExportBusy && ScopedBuyReportReady;",nav);
        Assert.Contains("await OpenScopedSupplierRequestAsync();",nav);
        var start=requests.IndexOf("private async Task OpenScopedSupplierRequestAsync",StringComparison.Ordinal);
        var end=requests.IndexOf("private async void ProcurementToShop_Click",start,StringComparison.Ordinal);
        var route=requests[start..end];
        var read=route.IndexOf("ReadOwnedReportOnWorker",StringComparison.Ordinal);
        var save=route.IndexOf("dialog.ShowDialog()",StringComparison.Ordinal);
        var verify=route.IndexOf("RequireMarkedRequestRows",StringComparison.Ordinal);
        var prepare=route.IndexOf("CreateOwnedSupplierRequest",StringComparison.Ordinal);
        var enqueue=route.IndexOf("SubmitScopedBuyPrepared",StringComparison.Ordinal);
        Assert.True(read>=0 && verify>read && prepare>verify && save>prepare && enqueue>save);
        Assert.Contains("PrepareMarking = (supplier, onlyNew, marked, number)",route);
        Assert.Contains("return SqlWriteExecutor.Prepare(command.Intent, command);",route);
        Assert.Contains("dialog.PreparedMarking is not { } prepared",route);
        var dialog=Source("GmcSmeta.App/ProcurementRequestDialog.cs");
        Assert.Contains("return Task.Run(() =>", route[route.IndexOf("PrepareMarking =",StringComparison.Ordinal)..verify]);
        Assert.Contains("!SubmitScopedBuyPrepared(prepared, basis, reviewedEdit: true)",route);
        var preflight=dialog.IndexOf("prepared = await prepare(options.Supplier, options.OnlyNew, marked, number)",StringComparison.Ordinal);
        var file=dialog.IndexOf("ExportFilePublication.Stage(path", preflight, StringComparison.Ordinal);
        Assert.Contains("if (!IsCurrent()) return;", dialog[preflight..file]);
        var publish=dialog.IndexOf("PreparedMarking = prepared;",StringComparison.Ordinal);
        Assert.True(preflight>=0 && file>preflight && publish>file);
        Assert.Contains("if (!success) return;",dialog);
        Assert.Contains("if (!IsCurrent())",route);
        Assert.Contains("ReferenceEquals(observed, _scopedBuyHistoryCursor)",route);
        Assert.DoesNotContain("SetProc(",route);
        Assert.DoesNotContain("Revision",route);
        var command=Source("GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs");
        Assert.Contains("requestProof:proof",command);
        Assert.Contains("supplierChoices, FixtureNonce, requestProof, materialSupplier, materialGroup",command);
        Assert.Equal(3,command.Split("SqlSupplierRequestProof.RequireCurrent(connection,transaction").Length-1);
        var proof=Source("GmcSmeta.Core/Db/SqlSupplierRequestProof.cs");
        Assert.Contains("holdRequestLocks:true",proof);
        Assert.Contains("SequenceEqual(actual)",proof);
        Assert.Contains("Native.Qty",proof);
        Assert.Contains("Native.SupplierId",proof);
        var sql=Source("GmcSmeta.Core/Db/SqlServerProcurement.cs");
        Assert.Contains("var hold = holdRequestLocks ? \" WITH(HOLDLOCK)\" : \"\";",sql);
        Assert.Contains("positionCount == 0",sql);
        Assert.Contains("FROM dbo.movements m\" + hold",sql);
    }


    [Fact]
    public void OwnedProcurementCapacityRetainsSharedAtomicAndProviderBudgets()
    {
        Assert.Equal(32,SqlProcurementFieldCommand.PositionLimit(false));
        Assert.Equal(SqlFeedSnapshot.MaxLargeRows,SqlProcurementFieldCommand.PositionLimit(true));
        Assert.Equal(2500,SqlProcurementFieldCommand.MaxOwnedPositions);
        // Inline parameters stay bounded; bulk inputs share the transaction
        // and still must pass the unchanged exact scope budget.
        Assert.True(7*(SqlProcurementFieldBatch.BulkThreshold-1)+4<2100);
        Assert.True(SqlProcurementFieldBatch.BulkThreshold<=1000);
        var command=Source("GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs");
        Assert.Contains("SqlWriteScopeLocks.RequireDomainBudget(scope, financialSelection: expanded);",command);
        Assert.Contains("rows.Length > PositionLimit(fixtureNonce is not null)",command);
        Assert.Contains("originals.Take(MaxOwnedPositions + 1)",command);
        var writer=Source("GmcSmeta.Core/Db/SqlProcurementFieldSql.cs");
        Assert.Contains("PositionLimit(originals[0].Identity.Schema32Fixture)",writer);
        Assert.Contains("keys.Count is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions",writer);
        Assert.Contains("SqlProcurementFieldBatch.Bind(cmd, intent, originals, field)",writer);
        Assert.Contains("mutation.Replace(\"@requested\", SqlProcurementFieldBatch.TableName",writer);
        var staging=Source("GmcSmeta.Core/Db/SqlProcurementFieldBatch.cs");
        Assert.Contains("SqlBulkCopyOptions.KeepNulls | SqlBulkCopyOptions.CheckConstraints, tx",staging);
        Assert.Contains("copy.WriteToServer(table)",staging);
        Assert.Contains("Procurement staging incomplete",staging);
        Assert.DoesNotContain("UseInternalTransaction",staging);
        Assert.DoesNotContain("Commit()",staging);
        var original=Source("GmcSmeta.Core/Db/SqlProcurementFieldOriginal.cs");
        Assert.Contains("SqlNoteWriteBaseline.BoundedTargets(targets)",original);
        Assert.Contains("targets.Take(SqlProcurementFieldCommand.MaxOwnedPositions + 1)",original);
        Assert.Contains("targets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)",original);
        Assert.Contains("result.AddRange(ReadBatch(batch))",original);
        var choices=Source("GmcSmeta.Core/Db/SqlSupplierChoice.cs");
        Assert.Contains("choices.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)",choices);
        var order=Source("GmcSmeta.Core/Db/SqlMixedCellWriteCommand.cs");
        Assert.Contains("MaxCells = SqlNoteWriteBatchAdapter.MaxPositions",order);
        Assert.Contains("r.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions",order);
        var proof=Source("GmcSmeta.Core/Db/SqlSupplierRequestProof.cs");
        Assert.Contains("originals.Count is <1 or >SqlProcurementFieldCommand.MaxOwnedPositions",proof);
        Assert.Contains("Chunk(SqlServerProcurement.MaxIncrementalBuyRows)",proof);
        Assert.Contains("SqlServerProcurement.ChargeBuyRowText(reader, budget)",proof);
    }

    [Fact]
    public void ProcurementStagingPreservesNativeTypesAndNulls()
    {
        foreach (var field in Enum.GetValues<SqlProcurementField>())
        {
            var storage=SqlProcurementFieldPolicy.Storage(field);
            using var table=SqlProcurementFieldBatch.CreateTable(storage.Type,storage.Size,
                SqlProcurementFieldPolicy.CompanionSize(field));
            object value=storage.Type switch
            {
                System.Data.SqlDbType.Float=>2.00000000001d,
                System.Data.SqlDbType.BigInt=>long.MaxValue-1,
                System.Data.SqlDbType.Bit=>true,
                System.Data.SqlDbType.Date=>new DateTime(2026,12,15,0,0,0,DateTimeKind.Unspecified),
                System.Data.SqlDbType.NVarChar=>"А ",
                _=>throw new InvalidOperationException()
            };
            var row=table.Rows.Add(101L,201L,DBNull.Value,value,DBNull.Value,DBNull.Value,true,"точно ");
            Assert.Equal(typeof(long),table.Columns["id"]!.DataType);
            Assert.Equal(value.GetType(),table.Columns["a"]!.DataType);
            Assert.True(row.IsNull("b") && row.IsNull("bs") && row.IsNull("as_"));
            Assert.Equal(value,row["a"]);
            Assert.Equal("точно ",row["details"]);
            if (value is DateTime)
                Assert.Equal(DateTimeKind.Unspecified,((DateTime)row["a"]).Kind);
        }
    }

    [Fact]
    public void OwnedExtraCreationRequiresExactAuditPayloadAfterCountingAllMarkerCandidates()
    {
        var creation = Source("GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraCreate.cs");
        var insert = Source("GmcSmeta.Core/Db/SqlServerProcurement.Extras.cs");
        var exactPrefixAt = insert.IndexOf("\"вне КП: \" + name.Trim()", StringComparison.Ordinal);
        Assert.True(exactPrefixAt >= 0);
        var witness = creation[creation.IndexOf("WITH marker AS (", StringComparison.Ordinal)..
            creation.IndexOf("using var cancellation = SqlReadCancellation.Register(cmd, token);",
                             creation.IndexOf("WITH marker AS (", StringComparison.Ordinal), StringComparison.Ordinal)];
        var suffix = witness.IndexOf("RIGHT(details,LEN(@marker))", StringComparison.Ordinal);
        var count = witness.IndexOf("COUNT_BIG(*) OVER() AS witnesses", StringComparison.Ordinal);
        var exact = witness.IndexOf("CONVERT(varbinary(max),w.details)=CONVERT(varbinary(max),@audit_details)", StringComparison.Ordinal);
        Assert.True(suffix >= 0 && count > suffix && exact > count);
        Assert.Contains("DATALENGTH(w.details)=DATALENGTH(@audit_details)", witness);
        Assert.Contains("Value = \"вне КП: \" + name + marker;", witness);
    }
    [Fact]
    public void OwnedExtraCreationPinsTheProcurementInsertOutputThroughTerminalReadback()
    {
        var insert = Source("GmcSmeta.Core/Db/SqlServerProcurement.Extras.cs");
        var creation = Source("GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraCreate.cs");
        var costStart = insert.IndexOf("if (purchaseCost is not null)", StringComparison.Ordinal);
        Assert.True(costStart >= 0);
        var costInsert = insert[costStart..insert.IndexOf("using (var log", costStart, StringComparison.Ordinal)];
        Assert.Contains("OUTPUT INSERTED.id INTO @created", costInsert);
        Assert.Contains("procurementId = ReadExtraInsertedId(cost);", costInsert);
        Assert.Contains("else if (SqlDmlCount.Execute(cost) != 1)", costInsert);
        Assert.Contains("CreatedProcurementId = procurementId", insert);
        Assert.Contains("ReadCreatedId(conn, tx, default, result.CreatedSystemId, result.CreatedProcurementId) != result.Id", creation);
        Assert.Contains("pr.position_id=p.id AND pr.id>0 AND pr.cost_price=@cost", creation);
        Assert.Contains("(@created_procurement IS NULL OR pr.id=@created_procurement)", creation);
        Assert.Contains("confirmedProcurementId = result.CreatedProcurementId", creation);
        Assert.Contains("ReadCreatedId(conn, tx, token, confirmedSystemId, confirmedProcurementId)", creation);
        Assert.Contains("cost.HasValue != (result.CreatedProcurementId is > 0)", creation);
        Assert.Contains(" [S-01-PAIR:", insert);
        Assert.Contains(" [S-01-PAIR:", creation);
        Assert.Contains("DATALENGTH(w.details)=DATALENGTH(pair.audit_details)", creation);
        Assert.Contains("CONVERT(varbinary(max),w.details)=CONVERT(varbinary(max),pair.audit_details)", creation);
        Assert.Contains("CONVERT(nvarchar(20),pr.id)+N']'+@marker", creation);
    }
    [Fact]
    public void OwnedExtraCreationChecksExactNativePostimageAfterProvisionalJournal()
    {
        var executor = Source("GmcSmeta.Core/Db/SqlWriteExecutor.cs");
        var branch = executor.IndexOf("if (adapter is SqlServerProcurement.OwnedExtraCreate extraCreation)", StringComparison.Ordinal);
        Assert.True(branch >= 0);
        Assert.Contains("extraCreation.ApplyAndRecord(conn, tx, intent)", executor[branch..]);
        var creation = Source("GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraCreate.cs");
        var write = creation.IndexOf("var result = ApplyAddExtra(", StringComparison.Ordinal);
        var journal = creation.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", StringComparison.Ordinal);
        var proof = creation.IndexOf("ReadCreatedId(conn, tx, default, result.CreatedSystemId, result.CreatedProcurementId)", StringComparison.Ordinal);
        var owner = creation.IndexOf("ReadExtraDeleteOwner(conn, tx, contract, default)", proof, StringComparison.Ordinal);
        var publish = creation.IndexOf("confirmedPositionId = result.Id;", StringComparison.Ordinal);
        Assert.True(write >= 0 && write < journal && journal < proof && proof < owner && owner < publish);
        Assert.Contains("throw new InvalidDataException", creation[owner..publish]);
    }

    [Fact]
    public void OwnedExtraCreationBindsProtectedIdentityToIntentAndNeverFallsBackForThatIntent()
    {
        var creation = Source("GmcSmeta.Core/Db/SqlServerProcurement.OwnedExtraCreate.cs");
        Assert.Contains("SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct)", creation);
        Assert.Contains("Field(\"extra_protected_identity\", true)", creation);
        Assert.Contains("GeneratedIdentity = requiresProtectedIdentity", creation);
        Assert.Contains("new ExtraGeneratedIdentity(result.Id.Value, result.CreatedSystemId.Value, result.CreatedProcurementId)", creation);
        var branch = creation[creation.IndexOf("if (requiresProtectedIdentity || receipt.GeneratedIdentity is not null)", StringComparison.Ordinal)
                              ..creation.IndexOf("// Compatibility only", StringComparison.Ordinal)];
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), ExtraGeneratedIdentity.PayloadBytes,", branch);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(", branch);
        Assert.Contains("if (payload is null || receipt.GeneratedIdentity is { } emitted", branch);
        Assert.Contains("ReadCreatedId(conn, tx, token, proof.SystemId, proof.ProcurementId) == proof.PositionId", branch);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(42L)]
    public void OwnedExtraCreationProofKeepsNativeRolesAndRejectsOtherOperations(long? procurement)
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        SqlWriteIntent Intent(Guid operation, Guid client, Guid protocol, string desired = "create_extra") =>
            new(operation, client, SqlServerProcurement.OwnedExtraCreate.FixtureKind,
                [new(new(SqlWriteEntity.Contract, 1, "extra_create"), SqlWriteValue.From(null), SqlWriteValue.From(desired))],
                protocolEpoch: protocol);
        var intent = Intent(Guid.NewGuid(), session, epoch);
        var keys = new SqlServerProcurement.ExtraGeneratedIdentity(42, 42, procurement);
        var payload = keys.Encode(intent, nonce);
        Assert.Equal(keys, SqlServerProcurement.ExtraGeneratedIdentity.Decode(payload, intent, nonce));
        Assert.Throws<InvalidDataException>(() => SqlServerProcurement.ExtraGeneratedIdentity.Decode(payload, intent, Guid.NewGuid().ToString("N")));
        Assert.Throws<InvalidDataException>(() => SqlServerProcurement.ExtraGeneratedIdentity.Decode(payload, Intent(Guid.NewGuid(), session, epoch), nonce));
        Assert.Throws<InvalidDataException>(() => SqlServerProcurement.ExtraGeneratedIdentity.Decode(payload, Intent(intent.OperationId, Guid.NewGuid(), epoch), nonce));
        Assert.Throws<InvalidDataException>(() => SqlServerProcurement.ExtraGeneratedIdentity.Decode(payload, Intent(intent.OperationId, session, Guid.NewGuid()), nonce));
        Assert.Throws<InvalidDataException>(() => SqlServerProcurement.ExtraGeneratedIdentity.Decode(payload, Intent(intent.OperationId, session, epoch, "different"), nonce));
        Assert.Throws<InvalidDataException>(() => SqlServerProcurement.ExtraGeneratedIdentity.Decode(payload[..^1], intent, nonce));
        Assert.Throws<InvalidDataException>(() => (keys with { ProcurementId = 0 }).Encode(intent, nonce));
    }

    [Fact]
    public void ExtraGeneratedIdentityAdmissionDoesNotConfuseMalformedSlotWithLegacyAbsence()
    {
        var helper = Source("GmcSmeta.Core/Db/SqlWriteGeneratedIds.cs");
        Assert.Contains("FixtureColumnExists + \" THEN 1 WHEN EXISTS(SELECT 1 \"", helper);
        Assert.Contains("FixtureColumnLookup + \") THEN -1 ELSE 0 END;\"", helper);
        Assert.False(SqlWriteGeneratedIds.DecodeFixtureColumnState(0));
        Assert.True(SqlWriteGeneratedIds.DecodeFixtureColumnState(1));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.DecodeFixtureColumnState(-1));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.DecodeFixtureColumnState(2));
        Assert.Throws<InvalidCastException>(() => SqlWriteGeneratedIds.DecodeFixtureColumnState(null));
    }

}
