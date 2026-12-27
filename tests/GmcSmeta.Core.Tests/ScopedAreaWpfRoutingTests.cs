namespace GmcSmeta.Core.Tests;

public sealed class ScopedAreaWpfRoutingTests
{
    private static string ReadApp(string file)=>ReadSource("GmcSmeta.App",file);

    private static string ReadSource(string project,string file)
    {
        for (var root = new DirectoryInfo(AppContext.BaseDirectory); root is not null; root = root.Parent)
        {
            var directory = Path.Combine(root.FullName, "src", project);
            if (Directory.Exists(directory)) return File.ReadAllText(Path.Combine(directory, file));
        }
        throw new DirectoryNotFoundException(project);
    }

    [Fact]
    public void NormalAreaButtonsSplitAtTheGrantedScopedRoute()
    {
        var buttons = ReadApp("EstimateView.AreaCollapse.cs");
        Assert.Contains("if (_scopedReadNonce is not null) _ = CollapseScopedAreaAsync();", buttons);
        Assert.Contains("if (_scopedReadNonce is not null) _ = ExpandOwnScopedAreaAsync();", buttons);
        Assert.Contains("else TransformArea(whole: false)", buttons);
        Assert.Contains("else ExpandArea(null)", buttons);
        Assert.Contains("TransformArea(whole: true, rectangularOnly: true)", buttons);
    }

    [Fact]
    public void RectangularBySystemRoutesThroughItsOwnSnapshotVariant()
    {
        var buttons = ReadApp("EstimateView.AreaCollapse.cs");
        var menu = ReadApp("EstimateView.DocumentActions.cs");
        var route = ReadApp("EstimateView.ScopedArea.cs");
        Assert.Contains("if (_scopedReadNonce is not null) _ = CollapseScopedAreaAsync(rectangularOnly: true);", buttons);
        Assert.Contains("else TransformArea(whole: false, rectangularOnly: true);", buttons);
        Assert.Contains("nav => CanStartScopedArea(snapshot, rectangularOnly, whole, nav)",menu);
        Assert.Contains("CollapseAreaRectSystem_Click, rectangularOnly: true",menu);
        Assert.Contains("(rectangularOnly ? basis.RectangularVariant : basis)) is not { } selected", route);
        Assert.Contains("!ScopedAreaOwnerCurrent(publication, snapshot, forMenuNavigation)", route);
        Assert.Contains("!CanStartScopedArea(snapshot, rectangularOnly, whole)", route);
    }

    [Fact]
    public void WholeAreaUsesTheExactPublishedSectionAndNeverFallsThroughToLegacyWriter()
    {
        var buttons = ReadApp("EstimateView.AreaCollapse.cs");
        var menu = ReadApp("EstimateView.DocumentActions.cs");
        var route = ReadApp("EstimateView.ScopedArea.cs");
        Assert.Contains("if (_scopedReadNonce is not null) _ = CollapseScopedAreaAsync(whole: true);", buttons);
        Assert.Contains("if (_scopedReadNonce is not null) _ = CollapseScopedAreaAsync(rectangularOnly: true, whole: true);", buttons);
        Assert.Contains("else TransformArea(whole: true, rectangularOnly: true);", buttons);
        Assert.Contains("CollapseAreaRectWhole_Click, rectangularOnly: true, whole: true",menu);
        Assert.Contains("nav => CanStartScopedArea(snapshot, rectangularOnly, whole, nav)",menu);
        Assert.Contains("basis.WholeRectangularVariant", route);
        Assert.Contains("basis.WholeVariant", route);
    }

    [Fact]
    public void DisabledAreaCommandShowsOnlyCurrentSnapshotEvidenceAndNeverWeakensItsGate()
    {
        var route = ReadApp("EstimateView.ScopedArea.cs");
        var menu = ReadApp("EstimateView.DocumentActions.cs");
        Assert.Contains("(area.ScopeRefusal ?? (undo ? null : area.CollapseRefusal)) is { } reason",route);
        Assert.Contains("&& ScopedAreaOwnerCurrent(area, snapshot, forMenuNavigation)", route);
        Assert.Contains("ActionOriginCurrent() && scopedReady(actionMode != \"estimate\")",menu);
        Assert.Contains("if (!SourceReady()) return;",menu);
        Assert.Contains("if (!ActionDocumentCurrent() || _visibleEstimateMode != \"estimate\" ||",menu);
        Assert.Contains("!EstimateTablePanel.IsVisible || !CanTransferDocument || !scopedReady(false)",menu);
        Assert.Contains("nav => CanStartScopedArea(snapshot, rectangularOnly, whole, nav)",menu);
        Assert.Contains("nav => CanExpandOwnScopedArea(snapshot, forMenuNavigation: nav)", menu);
        Assert.Contains("ScopedAreaUnavailableReason(snapshot, false, rectangularOnly, whole, actionMode != \"estimate\")", menu);
        Assert.Contains("ScopedAreaUnavailableReason(snapshot, undo: true, forMenuNavigation: actionMode != \"estimate\")", menu);
        var rowMenu = ReadApp("EstimateView.TemporaryView.cs");
        Assert.Contains("ExplainDisabled(expandArea,", rowMenu);
        Assert.Contains("ScopedAreaUnavailableReason(document, undo: true)", rowMenu);
        Assert.Contains("writeGuard: _scopedReadNonce is null ? null : AreaRowReady", rowMenu);
        Assert.Contains("SetStatus(ScopedAreaUnavailableReason(snapshot, undo: true), true)", route);
    }

    [Fact]
    public void ScopedModalUsesPublishedOwnerAndNeverReplaysTheMutationToRecoverReceipt()
    {
        var route = ReadApp("EstimateView.ScopedArea.cs");
        var common = ReadApp("EstimateView.ScopedDiscount.cs");
        Assert.Contains("ReferenceEquals(area.Displayed, snapshot)", route);
        Assert.Contains("ReferenceEquals(area.Cursor, _scopedCursor)", route);
        Assert.Contains("visit == _scopedEstimateVisit", route);
        Assert.Contains("stageVisit == _inlineStagesVersion", route);
        Assert.Contains("ownerBeforeAdmission: owner", route);
        Assert.Contains("Current() && OwnAreaHistoryStepCurrent", route);
        Assert.Contains("ReadScopedAreaProjection(conn, tx, nonce, document", common);
        Assert.Contains("AttachCommittedIds(conn, tx, confirmed, token)", route);
        Assert.Contains("command.MatchesReadback(inspection, hydrated)", route);
        Assert.DoesNotContain("ExecutePrepared(", route);
        Assert.DoesNotContain("SqlServerDatabase.CollapseArea(", route);
        Assert.DoesNotContain("SqlServerDatabase.ExpandArea(", route);
        // The prepared overload preserves the adapter for staged workbooks
        // and delegates ordinary area recovery to the same exact Intent.
        var begin=common.IndexOf("private async Task<bool> ReconcileScopedFinancialAsync(",StringComparison.Ordinal);
        Assert.True(begin>=0);
        var recovery=common[begin..];
        const string guard="ScopedQueueIntentCurrent(pending.Command,connectionString,nonce,cursor.ProtocolEpoch)";
        const string reconcile="ReconcileOwnedSchema32(connectionString, nonce, pending.Command)";
        const string confirm="SqlWriteReceipt.IsConfirmed(_scopedSession, pending.Command.Intent, result)";
        var read=recovery.IndexOf(reconcile,StringComparison.Ordinal);
        var confirmed=recovery.IndexOf(confirm,StringComparison.Ordinal);
        Assert.True(read>0 && confirmed>read);
        Assert.Contains(guard,recovery[..read]);
        Assert.Contains(guard,recovery[read..confirmed]);
        Assert.Contains("!ReferenceEquals(_scopedUnresolved,pending)",recovery[read..confirmed]);
        Assert.Contains("!ReferenceEquals(cursor,_scopedCursor)",recovery[read..confirmed]);
        Assert.DoesNotContain("ExecutePrepared(",recovery[..confirmed]);
        var executor=ReadSource("GmcSmeta.Core",Path.Combine("Db","SqlWriteExecutor.cs"));
        Assert.Contains("return ReconcileOwnedSchema32(connectionString,nonce,prepared.Intent);",executor);
    }

    [Fact]
    public void ExpandAllRewindsOnlyTheTopOwnCollapseOtherwiseSubmitsANewExplicitAction()
    {
        var route = ReadApp("EstimateView.ScopedArea.cs");
        Assert.Contains("command.HasOwnUnexpandedGroups(previous.Result, _scopedSession)", route);
        Assert.Contains("command.HasOwnSummary(previous.Result, _scopedSession, selected)", route);
        Assert.Contains("CanExpandOwnScopedArea(document, selected.Id)", ReadApp("EstimateView.TemporaryView.cs"));
        Assert.Contains("if (retained && summaryId is null && previous.Command?.Adapter is SqlAreaBySystemCommand { IsExpansion: false } &&", route);
        Assert.Contains("TopOwnAreaHistoryStep(previous))",route);
        Assert.Contains("await TryRunScopedAreaHistoryAsync(true, previous, owner);", route);
        Assert.Contains(".PrepareOwnExpand(previous.Result, Guid.NewGuid(), session, summaryId);", route);
        Assert.Contains("Разворачивание оставшихся групп м²", route);
    }

    [Fact]
    public void ExplicitExpansionCanFindEarlierOwnStepOnlyWithItsExactCurrentReceiptAndOwner()
    {
        var route=ReadApp("EstimateView.ScopedArea.cs");
        var common=ReadApp("EstimateView.ScopedDiscount.cs");
        Assert.Contains("_scopedUndo.FindLastIndex(item=>item.Command.Adapter is SqlAreaBySystemCommand)",route);
        Assert.Contains("step=_scopedUndo[index]",route);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession,step.Command.Intent,step.Result)",route);
        Assert.Contains("CaptureScopedAreaExpansionProbe()",common);
        Assert.Contains("areaUndo, areaRedo, areaExpand, literalSession, ct",common);
        Assert.Contains("!SqlWriteReceipt.IsConfirmed(session,candidate.Intent,recorded)",route);
        Assert.Contains("command.Intent.ClientSessionId==session",route);
        Assert.Contains("VerifyHistoryProbe(expand,recheckSource:true)",route);
        Assert.Contains("ReferenceEquals(expand.Command,undo.Command) && ReferenceEquals(expand.Result,undo.Result)",route);
        Assert.True(route.IndexOf("!candidate.MatchesReadback(inspection,recorded)",StringComparison.Ordinal) <
            route.IndexOf("candidate.RequireStoredExpansionSource(conn,tx,recorded,session,token)",StringComparison.Ordinal));
        Assert.Contains("area.CanExpand==step.Command.Intent.OperationId",route);
        Assert.Contains("ReferenceEquals(latest.Command,step.Command)",route);
        Assert.Contains("ReferenceEquals(latest.Result,step.Result)",route);
        Assert.Contains("OwnAreaExpansionStepCurrent(previous)",route);
        var explicitExpand=route[route.IndexOf("private async Task ExpandOwnScopedAreaAsync",StringComparison.Ordinal)..
            route.IndexOf("private async Task<bool> TryRunScopedAreaHistoryAsync",StringComparison.Ordinal)];
        Assert.Contains("TopOwnAreaHistoryStep(previous)",explicitExpand);
        Assert.Contains("bool Ready() => ScopedEstimateReady(snapshot) && Handoff();",explicitExpand);
        Assert.Contains("bool Handoff() => owner() && selectionCurrent?.Invoke() != false",explicitExpand);
        Assert.Contains("retained ? OwnAreaExpansionStepCurrent(previous)",explicitExpand);
        Assert.Contains("if (session != _scopedSession || !Ready()) return;",explicitExpand);
        Assert.Contains("ownerBeforeAdmission: Handoff",explicitExpand);
        Assert.DoesNotContain("_scopedUndo.Remove",explicitExpand);
        Assert.DoesNotContain("undo ? -1 : 1",explicitExpand);
        var core=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlAreaBySystemCommand.cs");
        Assert.Contains("RequireStored(conn,tx,HistoryIds(result,owner),token)",core);
        Assert.Contains("SqlWriteGeneratedIds.ReadPayload(conn, tx, inverse.Source, length, token)",core);
        Assert.Contains("ReadOwnIds(payload, inverse.Source).SequenceEqual(inverse.Ids)",core);
        Assert.DoesNotContain("gmc_write_operations",route); // no name/document scan, no new journal access mechanism
    }

    [Fact]
    public void DurableReopenUsesCurrentExactLocatorNotAnInvalidRetainedUndoStep()
    {
        var route=ReadApp("EstimateView.ScopedArea.cs");
        var probe=route.Split("var canExpand=expand is not null")[1].Split("return new(document,cursor,nonce,original,canUndo,canRedo,pendingResult")[0];
        Assert.Contains("VerifyHistoryProbe(expand,recheckSource:true)",probe);
        Assert.Contains("if ((canExpand is null || expand?.Command.IsPartialOwnRecollapse==true) && pending is null && original is null)",probe);
        Assert.Contains("ReadReopenedSource(conn,tx,nonce,inspection,session,token)",probe);
        Assert.DoesNotContain("if (expand is null",probe);
        var target=route.Split("private SqlAreaBySystemCommand.ReopenedSource? TryGetReopenedAreaExpansion(")[1]
            .Split("private bool TryGetOwnAreaExpansion(")[0];
        Assert.Contains("!source.CanExpand(_scopedSession,summaryId)",target);
        Assert.Contains("if (area.CanExpand is null) return source;",target);
        Assert.Contains("summaryId is not long selected",target);
        Assert.Contains("!OwnAreaExpansionStepCurrent(step,forMenuNavigation)",target);
        Assert.Contains("IsPartialOwnRecollapse:true",target);
        Assert.Contains("own.HasOwnSummary(step.Result,_scopedSession,selected) ? null : source",target);
        var expand=route.Split("private async Task ExpandOwnScopedAreaAsync(")[1].Split("private async Task<bool> TryRunScopedAreaHistoryAsync(")[0];
        Assert.Contains("var reopened=retained ? null : TryGetReopenedAreaExpansion",expand);
        Assert.Contains("if (retained && summaryId is null && previous.Command?.Adapter",expand);
        Assert.Contains("reopened.Prepare(Guid.NewGuid(),session,summaryId)",expand);
        Assert.Contains("ScopedEstimateReady(snapshot) ? CurrentReopenedAreaExpansion(snapshot,summaryId,forMenuNavigation) : null",target);
        Assert.Contains("ReferenceEquals(reopened,CurrentReopenedAreaExpansion(snapshot,summaryId))",expand);
        Assert.Contains("bool Ready() => ScopedEstimateReady(snapshot) && Handoff();",expand);
        Assert.Contains("ownerBeforeAdmission: Handoff",expand);
        Assert.DoesNotContain("_scopedUndo.Remove",expand);
    }

    [Fact]
    public void ScopedHistoryHydratesOnlyItsMatchingConfirmedStep()
    {
        var route = ReadApp("EstimateView.ScopedArea.cs");
        var common = ReadApp("EstimateView.ScopedDiscount.cs");
        Assert.Contains("PrepareOwnExpand(previous.Result", route);
        Assert.Contains("PrepareOwnRedo(previous.Result", route);
        Assert.Contains("ReferenceEquals(last.Command, pending)", route);
        Assert.Contains("history[^1] = (last.Command, hydrated)", route);
        Assert.Contains("if (pending.Command.Adapter is SqlAreaBySystemCommand)", common);
        Assert.Contains("PublishScopedAreaReadback(loaded.Area", common);
    }
    [Fact]
    public void Preparing_collapse_and_own_inverse_stays_off_dispatcher_and_rechecks_original_owner_before_fifo()
    {
        var route = ReadApp("EstimateView.ScopedArea.cs");
        var collapse = route[route.IndexOf("private async Task CollapseScopedAreaAsync", StringComparison.Ordinal)..
            route.IndexOf("private async Task ExpandOwnScopedAreaAsync", StringComparison.Ordinal)];
        var inverse = route[route.IndexOf("private async Task<bool> TryRunScopedAreaHistoryAsync", StringComparison.Ordinal)..];
        AssertDispatch(collapse, "SqlAreaBySystemCommand.Prepare", "session != _scopedSession || !owner()");
        AssertDispatch(inverse, "areaCommand.PrepareOwnExpand", "session != _scopedSession || !Handoff()");

        static void AssertDispatch(string source, string prepareMarker, string recheckMarker)
        {
            var worker = source.IndexOf("await Task.Run", StringComparison.Ordinal);
            var prepare = source.IndexOf(prepareMarker, StringComparison.Ordinal);
            var recheck = source.IndexOf(recheckMarker, StringComparison.Ordinal);
            var submit = source.IndexOf("await SubmitScopedEstimateAsync", StringComparison.Ordinal);
            Assert.True(worker >= 0 && worker < prepare && prepare < recheck && recheck < submit);
        }
    }
}
