namespace GmcSmeta.Core.Tests;

public sealed class ProcurementFirstReceiptUiSourceTests
{
    private static string Source(string file, string project = "GmcSmeta.App")
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", project, file))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, file));
    }

    [Fact]
    public void FirstReceiptUsesTheCommonOwnedMenuAndCannotReachLegacyMovementWriter()
    {
        var menu = Source("ProcurementPane.Navigation.cs");
        Assert.Contains("var hasReceipt = CanOpenScopedReceipt(selection);", menu);
        Assert.Contains("await OpenScopedReceiptAsync(selection, defaultDocument, thirdOffer);", menu);
        Assert.Contains("enabled: hasReceipt", menu);
        Assert.Contains("if (PopulateScopedBulkStatusMenu(scopedMenu,", menu);
        Assert.Contains("PopulateScopedBulkStatusMenu(MovementMenu, selected, includeSupplier: true)", Source("ProcurementPane.xaml.cs"));
        var flows = Source("ProcurementPane.MovementFlows.cs");
        var open = flows.IndexOf("private async Task OpenScopedReceiptAsync(", StringComparison.Ordinal);
        var legacy = flows.IndexOf("private async Task OpenMovementDialogAsync(", StringComparison.Ordinal);
        Assert.True(open >= 0 && legacy > open);
        var scoped = flows[..legacy];
        Assert.Contains("selected is [var row]", scoped);
        Assert.Contains("SqlServerProcurement.CanSelectFirstReceipt(basis,row.PositionId)", scoped);
        Assert.Contains("!HasUnsubmittedBuyDetails()", scoped);
        var dialog = scoped.IndexOf("new ProcurementMovementDialog(\"in\", selected, defaultDocument: defaultDocument, receiptMode: mode)", StringComparison.Ordinal);
        var prepare = scoped.IndexOf("await SqlServerProcurement.PrepareNextReceiptAsync", StringComparison.Ordinal);
        var firstPrepare = scoped.IndexOf("await SqlServerProcurement.PrepareFirstReceiptAsync", StringComparison.Ordinal);
        var enqueue = scoped.IndexOf("SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis, reviewedEdit: true)", StringComparison.Ordinal);
        Assert.True(dialog > 0 && prepare > dialog && firstPrepare > prepare && enqueue > firstPrepare);
        Assert.DoesNotContain("await ", scoped[..dialog]);
        Assert.Contains("if (!Current()) return;", scoped[..dialog]);
        Assert.Contains("if (dialog.ShowDialog() != true) return;", scoped[dialog..prepare]);
        Assert.Contains("!Current() || dialog.Items is not [var item]", scoped[dialog..prepare]);
        Assert.Contains("!Current() || command.PositionId != item.PositionId", scoped[prepare..enqueue]);
        Assert.Contains("ReferenceEquals(basis, _scopedBuySnapshot)", scoped);
        Assert.Contains("ReferenceEquals(observed, _scopedBuyHistoryCursor)", scoped);
        Assert.Contains("selection == _scopedBuySelectionVersion", scoped);
        Assert.Contains("candidate.ReviewedRows?.Includes(native.PositionId, procurement) != false", scoped);
        Assert.Contains("candidate.Snapshot.Rows.Any(current => ReferenceEquals(current, native))",scoped);
        Assert.Contains("подтверждённой первой поставке", Source("ProcurementMovementDialog.cs"));
        Assert.Contains("SqlServerProcurement.CanSelectNextReceipt(basis,row.PositionId)",scoped);
        Assert.Contains("currentMode==mode",scoped);
        Assert.Contains("command.Kind !=",scoped[firstPrepare..enqueue]);
        Assert.Contains("ReceiptMode.ScopedSecond",scoped);
        Assert.Contains("Количество второго прихода не может превышать остаток поставки",Source("ProcurementMovementDialog.cs"));
        Assert.DoesNotContain("AddMovements(", scoped);
        Assert.DoesNotContain("TryBeginOperation(", scoped);
    }

    [Fact]
    public void ManufacturedFirstReceiptUsesTheLegacyDocumentWithoutASecondStockWriter()
    {
        var menu = Source("ProcurementPane.Navigation.cs");
        var begin = menu.IndexOf("void AddReceipt(", StringComparison.Ordinal);
        var end = menu.IndexOf("private void ProcurementStatusMenu_Click(", StringComparison.Ordinal);
        Assert.True(begin >= 0 && end > begin);
        var owned = menu[begin..end];
        Assert.Contains("AddReceipt(\"Пришло на склад…\", glyph: \"Download\");", owned);
        Assert.Contains("AddReceipt(\"Изготовлено → на склад…\", \"из цеха\");", owned);
        Assert.Contains("Movement(\"Изготовлено → на склад…\", \"in\", document: \"из цеха\");", menu[end..]);
        Assert.Contains("CanOpenScopedReceipt(selection)", owned);
        Assert.Contains("enabled: hasReceipt", owned);
        Assert.Single(owned.Split("await OpenScopedReceiptAsync(", StringSplitOptions.None).Skip(1));
        var dialog = Source("ProcurementMovementDialog.cs");
        Assert.Contains("Text = edit?.Document ?? defaultDocument", dialog);
        Assert.Contains("public string Document => _document.Text.Trim();", dialog);
        var flows = Source("ProcurementPane.MovementFlows.cs");
        Assert.Contains("item, date, dialog.Document, dialog.Note, _scopedBuySession", flows);
    }

    [Fact]
    public void ThirdMenuStaysDisabledUntilExactBackgroundOfferAndThenUsesSameDialogWithoutSecondLookup()
    {
        var menu=Source("ProcurementPane.Navigation.cs");
        Assert.Contains("enabled: hasReceipt && !thirdCandidate",menu);
        Assert.Contains("BindScopedMovementOfferProbe<SqlServerProcurement.ThirdReceiptOffer>(menu,thirdItems,CurrentThird",menu);
        Assert.Contains("menu.Opened+=Probe",menu);
        Assert.Contains("menu.Closed+=CloseProbe",menu);
        Assert.Contains("cancellation.Cancel()",menu);
        Assert.Contains("await SqlServerProcurement.CaptureThirdReceiptOfferAsync",menu);
        var probe=menu.IndexOf("await SqlServerProcurement.CaptureThirdReceiptOfferAsync",StringComparison.Ordinal);
        var enable=menu.IndexOf("item.IsEnabled=true",probe,StringComparison.Ordinal);
        Assert.True(enable>probe);
        Assert.Contains("offer.MatchesScreen(nonce,basis,current,selection[0].PositionId)",menu[probe..enable]);
        var shared=menu[menu.IndexOf("private static void BindScopedMovementOfferProbe",StringComparison.Ordinal)..];
        var awaitNative=shared.IndexOf("await prepare(cancellation.Token)",StringComparison.Ordinal);
        var publish=shared.IndexOf("publish(offer);",StringComparison.Ordinal);
        var admit=shared.IndexOf("item.IsEnabled=true",StringComparison.Ordinal);
        Assert.True(awaitNative>=0&&publish>awaitNative&&admit>publish);
        Assert.Contains("if(offer is null || !current())return;",shared[awaitNative..publish]);
        var flows=Source("ProcurementPane.MovementFlows.cs");
        Assert.Contains("ReceiptMode.ScopedThird",flows);
        Assert.Contains("thirdOffer?.MatchesScreen(nonce,basis,observed,selected[0].PositionId)!=true",flows);
        Assert.Contains("thirdOffer!.CreateCommand(nonce,basis,observed",flows);
        Assert.DoesNotContain("PrepareThirdReceiptAsync",flows);
        Assert.Contains("ReceiptMode.ScopedThird",Source("ProcurementMovementDialog.cs"));
    }

    [Fact]
    public void MovementHistoryCanOnlyUndoTheExactSelectedOwnReceiptAfterConfirmation()
    {
        var shell = Source("ProcurementPane.xaml.cs");
        Assert.Contains("Отменить свой приход…", shell);
        Assert.Contains("if (_scopedBuyNonce is not null) { UndoSelectedReceipt(); return; }", shell);
        Assert.Contains("MovementDeleteButton.IsEnabled = CanUndoSelectedReceipt(out _, out _, out var ownMovement);", shell);
        Assert.Contains("Отменить свой возврат…",shell);
        var flows = Source("ProcurementPane.MovementFlows.cs");
        var helper = flows[flows.IndexOf("private bool CanUndoSelectedReceipt(", StringComparison.Ordinal)..
            flows.IndexOf("private async Task OpenMovementDialogAsync(", StringComparison.Ordinal)];
        Assert.Contains("ScopedBuyHistoryTop(undo: true)", helper);
        Assert.Contains("ReferenceEquals(position, _publishedMovementHistoryRow)", helper);
        Assert.Contains("movement is { Kind: \"in\" or \"back\", ShipmentId: null }", helper);
        Assert.Contains("original.MovementKind==movement.Kind",helper);
        Assert.Contains("movementCursor.IsCompletedContinuationOf(_scopedBuyHistoryCursor)", helper);
        Assert.Contains("CanScopedBuyHistory(undo: true)", helper);
        Assert.Contains("OwnedFirstReceipt { IsUndo: false } original", helper);
        Assert.Contains("FirstReceipt: { MatchesCurrent: true } proof", helper);
        Assert.Contains("proof.MovementId == movement.Id", helper);
        Assert.Contains("proof.OperationId == original.Intent.OperationId", helper);
        var confirmation = helper.IndexOf("MessageBox.Show(owner,", StringComparison.Ordinal);
        var dispatch = helper.IndexOf("RunScopedBuyHistory(undo: true, step);", confirmation, StringComparison.Ordinal);
        Assert.True(confirmation >= 0 && dispatch > confirmation);
        var guard = helper[confirmation..dispatch];
        Assert.Contains("MessageBoxResult.No", guard);
        Assert.Contains("selectedPosition != _scopedBuySelectionVersion", guard);
        Assert.Contains("selectedMovement != _movementHistorySelectionVersion", guard);
        Assert.Contains("!ReferenceEquals(buyCursor, _scopedBuyHistoryCursor)", guard);
        Assert.Contains("!ReferenceEquals(movementCursor, _movementHistoryObservedCursor)", guard);
        Assert.Contains("!ReferenceEquals(step, current)", guard);
        Assert.DoesNotContain("DeleteMovement(", helper);
    }

    [Fact]
    public void RemovingDialogPreflightDoesNotRemoveAuthoritativePrepareOrWriteValidation()
    {
        var core = Source("Db/SqlServerProcurement.FirstReceiptWrite.cs", "GmcSmeta.Core");
        var prepare = core[core.IndexOf("internal static Task<OwnedFirstReceipt> PrepareFirstReceiptAsync", StringComparison.Ordinal)..
            core.IndexOf("internal static Task<ScopedBuySnapshot> ReadOwnedFirstReceiptAsync", StringComparison.Ordinal)];
        Assert.Contains("CaptureSchema32ReadCursor(conn,tx,ct,observed)", prepare);
        Assert.Contains("!OwnedFirstReceipt.IsEnabled(conn,tx) || !OwnedFirstReceipt.ReviewedShape(conn,tx)", prepare);
        Assert.Contains("OwnedFirstReceipt.RequireOwner(conn,tx,original)", prepare);
        Assert.Contains("MatchesFirstReceiptStock(conn,tx,row.PositionId,null,lockRows:false)", prepare);
        Assert.Contains("ReadPlannedQuantity(conn,tx,row.PositionId)", prepare);
        Assert.Contains("public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)", core);
        Assert.Contains("tx.IsolationLevel!=IsolationLevel.ReadCommitted",core);
        Assert.Contains("!(objectIssue is null?ReviewedShape(conn,tx):ReviewedObjectReturnNativeShape(conn,tx))",core);
        Assert.DoesNotContain("CanOfferFirstReceiptAsync", core);
        Assert.Contains("subsequent && !displayed.NextReceiptRegistered",core);
        Assert.Contains("third ? row.TwoIndependentArrivals && !row.SingleIndependentArrival : row.SingleIndependentArrival",core);
        Assert.Contains("row.Received>0m && row.Received<row.Qty",core);
        Assert.Contains("bool third=false",core);
    }

    [Fact]
    public void ObjectReturnOnlyEnablesAfterExactMenuLocalProofAndUsesExistingDialogConfirmationAndHistory()
    {
        var menu=Source("ProcurementPane.Navigation.cs");
        var action=menu.IndexOf("MenuAction(menu,\"Возврат с объекта…\"",StringComparison.Ordinal);
        var probe=menu.IndexOf("await SqlServerProcurement.CaptureObjectReturnOfferAsync",StringComparison.Ordinal);
        Assert.True(action>=0&&probe>action);
        Assert.Contains("},enabled:false);",menu[action..probe]);
        Assert.Contains("CanOpenScopedObjectReturn(selection) && returnOffer is {} offer",menu[action..probe]);
        Assert.Contains("BindScopedMovementOfferProbe<SqlServerProcurement.ObjectReturnOffer>(menu,[returnItem],CurrentReturn",menu[action..probe]);
        var end=menu.IndexOf("private static void BindScopedMovementOfferProbe",probe,StringComparison.Ordinal);
        Assert.True(end>probe);
        Assert.Contains("offer.MatchesScreen(nonce,basis,current,selection[0].PositionId)",menu[probe..end]);
        var shared=menu[end..menu.IndexOf("private void ProcurementStatusMenu_Click(",StringComparison.Ordinal)];
        Assert.Contains("if(offer is null || !current())return;",shared);
        Assert.True(shared.IndexOf("publish(offer);",StringComparison.Ordinal)<shared.IndexOf("item.IsEnabled=true",StringComparison.Ordinal));
        var flows=Source("ProcurementPane.MovementFlows.cs");
        var method=flows[flows.IndexOf("private void OpenScopedObjectReturn(",StringComparison.Ordinal)..flows.IndexOf("private static bool ConfirmMovementReturn(",StringComparison.Ordinal)];
        var dialog=method.IndexOf("new ProcurementMovementDialog(\"back\",selected",StringComparison.Ordinal);
        var confirm=method.IndexOf("ConfirmMovementReturn(owner,\"back\",dialog.Items,date)",StringComparison.Ordinal);
        var create=method.IndexOf("offer.CreateCommand(nonce,basis,observed",StringComparison.Ordinal);
        var submit=method.IndexOf("SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command),basis,reviewedEdit:true)",StringComparison.Ordinal);
        Assert.True(dialog>=0&&confirm>dialog&&create>confirm&&submit>create);
        Assert.Contains("ReferenceEquals(basis,_scopedBuySnapshot)",method);
        Assert.Contains("ReferenceEquals(observed,_scopedBuyHistoryCursor)",method);
        Assert.Contains("selection==_scopedBuySelectionVersion",method);
        Assert.Contains("!Current() || !offer.MatchesScreen",method[confirm..create]);
        Assert.Contains("command.Kind!=SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind",method[create..submit]);
        Assert.DoesNotContain("AddMovements(",method);
        Assert.DoesNotContain("TryBeginOperation(",method);
        Assert.Contains("if (!ConfirmMovementReturn(Window.GetWindow(this),kind,items,date)) return;",flows);
        Assert.Contains("MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes",flows);
        Assert.Contains("ReceiptMode.ScopedObjectReturn && _lines[0].Quantity>_lines[0].Issued",Source("ProcurementMovementDialog.cs"));
        Assert.Contains("Возврат с объекта проведён; остатки сверены.",Source("ProcurementPane.ScopedCells.cs"));
    }

    [Fact]
    public void FirstReceiptMenuUsesTheRegisteredAdapterFromTheSameBuySnapshotAndRefresh()
    {
        const string core = "GmcSmeta.Core";
        var writer = Source("Db/SqlServerProcurement.FirstReceiptWrite.cs", core);
        Assert.Contains("!displayed.FirstReceiptRegistered", writer);
        Assert.Contains("BindEnabledPredicate(command)", writer);
        var buy = Source("Db/SqlServerProcurement.cs", core);
        Assert.Equal(2, buy.Split("ReadSchema32BuyAdmission(conn, tx, ct, out firstReceiptRegistered, out nextReceiptRegistered, out thirdReceiptRegistered)", StringSplitOptions.None).Length - 1);
        Assert.Contains("FirstReceiptRegistered = projectionAdmitted && firstReceiptRegistered", buy);
        Assert.Contains("internal bool NextReceiptRegistered { get; init; }",buy);
        Assert.Contains("next.FirstReceiptRegistered == firstReceiptRegistered", buy);
        Assert.Contains("FirstReceiptRegistered = firstReceiptRegistered", buy);
        Assert.Contains("NextReceiptRegistered = projectionAdmitted && nextReceiptRegistered",buy);
        Assert.Contains("next.NextReceiptRegistered == nextReceiptRegistered",buy);
        Assert.Contains("NextReceiptRegistered = nextReceiptRegistered",buy);
        Assert.Contains("internal bool ThirdReceiptRegistered { get; init; }",buy);
        Assert.Contains("ThirdReceiptRegistered = projectionAdmitted && thirdReceiptRegistered",buy);
        Assert.Contains("next.ThirdReceiptRegistered == thirdReceiptRegistered",buy);
        Assert.Contains("ThirdReceiptRegistered = thirdReceiptRegistered",buy);
        var probe = Source("Db/SqlPositionFeedBootstrap.cs", core);
        var flags = probe[probe.IndexOf("private static int ReadSchema32AdmissionFlags(")..
            probe.IndexOf("public sealed class SqlPositionFeedBootstrap")];
        Assert.Contains("OwnedFirstReceipt.BindEnabledPredicate(command)", flags);
        Assert.Contains("OwnedFirstReceipt.BindNextEnabledPredicate(command)",flags);
        Assert.Contains("nextReceiptRegistered = (flags & 7) == 7",probe);
        Assert.Contains("OwnedFirstReceipt.BindThirdEnabledPredicate(command)",flags);
        Assert.Contains("thirdReceiptRegistered = (flags & 15) == 15",probe);
        Assert.Contains("firstReceiptRegistered = (flags & 3) == 3",probe);
        Assert.Single(flags.Split("SqlReadCancellation.Scalar(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void FirstReceiptOnlyPublishesUndoFromTheMatchingNativeFullSnapshot()
    {
        var loader = Source("ProcurementPane.Loading.cs");
        var full = loader.IndexOf("await SqlServerProcurement.ReadOwnedFirstReceiptAsync", StringComparison.Ordinal);
        Assert.True(full >= 0);
        var native = loader.IndexOf("RequireScopedBuyReadback(pending, scoped!)", full, StringComparison.Ordinal);
        Assert.True(native > full);
        var publish = loader.IndexOf("_scopedBuySnapshot = scoped;", native, StringComparison.Ordinal);
        Assert.True(publish > native);
        var finish = loader.IndexOf("CompleteScopedBuyReadback(pending", publish, StringComparison.Ordinal);
        Assert.True(finish > publish);
        var sparse = Source("ProcurementPane.Incremental.cs");
        Assert.Contains("or SqlServerProcurement.OwnedFirstReceipt) return false;", sparse);
        var fifo = Source("ProcurementPane.ScopedCells.cs");
        Assert.Contains("movement.MatchesReadback(current, _scopedBuySession, result)", fifo);
        Assert.Contains("_scopedBuySnapshot?.ConfirmedFirstReceipt is { MatchesCurrent: true } proof", fifo);
        Assert.Contains("SqlServerProcurement.OwnedExtraEdit or SqlServerProcurement.OwnedFirstReceipt", fifo);
        Assert.Contains("movement.CreateInverse(_scopedBuySession, previous.Result, proof, Guid.NewGuid())", fifo);
        Assert.Contains("SubmitScopedBuyPrepared(inverse, basis, undo ? -1 : 1, previous)", fifo);
        Assert.Contains("if (historyRetained && !irreversible)", fifo);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, nonce, pending.Command.Intent)", fifo);
        Assert.Contains("повторная отправка запрещена.", fifo);
    }
}
