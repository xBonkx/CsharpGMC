namespace GmcSmeta.Core.Tests;

public sealed class SqlPositionTransferPreservationSourceTests
{
    [Fact]
    public void TransferBuildsExactCommandAndPreviewOnWorkerBeforeRecheckingOwnerOnUi()
    {
        var source = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "EstimateView.ScopedPositionTransfer.cs"));
        var route = source[source.IndexOf("private async Task MoveScopedPositionBlockAsync(", StringComparison.Ordinal)..
            source.IndexOf("private async Task MoveScopedPositionsFromPickerAsync()", StringComparison.Ordinal)];
        var capture = route.IndexOf("var selectionBasis = selection.Select", StringComparison.Ordinal);
        var freeze = route.IndexOf("roots = roots.ToArray();", StringComparison.Ordinal);
        var run = route.IndexOf("await Task.Run(() =>", StringComparison.Ordinal);
        var end = run >= 0 ? route.IndexOf("});", run, StringComparison.Ordinal) : -1;
        Assert.True(capture >= 0 && freeze > capture && run > freeze && end > run);
        var worker = route[run..end];
        Assert.Contains("SqlPositionTransferCommand.FromDisplayedPlacement(nonce, identity, snapshot", worker);
        Assert.DoesNotContain("EstimateMovePreview.TryCreate", worker);
        Assert.Contains("SqlWriteExecutor.Prepare(command.Intent, command)", worker);
        Assert.DoesNotContain("_scoped", worker);
        Assert.DoesNotContain("EstimateGrid", worker);
        Assert.DoesNotContain("row.Source", worker);
        var afterWorker = route[end..];
        var guard = afterWorker.IndexOf("if (!OwnerCurrent() || !ScopedPositionTransferContextReady(snapshot)", StringComparison.Ordinal);
        var preview = afterWorker.IndexOf("ScopedMoveDisplay(snapshot, preview, moneyPending, target)", StringComparison.Ordinal);
        var submit = afterWorker.IndexOf("await SubmitScopedEstimateAsync(prepared,", StringComparison.Ordinal);
        Assert.True(guard >= 0 && preview > guard && submit > preview);
        Assert.Contains("ownerBeforeAdmission: OwnerCurrent", afterWorker[submit..]);
        Assert.Contains("cellOutcome: display.Complete, displayAccepted: display.Begin", afterWorker[submit..]);
        Assert.Contains("!selectionWatch.Changed", route[..run]);
        Assert.Contains("_grid.SelectionChanged += OnSelectionChanged;", source);
        Assert.Contains("_grid.SelectionChanged -= OnSelectionChanged;", source);
        Assert.Contains("if (_scopedPositionTransferPreparing) return;", route[..run]);
        Assert.Contains("_scopedPositionTransferPreparing = true;", route[..run]);
        Assert.Contains("finally { _scopedPositionTransferPreparing = false; }", afterWorker[submit..]);
        Assert.DoesNotContain("Task.Delay", route);
    }

    [Fact]
    public void PickerScansOriginalDocumentOnWorkerAndDoesNotOpenForAnAbandonedSelection()
    {
        var source = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "EstimateView.ScopedPositionTransfer.cs"));
        var route = source[source.IndexOf("private async Task MoveScopedPositionsFromPickerAsync()", StringComparison.Ordinal)..];
        var prepare = route.IndexOf("await Task.Run(() =>", StringComparison.Ordinal);
        var guard = route.IndexOf("if (!OwnerCurrent() || !CanStartScopedPositionTransferFromPicker(selection", StringComparison.Ordinal);
        var dialog = route.IndexOf("picker.ShowDialog()", StringComparison.Ordinal);
        var submit = route.IndexOf("await MoveScopedPositionBlockAsync(", StringComparison.Ordinal);
        Assert.True(prepare >= 0 && guard > prepare && dialog > guard && submit > dialog);
        Assert.Contains("snapshot.Rows", route[prepare..guard]);
        Assert.DoesNotContain("snapshot.Rows", route[guard..submit]);
        Assert.Contains("!selectionWatch.Changed", route[..prepare]);
        Assert.Contains("lastBySystem.GetValueOrDefault(target)", route[dialog..submit]);
    }

    [Fact]
    public void TransferPickerPinsOwnerAndCursorUntilSharedFifoSubmission()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedPositionTransfer.cs"));
        var route = source[source.IndexOf("private async Task MoveScopedPositionsFromPickerAsync()", StringComparison.Ordinal)..];
        var capture = route.IndexOf("CaptureScopedPositionTransferOwner(selection, allowAreaSummary)", StringComparison.Ordinal);
        var modal = route.IndexOf("picker.ShowDialog()", StringComparison.Ordinal);
        var check = route.IndexOf("!OwnerCurrent()", modal, StringComparison.Ordinal);
        var relay = route.IndexOf("MoveScopedPositionBlockAsync(roots, target, after, selection,", StringComparison.Ordinal);
        Assert.True(capture >= 0 && modal > capture && check > modal && relay > check);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", source);
        Assert.Contains("ReferenceEquals(observed, _scopedFeedCursor)", source);
        Assert.Contains("observed.IsCompletedContinuationOf(cursor)", source);
        Assert.Contains("ReferenceEquals(window, Window.GetWindow(this))", source);
        Assert.Contains("session == _scopedSession && nonce == _scopedReadNonce", source);
        Assert.Contains("connection == _sqlConnectionString && identity == _scopedStructureIdentity", source);
        Assert.Contains("ReferenceEquals(snapshot, _estimate) && CommandSelectionCurrent(selection, allowAreaSummary)", source);
        var prepared = source.IndexOf("var draft = SqlWriteExecutor.Prepare(command.Intent, command);", StringComparison.Ordinal);
        var finalGuard = source.IndexOf("if (!OwnerCurrent() || !ScopedPositionTransferContextReady(snapshot))", prepared, StringComparison.Ordinal);
        var fifo = source.IndexOf("await SubmitScopedEstimateAsync(prepared,", finalGuard, StringComparison.Ordinal);
        Assert.True(prepared >= 0 && finalGuard > prepared && fifo > finalGuard);
        Assert.Contains("recoveryPositions: roots", source[fifo..]);
        Assert.DoesNotContain("ExecutePrepared", source);
    }

    [Fact]
    public void TransferPickerCannotReturnFromAnEarlierEstimateTableVisit()
    {
        var app = AppResourceSource.AppDirectory();
        var transfer = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedPositionTransfer.cs"));
        var route = transfer[transfer.IndexOf("private async Task MoveScopedPositionsFromPickerAsync()", StringComparison.Ordinal)..];
        var modal = route.IndexOf("picker.ShowDialog()", StringComparison.Ordinal);
        Assert.True(modal >= 0);
        var captured = transfer[transfer.IndexOf("private Func<bool>? CaptureScopedPositionTransferOwner(", StringComparison.Ordinal)..
            transfer.IndexOf("private async Task MoveScopedPositionBlockAsync(", StringComparison.Ordinal)];
        Assert.Contains("var visit = _scopedEstimateVisit;", captured);
        Assert.Contains("ScopedPositionTransferVisitCurrent(visit)", captured);
        Assert.Contains("ReferenceEquals(items, EstimateGrid.ItemsSource)", captured);
        Assert.Contains("visit == _scopedEstimateVisit", transfer);
        Assert.Contains("bool OwnerCurrent() => !selectionWatch.Changed && capturedOwner() &&", route[..modal]);
        var submit = route.IndexOf("MoveScopedPositionBlockAsync(roots, target, after, selection,", StringComparison.Ordinal);
        Assert.True(submit > modal);
        Assert.Contains("!OwnerCurrent()", route[modal..submit]);

        var feed = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedFeed.cs"));
        var visibility = feed[feed.IndexOf("EstimateTablePanel.IsVisibleChanged", StringComparison.Ordinal)..
            feed.IndexOf("SummaryPanel.IsVisibleChanged", StringComparison.Ordinal)];
        Assert.Contains("++_scopedEstimateVisit;", visibility);
        var unloaded = feed[feed.IndexOf("Unloaded +=", StringComparison.Ordinal)..
            feed.IndexOf("EstimateTablePanel.IsVisibleChanged", StringComparison.Ordinal)];
        Assert.Contains("++_scopedEstimateVisit;", unloaded);
    }

    [Fact]
    public void TransferRechecksExactOwnerAfterHandoffCallbacksAndBeforeReservingSharedFifo()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        var transfer = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedPositionTransfer.cs"));
        var shared = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedDiscount.cs"));
        Assert.Contains("ownerBeforeAdmission: OwnerCurrent", transfer);
        var submit = shared[shared.IndexOf("private async Task SubmitScopedEstimateAsync(", StringComparison.Ordinal)..];
        var callbacks = submit.IndexOf("SyncTotalsEditAvailability();", StringComparison.Ordinal);
        // A later argument handles optional admission notification; the transfer still
        // forwards this exact owner guard and display callback in their original slots.
        var dispatch = submit.IndexOf("await DispatchScopedEstimateAsync(prepared, connectionString, nonce, cursor.ProtocolEpoch, ownerBeforeAdmission, displayAccepted,", StringComparison.Ordinal);
        Assert.True(callbacks >= 0 && dispatch > callbacks);
        var boundary = submit[submit.IndexOf("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync(", StringComparison.Ordinal)..];
        var guard = boundary.IndexOf("ownerBeforeAdmission?.Invoke() == false", StringComparison.Ordinal);
        var reserve = boundary.IndexOf("_scopedOrder.Reserve()", StringComparison.Ordinal);
        var enqueue = boundary.IndexOf("queue.EnqueueScoped(prepared, reservation)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && reserve > guard && enqueue > reserve);
        Assert.Contains("return new(null, false,", boundary[guard..reserve]);
        Assert.Contains("OwnerRefused: true", boundary[guard..reserve]);
        Assert.DoesNotContain("ownerBeforeAdmission", boundary[enqueue..]);
        var refused = submit[submit.IndexOf("if (ownerRefused)", StringComparison.Ordinal)..
            submit.IndexOf("else if (remaining == 0)", StringComparison.Ordinal)];
        Assert.Contains("_cellRecovery.RecordFailure(recovery, false, failure)", refused);
        Assert.DoesNotContain("_serverConflict", refused);
        Assert.DoesNotContain("_saveAwaitingReadback", refused);
        Assert.DoesNotContain("_scopedUnresolved", refused);
    }

    [Fact]
    public void MaterialsCrossSectionDragUsesFrozenNativeOwnerAndExistingScopedTransferOnly()
    {
        var app = AppResourceSource.AppDirectory();
        var source = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.DragDrop.cs"));
        var estimate = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedPositionTransfer.cs"));
        var native = DbSource("SqlPositionTransferOriginal.cs");
        Assert.Contains("SqlPositionTransferOriginal.SupportsOwner(identity)", estimate);
        Assert.Contains("SqlPositionTransferOriginal.SupportsOwner(identity)", source);
        Assert.Contains("displayed.IsCompletedContinuationOf(owner)", source);
        Assert.Contains("ReferenceEquals(materialsObserved, _materialsFeedObserved)", source);
        Assert.Contains("visit == _materialsFeedVisit", source);
        Assert.Contains("GridSelectionScope.MatchesRows(MaterialsGrid!, selection)", source);
        Assert.Contains("original.MatchesMaterialsProjection(data)", source);
        Assert.Contains("Rows.Where(e => e.Outside != true)", native);
        var route = source[source.IndexOf("private Task MoveMaterialsRowsAsync", StringComparison.Ordinal)..];
        var owned = route.IndexOf("if (_scopedReadNonce", StringComparison.Ordinal);
        var legacy = route.IndexOf("return QueueMaterialsChange", StringComparison.Ordinal);
        Assert.True(owned >= 0 && legacy > owned);
        Assert.DoesNotContain("SqlServerDatabase.DragPositions", route[owned..legacy]);
        Assert.Contains("return ReorderMaterialsSectionAsync(source, order, after);", route[owned..legacy]);
        Assert.Contains("return PrepareReleasedMaterialsTransferAsync", route[owned..legacy]);

        var release = route[route.IndexOf("private async Task PrepareReleasedMaterialsTransferAsync", StringComparison.Ordinal)..];
        var worker = release.IndexOf("prepared = await Task.Run(", StringComparison.Ordinal);
        var prepared = release.IndexOf("return SqlWriteExecutor.Prepare(command.Intent, command)", StringComparison.Ordinal);
        var recheck = release.IndexOf("if (!ReleasedOwnerCurrent())", StringComparison.Ordinal);
        var fifo = release.IndexOf("await SubmitScopedEstimateAsync", StringComparison.Ordinal);
        Assert.True(worker >= 0 && prepared > worker && recheck > prepared && fifo > recheck);
        Assert.DoesNotContain("MaterialsGrid", release[worker..prepared]);
        Assert.DoesNotContain("scoped.Current()", release[worker..prepared]);
        Assert.Contains("ReferenceEquals(_materialsTransferRelease, release)", release);
        Assert.Contains("(_materialsDrag is null || ReferenceEquals(_materialsDrag, source))", release);
        Assert.Contains("GridSelectionScope.IsCurrentRow(grid, destination)", release);
        Assert.Contains("ownerBeforeAdmission: ReleasedOwnerCurrent", release[fifo..]);
        Assert.Contains("BuildMaterialTransferRows(source.Snapshot, command.Intent.Changes, collapsed, filterSystem)", release[worker..prepared]);
        Assert.Contains("cellOutcome: CompleteDisplay, displayAccepted: BeginDisplay", release[fifo..]);
        Assert.Contains("SameVisit() && display.IsDisplayed && before is not null", release);
        Assert.Contains("ReferenceEquals(_materialsPendingOrder, display)", release);
        Assert.Contains("MaterialsVisibleRows.SameReferences(before,", route);
        Assert.Contains("index.FilterCurrent(\"\", false, false, system)", route);
        Assert.Contains("projectedSelection?.Unchanged(gridAtDrop) == true ? originalSelection : null", release);
        Assert.DoesNotContain("source.SourceSystems.Count != 1", route[route.IndexOf("private HashSet", StringComparison.Ordinal)..route.IndexOf("internal static ObservableCollection", StringComparison.Ordinal)]);
        Assert.Contains("MaterialsProjection.PreviewTransfer(snapshot, changes)", route);
        Assert.Contains("MaterialsBuildKp(draft", route);
        Assert.Contains("sameSystem ? source.Order?.DragCurrent() != true : source.Scoped?.Current() != true", source);
    }

    [Fact]
    public void PersistedAreaRootPickerUsesTheExistingDragEligibilityAndTransferWriter()
    {
        var app = AppResourceSource.AppDirectory();
        var transfer = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedPositionTransfer.cs"));
        var drag = File.ReadAllText(Path.Combine(app, "EstimateView.DragDrop.cs"));
        Assert.Contains("bool allowAreaSummary = false", transfer);
        Assert.Contains("CommandSelectionCurrent(selection, allowAreaSummary)", transfer);
        Assert.Contains("ScopedPositionTransferContextReady(scoped.Snapshot)", drag);
        Assert.Contains("MoveScopedPositionBlockAsync(source.Ids, destination.SystemId, destination.AfterId, selected,", drag);
        Assert.Contains("ownerCurrent: () => OwnerCurrent() && transferOwner(), allowAreaSummary: true", drag);
        Assert.Contains("selection is [{ IsAreaSummary: true } row] && IsLiveDragRow(row)", transfer);
        Assert.Contains("CaptureScopedPositionTransferOwner(selection, allowAreaSummary) is not", transfer);
        Assert.Contains("anchor.Source.ParentPositionId is null && IsLiveDragRow(anchor)", transfer);
        Assert.Contains("OwnerCurrent() && (!allowAreaSummary || ScopedPickerAreaDestinationCurrent(target, after))", transfer);
        var menu = AppResourceSource.ReadSource("EstimateView.TemporaryView.cs");
        Assert.Contains("CanStartScopedPositionTransferFromPicker(selection)", menu);
        var shortcuts = AppResourceSource.ReadSource("EstimateView.Undo.cs");
        var move = shortcuts[shortcuts.IndexOf("if (key == Key.M)",StringComparison.Ordinal)..];
        Assert.Contains("if (!selection.Any(row => ReferenceEquals(row, anchor))) return false;",move);
        Assert.Contains("if (_scopedReadNonce is not null) return CanStartScopedPositionTransferFromPicker(selection);",move);
        var history = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("SqlPositionTransferCommand positionTransfer => PrepareInverse(positionTransfer.CreateInverse(", history);
    }

    private static string DbSource(string file) =>
        File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db", file));

    [Fact]
    public void TransferPreservesNativeFormulaAndOriginsForTheExactChangedRowsAfterJournal()
    {
        var source = DbSource("SqlPositionTransferCommand.cs");
        var update = source.IndexOf("UPDATE p SET system_id=v.next_system,[order]=v.next_order", StringComparison.Ordinal);
        var capture = source.IndexOf("OUTPUT DELETED.id,DELETED.source_row,DELETED.catalog_item_id", StringComparison.Ordinal);
        var audit = source.IndexOf("INSERT dbo.change_log", StringComparison.Ordinal);
        var write = source[capture..audit];
        Assert.True(update >= 0 && capture > update && audit > capture);
        Assert.Contains("CONVERT(varbinary(max),DELETED.formulas)", write);
        Assert.Contains("INTO #scoped_transfer_preserved(id,source_row,catalog_id,formula_bytes,qty,price,purchase_price,work_price,work_sell,work_cost,area_manual_bytes)", write);
        Assert.Contains("v.old_system<>v.next_system OR v.old_order<>v.next_order", write);
        Assert.Contains("p.system_id=v.old_system AND p.[order]=v.old_order", write);
        Assert.Contains("IF @@ROWCOUNT<>@affected", write);
        Assert.DoesNotContain("formulas", source[update..capture]);
        var readback = source[source.IndexOf("FROM #scoped_transfer_preserved original", StringComparison.Ordinal)..
            source.IndexOf("FROM #scoped_transfer_peer original", StringComparison.Ordinal)];
        Assert.Contains("LEFT JOIN dbo.positions p ON p.id=original.id", readback);
        Assert.Contains("WHERE p.id IS NULL OR EXISTS", readback);
        Assert.Contains("original.source_row,original.catalog_id,DATALENGTH(original.formula_bytes),original.formula_bytes", readback);
        Assert.Contains("EXCEPT", readback);
        Assert.Contains("p.source_row,p.catalog_item_id,DATALENGTH(p.formulas),CONVERT(varbinary(max),p.formulas)", readback);
        const string operands = "qty,price,purchase_price,work_price,work_sell,work_cost";
        Assert.Contains(string.Join(",", operands.Split(',').Select(x => $"DELETED.{x}")), write);
        Assert.Contains(string.Join(",", operands.Split(',').Select(x => $"original.{x}")), readback);
        Assert.Contains(string.Join(",", operands.Split(',').Select(x => $"p.{x}")), readback);
    }

    [Fact]
    public void TransferProvesStationaryPeerFormulasAndNativeMoneyAfterJournal()
    {
        var source = DbSource("SqlPositionTransferCommand.cs");
        var capture = source.IndexOf("INSERT #scoped_transfer_peer", StringComparison.Ordinal);
        var update = source.IndexOf("UPDATE p SET system_id=", StringComparison.Ordinal);
        var snapshot = source[capture..update];
        Assert.Contains("JOIN dbo.positions p ON p.id=v.id", snapshot);
        Assert.Contains("v.old_system=v.next_system AND v.old_order=v.next_order", snapshot);
        Assert.Contains("touched.system_id=v.old_system", snapshot);
        Assert.Contains("SELECT old_system AS system_id", snapshot);
        Assert.Contains("SELECT next_system FROM", snapshot);
        Assert.Contains("CASE WHEN touched.system_id IS NOT NULL THEN CONVERT(varbinary(max),p.formulas) END", snapshot);
        Assert.Contains("p.parent_id IS NULL AND (p.out_of_kp=0 OR p.out_of_kp IS NULL)", snapshot);
        Assert.Contains("exclusiveContract: true", source);
        var readback = source[source.IndexOf("FROM #scoped_transfer_peer original", StringComparison.Ordinal)..];
        Assert.Contains("LEFT JOIN dbo.positions p ON p.id=original.id", readback);
        Assert.Contains("WHERE p.id IS NULL OR EXISTS", readback);
        Assert.Contains("SELECT DATALENGTH(original.formula_bytes),original.formula_bytes", readback);
        Assert.Contains("CASE WHEN original.track_formula=1 THEN DATALENGTH(p.formulas) END", readback);
        Assert.Contains("CASE WHEN original.track_formula=1 THEN CONVERT(varbinary(max),p.formulas) END", readback);
        const string operands = "qty,price,purchase_price,work_price,work_sell,work_cost";
        var fields = operands.Split(',');
        Assert.Contains("INSERT #scoped_transfer_peer(id,track_formula,formula_bytes," + operands + ",area_manual_bytes)", snapshot);
        Assert.Contains(string.Join(",", fields.Select(x => $"p.{x}")), snapshot);
        var compare = readback.IndexOf("EXCEPT", StringComparison.Ordinal);
        Assert.True(compare > 0);
        Assert.Contains(string.Join(",", fields.Select(x => $"original.{x}")), readback[..compare]);
        Assert.Contains(string.Join(",", fields.Select(x => $"p.{x}")), readback[compare..]);
    }

    [Fact]
    public void TransferProvesNativeManualAreaOfChangedRowsAndTouchedSectionPeers()
    {
        var source = DbSource("SqlPositionTransferCommand.cs");
        var peerCapture = source.IndexOf("INSERT #scoped_transfer_peer", StringComparison.Ordinal);
        var update = source.IndexOf("UPDATE p SET system_id=", StringComparison.Ordinal);
        var audit = source.IndexOf("INSERT dbo.change_log", StringComparison.Ordinal);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var movedRead = source.IndexOf("FROM #scoped_transfer_preserved original", StringComparison.Ordinal);
        var peerRead = source.IndexOf("FROM #scoped_transfer_peer original", StringComparison.Ordinal);
        Assert.True(peerCapture >= 0 && update > peerCapture && audit > update && journal > audit &&
            movedRead > journal && peerRead > movedRead);
        Assert.Equal(2, source.Split("area_manual_bytes varbinary(8) NULL", StringSplitOptions.None).Length - 1);
        Assert.Contains("CASE WHEN touched.system_id IS NOT NULL THEN CONVERT(varbinary(8),p.area_manual) END", source[peerCapture..update]);
        Assert.Contains("CONVERT(varbinary(8),DELETED.area_manual)", source[update..audit]);
        Assert.Contains("original.work_cost,original.area_manual_bytes", source[movedRead..peerRead]);
        Assert.Contains("p.work_cost,CONVERT(varbinary(8),p.area_manual)", source[movedRead..peerRead]);
        Assert.Contains("original.work_cost,original.area_manual_bytes", source[peerRead..]);
        Assert.Contains("CASE WHEN original.track_formula=1 THEN CONVERT(varbinary(8),p.area_manual) END", source[peerRead..]);
        Assert.Contains("Use the existing same-system order command.", source[..peerCapture]);
        Assert.DoesNotContain("SET area_manual", source);
    }

    [Fact]
    public void TransferKeepsCanonicalContractAndSectionFinancialBasesOutsideTheOwnedMove()
    {
        var source = DbSource("SqlPositionTransferCommand.cs");
        var capture = source.IndexOf("INSERT #scoped_transfer_contract", StringComparison.Ordinal);
        var update = source.IndexOf("UPDATE p SET system_id=", StringComparison.Ordinal);
        var audit = source.IndexOf("INSERT dbo.change_log", StringComparison.Ordinal);
        var proof = source.IndexOf("FROM #scoped_transfer_contract original", StringComparison.Ordinal);
        var sections = source.IndexOf("FROM #scoped_transfer_system original", StringComparison.Ordinal);
        Assert.True(capture >= 0 && update > capture && audit > update && proof > audit && sections > proof);
        Assert.Contains("TOP(@section_count+1)", source[capture..update]);
        Assert.Contains("WHERE s.contract_id=@contract", source[capture..update]);
        Assert.Contains("LEFT JOIN dbo.systems s ON s.id=original.id AND s.contract_id=@contract", source[sections..]);
        Assert.Contains("SELECT original.smr_amount EXCEPT SELECT s.smr_amount", source[sections..]);
        foreach (var column in new[] { "vat_rate", "smr_amount", "smr_percent", "transport_amount", "pnr_amount", "discount_percent" })
        {
            Assert.Contains($"c.{column}", source[capture..update]);
            Assert.Contains($"original.{column}", source[proof..sections]);
            Assert.Contains($"c.{column}", source[proof..sections]);
        }
        Assert.Contains("DATALENGTH(c.smr_mode)", source[proof..sections]);
        Assert.Contains("CONVERT(varbinary(16),c.smr_mode)", source[proof..sections]);
        Assert.Contains("original.tag_id,original.tag_length,original.tag_rules", source[proof..sections]);
        Assert.Contains("t.id,DATALENGTH(t.rules),", source[proof..sections]);
        const string ruleCopy = "CASE WHEN DATALENGTH(t.rules)<=@max_tag_rule_bytes THEN CONVERT(varbinary(max),t.rules) END";
        Assert.Contains(ruleCopy, source[capture..update]);
        Assert.Contains(ruleCopy, source[proof..sections]);
        Assert.Contains("WHERE tag_length>@max_tag_rule_bytes", source[capture..update]);
        Assert.Contains("MaxTagRuleBytes = SqlWriteBinaryCodec.MaxTextLength * sizeof(char)", source);
        Assert.Contains("LEFT JOIN dbo.tags t WITH (HOLDLOCK) ON t.[key]=c.form", source);
        Assert.Contains("DATALENGTH(t.[key])=DATALENGTH(c.form)", source);
        Assert.Contains("CONVERT(varbinary(64),t.[key])=CONVERT(varbinary(64),c.form)", source);
        Assert.Contains("original.Sections.Count", source);
    }

    [Fact]
    public void TransferProvesNativeCostArticlesWithoutWritingThem()
    {
        var source = DbSource("SqlPositionTransferCommand.cs");
        var totals = DbSource("SqlServerCostTotals.cs");
        var table = source.IndexOf("CREATE TABLE #scoped_transfer_contract", StringComparison.Ordinal);
        var capture = source.IndexOf("INSERT #scoped_transfer_contract", StringComparison.Ordinal);
        var update = source.IndexOf("UPDATE p SET system_id=", StringComparison.Ordinal);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var terminal = source.IndexOf("terminalTransfer: true", journal, StringComparison.Ordinal);
        var compare = source.IndexOf("FROM #scoped_transfer_contract original", StringComparison.Ordinal);
        var difference = source.IndexOf("EXCEPT", compare, StringComparison.Ordinal);
        var required = source.IndexOf("THROW 51007, 'Position transfer changed contract financial inputs'", difference,
            StringComparison.Ordinal);
        Assert.True(table >= 0 && capture > table && update > capture && journal > update &&
            terminal > journal && compare > terminal && difference > compare && required > difference);
        var select = source.IndexOf("SELECT c.id,", capture, StringComparison.Ordinal);
        Assert.True(select > capture && select < update);
        string[] fields = ["pnr_cost", "transport_cost", "consumables_cost", "other_cost", "reserve_cost"];
        static string Compact(string sql) => System.Text.RegularExpressions.Regex.Replace(sql, @"\s+", "");
        static string Fields(string[] fields, string prefix = "", string suffix = "") =>
            string.Join(",", fields.Select(field => prefix + field + suffix));
        Assert.Contains(Fields(fields, suffix: "floatNULL"), Compact(source[table..capture]));
        Assert.Contains(Fields(fields), Compact(source[capture..select]));
        Assert.Contains(Fields(fields, "c."), Compact(source[select..update]));
        Assert.Contains(Fields(fields, "original."), Compact(source[compare..difference]));
        Assert.Contains(Fields(fields, "c."), Compact(source[difference..required]));
        foreach (var column in fields)
        {
            Assert.Contains($"c.{column}", totals);
            Assert.DoesNotContain(column, source[update..journal]);
        }
        // The inverse dispatches the same command, freezes current collateral,
        // and never restores the earlier values of these five peer fields.
        Assert.Contains("return new(FixtureNonce, original.Advance(receipt)", source);
    }

    [Fact]
    public void TransferReusesExistingFinalNativeReadForGuardAfterProvisionalJournal()
    {
        var source = DbSource("SqlPositionTransferCommand.cs");
        var dispatch = DbSource("SqlWriteExecutor.cs");
        var native = DbSource("SqlPositionTransferOriginal.cs");
        Assert.Contains("if (adapter is SqlPositionTransferCommand transfer)", dispatch);
        Assert.Contains("Recorded(transfer.ApplyAndRecord(conn, tx, intent))", dispatch);
        Assert.Contains("throw new InvalidOperationException(\"Position transfer requires terminal journal proof.\")", source);
        var apply = source.IndexOf("internal SqlWriteReceipt ApplyAndRecord(", StringComparison.Ordinal);
        var dml = source.IndexOf("update.ExecuteNonQuery()", apply, StringComparison.Ordinal);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", dml, StringComparison.Ordinal);
        var verify = source.IndexOf("terminalTransfer: true", journal, StringComparison.Ordinal);
        var ret = source.IndexOf("return receipt;", verify, StringComparison.Ordinal);
        Assert.True(apply >= 0 && dml > apply && journal > dml && verify > journal && ret > verify);
        Assert.Contains("throw new DBConcurrencyException", source[verify..ret]);
        Assert.Contains("terminalTransfer ? SqlPositionTransferCommand.TerminalStateSql", native);
        Assert.Contains("new SqlCommand(terminal + SqlSectionOrderOriginal.OwnedIdentitySql", native);
        Assert.Contains("DROP TABLE #scoped_transfer_contract", source);
        Assert.DoesNotContain("tx.Commit(", source);
    }
}
