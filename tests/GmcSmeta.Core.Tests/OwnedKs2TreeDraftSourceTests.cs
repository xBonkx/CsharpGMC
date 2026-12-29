namespace GmcSmeta.Core.Tests;

public sealed class OwnedKs2TreeDraftSourceTests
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
    public void OnlyDirectTreeDraftOfCurrentDocumentUsesItsExistingEditableOwner()
    {
        var selection = Source("AllContractActsWindow.Selection.cs");
        Assert.Contains("bool FromTree = false", selection);
        Assert.Contains("FromTree: shownReportCursor is null", selection);
        Assert.Contains("if (!TryOpenOwnedAct(act)) QueueTreeSelection();", Source("AllContractActsWindow.xaml.cs"));
        var host = Source("ContractActsWorkspace.OwnedKs2.cs");
        var open = host[host.IndexOf("private bool OpenOwnedLinkedKs2(", StringComparison.Ordinal)
            ..host.IndexOf("private void AttachOwnedKs2CloseGuard(", StringComparison.Ordinal)];
        var match = open.IndexOf("!ReferenceEquals(target.Cursor, overview.ScopedOverviewCursor)", StringComparison.Ordinal);
        var navigate = open.IndexOf("StaleTarget() || !EmbeddedEditor.TryCommitWorkspaceNavigation() || StaleTarget()", StringComparison.Ordinal);
        var release = open.IndexOf("CloseEditorGroupReport(visit, refresh: false);", StringComparison.Ordinal);
        var own = open.IndexOf("if (target.FromTree && target.ReportLines is null && target.Act.ContractId == _contractId && !target.Act.Signed)", StringComparison.Ordinal);
        var editable = open.IndexOf("EmbeddedEditor.TryStartOwnedTreeDraft(", StringComparison.Ordinal);
        var linked = open.IndexOf("await editor.BindOwnedLinkedSchema32ReadOnlyAsync", StringComparison.Ordinal);
        Assert.True(match >= 0 && navigate > match && release > navigate && own > release && editable > own && linked > editable);
        Assert.Contains("target.Act.Id <= 0", open[..navigate]);
        Assert.Contains("if (_creatingAct || _treeCommandPending || overview.IsBusy) return false;", open[own..editable]);
        Assert.Contains("target.OverviewDocumentId, _title, target.Act.Id, target.AgreementId, readFloor", open[editable..linked]);
        Assert.Contains("!StaleTarget() && visit == _groupPresentationVersion && EditorGroupHost.Content is null", open[editable..linked]);
        Assert.Contains("target.OverviewDocumentId, target.AgreementId, target.Act, readFloor, target.ReportLines", open[linked..]);

        var loading = Source("ActsEditorView.Loading.cs");
        var start = loading[loading.IndexOf("internal bool TryStartOwnedTreeDraft", StringComparison.Ordinal)
            ..loading.IndexOf("private sealed record OwnedLinkedAct", StringComparison.Ordinal)];
        Assert.Contains("IsLoaded && IsVisible && _scopedEditable", start);
        Assert.Contains("!OwnsEditor() || !CanOpen()",start);
        Assert.Contains("CanNavigateWorkspace || supersedeCleanRead && _loadingAct && !_building",start);
        Assert.Contains("!_actLoadRequired && !ActWritePending && !_exportInProgress && !ScopedActReadBlocked",start);
        Assert.Contains("!GridEditInteraction.HasLayoutBlockingEdit(ActGrid)",start);
        Assert.Contains("!supersedeCleanRead || _scopedHistoryReadback is null",start);
        Assert.Contains("_ownedLinkedAct is null",start);
        Assert.Contains("_connectionString == connection && _scopedReadNonce == nonce && _contractId == contractId",start);
        Assert.Contains("_scopedActAgreementId is long existing && existing != agreementId", start);
        Assert.Contains("var generation = _actLoadGeneration + 1;", start);
        Assert.Contains("_actLoadGeneration == generation && SelectedActId == actId", start);
        Assert.Contains("_loadingAct || !_loadFailed && _publishedActId == actId", start);
        Assert.Contains("_scopedActLaunchCursor?.IsCompletedContinuationOf(readFloor) == true", start);
        Assert.Contains("ScopedReadCursor?.IsCompletedContinuationOf(readFloor) == true", start);
    }

    [Fact]
    public void TheSameOwnedSnapshotProvesAgreementBeforeActDataAndBeforeUnchangedFastPath()
    {
        var loading = Source("ActsEditorView.Loading.cs");
        var scope = loading.IndexOf("return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>", StringComparison.Ordinal);
        var legal = loading.IndexOf("SqlServerKsExplicitGroups.AgreementId(conn,tx,contractId,ct)!=agreement", scope, StringComparison.Ordinal);
        var reuse = loading.IndexOf("if(checkpoint.Unchanged)", scope, StringComparison.Ordinal);
        var read = loading.IndexOf("ResolveRequestedAct(acts,requestedId,exactRequested)", scope, StringComparison.Ordinal);
        var inputs = loading.IndexOf("ReadScopedActInputs(conn,tx,contractId,id", scope, StringComparison.Ordinal);
        Assert.True(scope >= 0 && legal > scope && reuse > legal && read > reuse && inputs > read);
        Assert.Contains("var readModel=editable ? new SqlKsReadModel(conn,tx,contractId,acts) : null",loading);
        Assert.Contains("readModel is not null && sheet is not null && details is { ContractLocked:false }",loading);
        Assert.Contains("ReadScopedActInputs(conn,tx,contractId,id,sheet,details,totals,acts,ct,checkpoint.EnabledKinds,readModel,readPhase)",loading);
        Assert.Contains("ScopedCanSubmit => ScopedCommandReady && _scopedInputs is not null && !_signed;",
            Source("ActsEditorView.ScopedWrites.cs"));
        Assert.Contains("ScopedAgreementId:expectedAgreementId", loading[reuse..read]);
        Assert.Contains("ScopedAgreementId:expectedAgreementId", loading[inputs..]);
    }

    [Fact]
    public void ExportAndKs3PreviewRetainThePinnedAgreement()
    {
        var export = Source("ActsEditorView.Export.cs");
        var proof = export.IndexOf("if (expectedAgreementId is long agreement && rendered.Any(p => p.Scope.LegalAgreementId != agreement))", StringComparison.Ordinal);
        var stage = export.IndexOf("ExportFilePublication.Stage(destination,", StringComparison.Ordinal);
        Assert.True(proof >= 0 && stage > proof);
        Assert.Contains("expectedAgreementId != _scopedActAgreementId", export);
        Assert.Contains("var expectedAgreementId = _scopedActAgreementId;", export);
        // Group preview is owned by the tree; its independent cursor and agreement are pinned there.
        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("member:member,liveCursor:CurrentReportFloor", tree);
        Assert.Contains("expectedAgreementId:scope.LegalAgreementId", tree);
        var group = Source("KsGroupReportWindow.xaml.cs");
        var read = group.IndexOf("await SqlServerKsPrintData.ReadOwnedActAsync", StringComparison.Ordinal);
        var check = group.IndexOf("package.Scope.LegalAgreementId != agreement", StringComparison.Ordinal);
        var publish = group.IndexOf("return package;", StringComparison.Ordinal);
        Assert.True(read >= 0 && check > read && publish > check);
    }

    [Fact]
    public void FreshWritableInputsAndTheCommonQueueRequireThePinnedAgreement()
    {
        var creation = Source("ActsEditorView.CreateAct.cs");
        var create = creation.IndexOf("var basis=await SqlActLifecycleCommand.CaptureCreationAsync", StringComparison.Ordinal);
        var dialog = creation.IndexOf("var period=KsCreateActDialog.Show", create, StringComparison.Ordinal);
        var queue = creation.IndexOf("await BeginScopedActWrite(", dialog, StringComparison.Ordinal);
        Assert.Contains("displayedScope.LegalAgreementId != shownAgreement", creation[..create]);
        Assert.Contains("basis.AgreementId != agreement || basis.Scope.LegalAgreementId != agreement", creation[create..dialog]);
        Assert.Contains("expectedAgreementId == _scopedActAgreementId", creation[..create]);
        Assert.Contains("!CurrentTarget()", creation[dialog..queue]);

        var writes = Source("ActsEditorView.ScopedWrites.cs");
        var extra = writes.IndexOf("var basis=await SqlActExtraCommand.CaptureForSheetAsync", StringComparison.Ordinal);
        var extraReturn = writes.IndexOf("return basis;", extra, StringComparison.Ordinal);
        Assert.Contains("expectedAgreementId != _scopedActAgreementId", writes[extra..extraReturn]);
        Assert.Contains("basis.Header.Identity.AgreementId != agreement", writes[extra..extraReturn]);
        var write = writes.IndexOf("private Task BeginScopedActWrite(", StringComparison.Ordinal);
        var pending = writes.IndexOf("var pending=new ScopedPending(", write, StringComparison.Ordinal);
        Assert.Contains("command.DomainScope.TryGetMode(new(SqlWriteEntity.Agreement, agreement, SqlWriteScopeRole.Identity), out _)",
            writes[write..pending]);

        // Creation constructs its own plan; all other current KS-2 write families
        // take the exact agreement identity from the same charge/native scope as their CAS.
        Assert.Contains("new(SqlWriteEntity.Agreement,create.AgreementId,SqlWriteScopeRole.Identity)",
            Source("../GmcSmeta.Core/Db/SqlActLifecycleCommand.cs"));
        Assert.Contains("new(SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.Identity)",
            Source("../GmcSmeta.Core/Db/SqlActChargeCommand.cs"));
        foreach (var adapter in new[] {"Adjustment", "Charge", "Extra", "Lifecycle", "Properties", "Quantity", "Signature"})
        {
            var code = Source($"../GmcSmeta.Core/Db/SqlAct{adapter}Command.cs");
            if (adapter is not "Charge") Assert.Contains("SqlActChargeCommand.SharedScopeRequests(", code);
            var identityKeys = System.Text.RegularExpressions.Regex.Matches(code,
                @"new\(SqlWriteEntity\.Agreement,[^,\r\n]+,SqlWriteScopeRole\.Identity\)");
            Assert.Equal(adapter is "Charge" or "Lifecycle" ? 1 : 0, identityKeys.Count);
        }
        Assert.Contains("EmbeddedEditor.ShowActSelector(true);", Source("ContractActsWorkspace.OwnedKs2.cs"));
        Assert.Contains("SelectAct(item.Info.Id);", Source("ActsEditorView.xaml.cs"));
    }

    [Fact]
    public void RebindAndPrefetchedAndRecoveryReadsCannotDropTheLegalOwner()
    {
        var editor = Source("ActsEditorView.xaml.cs");
        Assert.Contains("_scopedActAgreementId = scopedAgreementId ?? (sameOwner && scopedEditable ? _scopedActAgreementId : null);", editor);
        var loading = Source("ActsEditorView.Loading.cs");
        Assert.Contains("var expectedAgreementId = _scopedActAgreementId;", loading);
        Assert.Contains("expectedAgreementId != _scopedActAgreementId", loading);
        Assert.Contains("expectedAgreementId: expectedAgreementId", loading);
        var publication = loading.IndexOf("loaded.ScopedAgreementId != expectedAgreementId", StringComparison.Ordinal);
        var edit = loading.IndexOf("_scopedInputs = loaded.ScopedInputs;", StringComparison.Ordinal);
        Assert.True(publication >= 0 && edit > publication);
        var poll = Source("ActsEditorView.ScopedFeed.cs");
        Assert.Contains("var expectedAgreementId = _scopedActAgreementId;", poll);
        Assert.Contains("expectedAgreementId == _scopedActAgreementId", poll);
        Assert.Contains("expectedAgreementId: expectedAgreementId", poll);
        Assert.Contains("if (loaded.ScopedAgreementId != expectedAgreementId)", poll);
    }
}
