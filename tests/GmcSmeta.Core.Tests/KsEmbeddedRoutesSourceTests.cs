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
        Assert.Contains("if (!_bound || !IsLoaded || !IsVisible || _allActs is not null) return;", workspace);
        Assert.Contains("var progress = mode == \"progress\";", workspace);
        Assert.Contains("EmbeddedEditor.ScopedReadCursor is not { IsPartial: false } cursor", workspace);
        Assert.Contains("_ownedProgressEpoch = cursor.ProtocolEpoch;", workspace);
        Assert.Contains("await RefreshOwnedProgressAsync(nonce);", workspace);
        Assert.Contains("SettingsButton.Visibility = _ownedKs2Nonce is null || acts ? Visibility.Visible : Visibility.Collapsed;", workspace);
        Assert.Contains("SettingsButton.IsEnabled = CanOpenSettings", workspace);
        var ownedWorkspace = Source("ContractActsWorkspace.OwnedKs2.cs");
        var admission = ownedWorkspace.IndexOf("RequireOwnedFixtureTarget", StringComparison.Ordinal);
        var binding = ownedWorkspace.IndexOf("BindOwnedSchema32EditableAsync", StringComparison.Ordinal);
        Assert.True(admission >= 0 && binding > admission);
        Assert.Contains("launchCursor.IsPartial || contractId <= 0", ownedWorkspace);
        Assert.Contains("!prior.IsCompletedContinuationOf(launchCursor)", ownedWorkspace);
        var rebind = ownedWorkspace.IndexOf("EmbeddedEditor.AdmitOwnedWorkspaceLaunch(connection, nonce, contractId, title, launchCursor)", StringComparison.Ordinal);
        var hostAdvance = ownedWorkspace.IndexOf("_ownedKs2LaunchCursor = launchCursor;", rebind, StringComparison.Ordinal);
        Assert.True(rebind >= 0 && hostAdvance > rebind);
        var treeRefresh = ownedWorkspace.IndexOf("_allActs?.RequestRefresh();",hostAdvance,StringComparison.Ordinal);
        Assert.True(treeRefresh>hostAdvance);
        Assert.Contains("overview.OwnedLaunchCursor = () => _ownedKs2LaunchCursor;",ownedWorkspace);
        Assert.Contains("ReferenceEquals(launch,_ownedKs2LaunchCursor)",ownedWorkspace);
        Assert.Contains("launch is null || !cursor.IsCompletedContinuationOf(launch)",ownedWorkspace);
        var publishProgress=ownedWorkspace.IndexOf("PublishProgress(summary, result.Extras!",StringComparison.Ordinal);
        var verifyProgress=ownedWorkspace.IndexOf("if (!CanContinuePublication())",publishProgress,StringComparison.Ordinal);
        Assert.Contains("ReferenceEquals(_ownedProgressObserved, result.Checkpoint.Cursor) && ReachesLiveParent(result.Checkpoint.Cursor)",ownedWorkspace);
        var progressCursor=ownedWorkspace.IndexOf("_ownedProgressCursor = result.Checkpoint.Cursor;",publishProgress,StringComparison.Ordinal);
        Assert.True(publishProgress>=0 && verifyProgress>publishProgress && progressCursor>verifyProgress);
        var hostCommandGate = ownedWorkspace.IndexOf("if (_creatingAct || _treeCommandPending || _allActs?.IsMutating == true)", StringComparison.Ordinal);
        Assert.True(hostCommandGate >= 0 && hostCommandGate < rebind);
        var ownerGate = ownedWorkspace.IndexOf("internal void AdmitOwnedWorkspaceLaunch(", StringComparison.Ordinal);
        var reuse = ownedWorkspace.IndexOf("displayed.IsCompletedContinuationOf(launchCursor)", ownerGate, StringComparison.Ordinal);
        var navigation = ownedWorkspace.IndexOf("if (!TryCommitWorkspaceNavigation())", ownerGate, StringComparison.Ordinal);
        var refresh = ownedWorkspace.IndexOf("BindOwnedSchema32EditableAsync(connection, nonce, contractId, title, SelectedActId, launchCursor)", ownerGate, StringComparison.Ordinal);
        Assert.True(ownerGate >= 0 && reuse > ownerGate && navigation > reuse && refresh > navigation);
        Assert.Contains("launchCursor.IsPartial || !_scopedEditable || _scopedReadNonce != nonce", ownedWorkspace[ownerGate..reuse]);
        Assert.Contains("_connectionString != connection || _contractId != contractId || _ownedLinkedAct is not null", ownedWorkspace[ownerGate..reuse]);
        Assert.Contains("draft.ContractId!=contractId || draft.AgreementId<=0 || draft.ActId<=0",ownedWorkspace);
        Assert.Contains("!launchCursor.IsCompletedContinuationOf(draft.Cursor)",ownedWorkspace);
        Assert.Contains("BindOwnedSchema32EditableAsync(connection, nonce, contractId, title, draft?.ActId??0,",ownedWorkspace);
        Assert.Contains("launchCursor,draft?.AgreementId);",ownedWorkspace);
        Assert.Contains("ReferenceWindowOperation.ProtectAncestorClose(host, GuardOwnedKs2Close,",ownedWorkspace);
        Assert.Contains("includeWindow: true",ownedWorkspace);
        Assert.Contains("_ownedKs2AncestorCloseGuard?.Dispose();",ownedWorkspace);
        Assert.Contains("host.Closed += OwnedKs2HostClosed", ownedWorkspace);
        Assert.Contains("host.Closed -= OwnedKs2HostClosed", ownedWorkspace);
        Assert.Contains("Unloaded += (_, _) => ReleaseOwnedKs2CloseGuardIfSettled();", ownedWorkspace);
        Assert.Contains("if (!IsLoaded) ReleaseOwnedKs2CloseGuardIfSettled();", ownedWorkspace);
        Assert.Contains("_creatingAct || _treeCommandPending || _allActs?.IsMutating == true || EmbeddedEditor.HasPendingOwnedKs2Outcome", ownedWorkspace);
        Assert.Contains("if (!HasPendingOwnedWorkspaceOutcome) DetachOwnedKs2CloseGuard();", ownedWorkspace);
        var closeGate = ownedWorkspace.IndexOf("private void GuardOwnedKs2Close(", StringComparison.Ordinal);
        var pendingGate = ownedWorkspace.IndexOf("if (!HasPendingOwnedWorkspaceOutcome)", closeGate, StringComparison.Ordinal);
        var cancelClose = ownedWorkspace.IndexOf("args.Cancel = true;", pendingGate, StringComparison.Ordinal);
        Assert.True(closeGate >= 0 && pendingGate > closeGate && cancelClose > pendingGate);
        Assert.Contains("ReportPendingOwnedKs2Close(_creatingAct || _treeCommandPending || _allActs?.IsMutating == true)", ownedWorkspace);
        Assert.Contains("ActWritePending || _scopedPending is not null || _actLoadRequired", ownedWorkspace);
        Assert.Contains("args.Cancel = true;", ownedWorkspace);
        Assert.Contains("ScopedChargeHasPendingInput() || GridEditInteraction.HasPendingEdit(ActGrid)", ownedWorkspace);
        var editor = Source("ActsEditorView.xaml.cs");
        Assert.Contains("private bool ScopedActReadBlocked", editor);
        Assert.Contains("(_scopedPending is not null || ScopedChargeHasPendingInput())", editor);
        var refreshGate = editor[editor.IndexOf("public void RefreshFromServer()", StringComparison.Ordinal)..editor.IndexOf("internal static bool CanReuseActOnReturn", StringComparison.Ordinal)];
        Assert.True(refreshGate.IndexOf("reconcileOnly:true", StringComparison.Ordinal) < refreshGate.IndexOf("TryCommitEditor(ActGrid)", StringComparison.Ordinal));
        Assert.Contains("if (ActWritePending || ScopedActReadBlocked) return;", refreshGate);
        var tab = editor[editor.IndexOf("internal async void RefreshOnTabReturn()", StringComparison.Ordinal)..];
        Assert.True(tab.IndexOf("|| ScopedActReadBlocked) return;", StringComparison.Ordinal) < tab.IndexOf("if (_resumeActId.HasValue)", StringComparison.Ordinal));
        var selection = editor[editor.IndexOf("public void SelectAct(long actId)", StringComparison.Ordinal)..editor.IndexOf("private void SyncActSelector()", StringComparison.Ordinal)];
        Assert.True(selection.IndexOf("TryCommitEditor(ActGrid)", StringComparison.Ordinal) < selection.IndexOf("ActWritePending || ScopedActReadBlocked)", StringComparison.Ordinal));
        var loader = Source("ActsEditorView.Loading.cs");
        Assert.Contains("ScopedActReadBlocked || _resumeActId is not long id", loader);
        Assert.Contains("(!requiredReadback && ScopedActReadBlocked)", loader);
    }

    [Fact]
    public void OwnedKs3RoutesOnlyExactLinkedSourceThroughOwnedReadOnlyConsumer()
    {
        var overview = Source("AllContractActsWindow.xaml.cs");
        var start = overview.IndexOf("private void OpenSelected", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = overview.IndexOf("private bool OpenGroupKs3", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var tree = overview[start..end];
        var owned = tree.IndexOf("TryOpenOwnedAct(act)", StringComparison.Ordinal);
        var legacy = tree.IndexOf("ActRequested is not", StringComparison.Ordinal);
        Assert.True(owned >= 0 && legacy > owned);
        Assert.Contains("return;", tree[owned..legacy]);
        Assert.Contains("(requested, lines, printCursor) => TryOpenOwnedAct(requested, cursor, key, lines, printCursor)", overview);

        var navigation = Source("AllContractActsWindow.Selection.cs");
        Assert.Contains("_scopedCursor is not { IsPartial: false } cursor", navigation);
        Assert.Contains("!ReferenceEquals(cursor, shownReportCursor)", navigation);
        Assert.Contains("printCursor?.IsCompletedContinuationOf(shownReportCursor) != true", navigation);
        Assert.Contains("RequiredOverviewCursor(cursor, _scopedOverviewFeedCursor, printCursor)", navigation);
        Assert.Contains("floor?.IsCompletedContinuationOf(cursor) != true", navigation);
        Assert.Contains("!ReferenceEquals(scope, _scopedBasis?.Scope)", navigation);
        Assert.Contains("a.Id == requested.Id && a.ContractId == requested.ContractId", navigation);
        Assert.Contains("g.Key == shownGroup", navigation);
        var sameDisplayedAct = navigation.IndexOf("shownReportCursor is not null && (act != requested || shownReportLines is null)", StringComparison.Ordinal);
        var dispatch = navigation.IndexOf("if (!open(new(", StringComparison.Ordinal);
        Assert.True(sameDisplayedAct >= 0 && sameDisplayedAct < dispatch);

        Assert.Contains("OpenOwnedReadOnlyAct is not { } open", navigation);
        Assert.Contains("if (_scopedNonce is not null || report.IsScopedReadOnly", navigation);

        var report = Source("KsGroupReportWindow.xaml.cs");
        Assert.Contains("package.ReadCursor is not { IsPartial:false } printCursor", report);
        Assert.Contains("OpenOwnedReadOnlyAct?.Invoke(act, package.LinesFor(act.Id), printCursor)", report);
        Assert.Contains("IsScopedReadOnly && (package.ReadCursor is not { IsPartial:false } || package.ReadKinds is null)", report);
        Assert.True(report.IndexOf("await Task.WhenAll(actsPaint, previousPaint);", StringComparison.Ordinal) <
            report.IndexOf("_package=package;", StringComparison.Ordinal));
        Assert.Contains("Откройте КС-3 заново из актуального списка", report);
        Assert.Contains("TryOwnedGroupActions", report);
        Assert.Contains("TryOwnedGroupActions?.Invoke(package, GroupActionsButton)", report);
        Assert.Contains("TryOwnedGroupActions = (package, anchor)", overview);
        Assert.Contains("SqlKsGroupCommand.MatchesDisplayedReport(scope, group, package.Scope, package.Report)", overview);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", overview);
        Assert.Contains("package.ReadKinds?.Contains(SqlKsGroupCommand.FixtureKind) == true", overview);
        Assert.Contains("HasGroupWriteSnapshot(scope)", overview);
        Assert.Contains("cursor.IsPartial || contractId<=0", report);
        Assert.Contains("KsWorkspaceProjection.GroupKey(member),key,StringComparison.Ordinal", report);
        Assert.Contains("forceGroup:true,expectedGroup:key", report);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(cursor,live)", report);
        Assert.Contains("var floor = ReadFloor();", report);
        Assert.Contains("ReadOwnedActAsync(cs,nonce,floor,contractId,member.Id", report);
        Assert.Contains("ReadOwnedGroupAsync(cs,nonce,floor,contractId,key,selected,token)", report);
        Assert.Contains("if (_closed || !ReferenceEquals(cursor,_scopedCursor)) return null;", overview);
        Assert.Contains("RequiredOverviewCursor(cursor,_scopedOverviewFeedCursor,launch)", overview);
        Assert.Contains("member:member,liveCursor:CurrentReportFloor", overview);
        Assert.Contains("expectedAgreementId:scope.LegalAgreementId", overview);
        Assert.Contains("memberActId.HasValue && member is null", overview);
        var load = report[report.IndexOf("private async Task ReadInitialReportAsync(", StringComparison.Ordinal)..
            report.IndexOf("private static void ShowDeduction(", StringComparison.Ordinal)];
        const string floorGuard = "!package.ReadCursor!.IsCompletedContinuationOf(_scopedReadFloor!.Invoke())";
        var floor = load.IndexOf(floorGuard, StringComparison.Ordinal);
        var firstFloor = load.IndexOf("if (!CanContinue()) return;", StringComparison.Ordinal);
        var bind = load.IndexOf("OpeningGridRows.BindReadOnly(ActGrid, r.Acts, CanContinue", StringComparison.Ordinal);
        Assert.Contains("OpeningGridRows.BindReadOnly(PreviousGrid, r.Previous, CanContinue", load);
        Assert.Contains("await Task.WhenAll(actsPaint, previousPaint);", load);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource, actsSource)", load);
        Assert.Contains("ReferenceEquals(PreviousGrid.ItemsSource, previousSource)", load);
        var terminalPolicy = load.IndexOf("bool CanPublish() => CanContinue()", StringComparison.Ordinal);
        var lastFloor = load.IndexOf("if (!SetExportButtons(true, CanPublish, package) || !CanPublish()) return;", StringComparison.Ordinal);
        var publishPackage = load.IndexOf("_package=package;", StringComparison.Ordinal);
        Assert.True(floor >= 0 && floor < firstFloor && firstFloor < bind && bind < terminalPolicy &&
            terminalPolicy < lastFloor && lastFloor < publishPackage);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerKsPrintData.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var print = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerKsPrintData.cs"));
        var gate = print.IndexOf("!string.Equals(KsWorkspaceProjection.GroupKey(act),expectedGroup,StringComparison.Ordinal)", StringComparison.Ordinal);
        Assert.True(gate >= 0);
        Assert.True(print.IndexOf("return read(conn,tx,scope,cursor,kinds,ct);", gate, StringComparison.Ordinal) > gate);
    }

    [Fact]
    public void GroupCardAuthoritySurvivesOnlyItsOwnDialogAndChecksTheReleasedHost()
    {
        var tree = Source("AllContractActsWindow.xaml.cs");
        var gate = tree[tree.IndexOf("private bool TryBeginGroupMutation(", StringComparison.Ordinal)..
            tree.IndexOf("private async Task FinishGroupMutationAsync", StringComparison.Ordinal)];
        var card = gate.IndexOf("cardCurrent?.Invoke() == false", StringComparison.Ordinal);
        var close = gate.IndexOf("CloseGroupReport();",StringComparison.Ordinal);
        var released = gate.IndexOf("IsGroupHostReleased?.Invoke() != true",StringComparison.Ordinal);
        var acquire = gate.IndexOf("_mutating = _loading = true;",StringComparison.Ordinal);
        Assert.True(card >= 0 && close > card && released > close && acquire > released);
        Assert.Contains("IsGroupHostReleased = () => CurrentGroupHost() && EditorGroupHost.Content is null",Source("ContractActsWorkspace.OwnedKs2.cs"));
        foreach (var file in new[] {"InitialCosts","Deductions"})
            Assert.Contains("TryBeginGroupMutation(cardCurrent)", Source("AllContractActsWindow." + file + ".cs"));
        var groups=Source("AllContractActsWindow.Groups.cs");
        Assert.Contains("EditGroupNumber(group, cardCurrent)",groups);
        Assert.Contains("true, date.Date, cardCurrent)",groups);
        Assert.Contains("date, cardCurrent);",groups);
        Assert.Contains("DissolveSelectedGroup(group, cardCurrent)",groups);
        Assert.Contains("AppendMarkedMergeCommand(menu, StillCurrent, cardCurrent)",groups);
        Assert.Contains("if (began) await FinishGroupMutationAsync();",groups);
    }

    [Fact]
    public void LinkedOwnedActChecksAgreementAndExactSourceInsideItsSnapshot()
    {
        var source = Source("ActsEditorView.Loading.cs");
        var binding = source.IndexOf("BindOwnedLinkedSchema32ReadOnlyAsync", StringComparison.Ordinal);
        Assert.True(binding >= 0);
        var bindEnd = source.IndexOf("internal sealed record ActReadContext", binding, StringComparison.Ordinal);
        Assert.True(bindEnd > binding);
        var admission = source[binding..bindEnd];
        Assert.Contains("RequireOwnedFixtureTarget", admission);
        Assert.Contains("expectedCursor.IsPartial", admission);
        Assert.Contains("exactAct: true, scopedReadNonce: nonce", admission);
        Assert.DoesNotContain("scopedEditable: true", admission);
        Assert.Contains("SqlServerActs.ActInfo expectedAct", admission);
        Assert.Contains("expectedAct.ContractId", admission);
        Assert.Contains("expectedAct.Id", admission);


        var snapshot = source.IndexOf("private static Task<ActLoadSnapshot> ReadOwnedActSnapshotAsync", StringComparison.Ordinal);
        Assert.True(snapshot >= 0);
        var proof = source.IndexOf("membershipOnly: true", snapshot, StringComparison.Ordinal);
        var read = source.IndexOf("ReadActProjection(", snapshot, StringComparison.Ordinal);
        Assert.True(proof > snapshot && read > proof);
        var gate = source[snapshot..read];
        Assert.Contains("cursor.IsCompletedContinuationOf(target.Cursor)", gate);
        Assert.Contains("scope.LegalAgreementId != target.AgreementId", gate);
        Assert.Contains("a.ContractId == target.SourceDocumentId && a.Id == target.ActId", gate);
        var readResult = source.IndexOf("loaded = prefetched ??", StringComparison.Ordinal);
        var exactOriginal = source.IndexOf("openingMember.Selected != linked.ExpectedAct", StringComparison.Ordinal);
        var select = source.IndexOf("ReadOpeningActMember(contractId, loaded.ActId, loaded.Sheet, loaded.Details, loaded.Acts,",
            readResult, StringComparison.Ordinal);
        Assert.True(select > readResult && exactOriginal > select);
        Assert.Contains("var requireLinkedMember = linked is not null && _publishedActId == 0;", source[readResult..exactOriginal]);
        var publish = source.IndexOf("ApplyActSnapshot(loaded, LoadOwnerCurrent);", StringComparison.Ordinal);
        Assert.True(readResult >= 0 && exactOriginal > readResult && publish > exactOriginal);
        Assert.Contains("if (linked is not null && _publishedActId == 0)", source[readResult..publish]);
        Assert.Contains("(expectedAct.ExplicitKs3Group, expectedAct.ExplicitKs3Date)", admission);
        Assert.Contains("linkedGroup = (member.ExplicitKs3Group, member.ExplicitKs3Date);", gate);
        var groupProof = source.IndexOf("loaded.LinkedGroup != linked.ExpectedGroup", exactOriginal,
            StringComparison.Ordinal);
        Assert.True(groupProof > exactOriginal && groupProof < publish);
        Assert.Contains("linked.ExpectedReportLines is not null && !loaded.LinkedReportLinesConfirmed", source[groupProof..publish]);
        Assert.Contains("SqlServerKsPrintData.RequireLinkedReportLines(conn,tx,contractId,target.ActId,reportLines,ct)", gate);
        Assert.Contains("requireLinkedReportProof:linked?.ExpectedReportLines is not null && _publishedActId == 0", source);
        Assert.Contains("requireLinkedReportProof: linked?.ExpectedReportLines is not null && _publishedActId == 0",
            Source("ActsEditorView.ScopedFeed.cs"));


    }


    [Fact]
    public void LinkedReportProofAlsoChecksTheSheetBeforeCompletingTheSnapshot()
    {
        var source = Source("ActsEditorView.Loading.cs");
        var sheet = source.IndexOf("var (sheet,details,shared)=ReadActProjection(conn,contractId,id,totals,rules,ct,tx,32,positionTotals)", StringComparison.Ordinal);
        var proof = source.IndexOf("SqlServerKsPrintData.SameLinkedReportSheet", StringComparison.Ordinal);
        var publishProof = source.IndexOf("linkedReportLinesConfirmed = true", StringComparison.Ordinal);
        Assert.True(sheet >= 0 && proof > sheet && publishProof > proof);
        Assert.Contains("requireLinkedReportProof && linked?.ExpectedReportLines", source[sheet..proof]);
    }

    [Fact]
    public void LinkedReportSheetRequiresEveryClosedRowAndAllowsSubsectionsAndExtras()
    {
        static GmcSmeta.Core.Db.SqlServerKsPrintData.Line Print(long position, long id, long system, decimal qty, bool extra) =>
            new(7, "Раздел", "Материал", "шт", "source", qty, 10m, 4m, extra, SystemId: system)
            { Witness = new(position, id, null, null, null, null) };
        static GmcSmeta.Core.Db.SqlServerActs.ActSheetRow Row(long position, long? id, long system, decimal qty, bool extra) =>
            new(position, system, "different view number", "Материал", "шт", 0m, 0m, 0m, extra,
                "", id, qty, "", 10m, 4m, 0m, 0m, false);

        var expected = new[] { Print(1, 21, 2, 2m, false), Print(2, 22, 3, 3m, true) };
        var first = Row(1, 21, 2, 2m, false);
        var extra = Row(2, 22, 3, 3m, true);
        var unclosed = Row(3, null, 2, 0m, false);
        bool Matches(params GmcSmeta.Core.Db.SqlServerActs.ActSheetRow[] positions)
        {
            var numbered = GmcSmeta.Core.Domain.KsActSheetProjection.NumberRows(
                new (long, string, long)[] { (2, "Раздел", 0), (3, "Подраздел", 2) }, positions, false);
            return GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportSheet(expected, numbered.Rows, default);
        }

        Assert.True(Matches(first, unclosed, extra));
        Assert.False(Matches(first, unclosed)); // Linked print row hidden by the root-only editor query.
        Assert.False(Matches(first, unclosed, extra with { LineId = 99 }));
        Assert.False(Matches(first, extra with { PositionId = 3 }));
        Assert.False(Matches(first, extra with { SystemId = 2 }));
        Assert.False(Matches(first, extra, extra));
        Assert.False(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportSheet(
            new[] { expected[0], Print(1, 23, 2, 2m, false) }, new[] { first, first with { LineId = 23 } }, default));
        Assert.False(Matches(first with { LineQty = 1m }, extra with { LineQty = 4m })); // Equal total.
    }

    [Fact]
    public void LinkedReportLinesRejectEqualAggregateChangesAndMissingNativeEvidence()
    {
        static GmcSmeta.Core.Db.SqlServerKsPrintData.Line Row(long position, long line, decimal qty) =>
            new GmcSmeta.Core.Db.SqlServerKsPrintData.Line(7, "Система", "Материал", "шт", "",
                qty, 10m, 0m, false, SystemId: 2)
            {
                Witness = new GmcSmeta.Core.Db.SqlServerKsPrintData.LineWitness(position, line,
                    BitConverter.DoubleToInt64Bits((double)qty), BitConverter.DoubleToInt64Bits(10),
                    BitConverter.DoubleToInt64Bits(0), null)
            };
        var first = Row(1, 21, 2m);
        var second = Row(2, 22, 3m);
        var expected = new[] { first, second };
        Assert.True(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportLines(7, expected, expected.ToArray()));
        Assert.False(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportLines(7, expected, new[] { Row(1, 21, 1m), Row(2, 22, 4m) }));
        Assert.False(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportLines(7, expected, new[] { Row(1, 99, 2m), second }));
        Assert.False(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportLines(7, expected, new[] { first with { Witness = first.Witness!.Value with { Formula = "" } }, second }));
        Assert.False(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportLines(7, expected, new[] { first with { Witness = first.Witness!.Value with { QuantityBits = first.Witness.Value.QuantityBits + 1 } }, second }));
        Assert.False(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportLines(7, new[] { first with { Witness = null } }, new[] { first with { Witness = null } }));
        Assert.False(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportLines(8, expected, expected));
        Assert.False(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportLines(7, expected, new[] { first }));
        Assert.False(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportLines(7, expected, new[] { second, first }));
        Assert.True(GmcSmeta.Core.Db.SqlServerKsPrintData.SameLinkedReportLines(7,
            Array.Empty<GmcSmeta.Core.Db.SqlServerKsPrintData.Line>(), Array.Empty<GmcSmeta.Core.Db.SqlServerKsPrintData.Line>()));
    }

    [Fact]
    public void OwnedWorkspaceMountsTreeAndNavigatesLinkedActWithoutLegacyBind()
    {
        var host = Source("ContractActsWorkspace.OwnedKs2.cs");
        Assert.Contains("AllContractActsWindow.CreateOwnedSchema32(_connectionString, nonce", host);
        Assert.Contains("overview.CanMutate = () =>", host);
        Assert.Contains("CurrentGroupHost() && EmbeddedEditor.TryCommitWorkspaceNavigation() && CurrentGroupHost()", host);
        Assert.Contains("overview.ReportInvalidated +=", host);
        Assert.Contains("overview.MutationCompleted +=", host);
        Assert.Contains("overview.TryOpenMutationResult()", host);
        Assert.Contains("if (_creatingAct || _treeCommandPending || _allActs?.IsMutating == true)", host);
        Assert.Contains("!report.IsScopedReadOnly", host);
        Assert.Contains("!ReferenceEquals(target.Cursor, overview.ScopedOverviewCursor)", host);
        Assert.Contains("var targetFloor = target.ReadFloor ?? target.Cursor;", host);
        Assert.Contains("!targetFloor.IsCompletedContinuationOf(target.Cursor)", host);
        Assert.Contains("targetFloor.IsCompletedContinuationOf(launchFloor)", host);
        Assert.Contains("StaleTarget() || !EmbeddedEditor.TryCommitWorkspaceNavigation() || StaleTarget()", host);
        Assert.Contains("editor.BindOwnedLinkedSchema32ReadOnlyAsync", host);
        Assert.Contains("target.OverviewDocumentId, target.AgreementId, target.Act, readFloor, target.ReportLines", host);
        Assert.Contains("ShowEditorGroupReport(report);", host);
        Assert.DoesNotContain("CreateOwnedKsWindow", host);
        Assert.DoesNotContain("popup.Show()", host);
        var linkedPopup = host[host.IndexOf("private bool OpenOwnedLinkedKs2(", StringComparison.Ordinal)
            ..host.IndexOf("private void AttachOwnedKs2CloseGuard(", StringComparison.Ordinal)];
        Assert.Contains("_ownedKs2LaunchCursor is not { IsPartial: false } launchFloor", linkedPopup);
        Assert.Contains("targetFloor.IsCompletedContinuationOf(launchFloor) ? targetFloor", linkedPopup);
        Assert.Contains("launchFloor.IsCompletedContinuationOf(targetFloor) ? launchFloor : null", linkedPopup);
        Assert.Contains("if (readFloor is null) return false;", linkedPopup);
        var hostFloor = linkedPopup.IndexOf("!ReferenceEquals(launchFloor, _ownedKs2LaunchCursor)", StringComparison.Ordinal);
        var beforeShow = linkedPopup.IndexOf("if (StaleTarget() || !EmbeddedEditor.TryCommitWorkspaceNavigation()",
            StringComparison.Ordinal);
        Assert.True(hostFloor >= 0 && beforeShow > hostFloor);
        var unhook = linkedPopup.IndexOf("editor.Loaded -= load;", StringComparison.Ordinal);
        var recheck = linkedPopup.IndexOf("if (!StillInstalled() || !editor.IsVisible)",
            StringComparison.Ordinal);
        var bind = linkedPopup.IndexOf("await editor.BindOwnedLinkedSchema32ReadOnlyAsync", StringComparison.Ordinal);
        Assert.True(unhook >= 0 && recheck > unhook && bind > recheck);
        Assert.Contains("CloseEditorGroupReport(visit, refresh: false);", linkedPopup[recheck..bind]);
        Assert.Contains("editor.Unloaded += (_, _) => editor.Loaded -= load;", linkedPopup);
        Assert.Contains("EditorGroupHost.Content = editor;", linkedPopup);
        Assert.Contains("ReferenceEquals(EditorGroupHost.Content, editor)", linkedPopup);
        Assert.Contains("visit == _groupPresentationVersion", linkedPopup);
        Assert.Contains("EmbeddedEditor.Visibility = Visibility.Collapsed;", linkedPopup);
        Assert.Contains("EditorGroupHost.Visibility = Visibility.Visible;", linkedPopup);
        var workspace = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("Unloaded += (_, _) => { SuspendEditorGroupReport();", workspace);
        Assert.Contains("SuspendEditorGroupReport();", workspace);
        Assert.Contains("var visit = ++_groupPresentationVersion;", Source("ContractActsWorkspace.GroupReport.cs"));
        Assert.Contains("if (!installed)", linkedPopup);

        Assert.DoesNotContain("editor.Bind(", host);
        Assert.DoesNotContain("BindOwnedSchema32ReadOnlyAsync", host);
        var view = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("_scopedGroupEnabled=editable;", view);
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
        Assert.Contains("var exactRequested = _exactOverviewActId == requested || (_scopedReadNonce is not null && requested > 0);", loader);
        var guard = loader.IndexOf("if (exactRequested && !acts.Any(a => a.Id == requestedId))", StringComparison.Ordinal);
        var fallback = loader.IndexOf("KsWorkspaceProjection.ResolveActId(acts, requestedId)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && fallback > guard);
    }

    [Fact]
    public void GroupReportUsesExistingControlAndCancelsWhenLeavingHost()
    {
        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("new KsGroupReportWindow(_connectionString, sourceDocumentId ?? _contractId, key, scope.Revision,", tree);
        Assert.Contains("memberActId: memberActId);", tree);
        Assert.Contains("report.EmbeddedSourceCurrent = () => CanUseTree && ReferenceEquals(scope, _scope) && _selectedGroupKey == key;", tree);
        Assert.Contains("open(this, report);", tree);
        Assert.Contains("return report.IsEmbeddedInstalled;", tree);
        var host = Source("ContractActsWorkspace.GroupReport.cs");
        Assert.Contains("EditorGroupHost.Content = report;", host);
        Assert.Contains("report.Dispose();", host);
        Assert.Contains("EmbeddedEditor.Visibility = Visibility.Visible;", host);
        Assert.Contains("EmbeddedEditor.RefreshOnTabReturn();", host);
        Assert.Contains("overview.TryOpenReportAct(report, act)", host);
        Assert.Contains("overview.TryOpenReportActions(report, anchor)", host);
        var workspace = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("overview.ReportRequested += (_, group) => ShowEditorGroupReport(group)", workspace);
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
        Assert.Contains("() => EditGroupNumber(group, cardCurrent)", groups);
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
        Assert.Contains("ReferenceEquals(CurrentSettingsTarget(sender), target)", host);
        Assert.Contains("new KsRequisitesWindow(target.Connection, target.Document, LegacyTargetCurrent)", host);
        Assert.Contains("bool LegacyTargetCurrent() => _ownedKs2Nonce is null && _bound && IsLoaded && IsVisible", host);
        Assert.Contains("target.Connection == _connectionString && target.Document == _contractId", host);
        Assert.Contains("ReferenceEquals(target.Overview, _allActs)", host);
    }

    [Fact]
    public void OwnedSettingsPinPrintAndInitialCostsToTheirOwnWorkspace()
    {
        var commands = Source("ContractActsWorkspace.Commands.cs");
        var host = Source("ContractActsWorkspace.xaml.cs");
        var tree = Source("AllContractActsWindow.ActCommands.cs");
        var initial = Source("AllContractActsWindow.InitialCosts.cs");
        Assert.Contains("ActsPage.IsVisible &&", commands);
        Assert.Contains("EditorGroupHost.Content is null ?", commands);
        Assert.Contains("EditorGroupHost.IsVisibleChanged += (_, _) => SettingsButton.IsEnabled = CanOpenSettings;", host);
        Assert.Contains("SettingsButton.Visibility = _ownedKs2Nonce is null || acts ? Visibility.Visible : Visibility.Collapsed;", host);
        Assert.Contains("x:Name=\"SettingsButton\" IsEnabled=\"False\"", Source("ContractActsWorkspace.xaml"));
        Assert.Contains("_allActs?.CaptureInitialCostsScope() is not null", commands);
        Assert.Contains("RequisitesMenuItem.IsEnabled = target is { ScopedNonce: null } or { PrintScope: not null } or { ViewReportRequisites: not null };", commands);
        Assert.Contains("current.ObjectId == print.ObjectId && current.AgreementId == print.AgreementId", host);
        Assert.Contains("target.ScopedNonce == _ownedKs2Nonce", commands);
        Assert.Contains("ReferenceEquals(overview.ScopedOverviewCursor, target.Cursor)", commands);
        Assert.Contains("overview.RequestInitialCosts(scope, OwnedTargetCurrent);", commands);
        Assert.Contains("hostCurrent?.Invoke() != false", tree);
        Assert.Contains("cardCurrent?.Invoke() == false", initial);
        Assert.Contains("TryBeginGroupMutation(cardCurrent)", initial);
        Assert.Contains("SqlKsGroupCommand.CorrectInitialOwnedSchema32(_scopedNonce!", initial);
    }

    [Fact]
    public void SavedOwnedReportOffersInitialCostsThroughTheSameWriter()
    {
        var settings = Source("ContractActsWorkspace.Commands.cs");
        Assert.Contains("_publishedGroupReport is { CanUseOwnedGroupActions: true } report", settings);
        Assert.Contains("ReferenceEquals(EditorGroupHost.Content, report) && report.SourceDocumentId == _contractId", settings);
        Assert.Contains("CaptureInitialCostsScope() is { Opening: null } scope && !scope.Acts.Any(a => a.Signed)", settings);
        Assert.Contains("EditorGroupHost.Content is null ? _allActs?.CaptureOwnedPrintRequisitesTarget(_contractId) : null", settings);
        Assert.Contains("ReferenceEquals(EditorGroupHost.Content, target.Report)", settings);
        Assert.Contains("ReferenceEquals(CurrentOwnedSettingsReport(), target.Report)", settings);
        Assert.Contains("ReferenceEquals(CurrentOwnedInitialCostReport(), target.Report)", settings);
        Assert.Contains("overview.RequestInitialCosts(scope, OwnedTargetCurrent);", settings);
        var reportCode = Source("KsGroupReportWindow.xaml.cs");
        Assert.Contains("CanUseOwnedGroupActions => CanLeaveForOwnedGroupMutation", reportCode);
        Assert.Contains("_package is { } package && TryOwnedGroupActions?.Invoke(package, null) == true", reportCode);
        Assert.Contains("!_closed && !_exportInProgress && IsLoaded && IsVisible", reportCode);
        Assert.Contains("report.OwnedGroupActionsChanged +=", Source("ContractActsWorkspace.GroupReport.cs"));
    }

    [Fact]
    public void CachedActReturnRefreshesSettingsAndCannotReviveAnOldMenuVisit()
    {
        var host = Source("ContractActsWorkspace.xaml.cs").Replace("\r\n", "\n");
        Assert.Contains("ActsPage.IsVisibleChanged += (_, _) => SettingsButton.IsEnabled = CanOpenSettings;", host);
        var visibility = host[host.IndexOf("IsVisibleChanged += (_, _) =>\n", StringComparison.Ordinal)..
            host.IndexOf("public void Bind(", StringComparison.Ordinal)];
        Assert.Contains("SettingsButton.IsEnabled = CanOpenSettings;", visibility);
        var commands = Source("ContractActsWorkspace.Commands.cs");
        Assert.Contains("_allActs?.ScopedOverviewCursor, owner, _groupPresentationVersion", commands);
        Assert.Contains("target.Visit == _groupPresentationVersion", commands);
        Assert.Contains("bool OwnedTargetCurrent() => IsCurrentSettingsHost(target)", commands);
        var reports = Source("ContractActsWorkspace.GroupReport.cs");
        var suspend = reports[reports.IndexOf("private void SuspendEditorGroupReport()", StringComparison.Ordinal)..];
        Assert.Contains("++_groupPresentationVersion", suspend);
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
        Assert.Contains("overview.CaptureGroupSelection(report) is { } selection", host);
        Assert.Contains("CloseEditorGroupReport(visit, refresh: false);", host);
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
    public void OwnedTreeMoveSharesExactDestinationsAndRequiresConfirmation()
    {
        var owned = Source("AllContractActsWindow.ActCommands.cs").Split("private void ShowOwnedActActionsMenu(")[1]
            .Split("private void ShowActActionsMenu(")[0];
        Assert.Contains("StillCurrent() && act.ContractId == _contractId", owned);
        Assert.Contains("group.Acts.Any(a => ReferenceEquals(a, act)) && group.Acts.All(a => !a.Signed)", owned);
        Assert.Contains("HasGroupWriteSnapshot(scope) && !HasGroupDeductions(scope, group.Key)", owned);
        Assert.Contains("AddSingleActTransferDestinations(transfer, group, act, canCreate: true, stillCurrent: CanTransferHere, confirm: true)", owned);
        var groups = Source("AllContractActsWindow.Groups.cs");
        Assert.Contains("ReferenceEquals(g, target)", groups);
        Assert.Contains("CanTransfer(act.Id, target.Key)", groups);
        Assert.Contains("await TransferAsync(act.Id, target.Key, confirm ? Current : cardCurrent, confirm)", groups);
        Assert.Contains("if (confirm || date is not null)", groups);
        Assert.Contains("!CanTransfer(id, to) || RequiredTransferDate(to, ids) != date", groups);
    }

    [Fact]
    public void GroupMenuCanMoveOneActToNewGroupWithoutAnExistingDestination()
    {
        var route = Source("AllContractActsWindow.Groups.cs");
        Assert.Contains("AddSingleActTransferDestinations(entry, group, act, compositionReason is null, StillCurrent, cardCurrent)", route);
        var destinations = route.Split("private void AddSingleActTransferDestinations(")[1].Split("private void AddMarkedTransferCommands(")[0];
        Assert.Contains("Header = \"В новую КС-3…\"", destinations);
        Assert.Contains("await TransferToNewGroupAsync(group, act, stillCurrent)", destinations);
        var move = route.Split("private async Task TransferToNewGroupAsync(")[1].Split("internal async Task ReassignAsync")[0];
        var modal = move.IndexOf("KsActPropertiesDialog.NewGroup", StringComparison.Ordinal);
        var revalidate = move.IndexOf("!Current()", modal, StringComparison.Ordinal);
        var write = move.IndexOf("await ReassignAsync", revalidate, StringComparison.Ordinal);
        Assert.True(modal >= 0 && revalidate > modal && write > revalidate);
        Assert.Contains("ReferenceEquals(scope, _scope)", move);
        Assert.Contains("_groups.Any(g => string.Equals(g.Key, destination.Key, StringComparison.OrdinalIgnoreCase))", move);
        Assert.Contains("new[] { act.Id }", move[write..]);
        Assert.Contains("rename: false, date: destination.Date, cardCurrent: Current", move[write..]);
        Assert.Contains("group.Acts.All(a => !a.Signed)", route);
        Assert.Contains("!HasGroupDeductions(scope, group.Key)", route);
        Assert.Contains("ToolTipService.SetShowOnDisabled", route);
        Assert.Contains("Сохранённой группы для разъединения нет", route);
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
        Assert.Contains("await ReassignAsync(KsWorkspaceProjection.GroupKey(act), to, ids, false, date, cardCurrent)", code);
        Assert.Contains("await ReassignAsync(from, to, ids, false, date, canMove)", Source("AllContractActsWindow.BatchDrag.cs"));
    }
}
