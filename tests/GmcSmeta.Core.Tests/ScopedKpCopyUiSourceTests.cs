namespace GmcSmeta.Core.Tests;

public sealed class ScopedKpCopyUiSourceTests
{
    [Fact]
    public void CopyIsNotOfferedFromAnUnadmittedOrDifferentOpenEstimate()
    {
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        Assert.Contains("_openDocumentId != doc.Id",source);
        Assert.Contains("owner.OwnedKpCopyCapabilityIssue(connection, nonce, cursor)",source);
        var editor=AppResourceSource.ReadSource("EstimateView.DocumentActions.cs");
        Assert.Contains("_scopedFeedCursor?.IsCompletedContinuationOf(cursor) != true",editor);
        Assert.Contains("kinds.Contains(SqlKpCopyCommand.FixtureKind) ? null",editor);
    }

    [Fact]
    public void BothCopyMenusExplainUnavailabilityWithoutOpeningOrSubmittingAnything()
    {
        var shell = AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var menu = shell.Split("var copy = ContextMenuIcons.Create", 2)[1]
            .Split("menu.Items.Add(copy);", 2)[0];
        Assert.Contains("menuNonce is not null && !copy.IsEnabled", menu);
        Assert.Contains("copy.ToolTip = OwnedKpCopyUnavailableReason(doc)", menu);
        Assert.Contains("ToolTipService.SetShowOnDisabled(copy, true)", menu);
        var editor = AppResourceSource.ReadSource("EstimateView.DocumentActions.cs");
        var action = editor.Split("Add(\"Создать копию КП (вариант)…\"", 2)[1]
            .Split("Add(\"Создать КП из остатка…\"", 2)[0];
        Assert.Contains("main.OwnedKpCopyUnavailableReason(document)", action);
    }

    [Fact]
    public void TreeAndEstimateUseExactlyOneOwnedCopyRouteAndKeepTheLegacyRemainder()
    {
        var shell=AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var relay=shell.Split("internal void CopyCurrentDocument(",2)[1]
            .Split("internal void CreateDopAgreement(",2)[0];
        Assert.Contains("ScopedShellNonce is { } nonce",relay);
        Assert.Contains("RunOwnedKpCopyAsync(doc, nonce)",relay);
        Assert.DoesNotContain("NewContractFlow",relay.Split("return; //",2)[0]);
        Assert.Contains("copyFrom: doc.Id, expectedRevision: revision",relay);
        var menu=shell.Split("var copy = ContextMenuIcons.Create",2)[1].Split("menu.Items.Add(copy);",2)[0];
        Assert.Contains("CanOfferOwnedKpCopy(doc)",menu);
        Assert.Contains("if (menuNonce is null) RunDocumentWrite",menu);
        Assert.Contains("else if (ValidDocumentTarget()",menu);
        Assert.Contains("RunOwnedKpCopyAsync(doc, menuNonce)",menu);
        var editor=AppResourceSource.ReadSource("EstimateView.DocumentActions.cs");
        Assert.Contains("main.CanOfferOwnedKpCopy(document)",editor);
        Assert.Contains("main.CanCopyStageRest(_contractId, _objectId)",editor);
    }

    [Fact]
    public void UnopenedTreeCopyDirectlyUsesAdmittedOrdinarySourceAndRetainsStageRead()
    {
        var shell = AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var menu = shell.Split("var copy = ContextMenuIcons.Create", 2)[1]
            .Split("menu.Items.Add(copy);", 2)[0];
        Assert.Contains("BindOwnedKpCopyFromTree(menu, copy, doc, menuNonce, ValidDocumentTarget)", menu);

        var source = AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        var prepare = source.Split("private bool CanPrepareOwnedKpCopyFromTree(", 2)[1]
            .Split("private bool KpCopyShellCurrent(", 2)[0];
        Assert.Contains("_openDocumentId != doc.Id", prepare);
        Assert.Contains("OrdinaryCopyKp(doc)", prepare);
        Assert.Contains("CanStartDocumentMutation(doc)", prepare);
        Assert.Contains("EnabledKinds.Contains(SqlKpCopyCommand.FixtureKind)", prepare);
        Assert.Contains("SqlWriteGeneratedIds.IsFixtureColumnInstalled", prepare);
        var probe = prepare.IndexOf("EnabledKinds.Contains", StringComparison.Ordinal);
        var enable = prepare.IndexOf("item.IsEnabled = true;", StringComparison.Ordinal);
        var open = prepare.IndexOf("OpenEstimate(doc.Id);", StringComparison.Ordinal);
        var completed = prepare.IndexOf("view.RunAfterOwnedEstimateRead", StringComparison.Ordinal);
        var run = prepare.IndexOf("RunOwnedKpCopyAsync(doc, nonce)", StringComparison.Ordinal);
        Assert.True(probe >= 0 && probe < enable && enable < open && open < completed && completed < run);
        var direct = prepare.IndexOf("RunOwnedKpCopyAsync(doc, nonce, treeAdmission)", StringComparison.Ordinal);
        Assert.True(enable < direct && direct < open);
        Assert.Contains("if (OrdinaryCopyKp(doc) && _serverConn is { } server)", prepare[enable..open]);
        Assert.Contains("return;", prepare[direct..open]);
        var witness = prepare.Split("private bool TreeKpCopyCurrent(", 2)[1];
        Assert.Contains("_kpCopyPending is null", witness);
        Assert.Contains("OrdinaryCopyKp(doc) && _openDocumentId != doc.Id", witness);
        Assert.Contains("ReferenceEquals(admission.Server, _serverConn) && ReferenceEquals(admission.Page, PageHost.Content)", witness);
        Assert.Contains("admission.Visit == _estimateOpenGeneration && admission.Selection == _treeSelectionVersion", witness);
        Assert.Contains("ScopedShellCursor?.IsCompletedContinuationOf(admission.Floor) == true", witness);
        Assert.Contains("admission.TargetCurrent() && DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc)", witness);
        var actual = source.Split("private async Task RunOwnedKpCopyAsync(", 2)[1].Split("internal bool CanOfferOwnedKpCopyUndo(", 2)[0];
        Assert.Contains("treeAdmission is null ? KpCopyCapabilityCurrent(doc)", actual);
        Assert.Contains("TreeKpCopyCurrent(doc, nonce, treeAdmission)", actual);
        Assert.Contains("SourceCurrent() && _objects.Any(o => ReferenceEquals(o, folder))", actual);
        Assert.Contains("SqlKpCopyCommand.CaptureAsync(connection, nonce, doc.ObjectId, doc.Id, floor", actual);
        Assert.Contains("!OriginalCurrent() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)", actual);
        Assert.Contains("ReferenceEquals(NavigationTree.SelectedItem, node)", prepare);
        Assert.Contains("CanOfferOwnedKpCopy(doc)", prepare[completed..run]);
        Assert.DoesNotContain("ExecutePrepared", prepare);
    }

    [Fact]
    public void IndependentOrdinaryTreeCopyKeepsTheExactMountedOwnerAndDoesNotNavigateAfterReceipt()
    {
        var source = AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        Assert.Contains("CanKeepIndependentEstimateForKpTrash(doc)",source);
        Assert.Contains("DocRow? RetainedOwner",source);
        var independent = source.Split("private bool IndependentCopyOwnerCurrent(", 2)[1]
            .Split("private DocumentFileRoute? CaptureKpCopyRoute(",2)[0];
        Assert.Contains("retained.ObjectId != target.ObjectId && retained.Id != target.Id",independent);
        Assert.Contains("ReferenceEquals(owner, PageHost.Content)",independent);
        Assert.Contains("IsCurrentEstimatePage(retained.Id, retained.ObjectId, owner)",independent);
        Assert.Contains("admission.Selection == _treeSelectionVersion",independent);
        Assert.Contains("owner.ScopedNonce == nonce",independent);
        Assert.Contains("owner.CanTransferDocument || owner.CanKeepMountedDuringIndependentKpTrash",independent);
        Assert.Contains("CaptureKpCopyRoute(connection, doc, nonce, treeAdmission)",source);
        Assert.Contains("retained.CanAdmitIndependentShellCopy(prepared)",source);
        var scope = AppResourceSource.ReadSource("EstimateView.IndependentDocumentOps.cs");
        Assert.Contains("CanRetainIndependentShellReceipt(burst)",scope);
        Assert.Contains("!input.Command.DomainScope.ConflictsWith(copy.DomainScope)",scope);
        var settle = source.Split("private async Task FinishOwnedKpCopyAsync(", 2)[1];
        Assert.True(settle.IndexOf("TryRetainIndependentKpCopyReceipt",StringComparison.Ordinal) <
            settle.IndexOf("PublishScopedObjectRows(fresh);",StringComparison.Ordinal));
        var after = settle.Split("PublishScopedObjectRows(fresh);", 2)[1];
        var retained = after.Split("if (retained is not null)", 2)[1].Split("// Rebuilding the tree", 2)[0];
        Assert.Contains("ShowKpCopyNotice",retained);
        Assert.Contains("return;",retained);
        Assert.DoesNotContain("OpenEstimate(",retained);
        Assert.DoesNotContain("ShowEmptyPage(",retained);
    }

    [Fact]
    public void ExactSourceAndVisitSurviveTheFormAndPublicationDoesNotReplayPendingCopy()
    {
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        var recovery=source.IndexOf("await FinishOwnedKpCopyAsync(previous",StringComparison.Ordinal);
        var capture=source.IndexOf("SqlKpCopyCommand.CaptureAsync(",StringComparison.Ordinal);
        var form=source.IndexOf("new ContractDialog(",StringComparison.Ordinal);
        var guard=source.IndexOf("value.CopyFrom != doc.Id",StringComparison.Ordinal);
        var write=source.IndexOf("_shellTrashOrder.Reserve()",StringComparison.Ordinal);
        Assert.True(recovery>=0 && recovery<capture && capture<form && form<guard && guard<write);
        Assert.Contains("basis.SourceId != doc.Id",source);
        Assert.Contains("copyFromId: doc.Id",source);
        Assert.Contains("dialog.KindCombo.IsEnabled = dialog.EmptyRadio.IsEnabled",source);
        Assert.Contains("allowExcelImport: false",source);
        Assert.Contains("ReferenceEquals(PageHost.Content, origin.Page)",source);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(",source);
        var confirm=source.IndexOf("SqlWriteReceipt.RequireConfirmed",StringComparison.Ordinal);
        var response=source.IndexOf("ReadConfirmedAsync(",StringComparison.Ordinal);
        var publish=source.IndexOf("PublishScopedObjectRows(",StringComparison.Ordinal);
        var open=source.IndexOf("OpenEstimate(target.Id);",StringComparison.Ordinal);
        Assert.True(confirm>=0 && confirm<response && response<publish && publish<open);
        Assert.Contains("read.Id == origin.Source.Id",source);
        Assert.Contains("Closing += GuardOwnedKpCopyClose",source);
        var refresh=AppResourceSource.ReadSource("MainWindow.Navigation.cs")
            .Split("private async void RefreshWorkspaceNavigation()",2)[1];
        var pending=refresh.IndexOf("await RecoverOwnedKpCopyAsync()",StringComparison.Ordinal);
        var refreshRead=refresh.IndexOf("Workspace.ReadOwnedNavigationAsync(",StringComparison.Ordinal);
        Assert.True(pending>=0 && pending<refreshRead);
    }

    [Fact]
    public void ExplicitClickExplainsFailureButF5DoesNotRaiseAnotherModal()
    {
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        Assert.Contains("if (showDialog) MessageBox.Show(this, message",source);
        Assert.Contains("ReportOwnedKpCopyFailure(ex, showDialog: true)",source);
        Assert.Contains("ReportOwnedKpCopyFailure(ex, showDialog: false)",source);
        Assert.Contains("Нажмите F5 для сверки без повторной записи.",source);
    }


    [Fact]
    public void F5DoesNotRevealTheCopyWhileTheDocumentsWorkspaceIsHidden()
    {
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        var gate=source.Split("private bool KpCopyViewCurrent(",2)[1]
            .Split("private void GuardOwnedKpCopyClose(",2)[0];
        Assert.Contains("DocumentsWorkspaceSurface.IsVisible",gate);
        var finish=source.Split("private async Task FinishOwnedKpCopyAsync(",2)[1];
        var sections=finish.Split("PublishScopedObjectRows(fresh);",2);
        Assert.Contains("!KpCopyViewCurrent(origin, origin.Generation)",sections[0]);
        Assert.Contains("KpCopyViewCurrent(origin, origin.Generation + 1)",sections[1]);
    }

    [Fact]
    public void OwnUndoIsExplicitAndCanOnlyUseThePublishedCopyReceipt()
    {
        var shell=AppResourceSource.ReadSource("MainWindow.xaml.cs");
        Assert.Contains("ValidDocumentTarget() && CanOfferOwnedKpCopyUndo(doc)",shell);
        Assert.Contains("RunOwnedKpCopyUndoAsync(doc)",shell);
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        Assert.Contains("_kpCopyUndo = own;",source);
        Assert.Contains("new OwnKpCopyUndo(origin, target.Id, pending.Command, result,",source);
        Assert.Contains("own.TargetId == doc.Id",source);
        Assert.Contains("MessageBoxResult.No",source);
        Assert.Contains("own.Command.PrepareOwnUndoAsync(",source);
        Assert.Contains("own.Receipt, Guid.NewGuid(), displayed, doc.Id",source);
    }

    [Fact]
    public void OpenEstimateOffersTheSameOwnCopyUndoOnlyWhileItsMenuOwnerIsCurrent()
    {
        var editor = AppResourceSource.ReadSource("EstimateView.DocumentActions.cs");
        Assert.Contains("bool UndoCopyCurrent()", editor);
        var undo = editor.Split("bool UndoCopyCurrent()", 2)[1]
            .Split("Add(\"Создать КП из остатка…\"", 2)[0];
        Assert.Contains("kp && copyUndoNonce is not null && copyUndoNonce == _scopedReadNonce", undo);
        Assert.Contains("copyUndoVisit == _scopedEstimateVisit && Settled() && main.CanOfferOwnedKpCopyUndo(document)", undo);
        Assert.Contains("if (UndoCopyCurrent())", undo);
        Assert.Contains("Add(\"Отменить создание этой копии КП…\"", undo);
        Assert.Contains("main.RunOwnedKpCopyUndoAsync(document), \"Undo\", UndoCopyCurrent", undo);
        Assert.DoesNotContain("DeleteContract_Click", undo);
        Assert.Contains("if (!item.IsEnabled || !allowed())", editor);
    }

    [Fact]
    public void PendingOwnUndoCannotReopenTheTargetOrResubmitOnF5()
    {
        var shell=AppResourceSource.ReadSource("MainWindow.SqlServer.cs");
        Assert.Contains("KpCopyUndoAffects(restored.Id)",shell);
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        var settle=source.Split("private async Task FinishOwnedKpCopyAsync(",2)[1];
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(",settle);
        var reconcile=settle.IndexOf("ReconcileOwnedSchema32(",StringComparison.Ordinal);
        var guard=settle.IndexOf("if (!KpCopyShellCurrent(origin)) throw new SqlWriteDependencyException(\"Подключение копии КП изменилось после сверки.\")",reconcile,StringComparison.Ordinal);
        var nonApp=settle.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(session, intent, result, journalOnly: true)",reconcile,StringComparison.Ordinal);
        Assert.True(reconcile>=0 && guard>reconcile && nonApp>guard);
        Assert.Contains("var session=pending.Session;",settle);
        Assert.Contains("session!=pending.Command.Intent.ClientSessionId",settle);
        Assert.Contains("FinishOwnedKpCopyUndoAsync",settle);
        Assert.DoesNotContain("ExecutePrepared(",settle);
        Assert.Contains("Workspace.ReadDocumentMetadata(conn, id, ct, tx) is not null",settle);
        Assert.Contains("!KpCopyViewCurrent(origin, origin.Generation)",settle);
    }

    [Fact]
    public void OwnUndoKeepsTheEditorOnDefiniteRejectionButDetachesOnUnknownAfterAdmission()
    {
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        var submit=source.Split("private async Task SubmitOwnedKpCopyAsync(",2)[1]
            .Split("private PendingKpCopy SuspendOwnedUndoTarget(",2)[0];
        var rejected=submit.IndexOf("if (!ack.RequiresScopedReconciliation",StringComparison.Ordinal);
        var suspend=submit.IndexOf("pending = SuspendOwnedUndoTarget(pending);",StringComparison.Ordinal);
        Assert.True(rejected>=0 && suspend>rejected);
        Assert.Contains("if (ticket?.HasQueueAdmission != true) _kpCopyPending = null;",submit[..rejected]);
        Assert.Contains("else SuspendOwnedUndoTarget(pending);",submit[..rejected]);
        Assert.DoesNotContain("ShowEmptyPage()",submit);
        var suspendBody=source.Split("private PendingKpCopy SuspendOwnedUndoTarget(",2)[1]
            .Split("private async Task RecoverOwnedKpCopyAsync(",2)[0];
        Assert.Contains("ReferenceEquals(PageHost.Content, origin.Page)",suspendBody);
        Assert.Contains("_estimateOpenGeneration == origin.Route.NavigationGeneration",suspendBody);
    }

    [Fact]
    public void ConfirmedCopyPublishesBeforeOptionalUndoSchemaCheck()
    {
        var core=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db","SqlKpCopyCommand.cs"));
        var confirmed=core.Split("internal Task<PublishedCopy> ReadConfirmedAsync(",2)[1]
            .Split("// Native stage_no",2)[0];
        Assert.Contains("SqlWriteReceipt.RequireConfirmed",confirmed);
        Assert.Contains("SqlKpCopyReceiptMap.ReadStored",confirmed);
        Assert.Contains("HasExpectedTarget",confirmed);
        Assert.Contains("Workspace.ReadScopedObjectNavigation",confirmed);
        Assert.DoesNotContain("IsSnapshotSchemaEligible",confirmed);
        var undoCore=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db","SqlKpCopyCommand.OwnUndo.cs"));
        var eligibilityCore=undoCore.Split("internal Task<bool> ReadUndoSchemaEligibilityAsync(",2)[1]
            .Split("internal Task<SqlKpCopyCommand> PrepareOwnUndoAsync(",2)[0];
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(owner, Intent, result)",eligibilityCore);
        Assert.Contains("confirmed.IsCompletedContinuationOf(basis.Cursor)",eligibilityCore);
        Assert.Contains("RunOwnedSchema32Async(connection, FixtureNonce",eligibilityCore);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, confirmed)",eligibilityCore);
        Assert.Contains("SqlKpCopyUndoSql.IsSnapshotSchemaEligible(conn, tx, ct)",eligibilityCore);
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        var settle=source.Split("private async Task FinishOwnedKpCopyAsync(",2)[1]
            .Split("private async Task FinishOwnedKpCopyUndoAsync(",2)[0];
        var publish=settle.IndexOf("PublishScopedObjectRows(fresh);",StringComparison.Ordinal);
        var open=settle.IndexOf("OpenEstimate(target.Id);",StringComparison.Ordinal);
        var independentEligibility=settle.IndexOf("ReadOwnedKpCopyUndoEligibilityAsync(",StringComparison.Ordinal);
        var independentHistory=settle.IndexOf("_kpCopyUndo = own;",StringComparison.Ordinal);
        var eligibility=settle.IndexOf("ReadOwnedKpCopyUndoEligibilityAsync(",open,StringComparison.Ordinal);
        var history=settle.IndexOf("_kpCopyUndo = own;",open,StringComparison.Ordinal);
        Assert.True(publish>=0 && independentEligibility>publish && independentHistory>independentEligibility && open>independentHistory && eligibility>open && history>eligibility);
        Assert.Contains("return;",settle[independentHistory..open]);
        Assert.DoesNotContain("await ReadOwnedKpCopyUndoEligibilityAsync",settle);
        Assert.Contains("_ = ObserveOwnedKpCopyUndoEligibilityAsync(own);",settle);
        var observer=source.Split("private async Task ObserveOwnedKpCopyUndoEligibilityAsync(",2)[1]
            .Split("private async Task FinishOwnedKpCopyUndoAsync(",2)[0];
        Assert.Contains("await own.SchemaEligible != false",observer);
        Assert.Contains("ReferenceEquals(_kpCopyUndo, own)",observer);
        Assert.Contains("_kpCopyUndo = null;",observer);
        Assert.DoesNotContain("_kpCopyUndo = own;",observer);
    }

    [Fact]
    public void PendingOwnUndoRemainsActionableButCannotSubmitBeforeEligibilityAndCurrentOwner()
    {
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        var gate=source.Split("internal bool CanOfferOwnedKpCopyUndo(",2)[1].Split("private bool KpCopyUndoAffects(",2)[0];
        Assert.Contains("!own.SchemaEligible.IsCompletedSuccessfully || own.SchemaEligible.Result != false",gate);
        var action=source.Split("internal async Task RunOwnedKpCopyUndoAsync(",2)[1]
            .Split("private async Task SubmitOwnedKpCopyAsync(",2)[0];
        var wait=action.IndexOf("await own.SchemaEligible",StringComparison.Ordinal);
        var confirm=action.IndexOf("MessageBox.Show(this",StringComparison.Ordinal);
        var prepare=action.IndexOf("own.Command.PrepareOwnUndoAsync(",StringComparison.Ordinal);
        var disable=action.IndexOf("RootLayout.IsEnabled = false",StringComparison.Ordinal);
        Assert.True(wait>=0 && wait<confirm && confirm<prepare && prepare<disable);
        Assert.Contains("var eligible = await own.SchemaEligible;",action);
        Assert.Contains("if (!OriginalCurrent()) return;",action[wait..confirm]);
        Assert.Contains("if (eligible is null)",action[wait..confirm]);
        Assert.Contains("ReadOwnedKpCopyUndoEligibilityAsync(",action[wait..confirm]);
        Assert.Contains("eligible != true",action[wait..confirm]);
        Assert.Contains("ReferenceEquals(own, _kpCopyUndo)",action);
        var probe=source.Split("private async Task<bool?> ReadOwnedKpCopyUndoEligibilityAsync(",2)[1]
            .Split("private async Task ObserveOwnedKpCopyUndoEligibilityAsync(",2)[0];
        Assert.Contains("catch (Exception ex)",probe);
        Assert.Contains("return null;",probe);
    }

}
