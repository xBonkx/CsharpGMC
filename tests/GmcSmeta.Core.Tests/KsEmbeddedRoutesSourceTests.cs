namespace GmcSmeta.Core.Tests;

public sealed class KsEmbeddedRoutesSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void OwnedEstimateMountsKs2WithoutUsingLegacyAndRetainsCloseGuard()
    {
        var estimate = Source("EstimateView.xaml.cs");
        var mount = estimate.IndexOf("EnsureContractActsWorkspace(ContractActsPanel)", StringComparison.Ordinal);
        Assert.True(mount >= 0);
        var end = estimate.IndexOf("break;", mount, StringComparison.Ordinal);
        Assert.True(end > mount);
        var route = estimate[mount..end];
        var owned = route.IndexOf("ks.BindOwnedKs2", StringComparison.Ordinal);
        var fallback = route.IndexOf("else", StringComparison.Ordinal);
        Assert.Contains("if (_scopedReadNonce is { } ksNonce)", route);
        Assert.True(owned >= 0 && fallback > owned &&
            route.IndexOf("ks.Bind(", StringComparison.Ordinal) > fallback);

        var workspace = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("if (_ownedKs2Nonce is not null || !_bound", workspace);
        Assert.Contains("_ownedKs2Nonce is null && mode == \"progress\"", workspace);
        var ownedWorkspace = Source("ContractActsWorkspace.OwnedKs2.cs");
        var admission = ownedWorkspace.IndexOf("RequireOwnedFixtureTarget", StringComparison.Ordinal);
        var binding = ownedWorkspace.IndexOf("BindOwnedSchema32EditableAsync", StringComparison.Ordinal);
        Assert.True(admission >= 0 && binding > admission);
        Assert.Contains("host.Closing += GuardOwnedKs2Close", ownedWorkspace);
        Assert.Contains("host.Closing -= GuardOwnedKs2Close", ownedWorkspace);
        Assert.Contains("ActWritePending || _scopedPending is not null", ownedWorkspace);
        Assert.Contains("args.Cancel = true;", ownedWorkspace);
    }

    [Fact]
    public void OverviewPassesExactSourceAndActToExistingEditor()
    {
        var overview = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("_scope.Documents.Any(document => document.Id == act.ContractId)", overview);
        Assert.Contains("open(this, act);", overview);
        Assert.DoesNotContain("new ActsWindow(", overview);
        var host = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("var sourceId = checked((int)act.ContractId);", host);
        Assert.Contains("EmbeddedEditor.TryBindOverviewAct(_connectionString, sourceId, act.SourceName, act.Id)", host);
        Assert.Contains("!ReferenceEquals(_allActs, overview)", host);
        Assert.Contains("EmbeddedEditor.HasCacheActivity", host);
        Assert.Contains("var contractId = _contractId;", host); // summary retains original source
        Assert.Contains("ActSourceCombo.SelectedValue = act.ContractId;", host);
        var editor = Source("ActsEditorView.xaml.cs");
        Assert.Contains("_actLoadRequired || HasCacheActivity", editor);
        Assert.Contains("BindDocument(connectionString, contractId, title, actId, exactAct: true)", editor);
        var loader = Source("ActsEditorView.Loading.cs");
        Assert.Contains("var exactRequested = _exactOverviewActId == requested;", loader);
        var guard = loader.IndexOf("if (exactRequested && !acts.Any(a => a.Id == requestedId))", StringComparison.Ordinal);
        var fallback = loader.IndexOf("KsWorkspaceProjection.ResolveActId(acts, requestedId)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && fallback > guard);
    }

    [Fact]
    public void GroupReportUsesExistingControlAndCancelsWhenLeavingHost()
    {
        var export = Source("ActsEditorView.Export.cs");
        Assert.Contains("new KsGroupReportWindow(_connectionString, _contractId, key, expectedRevision, memberActId: memberActId)", export);
        Assert.Contains("open(this, report);", export);
        Assert.DoesNotContain("host.ShowDialog()", export);
        var host = Source("ContractActsWorkspace.GroupReport.cs");
        Assert.Contains("EditorGroupHost.Content = report;", host);
        Assert.Contains("report.Dispose();", host);
        Assert.Contains("EmbeddedEditor.Visibility = Visibility.Visible;", host);
        Assert.Contains("EmbeddedEditor.RefreshOnTabReturn();", host);
        Assert.Contains("overview.TryOpenReportAct(report, act)", host);
        Assert.Contains("overview.TryOpenReportActions(report, anchor)", host);
        var workspace = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("GroupReportRequested += (_, report) => ShowEditorGroupReport(report)", workspace);
        Assert.Contains("Unloaded += (_, _) => { SuspendEditorGroupReport(); _allActs?.CancelOverviewRead();", workspace);
        Assert.Contains("if (progress)", workspace);
        Assert.Contains("CloseEditorGroupReport(refresh: false);", workspace);
        Assert.Contains("x:Name=\"EditorGroupHost\"", Source("ContractActsWorkspace.xaml"));
    }

    [Fact]
    public void ActTreeCommandsLoadExactActThenReuseEditorHandlers()
    {
        var menu = Source("AllContractActsWindow.ActCommands.cs");
        Assert.DoesNotContain("Перенести в КС-3", menu);
        Assert.Contains("Свойства акта…", menu);
        Assert.Contains("Удалить акт…", menu);
        var host = Source("ContractActsWorkspace.Commands.cs");
        var editor = Source("ActsEditorView.TreeCommands.cs");
        Assert.Contains("ReferenceEquals(_scope, command.Scope)", menu);
        Assert.Contains("a.Id == command.Act.Id && a.ContractId == command.Act.ContractId && !a.Signed", menu);
        Assert.Contains("ActCommandRequested?.Invoke(this, command)", menu);
        Assert.Contains("await load;", host);
        Assert.Contains("if (!StillCurrent()) return;", host);
        Assert.Contains("command.Scope.Revision!", host);
        Assert.Contains("target.ActId != actId || target.Revision != expectedRevision", editor);
        Assert.Contains("_contractLocked || _signed || !IsCurrentActCommand(target)", editor);
        Assert.Contains("Props_Click(this, new RoutedEventArgs())", editor);
        Assert.Contains("DeleteAct_Click(this, new RoutedEventArgs())", editor);
        Assert.DoesNotContain("SqlServerActs.Delete(", menu + host + editor);
    }

    [Fact]
    public void GroupCardAndTreeUseSameCurrentScopedCommands()
    {
        var selection = Source("AllContractActsWindow.Selection.cs");
        var groups = Source("AllContractActsWindow.Groups.cs");
        Assert.Contains("scope.Revision != report.ExpectedRevision", selection);
        Assert.Contains("a.Id == requested.Id && a.ContractId == requested.ContractId", selection);
        Assert.Contains("open(this, act);", selection);
        Assert.Contains("ShowGroupActionsMenu(group, anchor, includeNavigationAndExport: false)", selection);
        Assert.Contains("ShowGroupActionsMenu(group, item, includeNavigationAndExport: true)", groups);
        Assert.Contains("ReferenceEquals(scope, _scope)", groups);
        Assert.Contains("if (StillCurrent()) await TransferAsync", groups);
        Assert.Contains("() => EditGroupNumber(group)", groups);
        Assert.DoesNotContain("Исключить в отдельную КС-3", groups);
        Assert.DoesNotContain("Исключить в отдельную КС-3", Source("AllContractActsWindow.ActCommands.cs"));
        Assert.Contains("anchor.IsLoaded && anchor.IsVisible", groups);
    }

    [Fact]
    public void MarkedTransferUsesOneExistingAtomicReassignAndRejectsMixedOrigins()
    {
        var groups = Source("AllContractActsWindow.Groups.cs");
        var start = groups.IndexOf("private void AddMarkedTransferCommands(", StringComparison.Ordinal);
        var end = groups.IndexOf("private async void EditGroupNumber(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var batch = groups[start..end];
        Assert.Contains("origins.Length != 1", batch);
        Assert.Contains("SetEquals(ids)", batch);
        Assert.Contains("ids.All(id => CanTransfer(id, to))", batch);
        Assert.Contains("ConfirmMarkedTransferAsync(from, to, ids,", batch);
        Assert.DoesNotContain("TransferAsync(id,", batch);
        Assert.DoesNotContain("SqlServerKsExplicitGroups.", batch);
        Assert.Contains("_markedIds.ExceptWith(ids);", groups);
    }

    [Fact]
    public void SettingsMenuCapturesHostAndInitialCostScopeForAllOpeningRoutes()
    {
        var markup = Source("ContractActsWorkspace.xaml");
        var commands = Source("ContractActsWorkspace.Commands.cs");
        var host = Source("ContractActsWorkspace.xaml.cs");
        var tree = Source("AllContractActsWindow.ActCommands.cs");
        Assert.Contains("Opened=\"Settings_Opened\"", markup);
        Assert.Contains("RequisitesMenuItem.Tag = InitialCostsMenuItem.Tag = target;", commands);
        Assert.Contains("target.Connection == _connectionString && target.Document == _contractId", commands);
        Assert.Contains("ReferenceEquals(target.Overview, _allActs)", commands);
        Assert.Contains("overview.RequestInitialCosts(scope);", commands);
        Assert.Contains("ReferenceEquals(scope, CaptureInitialCostsScope())", tree);
        Assert.Contains("CurrentSettingsTarget(sender) is null", host);
        Assert.Contains("new KsRequisitesWindow(target.Connection, target.Document)", host);
    }

    [Fact]
    public void GroupMutationOpensConfirmedDestinationFromFreshReadback()
    {
        var route = Source("AllContractActsWindow.MutationNavigation.cs");
        var tree = Source("AllContractActsWindow.xaml.cs");
        var host = Source("ContractActsWorkspace.xaml.cs");
        var groups = Source("AllContractActsWindow.Groups.cs");
        var initial = Source("AllContractActsWindow.InitialCosts.cs");
        Assert.Contains("ReferenceEquals(scope, result.Before)", route);
        Assert.Contains("scope.LegalAgreementId != result.Before.LegalAgreementId", route);
        Assert.Contains("scope.SelectedDocumentId != result.Before.SelectedDocumentId", route);
        Assert.Contains("!result.ActIds.All(id => group.Acts.Any(a => a.Id == id))", route);
        Assert.Contains("a.Id == result.ActIds[0] && a.ContractId == document", route);
        Assert.Contains("RememberGroupMutationResult(scope, groupNumber, ids)", tree);
        Assert.Contains("RememberGroupMutationResult(scope, to, ids)", groups);
        Assert.Contains("RememberActMutationResult(scope, group.Acts[0])", tree);
        Assert.Contains("RememberGroupMutationResult(scope, firstKey, first.Acts.Select(a => a.Id).ToArray())", initial);
        Assert.DoesNotContain("OpenGroupKs3(firstKey)", initial);
        Assert.Contains("if (overview.TryOpenMutationResult()) return;", host);
        Assert.Contains("overview.DiscardMutationResult();", host);
    }

    [Fact]
    public void SavedGroupRestoresOnlyAfterFreshScopedReadWithoutReplayingExport()
    {
        var host = Source("ContractActsWorkspace.GroupReport.cs");
        var workspace = Source("ContractActsWorkspace.xaml.cs");
        var selection = Source("AllContractActsWindow.Selection.cs");
        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("_pendingGroupSelection = _allActs?.CaptureGroupSelection(report);", host);
        Assert.Contains("CloseEditorGroupReport(refresh: false);", host);
        Assert.Contains("!_pendingGroupSnapshotReady", host);
        Assert.Contains("!EmbeddedEditor.CanNavigateWorkspace", host);
        Assert.Contains("overview.OverviewReadCompleted +=", workspace);
        Assert.Contains("if (!success) { AbandonPendingGroup(); return; }", workspace);
        Assert.Contains("scope.LegalAgreementId != selection.LegalAgreementId", selection);
        Assert.Contains("!group.Acts.Any(a => selection.ActIds.Contains(a.Id))", selection);
        Assert.Contains("a.Id == member && a.ContractId == selection.SourceDocumentId", selection);
        Assert.Contains("!report.IsSavedGroup", selection);
        Assert.Contains("return OpenGroupKs3(selection.Key, sourceDocumentId: selection.SourceDocumentId,", selection);
        Assert.Contains("OverviewReadCompleted?.Invoke(this, success);", tree);
        Assert.Contains("!IsLoaded || !CanRead", tree);
        Assert.Contains("overview.CanReadOverview = () =>", workspace);
    }

    [Fact]
    public void ActPropertiesStageNewGroupLocallyAndSaveThroughExistingRevisionCheckedRoute()
    {
        var dialog = Source("KsActPropertiesDialog.cs");
        Assert.Contains("Привязка к КС-3", dialog);
        Assert.Contains("Content = \"+\"", dialog);
        Assert.Contains("picker.SelectedItem = created", dialog);
        Assert.Contains("PlanDraftTransfer(scope, details.Id, edit)", dialog);
        Assert.Contains("selected.Key != origin || naturalGroupChanged || savedGroupDateChanged", dialog);
        Assert.DoesNotContain("SqlServerKsExplicitGroups.Reassign(", dialog);
        var editor = Source("ActsEditorView.xaml.cs");
        Assert.Contains("ReadOverviewForAct(target)", editor);
        var loading = Source("ActsEditorView.Loading.cs");
        Assert.Contains("target.WriteBaseline.MatchesDocument(current)", loading);
        Assert.Contains("await SavePropsAsync(target, accepted.Edit, accepted.Message, scope)", editor);
        var sql = Source("../GmcSmeta.Core/Db/SqlServerActs.Parity.cs");
        Assert.Contains("new Ks3Transfer(group.Number, group.Number, false)", sql);
        Assert.Contains("await ReloadAsync(target.ActId, reuseList: false)", editor);
        Assert.Contains("actual.Date.Date != edit.Date.Date", editor);
        Assert.Contains("ReportFailure(\"Не сохранено: \" + saved.Error)", editor);
        var plan = sql.IndexOf("PrepareDraftTransfer(conn, tx", StringComparison.Ordinal);
        var header = sql.IndexOf("UPDATE dbo.acts SET", plan, StringComparison.Ordinal);
        var group = sql.IndexOf("PersistDraftTransfer(conn, tx", header, StringComparison.Ordinal);
        var commit = sql.IndexOf("tx.Commit()", group, StringComparison.Ordinal);
        Assert.True(plan >= 0 && header > plan && group > header && commit > group);
    }

    [Fact]
    public void DragUsesPointerHitTestingAndRunsConfirmedTransferAfterNativeDragLoop()
    {
        var markup = Source("AllContractActsWindow.xaml");
        var code = Source("AllContractActsWindow.Groups.cs");
        Assert.Contains("PreviewDragOver=\"TreeDragOver\"", markup);
        Assert.Contains("PreviewDrop=\"TreeDrop\"", markup);
        Assert.Contains("ActsTree.InputHitTest(e.GetPosition(ActsTree))", code);
        Assert.Contains("_acceptedDropTarget = key", code);
        Assert.Contains("outcome = DragDrop.DoDragDrop", code);
        Assert.Contains("await TransferAsync(payload.Ids[0], target)", code);
        Assert.Contains("MessageBoxResult.No) != MessageBoxResult.Yes", code);
        Assert.Contains("await ReassignAsync(KsWorkspaceProjection.GroupKey(act), to, ids, false, date)", code);
        Assert.Contains("await ReassignAsync(from, to, ids, false, date)", Source("AllContractActsWindow.BatchDrag.cs"));
    }
}
