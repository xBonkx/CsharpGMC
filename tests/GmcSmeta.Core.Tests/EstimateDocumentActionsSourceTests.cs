namespace GmcSmeta.Core.Tests;

public sealed class EstimateDocumentActionsSourceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullNativeCompanyKpSkipsOnlyImpossiblePlainArticleRead(bool transportNote)
    {
        var plain = GmcSmeta.Core.Db.SqlTotalsArticleOriginal.ReadSql(true, transportNote);
        var extended = GmcSmeta.Core.Db.SqlTotalsArticleOriginal.ReadSql(true, transportNote, stageGroup: true);
        Assert.Contains("c.company_id IS NULL", plain);
        Assert.DoesNotContain("c.company_id IS NULL", extended);
        Assert.Contains("AGR10-expand-1", plain);
        Assert.Contains("AGR10-expand-1", extended);

        var scoped = Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("bool freshCompanyArticleOwner = false;", scoped);
        var fullRead = scoped.Split("(document, metadata) = EstimateReader.ReadSqlDocumentAsync", 2)[1]
            .Split("metadata ??= Workspace.ReadDocumentMetadata", 2)[0];
        Assert.Contains("withMetadata: true", fullRead);
        Assert.Contains("freshCompanyArticleOwner = metadata is { Kind: \"kp\", CompanyId: > 0 }", fullRead);
        Assert.Contains("metadata.Id == _contractId && document.ContractId == _contractId;", fullRead);
        Assert.Contains("stageGroupHint: metadata.IsStage || document.MoneyFromStages || freshCompanyArticleOwner,", scoped);
        Assert.Contains("smrOwnerHint: document.SmrMode == \"systems\"", scoped);
    }

    [Fact]
    public void PendingDocumentActionsKeepTheirVisitAndRequireExplicitResolution()
    {
        var menu = Source("EstimateView.DocumentActions.cs");
        Assert.Contains("reportVersion == DocumentSwitchRecoveryVersion && CanOfferDocumentSwitchRecovery", menu);
        Assert.Contains("ShowCellRecoveryReport(main)", menu);
        Assert.DoesNotContain("Acknowledge(", menu);
        Assert.Contains("ReferenceEquals(rows, EstimateGrid.ItemsSource) && EstimateGrid.CurrentCell.Equals(cell)", menu);
        Assert.Contains("GridEditInteraction.TryCommitEditor(EstimateGrid)", menu);
        Assert.Contains("!ReferenceEquals(_documentActionsMenu, menu) || !SameVisit()", menu);
        Assert.Contains("menu.Closed += (_, _) => pending.Stop()", menu);
        Assert.Contains("foreach (var update in refresh) update()", menu);
        Assert.Contains("if (!item.IsEnabled || !allowed())", menu);
    }

    [Fact]
    public void OrdinaryStageDeleteUsesOnlyTheExistingConfirmedTrashAndRestoreRoute()
    {
        var menu = Source("EstimateView.InlineStages.cs");
        Assert.Contains("? CanDeleteScopedInlineStage(snapshot, stage) : Writable()", menu);
        Assert.Contains("await InvokeScopedStageActionAsync(stage, action, snapshot)", menu);
        var stages = Source("EstimateView.ScopedStages.cs");
        var gate = stages.Split("private bool ScopedStageDeletionContextCurrent", 2)[1]
            .Split("private Func<bool> CaptureScopedStageOwner", 2)[0];
        Assert.Contains("SqlStageDeleteCommand.FixtureKind", gate);
        Assert.Contains("SqlStageRestoreCommand.FixtureKind", gate);
        Assert.Contains("!stage.Locked && snapshot.Stages.Any(item => ReferenceEquals(stage, item))", gate);
        Assert.Contains("stage.Id is > 0 and <= int.MaxValue && stage.StageSum is null", gate);
        Assert.Contains("ScopedStageReady(snapshot, forDeletion: true)", gate);
        var remove = stages.Split("else if (action == \"delete\")", 2)[1]
            .Split("else if (action is ", 2)[0];
        var capture = remove.IndexOf("CaptureOwnedSchema32Async", StringComparison.Ordinal);
        var confirm = remove.IndexOf("ConfirmStageCommand", StringComparison.Ordinal);
        var submit = remove.IndexOf("ownerBeforeAdmission", StringComparison.Ordinal);
        Assert.True(capture >= 0 && capture < confirm && confirm < submit);
        Assert.Contains("CaptureScopedStageOwner(null, nonce, forOwnSubmission: true)", remove);
        Assert.Contains("ScopedStageReady(stages, forDeletion: true)", stages);
        Assert.Contains("!MatchesScopedStageMembers(snapshot, original.Context.Group)", stages);
    }

    [Fact]
    public void OrdinaryInlineStageUsesTheExistingCreationWriterOnlyAfterAdmission()
    {
        Assert.Contains(GmcSmeta.Core.Db.SqlStageCreationCommand.FixtureKind,
            GmcSmeta.Core.Db.SqlWriteProtocolAdmission.RuntimeInstallKinds);
        var buttons = Source("EstimateView.InlineStages.Commands.cs");
        Assert.Contains("? CanCreateScopedInlineStage(data) : BulkStageAllowed", buttons);
        Assert.Contains("InlineRestButton.IsEnabled = BulkStageAllowed;", buttons);
        var stages = Source("EstimateView.ScopedStages.cs");
        var gate = stages.Split("private bool ScopedStageCreationContextCurrent(", 2)[1]
            .Split("private Func<bool> CaptureScopedStageOwner", 2)[0];
        Assert.Contains("snapshot.FullMutationProblem is null && !_stageReadbackRequired", gate);
        Assert.Contains("SqlStageCreationCommand.FixtureKind", gate);
        Assert.DoesNotContain("GmcSmetaPilot_", gate);
        var creation = stages.Split("private async Task CreateScopedStageAsync(", 2)[1]
            .Split("private bool CanStartScopedChildStageRename", 2)[0];
        Assert.Contains("MatchesScopedStageMembers(snapshot, original)", creation);
        Assert.Contains("ReferenceEquals(document, _doc)", creation);
        Assert.Contains("ReferenceEquals(snapshot, _inlineStagesData)", creation);
        Assert.Contains("CaptureScopedStageOwner(null, nonce, forOwnSubmission: true)", creation);
        Assert.Contains("ownerBeforeAdmission: BeforeAdmission", creation);
        Assert.Contains("creation.ReadCreatedId(conn, tx, fullId, pending.Intent.OperationId, token)", stages);

        var submit = Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("prepared.Adapter is (SqlPositionOrderCommand or SqlStageCreationCommand or SqlStageDeleteCommand) && ownerBeforeAdmission is not null", submit);
        Assert.Contains("displayAccepted = () => { RequireStageReadback(); begin?.Invoke(); };", submit);
        Assert.True(submit.IndexOf("completion = queue.EnqueueScoped(prepared, reservation);", StringComparison.Ordinal) <
            submit.IndexOf("try { displayAccepted?.Invoke(); }", StringComparison.Ordinal));
    }

    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void ScopedSectionRenamePreservesAcceptedInputWhenOwnerChangesBeforeFifo()
    {
        var structure = Source("EstimateView.ScopedStructure.cs");
        var rename = structure[structure.IndexOf("private async Task RenameScopedSectionAsync()", StringComparison.Ordinal)..
            structure.IndexOf("// Keep this kind-specific gate", StringComparison.Ordinal)];
        var accepted = rename.IndexOf("prompt.ShowDialog() != true", StringComparison.Ordinal);
        var revalidate = rename.IndexOf("if (!ScopedSectionContextCurrent(context, reorder: false))", accepted, StringComparison.Ordinal);
        var prepare = rename.IndexOf("SqlSectionRenameCommand.CreateOwnedSchema32", StringComparison.Ordinal);
        Assert.True(accepted < revalidate && revalidate < prepare);
        var rejected = rename[revalidate..prepare];
        Assert.Contains("_cellRecovery.BeginContract(context.Snapshot.ContractId", rejected);
        Assert.Contains("prompt.RawValue, caption", rejected);
        Assert.Contains("unknownCommit: false", rejected);
        Assert.Contains("AttachSaveCloseGuard();", rejected);
        Assert.Contains("ScheduleCellRecoveryReport();", rejected);
        Assert.Contains("return;", rejected);
        Assert.DoesNotContain("SubmitScopedEstimateAsync", rejected);
        Assert.Equal(1, rename.Split("await SubmitScopedEstimateAsync").Length - 1);
    }

    [Fact]
    public void RestCopyMenuSharesTheOwnedHandlerGateAndBindsTheDisplayedParent()
    {
        var menu = Source("EstimateView.DocumentActions.cs").Split("Add(\"Создать КП из остатка…\",", 2)[1]
            .Split("Add(", 2)[0];
        Assert.Contains("_scopedReadNonce is null ? Settled() && main.CanCopyStageRest", menu);
        Assert.Contains(": Current() && CanTransferDocument && main.CanOfferOwnedKpCopy(document)", menu);
        Assert.Contains("main.OwnedKpCopyUnavailableReason(document)", menu);
        var shell = Source("MainWindow.KpCopy.cs");
        Assert.Contains("!OrdinaryCopyKp(doc) && !SqlKpCopyCommand.IsRemainderSource(doc) && !SqlKpCopyCommand.IsRegularStageSource(doc)", shell);
        Assert.Contains("expectedFullId: doc.StageOf, regularStage: SqlKpCopyCommand.IsRegularStageSource(doc)", shell);
        Assert.Contains("kp || _scopedReadNonce is not null && SqlKpCopyCommand.IsRegularStageSource(document)",Source("EstimateView.DocumentActions.cs"));
        Assert.Contains("CanOfferOwnedKpCopy(DocRow doc) => OwnedKpCopyUnavailableReason(doc) is null", shell);
    }

    [Fact]
    public void NativeMenuCapturesSnapshotAndChecksEveryCommandAgain()
    {
        var menu = Source("EstimateView.DocumentActions.cs");
        Assert.Contains("new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom }", menu);
        Assert.Contains("ReferenceEquals(snapshot, _estimate) && revision == _serverRevision", menu);
        Assert.Contains("main.IsCurrentEstimatePage(_contractId, _objectId, this)", menu);
        Assert.Contains("if (!item.IsEnabled || !allowed())", menu);
        Assert.Contains("menu.IsOpen = false;\n                handler(s, args);", menu.Replace("\r\n", "\n"));
        Assert.DoesNotContain("bool SelectionCurrent()", menu);
        Assert.DoesNotContain("ExtraActionsExpander", Source("EstimateView.xaml"));
    }

    [Fact]
    public void ScopedDocumentDeletionExplainsUnavailableTrashTransferAndCannotFallBack()
    {
        var menu = Source("EstimateView.DocumentActions.cs");
        var entry = menu[menu.IndexOf("Add(\"Удалить документ…", StringComparison.Ordinal)..];
        Assert.Contains("_scopedReadNonce is null && ordinary && Write(false)", entry);
        Assert.Contains("disabledReason: _scopedReadNonce is null ? null : () => MainWindow.ScopedDocumentDeleteUnavailable", entry);
        Assert.Contains("ToolTipService.SetShowOnDisabled(item, true)", menu);
        var tree = Source("MainWindow.xaml.cs");
        var delete = tree.IndexOf("DeleteSqlServerContractFlow(doc));", StringComparison.Ordinal);
        Assert.True(delete >= 0);
        var deleteStart = tree.LastIndexOf("var delete = ContextMenuIcons.Create(", delete, StringComparison.Ordinal);
        var deleteEnd = tree.IndexOf("menu.Items.Add(delete);",delete,StringComparison.Ordinal);
        Assert.True(deleteStart >= 0 && deleteEnd > delete);
        var deleteMenu=tree[deleteStart..deleteEnd];
        Assert.Contains("ScopedShellNonce is null && activeWrite", deleteMenu);
        Assert.Contains("delete.ToolTip = LocalRefusal() ?? ScopedDocumentDeleteUnavailable", deleteMenu);
        Assert.Contains("if (menuNonce is null) delete.Click += (_, _) => RunDocumentWrite(() => DeleteSqlServerContractFlow(doc));",deleteMenu);
        Assert.Contains("BindOwnedEmptyDopTrash(menu, delete, doc, ValidDocumentTarget);",deleteMenu);

        var deletion = Source("MainWindow.Deletion.cs");
        var flow = deletion[deletion.IndexOf("private async void DeleteSqlServerContractFlow", StringComparison.Ordinal)..];
        var guard = flow.IndexOf("if (ScopedShellNonce is not null)", StringComparison.Ordinal);
        var read = flow.IndexOf("SqlServerWorkspace.PrepareContractDeleteWithDiscard", StringComparison.Ordinal);
        Assert.True(guard >= 0 && read > guard);
        Assert.Contains("StatusText.Text = ScopedDocumentDeleteUnavailable", flow[guard..read]);
        Assert.Contains("return;", flow[guard..read]);
    }

    [Fact]
    public void NormalKpTrashHasTaskLocalVisibleProgressAndFixedRefusalDiagnostics()
    {
        var markup=Source("MainWindow.xaml");
        // Preserve the deliberately collapsed global diagnostic status;
        // the transaction alone temporarily shows its own dismissible notice.
        Assert.Contains("<Grid Visibility=\"Collapsed\">\n            <TextBlock x:Name=\"StatusText\"/>",markup.ReplaceLineEndings("\n"));
        Assert.Contains("x:Name=\"KpTrashNotice\" DockPanel.Dock=\"Bottom\" Visibility=\"Collapsed\"",markup);
        Assert.Contains("x:Name=\"KpTrashNoticeProgress\"",markup);
        Assert.Contains("x:Name=\"KpTrashNoticeText\"",markup);
        Assert.Contains("Click=\"DismissKpTrashNotice_Click\"",markup);
        var flow=Source("MainWindow.EmptyKpTrash.cs");
        Assert.Contains("KpTrashNoticeText.Text=message;",flow);
        Assert.Contains("KpTrashNotice.Visibility=Visibility.Visible;",flow);
        Assert.Contains("KpTrashNoticeProgress.Visibility=readingOrWriting?Visibility.Visible:Visibility.Collapsed;",flow);
        Assert.Contains("if(!_emptyKpTrashBusy && _kpTrashProgress is null)KpTrashNotice.Visibility=Visibility.Collapsed;",flow);
        var menu=flow[flow.IndexOf("internal void AddKpTrashToMenu",StringComparison.Ordinal)..
            flow.IndexOf("internal static bool IsKpTrashCandidate",StringComparison.Ordinal)];
        Assert.Contains("var refusal=KpTrashLocalRefusal(doc);",menu);
        Assert.Contains("item.IsEnabled=refusal is null;",menu);
        Assert.Contains("ToolTipService.SetShowOnDisabled(item,true);",menu);
        Assert.DoesNotContain("CaptureEmptyTrashAsync",menu);
        Assert.Contains("live_ui_kp_trash_target_refused",menu);
        var run=flow[flow.IndexOf("private async Task RunOwnedEmptyTrashAsync",StringComparison.Ordinal)..
            flow.IndexOf("private void InstallEmptyKpTrashCloseGuard",StringComparison.Ordinal)];
        var visible=run.IndexOf("live_ui_kp_trash_capture_begin",StringComparison.Ordinal);
        var capture=run.IndexOf("await CaptureEmptyTrashAsync",StringComparison.Ordinal);
        var page=run.IndexOf("() => { if (_openDocumentId==doc.Id) ShowEmptyPage(); }",StringComparison.Ordinal);
        var submit=run.IndexOf("private async Task SubmitForwardTrashAsync",StringComparison.Ordinal);
        var callback=run.IndexOf("if (ticket.HasQueueAdmission) onAdmission?.Invoke();",StringComparison.Ordinal);
        var progress=run.IndexOf("live_ui_kp_trash_queue_admitted",StringComparison.Ordinal);
        var ack=run.IndexOf("ack = await completion;",StringComparison.Ordinal);
        Assert.True(visible>=0&&capture>visible&&page>capture&&submit>page&&callback>submit&&progress>callback&&ack>progress);
        var common=run[submit..];
        Assert.Contains("bool kp=command.Adapter is TrashCommand;",common);
        Assert.Contains("if(kp && ticket.HasQueueAdmission)",common);
        Assert.Contains("if(!dop)",run);
        Assert.Contains("live_ui_kp_trash_confirmation_cancel",run);
        Assert.Contains("live_ui_kp_trash_confirmation_details_cancel",run);
        Assert.Contains("ReportEmptyKpTrashFailure(ex,kp:!dop)",run);
        Assert.Contains("if(!dop)ClearUnsettledKpTrashNotice();",run);
        var recovery=flow[flow.IndexOf("private async Task RecoverEmptyKpTrashAsync",StringComparison.Ordinal)..
            flow.IndexOf("private void ReportEmptyKpTrashFailure",StringComparison.Ordinal)];
        Assert.Contains("if(kp)ClearUnsettledKpTrashNotice();",recovery);
        var cleanup=flow[flow.IndexOf("private void ClearUnsettledKpTrashNotice",StringComparison.Ordinal)..
            flow.IndexOf("private void ReportKpTrashLocalRefusal",StringComparison.Ordinal)];
        Assert.Contains("if(_kpTrashProgress is null)return;",cleanup);
        Assert.Contains("KpTrashNoticeProgress.Visibility=Visibility.Collapsed;",cleanup);
        Assert.Contains("KpTrashNoticeDismiss.Visibility=Visibility.Visible;",cleanup);
        Assert.Contains("KpTrashNotice.Visibility=Visibility.Collapsed;",cleanup);
        Assert.DoesNotContain("_emptyKpTrashPending",cleanup);
        Assert.DoesNotContain("StatusText.Text",cleanup);
        var close=flow[flow.IndexOf("private void InstallEmptyKpTrashCloseGuard",StringComparison.Ordinal)..
            flow.IndexOf("private async Task RecoverEmptyKpTrashAsync",StringComparison.Ordinal)];
        Assert.Contains("if(_kpTrashProgress is not null)ShowKpTrashBusyOnRefresh(closing:true);",close);
        Assert.Contains("else if(_emptyKpTrashPending?.Command.Adapter is TrashCommand)ShowKpTrashNotice(message);",close);
        Assert.Contains("else StatusText.Text=message;",close);
        Assert.Contains("if(kp)ShowKpTrashNotice(message);",flow);
        Assert.Contains("if (_emptyKpTrashBusy) { ShowKpTrashBusyOnRefresh(); return; }",Source("MainWindow.Navigation.cs"));
        var refresh=flow[flow.IndexOf("private void ShowKpTrashBusyOnRefresh",StringComparison.Ordinal)..
            flow.IndexOf("private void ReportKpTrashLocalRefusal",StringComparison.Ordinal)];
        Assert.DoesNotContain("ExecutePrepared",refresh);
        Assert.DoesNotContain("EnqueueScoped",refresh);
        var core=Source("../GmcSmeta.Core/Db/SqlServerWorkspace.EmptyKpTrash.cs");
        var native=core[core.IndexOf("internal static Task<Original> CaptureOfferedAsync",StringComparison.Ordinal)..
            core.IndexOf("private static (Original Original",StringComparison.Ordinal)];
        var cp=native.IndexOf("capture_checkpoint_refused",StringComparison.Ordinal);
        var restore=native.IndexOf("capture_restore_kind_refused",StringComparison.Ordinal);
        var generated=native.IndexOf("capture_generated_slot_refused",StringComparison.Ordinal);
        var shape=native.IndexOf("capture_shape_kind",StringComparison.Ordinal);
        var populated=native.IndexOf("capture_populated_kind_refused",StringComparison.Ordinal);
        var command=native.IndexOf("return Capture(conn,tx,checkpoint.Cursor",StringComparison.Ordinal);
        Assert.True(cp>=0&&restore>cp&&generated>restore&&shape>generated&&populated>shape&&command>populated);
        Assert.Contains("capture_empty_kind_refused",native);
        Assert.Contains("capture_procurement_kind_refused",native);
        Assert.Contains("capture_legacy_area_kind_refused",native);
    }

    [Fact]
    public void ScopedEmptyKpTrashChecksStoredCapabilityAndNeverReplaysAnUncertainWrite()
    {
        var menu = Source("EstimateView.DocumentActions.cs");
        Assert.Contains("AddKpTrashToMenu(menu, document", menu);
        Assert.Contains("Current, () => ReferenceEquals(_documentActionsMenu, menu)", menu);
        var tree = Source("MainWindow.xaml.cs");
        Assert.Contains("AddKpTrashToMenu(menu, doc, doc.Positions > 0, ValidDocumentTarget)", tree);
        Assert.Contains("AddKpTrashToMenu(menu, target, target.Positions > 0, Current)", tree);
        Assert.Contains("Equals(button.Tag, id) && mode == CurrentMode && CardDocumentCurrent(target)", tree);
        Assert.Contains("RecoverEmptyKpTrashAsync()", Source("MainWindow.Navigation.cs"));
        var flow = Source("MainWindow.EmptyKpTrash.cs");
        // KP now captures the exact native basis only after a click. No SQL or
        // write preparation merely for opening any of its three menus.
        var offer = flow[flow.IndexOf("internal void AddKpTrashToMenu",StringComparison.Ordinal)..
            flow.IndexOf("internal static bool IsKpTrashCandidate",StringComparison.Ordinal)];
        Assert.DoesNotContain("CaptureEmptyTrashAsync",offer);
        Assert.DoesNotContain("EnableProbedEmptyTrashAsync",offer);
        Assert.DoesNotContain("SqlWriteExecutor",offer);
        Assert.Contains("current() && (!menu.IsOpen || ownsMenu?.Invoke()!=false)",offer);
        foreach(var fence in new[]{"ReferenceEquals(page,PageHost.Content)","ReferenceEquals(server,_serverConn)",
            "connection==_sqlConnectionString","nonce==ScopedShellNonce","mode==CurrentMode","visit==_estimateOpenGeneration",
            "generation==_navigationDataGeneration","ScopedShellCursor?.IsCompletedContinuationOf(shown)==true"})
            Assert.Contains(fence,offer);
        var click = offer.IndexOf("if(TargetCurrent())",StringComparison.Ordinal);
        var close = offer.IndexOf("menu.IsOpen=false;",StringComparison.Ordinal);
        var recheck = offer.IndexOf("if(TargetCurrent())",close,StringComparison.Ordinal);
        var enter = offer.IndexOf("await RunOwnedEmptyTrashAsync(doc,dop:false);",StringComparison.Ordinal);
        Assert.True(click>=0&&click<close&&close<recheck&&recheck<enter);
        Assert.Single(offer.Split("RunOwnedEmptyTrashAsync(",StringSplitOptions.None).Skip(1));
        Assert.Contains("ReportKpTrashLocalRefusal(KpTrashLocalRefusal(doc)",offer[enter..]);
        var local = flow[flow.IndexOf("private string? KpTrashLocalRefusal",StringComparison.Ordinal)..
            flow.IndexOf("private void ReportKpTrashLocalRefusal",StringComparison.Ordinal)];
        foreach(var fence in new[]{"if(_startupClosed)","if(_emptyKpTrashPending is not null)","if(_emptyKpTrashBusy)",
            "if(!SqlRuntimeAdmission.Active || !TrashCommand.ClientCanPrepare)","ScopedShellNonce is null || _serverConn is null || _sqlConnectionString is null",
            "ScopedShellCursor is not {IsPartial:false}","CurrentMode!=NavigationMode.Kp","!DocumentLocallyCurrent(doc)","if(doc.Locked)",
            "if(doc.IsKpArchived)","!IsKpTrashCandidate(doc)","!_objects.Any(o=>o.Id==doc.ObjectId && !o.Archived)","CanStartDocumentMutation(doc)"})
            Assert.Contains(fence,local);
        Assert.Contains("CanOfferOwnedEmptyKpTrash(DocRow doc) => KpTrashLocalRefusal(doc) is null",flow);
        Assert.Contains("await TrashCommand.CaptureOfferedAsync(",flow);
        Assert.Contains("ProcurementCount: basis.ProcurementCount",flow);
        Assert.Contains("if (command.ProcurementCount > 0) contents.Add",flow);
        // The shared paired DS menu still requires its precise once-only review.
        // It must never be treated as an ordinary unreviewed KP click.
        Assert.Contains("var review = item.Tag as EmptyTrashMenuReview;",flow);
        Assert.Contains("item.Tag = null;",flow);
        Assert.Contains("item.IsEnabled = false; // one shot",flow);
        Assert.Contains("review.Dop == dop && review.Current(this, doc)",flow);
        Assert.Contains("return RunOwnedEmptyTrashAsync(doc, dop, review: review);",flow);
        Assert.Contains("ReferenceEquals(Command.Intent, trash.Intent) && Command.Intent.Kind == trash.Kind",flow);
        Assert.Contains("Command.Sections == trash.Basis.Sections && Command.Positions == trash.Basis.Positions",flow);
        Assert.Contains("Command.ProcurementCount == trash.Basis.ProcurementCount",flow);
        Assert.Contains("Command.HasLegacyArea == trash.Basis.HasLegacyArea",flow);
        var run = flow[flow.IndexOf("private async Task RunOwnedEmptyTrashAsync",StringComparison.Ordinal)..
            flow.IndexOf("private void InstallEmptyKpTrashCloseGuard",StringComparison.Ordinal)];
        Assert.Contains("!(dop ? CanOfferOwnedEmptyDopTrash(doc) : CanOfferOwnedEmptyKpTrash(doc))",run);
        Assert.Contains("!CanStartDocumentMutation(doc) ||",run);
        Assert.Contains("(!CanLeaveScopedEstimate() && (dop || !CanKeepIndependentEstimateForKpTrash(doc)))",run);
        var independent = flow.Split("private bool CanKeepIndependentEstimateForKpTrash(",2)[1]
            .Split("private async Task RunOwnedEmptyTrashAsync",2)[0];
        Assert.Contains("IsKpTrashCandidate(target)",independent);
        Assert.Contains("open != target.Id",independent);
        Assert.Contains("current.ObjectId != target.ObjectId",independent);
        Assert.Contains("owner.MatchesDocumentIdentity(current) && IsCurrentEstimatePage(open, current.ObjectId, owner)",independent);
        Assert.Contains("owner.ScopedNonce == ScopedShellNonce && owner.CanKeepMountedDuringIndependentKpTrash",independent);
        var owner=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var allow=owner.Split("internal bool CanKeepMountedDuringIndependentKpTrash",2)[1]
            .Split("internal bool CanLeaveCleanOpening",2)[0];
        Assert.Contains("!HasCellRecovery && !_serverConflict && _saveError is null",allow);
        Assert.Contains("_scopedUnresolved is null && !HasActiveEstimateEdit() && _scopedQueue is { Blocked: false }",allow);
        Assert.Contains("Accepted.Count: > 0",allow);
        Assert.Contains("input.Field == \"price\" && input.Command.Intent.AtomicGroupId is null",allow);
        Assert.Contains("ScopedQueuePending > 0",allow);
        Assert.Contains("bool ReviewCurrent() => Current() && (review is null || review.Current(this, doc))",run);
        var capture=run.IndexOf("command=review?.Command??await CaptureEmptyTrashAsync(connection,nonce,shown,doc,dop);",StringComparison.Ordinal);
        var confirm=run.IndexOf("MessageBoxResult.No",StringComparison.Ordinal);
        var check=run.IndexOf("if (!ReviewCurrent())",confirm,StringComparison.Ordinal);
        var prepare=run.IndexOf("var prepared = SqlWriteExecutor.Prepare(command.Intent, command.Adapter);",StringComparison.Ordinal);
        var queue=run.IndexOf("queue.EnqueueScoped(prepared, ticket)",StringComparison.Ordinal);
        Assert.True(capture>=0&&capture<confirm&&confirm<check&&check<prepare&&prepare<queue);
        Assert.Contains("if (!confirmed) return;",run[confirm..prepare]);
        Assert.Contains("if(populated && new ConfirmDeleteDialog(",run[confirm..prepare]);
        Assert.Contains("if (!ReviewCurrent()) throw new SqlWriteDependencyException",run[prepare..queue]);
        Assert.Contains("_emptyKpTrashPending = pending;",run[prepare..queue]);
        Assert.Single(run.Split("queue.EnqueueScoped(",StringSplitOptions.None).Skip(1));
        Assert.Contains("if (ticket is null || !ticket.HasQueueAdmission) _emptyKpTrashPending = null",run);
        Assert.Contains("!ack.RequiresScopedReconciliation(_emptyKpTrashSession, command.Intent) && !ack.Saved",run);
        var finish = flow[flow.IndexOf("private async Task FinishEmptyKpTrashAsync",StringComparison.Ordinal)..];
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, command.Intent)",finish);
        Assert.Contains("if (!SameShell()) throw new SqlWriteDependencyException",finish);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(session, command.Intent, result, journalOnly: true)",finish);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(session, command.Intent, result)",finish);
        Assert.Contains("var session=pending.Session;",finish);
        Assert.DoesNotContain("ExecutePrepared",finish);
        Assert.DoesNotContain("EnqueueScoped",finish);
        Assert.True(finish.IndexOf("ReadConfirmedEntry",StringComparison.Ordinal)<finish.IndexOf("PublishScopedObjectRows",StringComparison.Ordinal));
        // Capture itself still checks the exact stored restore kind + generated
        // slot + shape-specific writer, not a local or menu-only assumption.
        var core=Source("../GmcSmeta.Core/Db/SqlServerWorkspace.EmptyKpTrash.cs");
        var native=core[core.IndexOf("internal static Task<Original> CaptureOfferedAsync",StringComparison.Ordinal)..
            core.IndexOf("private static (Original Original",StringComparison.Ordinal)];
        Assert.Contains("!checkpoint.Cursor.IsCompletedContinuationOf(displayed)",native);
        Assert.Contains("!enabled.Contains(SqlStandaloneTrashRestoreCommand.FixtureKind)",native);
        Assert.Contains("!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct)",native);
        Assert.Contains("!enabled.Contains(legacyArea ? LegacyAreaFixtureKind : procurement ? ProcurementFixtureKind : populated ? PopulatedFixtureKind : FixtureKind)",native);
        Assert.Contains("Capture(conn,tx,checkpoint.Cursor,document,owner,forWrite:false,ct,populated,procurement,legacyArea).Original",native);
    }

    [Fact]
    public void WholeEstimateDiscountMenuUsesOnlyTheBoundOwnerAndAdmittedTotalRoute()
    {
        var menu = Source("EstimateView.DocumentActions.cs");
        var entry = menu[menu.IndexOf("Add(\"Скидка на всю смету…", StringComparison.Ordinal)..
            menu.IndexOf("AddEstimateAction(\"Цены работ из справочника", StringComparison.Ordinal)];
        Assert.Contains("Discount_Click(DiscountOwnerCurrent)", entry);
        Assert.Contains("ordinary && DiscountOwnerCurrent()", entry);
        Assert.Contains("ScopedDiscountReady(snapshot) || ScopedPriceDiscountReady(snapshot)", entry);
        Assert.Contains("DiscountOwnerCurrent() => Current() && discountNonce == _scopedReadNonce", menu);
        Assert.Contains("discountVisit == _scopedEstimateVisit && ReferenceEquals(discountOriginal, _scopedDiscountOriginal)", menu);
        Assert.Contains("ReferenceEquals(discountFinancial, _scopedEstimateFinancial)", menu);
        var scoped = Source("EstimateView.ScopedDiscount.cs");
        var ready = scoped[scoped.IndexOf("private bool ScopedDiscountReady", StringComparison.Ordinal)..
            scoped.IndexOf("private bool ScopedArticleAvailable", StringComparison.Ordinal)];
        foreach (var gate in new[] { "ScopedEstimateReady(estimate)", "!estimate.Locked", "estimate.SupportsFinalDiscount",
            "Contains(SqlContractDiscountCommand.FixtureKind)", "original.Epoch == _scopedCursor?.ProtocolEpoch",
            "original.ContractId == _contractId", "original.ObjectId == _objectId" })
            Assert.Contains(gate, ready);
        Assert.Contains("private bool ScopedPriceDiscountReady", ready);
        Assert.Contains("SqlFinancialGraphCommand.SupportsEstimatePriceDiscount(basis.Original)", ready);
        Assert.Contains("basis.Original.FixtureNonce == _scopedReadNonce", ready);
        var apply = scoped[scoped.IndexOf("private async Task ApplyScopedDiscountAsync", StringComparison.Ordinal)..
            scoped.IndexOf("private async Task SubmitScopedEstimateAsync", StringComparison.Ordinal)];
        Assert.Contains("!ownerCurrent()", apply);
        Assert.Contains("SqlContractDiscountCommand.CreateOwnedSchema32", apply);
        Assert.Contains("SqlFinancialGraphCommand.CreateEstimatePriceDiscount", apply);
        Assert.Contains("!ScopedPriceDiscountReady(estimate)", apply);
        Assert.Contains("ownerBeforeAdmission: ownerCurrent", apply);
        Assert.DoesNotContain("SqlServerEditorOps.ApplyDiscount", apply);
    }

    [Fact]
    public void DocumentActionsDoNotDuplicateRefreshOrContractCardTools()
    {
        var menu = Source("EstimateView.DocumentActions.cs");
        Assert.DoesNotContain("RefreshNow_Click", menu);
        Assert.DoesNotContain("ShowPeople_Click", menu);
        Assert.DoesNotContain("ShowOrders_Click", menu);
        Assert.DoesNotContain("Group(\"Объект\")", menu);
        var tree = Source("MainWindow.xaml.cs").Replace("\r\n", "\n");
        var objectToolsStart = tree.IndexOf("if (menuMode == NavigationMode.Contracts)\n            {\n                if (menuNonce is not null)", StringComparison.Ordinal);
        Assert.True(objectToolsStart >= 0);
        var objectToolsEnd = tree.IndexOf("menu.Items.Add(new Separator());", objectToolsStart, StringComparison.Ordinal);
        Assert.True(objectToolsEnd > objectToolsStart);
        var objectTools = tree[objectToolsStart..objectToolsEnd];
        var legacyBranch = objectTools.IndexOf("else\n", StringComparison.Ordinal);
        Assert.True(legacyBranch > 0);
        Assert.Contains("OpenAccessListHistory(obj, HistoryTargetCurrent)", objectTools[..legacyBranch]);
        Assert.Contains("OpenScopedOrders(obj, HistoryTargetCurrent)", objectTools[..legacyBranch]);
        Assert.DoesNotContain("new PeopleWindow", objectTools[..legacyBranch]);
        Assert.Contains("AddObjectCommand(\"Список людей на допуск…\"", objectTools[legacyBranch..]);
        Assert.Contains("new PeopleWindow", objectTools[legacyBranch..]);
        Assert.Contains("new OrdersWindow", objectTools[legacyBranch..]);
        Assert.Contains("ObjectDocumentTools.Visibility = mode == NavigationMode.Contracts ? Visibility.Visible : Visibility.Collapsed", Source("MainWindow.ObjectCards.cs"));
        var card = Source("MainWindow.xaml");
        Assert.Contains("Click=\"ObjectAccess_Click\"", card);
        Assert.Contains("Click=\"ObjectOrders_Click\"", card);
        Assert.Contains("estimate.RequestRefresh()", Source("MainWindow.Navigation.cs"));
    }

    [Fact]
    public void WorkPriceBatchDialogIsNotAnEstimateAction()
    {
        var menu = Source("EstimateView.DocumentActions.cs");
        Assert.DoesNotContain("Цена работы для выделенных строк", menu);
        Assert.DoesNotContain("SetWork_Click", menu);
        Assert.DoesNotContain("SetWork_Click(", Source("EstimateView.Cells.cs"));
        Assert.Contains("FillWork_Click", menu);
    }

    [Fact]
    public void PermanentPositionSortingIsNotAnEstimateAction()
    {
        var menu = Source("EstimateView.DocumentActions.cs");
        Assert.DoesNotContain("Пересортировать строки КП", menu);
        Assert.DoesNotContain(", Sort_Click,", menu);
        var cells = Source("EstimateView.Cells.cs");
        Assert.DoesNotContain("private void Sort_Click(", cells);
        Assert.DoesNotContain("SqlServerEditorOps.SortPositions(", cells);
        Assert.Contains("private async void ToSections_Click(", cells);
    }

    [Fact]
    public void ComputedStageRestCanBeCopiedWithoutEnablingSourceEdits()
    {
        var tree = Source("MainWindow.xaml.cs");
        Assert.Contains("doc.StageRest ? \"Создать КП из остатка…\"", tree);
        var menu = Source("EstimateView.DocumentActions.cs");
        Assert.Contains("Settled() && main.CanCopyStageRest(_contractId, _objectId)", menu);
        var sql = Source("MainWindow.SqlServer.cs");
        Assert.Contains("(!d.StageRest || value.Kind == \"kp\")", sql);
        Assert.Contains("source.StageRest && (copyFrom is null || baseId is not null || kind != \"kp\")", sql);
        var policy = Source("MainWindow.DocumentMutation.cs");
        Assert.Contains("d.StageRest && d.Kind == \"kp\"", policy);
        Assert.Contains("d.ObjectId == objectId && !d.StageRest", policy);
    }

    [Fact]
    public void ModalChangesNeverUseARevisionReadAfterConfirmation()
    {
        var area = Source("EstimateView.AreaCollapse.cs");
        Assert.Contains("ExecuteAreaTransformAsync(snapshot, whole, null, false, revision, rectangularOnly)", area);
        Assert.Contains("CommandWriteCurrent(snapshot, revision)", area);
        Assert.Contains("var revision = _serverRevision;", area[..area.IndexOf("MessageBox.Show", StringComparison.Ordinal)]);
        var cells = Source("EstimateView.Cells.cs");
        Assert.Contains("baselineRevision != _serverRevision", cells);
        Assert.Contains("SaveContractDiscount(targetConnection,targetContract,result.Percent,baselineRevision)", cells);
        Assert.Contains("CanChangeHeader(estimate, baselineRevision, false)", cells);
        var spec = Source("EstimateView.SpecificationUpdate.cs");
        var picker = spec.IndexOf("dialog.ShowDialog(owner)", StringComparison.Ordinal);
        var preview = spec.IndexOf("preview.ShowDialog() != true || preview.Plan is not { } plan", StringComparison.Ordinal);
        var write = spec.IndexOf("await RunEstimateMutationAsync", StringComparison.Ordinal);
        Assert.True(picker >= 0 && picker < preview && preview < write);
        var captured = spec[..picker];
        Assert.Contains("var document = _doc;", captured);
        Assert.Contains("var connection = _sqlConnectionString;", captured);
        Assert.Contains("var revision = _serverRevision;", captured);
        Assert.Contains("var baseline = MoveWriteBaseline(revision);", captured);
        Assert.Contains("connection == _sqlConnectionString && contract == _contractId && objectId == _objectId", captured);
        Assert.Contains("ReferenceEquals(document, _doc) && CommandWriteCurrent(snapshot, revision)", captured);
        Assert.Contains("PreviewCurrent() => TargetCurrent() && CanTransferDocument && CanAppendImport(revision)", captured);
        var beforePreview = spec[picker..preview];
        Assert.Equal(2, beforePreview.Split("if (!PreviewCurrent())").Length - 1);
        Assert.Contains("objectId, connection, path, fingerprint", beforePreview);
        var afterPreview = spec[preview..write];
        Assert.Contains("baseline.MatchesDocument(plan.DocumentBaseline)", afterPreview);
        Assert.Contains("if (!PreviewCurrent() || plan.ContractId != _contractId || !sameDocument)", afterPreview);
        var mutation = spec[write..];
        Assert.Matches(@"expected => expected == revision\s*\? ApplyAndReconcile\(\)\s*: throw", mutation);
        Assert.Matches(@"SqlServerDatabase.SaveResult ApplyAndReconcile\(\)\s*\{\s*try \{ return SqlServerExcelExistingUpdate\.Apply\(connection, path, plan, CancellationToken\.None\);", mutation);
        Assert.Contains("TargetCurrent,", mutation);
        Assert.Contains("invalidateLocalHistory: true", mutation);
    }

    [Fact]
    public void CachedEstimateUnloadRetainsUnsettledScopedBurstUntilSnapshotPublication()
    {
        var source = Source("EstimateView.xaml.cs");
        var unload = source[source.IndexOf("private void EstimateView_Unloaded(", StringComparison.Ordinal)..
            source.IndexOf("private void RestoreEstimateUiSettings(", StringComparison.Ordinal)];
        Assert.Contains("if (!HasUnsettledCacheWrites) ResetScopedQueue();", unload);
        Assert.Equal(1, unload.Split("ResetScopedQueue();").Length - 1);
        Assert.Contains("SaveEstimateUiSettings();", unload);

        var reload = source[source.IndexOf("private async Task ReloadDocumentAsync(", StringComparison.Ordinal)..
            source.IndexOf("private void EstimateView_Unloaded(", StringComparison.Ordinal)];
        Assert.Contains("if (_detached && !HasUnsettledCacheWrites)", reload);
        var publishCells = reload.IndexOf("_scopedCells = loaded.Cells;", StringComparison.Ordinal);
        var reset = reload.IndexOf("ResetScopedQueue();", StringComparison.Ordinal);
        Assert.True(publishCells >= 0 && reset > publishCells);
        Assert.Contains("_scopedIdentityCursor = loaded.ScopedCursor;", reload[publishCells..reset]);
    }

    [Fact]
    public void ScopedContractDiscountUsesOneOwnedSnapshotFifoAndReadback()
    {
        var scoped = Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async", scoped);
        Assert.Contains("SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint", scoped);
        Assert.Contains("SqlContractDiscountCommand.CaptureInSnapshot", scoped);
        Assert.Contains("includeDiscount: true", scoped);
        Assert.Contains("CreateOwnedSchema32(nonce, original", scoped);
        Assert.Contains("EnqueueScoped(prepared, reservation)", scoped);
        Assert.Contains("ReconcileOwnedSchema32(connectionString, nonce, prepared)", scoped);
        var dispatch = scoped[scoped.IndexOf("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync", StringComparison.Ordinal)..];
        var ownerCheck = dispatch.IndexOf("!ScopedQueueIntentCurrent(prepared, connectionString, nonce, epoch)", StringComparison.Ordinal);
        var reserve = dispatch.IndexOf("var reservation = _scopedOrder.Reserve();", StringComparison.Ordinal);
        var enqueue = dispatch.IndexOf("completion = queue.EnqueueScoped(prepared, reservation);", StringComparison.Ordinal);
        var wait = dispatch.IndexOf("var receipt = await completion;", StringComparison.Ordinal);
        Assert.True(ownerCheck >= 0 && reserve > ownerCheck && enqueue > reserve && wait > enqueue);
        Assert.Contains("unknown = reservation.HasQueueAdmission;", dispatch);
        Assert.Contains("reservation.DiscardIfUnused();", dispatch);
        Assert.DoesNotContain("reservation.Dispose()", dispatch);
        Assert.Contains("unknown = receipt.RequiresScopedReconciliation(_scopedSession, prepared.Intent)", dispatch);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, prepared.Intent, execution, journalOnly: true)", dispatch);
        Assert.DoesNotContain("if (unknown || execution is null)", dispatch);
        var retire = dispatch.IndexOf("await queue.SealScopedAndDrainAsync()", StringComparison.Ordinal);
        var journal = dispatch.IndexOf("ReconcileOwnedSchema32(connectionString, nonce, prepared)", StringComparison.Ordinal);
        Assert.True(retire >= 0 && journal > retire);
        Assert.Contains("if (unknown)", dispatch[retire..journal]);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession, prepared.Intent, execution)", scoped);
        Assert.Contains("await ReloadDocumentAsync();", scoped);
        Assert.Contains("ReferenceEquals(estimate, _estimate)", scoped);
        var cells = Source("EstimateView.Cells.cs");
        Assert.Contains("var scoped=_scopedReadNonce is not null;", cells);
        Assert.Contains("await ApplyScopedDiscountAsync(estimate,result,targetConnection,targetContract,ownerCurrent);", cells);
        Assert.Contains("totalOnly:scoped", cells);
        Assert.Contains("SqlTotalsArticleCommand.CreateOwnedSchema32", scoped);
        Assert.Contains("SqlSmrModeCommand.CreateOwnedSchema32", scoped);
        Assert.Contains("article.CreateInverse(_scopedSession", scoped);
        Assert.Contains("mode.CreateInverse(_scopedSession", scoped);
        Assert.Contains("_cellRecovery.RecordFailure(recovery, unknown", scoped);
        Assert.Contains("else if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, pending.Command.Intent, result, journalOnly: true))", scoped);
        Assert.Contains("await ReconcileScopedFinancialAsync(scopedNonce, visit)", Source("EstimateView.xaml.cs"));
        var reload = Source("EstimateView.xaml.cs");
        Assert.Contains("loaded.ScopedCursor?.IsCompletedContinuationOf(_scopedCursor)", reload);
        Assert.Contains("if (!scopedContinuation)", reload);
        Assert.Contains("InitializeScopedEstimateFeed();", reload);
        var readStart = reload.IndexOf("var readTask = prefetchedScoped is not null ? Task.FromResult(prefetchedScoped) :", StringComparison.Ordinal);
        Assert.True(readStart >= 0);
        var legacyRead = reload.IndexOf(": Task.Run(async () =>", readStart, StringComparison.Ordinal);
        Assert.True(legacyRead > readStart);
        var ownedRead = reload[readStart..legacyRead];
        Assert.Contains("scopedNonce is not null ? ReadOwnedEstimateSnapshotAsync(scopedNonce, token, scopedProbeCursor", ownedRead);
        Assert.Contains("requiredDisplayed: scopedDisplayed", ownedRead);
        Assert.Contains("requiredObserved: scopedObserved", ownedRead);
        Assert.Contains("sparse: cellReadback", ownedRead);
        Assert.Contains("loaded.ScopedCursor.IsCompletedContinuationOf(_scopedFeedCursor)", reload);
        Assert.Contains("!loaded.FeedHistoryLost", reload);
        Assert.Contains("checkpoint.Unchanged", scoped);
        var feed = Source("EstimateView.ScopedFeed.cs");
        Assert.Contains("EstimateTablePanel.IsVisibleChanged", feed);
        Assert.Contains("_scopedEstimatePollTimer?.Stop()", feed);
        Assert.Contains("_scopedEstimatePollCancellation?.Cancel()", feed);
        Assert.Contains("ReferenceEquals(displayed, _scopedCursor)", feed);
        Assert.Contains("ReferenceEquals(observed, _scopedFeedCursor)", feed);
        Assert.Contains("CanTransferDocument", feed);
        Assert.Contains("if (!Current()) return;", feed);
        Assert.Contains("await ReloadDocumentAsync(prefetchedScoped: loaded, prefetchedCancellation: token)", feed);
        Assert.Contains("VerifyScopedFinancialReadback(loaded, scopedContinuation)", reload);
        Assert.Contains("scopedContinuation && loaded.StageBurstReadback == true", scoped);
        Assert.Contains("scopedContinuation && loaded.ScopedCursor?.ProtocolEpoch", scoped);
        Assert.Contains("pending.Receipt.Changes.All(Matches)", scoped);
        Assert.Contains("UndoManager.MaxSteps", scoped);
        Assert.Contains("ReferenceEquals(previous.Command, (undo ? _scopedUndo : _scopedRedo)[^1].Command)", scoped);
        Assert.Contains("PrepareInverse(palette.CreateInverse(session, previous.Result, paletteOperation))", scoped);
        Assert.Contains("256L * step.Command.ExecutionScope.Requests.Count", scoped);
        Assert.Contains("history.Count > 1 && history.Any", scoped);
        Assert.Contains("await ApplyScopedArticleAsync(_scopedArticleOriginal", Source("EstimateView.Header.cs"));
        var header = Source("EstimateView.Header.cs");
        Assert.Contains("await ApplyScopedModeAsync(snapshot, mode)", header);
        Assert.Contains("original.Preview(targetMode)", header);
        Assert.Contains("option.IsEnabled = targetMode == mode || plan?.Allowed == true", header);
        Assert.Contains("var enabled = checkpoint.EnabledKinds;", scoped);
        Assert.Contains("pending?.Adapter is SqlTotalsArticleCommand or SqlSmrModeCommand", scoped);
        Assert.Contains("SqlTotalsArticleOriginal.ReadDirectOwned(conn, tx, _contractId, metadata.Kind, ct,", scoped);
        Assert.Contains("stageGroupHint: metadata.IsStage || document.MoneyFromStages || freshCompanyArticleOwner,", scoped);
        Assert.Contains("!articleCommand.MatchesReadbackOwner(articles)", scoped);
        Assert.Contains("change.Target.Field == \"smr_mode\" && modeCommand.MatchesReadbackOwner(articles)", scoped);
        Assert.Contains("discountCommand.MatchesReadback(discount, pending.Receipt)", scoped);
        Assert.Contains("if (pending.Command.Adapter is not SqlTotalsArticleCommand) return false;", scoped);
        Assert.DoesNotContain("discount.Acts.Any(act => act.Id == change.Target.Id", scoped);
        Assert.Contains("loaded.ArticlesAdmitted ? loaded.ArticleOriginal : null", Source("EstimateView.xaml.cs"));
        var totals = Source("EstimateView.CostTotals.cs");
        Assert.Contains("SqlServerCostTotals.CaptureOwnedTotalsAsync", totals);
        Assert.DoesNotContain("SqlFinancialArticleSnapshot.CaptureOwnedSchema32Async", totals);
        Assert.Contains("_scopedReadNonce == nonce && ReferenceEquals(document, _estimate)", totals);
        Assert.Contains("if (financial is null || !ScopedContextCurrent() || !financial.Cursor.IsCompletedContinuationOf(displayed)) return;", totals);
        Assert.Contains("ReferenceEquals(displayed, _scopedCursor)", totals);
        Assert.Contains("CanEditTotalsArticle", totals);
        Assert.Contains("ScopedArticleAvailable(_scopedTotalsGridOriginal, article)", totals);
        Assert.Contains("original.CanUseStageMoneyArticle(article)", scoped);
        Assert.Contains("SqlStageTargetCommand.CreateDirectArticleOwnedSchema32(nonce, stage, original,", scoped);
        Assert.Contains("ReferenceEquals(original, mode == \"totals\" ? _scopedTotalsGridOriginal : _scopedArticleOriginal)", scoped);
        var groupStart = scoped.IndexOf("SqlWritePreparedCommand PrepareGroup()", StringComparison.Ordinal);
        Assert.True(groupStart >= 0);
        var groupDispatch = scoped.IndexOf("await SubmitScopedEstimateAsync(prepared, caption, field, input,", groupStart, StringComparison.Ordinal);
        Assert.True(groupDispatch > groupStart);
        var groupPreparation = scoped[groupStart..groupDispatch];
        Assert.Contains("return SqlWriteExecutor.Prepare(grouped.Intent, grouped);", groupPreparation);
        Assert.Contains("prepared = await Task.Run", groupPreparation);
        Assert.Contains("if (!Current() || ownerBeforeAdmission?.Invoke() == false)", groupPreparation);
        Assert.Contains("TotalsField(row.Key, column)", totals);
        Assert.Contains("column switch", totals);
        Assert.Contains("SqlTotalsArticleCommand article => PrepareInverse", scoped);
        Assert.Contains("SqlSmrModeCommand mode => PrepareInverse", scoped);
        var totalsQueue = Source("EstimateView.CostTotals.Queue.cs");
        Assert.Contains("ApplyScopedArticleAsync(transport.Original, field, value,", totalsQueue);
        Assert.Contains("ownerBeforeAdmission: () => isOwned() && transport.OwnerCurrent() &&", totalsQueue);
        Assert.Contains("ReferenceEquals(transport, _totalsTransportInput), cellOutcome: complete", totalsQueue);
        Assert.Contains("await ScopedUndoRedoAsync(undo)", Source("EstimateView.Undo.cs"));
        var structure = Source("EstimateView.ScopedStructure.cs");
        Assert.Contains("SqlSectionOrderOriginal.MatchesDisplayedTree", structure);
        Assert.Contains("captureNativeSectionOrders: true", scoped);
        Assert.Contains("SqlSectionRenameOriginal.FromDisplayed(context.Identity, snapshot", structure);
        Assert.Contains("prompt.RawValue == original.Name", structure);
        Assert.Contains("SqlSectionOrderOriginal.FromDisplayed(_scopedStructureIdentity!, snapshot)", structure);
        Assert.Contains("structureIdentity = SqlSectionOrderOriginal.ReadOwnedIdentity", scoped);
        Assert.DoesNotContain("!selection[0].IsSystem && _scopedArticleOriginal is null", structure);
        Assert.DoesNotContain("SqlSectionRenameOriginal.CaptureOwnedSchema32Async", structure);
        Assert.DoesNotContain("SqlSectionOrderOriginal.CaptureOwnedSchema32Async", structure);
        Assert.Contains("SqlPositionOrderCommand.FromDisplayedPlacement(nonce, identity, snapshot, next, systemId, owner)", structure);
        var positionOrder = Source("../GmcSmeta.Core/Db/SqlPositionOrderCommand.cs");
        Assert.Contains("SqlPositionOrderOriginal.FromDisplayed(identity,snapshot,system)", positionOrder);
        Assert.Contains("return CreateOwnedSchema32(nonce,original,", positionOrder);
        Assert.DoesNotContain("SqlPositionOrderOriginal.CaptureOwnedSchema32Async", structure);
        var drag = Source("EstimateView.DragDrop.cs");
        Assert.Contains("await DropScopedOrderAsync(snapshot, source, destination)", drag);
        Assert.Contains("allowCrossSystem: false", drag);
        Assert.Contains("await ApplyScopedOrderAsync(snapshot, selected, step.Preview,", drag);
        Assert.Contains("allowInlineOrder: data.Kind == DragKind.Rows", drag);
        Assert.Contains("!selected.Select(r => (long)(r.Source.ParentPositionId ?? r.Id)).ToHashSet().SetEquals(source.Ids)", drag);
        Assert.DoesNotContain("selection.Any(r => r.IsSub)", drag);
        Assert.Contains("ScopedInlinePositionOrderReady", structure);
        Assert.Contains("_inlineStagesFilter == StageAllocationPresentation.All", structure);
        Assert.Contains("_stageEditSession is null", structure);
        Assert.Contains("data.ScopedCursor is { } cursor", structure);
        Assert.Contains("IsScopedStageCommand(prepared.Adapter) || prepared.Adapter is SqlPositionOrderCommand", scoped);
        Assert.Contains("SqlSectionRenameCommand.CreateOwnedSchema32", structure);
        Assert.Contains("SqlSectionOrderCommand.CreateOwnedSchema32", structure);
        Assert.Contains("await SubmitScopedEstimateAsync", structure);
        Assert.Contains("await RenameScopedSectionAsync()", Source("EstimateView.Sections.cs"));
        Assert.Contains("await MoveScopedSelectionAsync(direction)", Source("EstimateView.Sections.cs"));
        Assert.Contains("await MoveScopedSectionToAnchorAsync()", Source("EstimateView.SectionOrder.cs"));
        Assert.Contains("ReadScopedStructureReceipt(conn, tx, _contractId, pending, ct, out restoredIdentity, out createdPosition,", scoped);
        Assert.Contains("cursor, pendingReadback?.Receipt.GeneratedIdentity, out systemTerminal,", scoped);
        Assert.Contains("positions.CreateInverse(_scopedSession", scoped);
        var stages = Source("EstimateView.ScopedStages.cs");
        Assert.Contains("CaptureOwnedStageDistributionAsync", stages);
        Assert.Contains("SqlStageAllocationCommand.CreateOwnedSchema32", stages);
        Assert.Contains("SqlStageAllocationCommand.CreateBatchOwnedSchema32", stages);
        Assert.Contains("SqlStageAllocationCommand.CreateClearOwnedSchema32", stages);
        Assert.Contains("SqlStageTargetCommand.CaptureOwnedDialogAsync", stages);
        Assert.Contains("SqlStageCreationCommand.CreateOwnedSchema32", stages);
        Assert.Contains("creation.ReadCreatedId(conn, tx, fullId, pending.Intent.OperationId, token)", stages);
        Assert.DoesNotContain("SqlStageCreationCommand.ReadCreatedId(conn, tx, fullId", stages);
        Assert.Contains("SqlStageRenameCommand.CreateOwnedSchema32", stages);
        Assert.Contains("SqlStageDeleteCommand.CreateOwnedSchema32", stages);
        Assert.Contains("deletion.ReadReceiptValues", stages);
        Assert.Contains("_scopedReadNonce is null", cells);
        Assert.Contains("AcceptStageCell(snapshot, row, index, source, change, input, graph)", Source("EstimateView.InlineStages.cs"));
        Assert.Contains("await SubmitScopedEstimateAsync", stages);
        Assert.Contains("MatchesScopedAllocation", stages);
        Assert.Contains("allocation.ReadReceiptValues", stages);
        Assert.Contains("money.ReadReceiptValues", stages);
        Assert.Contains("if (_scopedReadNonce is not null || !CanRunInlineStageCommand(snapshot))", Source("EstimateView.InlineStages.Commands.cs"));
        Assert.Contains("SaveContractDiscount(targetConnection,targetContract,result.Percent,baselineRevision)", cells);
    }

    [Fact]
    public void LegacyNewContractRechecksTheConfirmedAnnexBaseBeforeEitherWriter()
    {
        var sql = Source("MainWindow.SqlServer.cs");
        var helper = sql.Split("internal static bool LegacyNewContractBaseCurrent(")[1]
            .Split("private async void NewSqlServerContractFlow(")[0];
        Assert.Contains("value.BaseContractId is not long id ||", helper);
        Assert.Contains("d.Id == id && d.ObjectId == objectId && !d.IsKpArchived && !d.IsStage && !d.StageRest", helper);
        Assert.Contains("(d.Kind is \"main\" or \"kp\") && current(d)", helper);
        var route = sql.Split("private async void NewSqlServerContractFlow(")[1]
            .Split("private void SaveSqlServerObjectRename(")[0];
        var modal = route.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var result = route.IndexOf("dialog.Result is not { } value", StringComparison.Ordinal);
        var guard = route.IndexOf("!LegacyNewContractBaseCurrent(value, metadata, objectId,", StringComparison.Ordinal);
        var write = route.IndexOf("var created = value.CopyFrom is long sourceId", StringComparison.Ordinal);
        Assert.True(modal >= 0 && result > modal && guard > result && write > guard);
        Assert.Contains("DocumentLocallyCurrent(d) && CanStartDocumentMutation(d)", route[guard..write]);
        Assert.Contains("value.CopyFrom is long chosen", route[result..guard]);
        Assert.Contains("!ObjectMutationCurrent(obj, captured)", route);
        Assert.Contains("SqlServerWorkspace.CopyContract(captured.Connection, sourceId, data, revision)", route);
        Assert.Contains("SqlServerWorkspace.CreateEmptyContract(captured.Connection, objectId, data, revision)", route);
    }

    [Fact]
    public void LegacyDocumentCommandsKeepPublishedRevisionAcrossEntryPoints()
    {
        var header = Source("EstimateView.Header.cs");
        foreach (var method in new[] { "OpenContractProperties", "CopyCurrentDocument",
            "MakeCurrentDocumentContract", "CreateDopAgreement", "MoveCurrentContract",
            "DeleteCurrentDocument", "CreateGmcsLink" })
            Assert.Contains($"main.{method}(_doc, _publishedEstimateRevision);", header);
        var compare = header[header.IndexOf("private void CompareDocs_Click", StringComparison.Ordinal)..
            header.IndexOf("private async void LockToggle_Click", StringComparison.Ordinal)];
        Assert.Contains("var revision = _publishedEstimateRevision;", compare);
        Assert.Contains("main.CompareCurrentDocument(doc, revision, OwnerCurrent);", compare);
        // Object-level orders are no longer an estimate-header mutation.
        Assert.DoesNotContain("OpenEstimateObjectTool(", header);
        var orders = Source("MainWindow.Passports.cs");
        var route = orders[orders.IndexOf("private void ObjectOrders_Click", StringComparison.Ordinal)
            ..orders.IndexOf("private void OpenObjectTool", StringComparison.Ordinal)];
        Assert.Contains("OpenScopedOrders(selected, () => ReferenceEquals(PageHost.Content, ObjectPage)", route);
        Assert.Contains("_displayedObjectId == selected.Id && Equals(_selectedObject, selected)", route);
        Assert.Contains("OpenObjectTool(", route);
        Assert.Contains("new OrdersWindow(connection, obj.Id)", route);
        var main = Source("MainWindow.xaml.cs");
        Assert.Contains("expectedRevision: revision", main);
        Assert.Contains("captured.Revision != expectedRevision", Source("MainWindow.Deletion.cs"));
        var sql = Source("MainWindow.SqlServer.cs");
        Assert.Contains("revision != expectedRevision", sql);
        Assert.Contains("!CanStartDocumentMutation(source)", sql);
        Assert.Contains("DocumentLocallyCurrent(d) && CanStartDocumentMutation(d)", sql);
        Assert.Contains("captured.Revision != expectedRevision", Source("MainWindow.ContractTransfer.cs"));
        Assert.Contains("revision != expectedRevision", Source("MainWindow.DocumentLinks.cs"));
        var tools = Source("MainWindow.DocumentMutation.cs");
        var check = tools[tools.IndexOf("private bool DocumentMatchesServer(", StringComparison.Ordinal)
            ..tools.IndexOf("private bool DocumentLocallyCurrent(", StringComparison.Ordinal)];
        var before = check.IndexOf("SqlServerDatabase.Revision(_serverConn) != revision", StringComparison.Ordinal);
        var read = check.IndexOf("Workspace.ReadDocumentMetadata(_serverConn, expected.Id)", StringComparison.Ordinal);
        var match = check.IndexOf("Equals(DocumentMetadata(expected), DocumentMetadata(actual))", StringComparison.Ordinal);
        var after = check.IndexOf("SqlServerDatabase.Revision(_serverConn) == revision", StringComparison.Ordinal);
        Assert.True(before >= 0 && read > before && match > read && after > match);
        Assert.Contains("CaptureObjectMutation(parent) is not { } target ||", tools);
        Assert.Contains("!DocumentMatchesServer(expected, target.Revision)", tools);
        Assert.Contains("ReferenceEquals(document, _doc)", Source("EstimateView.DocumentActions.cs"));
    }
}
