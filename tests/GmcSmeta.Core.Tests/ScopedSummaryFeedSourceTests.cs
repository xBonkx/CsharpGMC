namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryFeedSourceTests
{
    [Fact]
    public void SingleCustomerPriceFallbackPinsSnapshotAndPreparesOffDispatcher()
    {
        var grid = Source("EstimateView.CostSummary.cs");
        Assert.Contains("ScopedSummarySingleSaleBasis", grid);
        Assert.Contains("ReferenceEquals(edit.SingleSaleBasis, _scopedSummaryFinancial)", grid);
        Assert.Contains("await Task.Run", grid[grid.IndexOf("private async Task SubmitScopedSummarySinglePriceAsync", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void SummarySaleGroupUsesThePublishedReceiptRatherThanTheNewVisibleSelection()
    {
        var summary = Source("EstimateView.ScopedSummaryFeed.cs");
        var gate = summary[summary.IndexOf("private bool IsVisibleSummaryPriceHistory(", StringComparison.Ordinal)..
            summary.IndexOf("private bool SummaryPriceHistoryPublished", StringComparison.Ordinal)];
        Assert.Contains("number.RequiresOwnedSummarySaleJournalProof ||", gate);
        Assert.Contains("command.Intent.AtomicGroupId is null && !number.PositionIds.Skip(1).Any()", gate);
        var owner = summary[summary.IndexOf("private Func<bool> CaptureSummaryPriceHistoryOwner(", StringComparison.Ordinal)..
            summary.IndexOf("private void RevokeScopedSummaryRead()", StringComparison.Ordinal)];
        Assert.Contains("previous.Command.Adapter is not SqlPurchasePriceKeyCommand number",owner);
        Assert.Contains("!(number.RequiresOwnedSummarySaleJournalProof || number.IsIndependentSummaryWork && number.HasMarkupCostDependency)",owner);
        Assert.Contains("previous.Result.Receipt is { } receipt && _scopedSummaryNumbers is { } numbers",owner);
        Assert.Contains("number.MatchesOwnedReadback(receipt, numbers.Numbers)", owner);
        Assert.DoesNotContain("SelectedItem", owner);
        Assert.DoesNotContain("SummaryGrid.Items", owner);
    }

    [Fact]
    public void SameSummaryCanRecoverOwnPriceHistoryOnlyAfterItsReadPublishes()
    {
        var summary = Source("EstimateView.ScopedSummaryFeed.cs");
        var history = Source("EstimateView.ScopedDiscount.cs");
        var load = Source("EstimateView.CostSummary.cs");
        Assert.Contains("IsVisibleSummaryPriceHistory(steps[^1].Command) && !SummaryPriceHistoryPublished", history);
        Assert.Contains("CaptureSummaryPriceHistoryOwner(undo, previous)", history);
        Assert.Contains("ownerBeforeAdmission: numericOwner ?? identityOwner", history);
        Assert.Contains("SummarySnapshotReady => !_summaryReadOnlyShape && SummaryDisplayCurrent &&", load);
        Assert.Contains("SummaryDisplayCurrent => !_refreshing && SummaryDisplayOwnerCurrent", load);
        Assert.Contains("ReferenceEquals(_scopedSummaryOwner, _scopedCursor) && cursor.IsCompletedContinuationOf(_scopedCursor)", load);
        Assert.Contains("SummaryDisplayCurrent && IsLoaded && IsVisible && IsEnabled && SummaryPanel.IsVisible", summary);
        var owner = summary[summary.IndexOf("private Func<bool> CaptureSummaryPriceHistoryOwner(", StringComparison.Ordinal)..];
        Assert.Contains("visit == _summaryFeedVisit", owner);
        Assert.Contains("ReferenceEquals(displayed, _scopedSummaryCursor)", owner);
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved)", owner);
        Assert.Contains("ReferenceEquals(steps[^1].Command, previous.Command)", owner);
        Assert.Contains("ReferenceEquals(steps[^1].Result, previous.Result)", owner);
        Assert.DoesNotContain("SelectedItem", owner);
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedCursor)", load);
        Assert.Contains("_summaryFeedObserved?.IsCompletedContinuationOf(cursor) == true", summary);
        Assert.Contains("if (owner is not null) UpdateUndoButtons();", summary);
        var finish = load[load.IndexOf("request.Dispose(); // release ownership before updating UI state", StringComparison.Ordinal)..];
        Assert.True(finish.IndexOf("_summaryLoading = false;", StringComparison.Ordinal) <
            finish.IndexOf("if (nonce is not null) UpdateUndoButtons();", StringComparison.Ordinal));
    }

    [Fact]
    public void ScopedSummaryChecksEveryStructuralNotificationBoundary()
    {
        var grid = Source("EstimateView.CostSummary.cs").Replace("\r\n", "\n");
        Assert.Contains("grid.UnselectAllCells();\n            if (!ContinueStructure()) return false;\n            grid.CurrentCell = default;", grid);
        Assert.Contains("patch.ApplyStructure(source, ContinueStructure)", grid);
        Assert.Contains("expectedSource = source;\n            grid.ItemsSource = source;\n            if (!ContinueStructure()) return;", grid);
        Assert.Contains("continuePublication?.Invoke(ReferenceEquals(grid.ItemsSource, expectedSource))", grid);
        var sequence = Source("SummaryRowSequence.cs");
        Assert.Contains("if (continuePublication?.Invoke() == false) return false;", sequence);
        Assert.Contains("return continuePublication?.Invoke() != false;", sequence);
    }

    [Fact]
    public void SummaryOwnedBindingDoesNotAdmitEvidenceWhenAnEditorInterruptsPublication()
    {
        var source = Source("EstimateView.ScopedSummaryFeed.cs");
        var publication = source[source.IndexOf("private void PublishLoadedSummary(", StringComparison.Ordinal)..
            source.IndexOf("private void PublishSummaryEvidence(", StringComparison.Ordinal)];
        Assert.Contains("if (!PublicationCurrent()) return false;", publication);
        Assert.Contains("if (owner is null || (bindingCurrent && !HasGridEdit(SummaryGrid) && _summaryDeferredRows is null)) return true;", publication);
        var guard = publication[publication.IndexOf("bool ContinuePublication(bool bindingCurrent = true)", StringComparison.Ordinal)..
            publication.IndexOf("// Do not admit edits", StringComparison.Ordinal)];
        var owner = guard.IndexOf("if (!PublicationCurrent()) return false;", StringComparison.Ordinal);
        var discard = guard.IndexOf("_summaryDeferredRows = null;", StringComparison.Ordinal);
        var revoke = guard.IndexOf("RevokeScopedSummaryRead();", StringComparison.Ordinal);
        Assert.True(owner >= 0 && discard > owner && revoke > discard);
        Assert.Contains("_summaryPreparedProjection = null;", guard[discard..revoke]);
        Assert.Contains("_costSummaryData = null;", guard[discard..revoke]);
        var button = publication.IndexOf("SummaryExcelButton.IsEnabled", StringComparison.Ordinal);
        var filter = publication.IndexOf("SummaryFillSystemFilter();", StringComparison.Ordinal);
        var bind = publication.IndexOf("SummaryRebuild(continuePublication: owner is null ? null : ContinuePublication);", StringComparison.Ordinal);
        var evidence = publication.IndexOf("PublishSummaryEvidence(", StringComparison.Ordinal);
        foreach (var (start, end) in new[] { (button, filter), (filter, bind), (bind, evidence) })
            Assert.Contains("if (!ContinuePublication()) return;", publication[start..end]);
    }

    [Fact]
    public void SummaryPollingUsesSharedCheckpointAndNeverPublishesAnUnprovedDelta()
    {
        var feed = Source("EstimateView.ScopedFeed.cs");
        Assert.Contains("SummaryPanel.IsVisibleChanged", feed);
        Assert.Contains("await PollScopedSummaryAsync();", feed);
        var summary = Source("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("!HasGridEdit(SummaryGrid)", summary);
        Assert.Contains("ReferenceEquals(displayed, _scopedSummaryCursor)", summary);
        Assert.Contains("CaptureOwnedProjectionCheckpoint", summary);
        Assert.Contains("_summaryFeedVisit == visit", summary);
        Assert.Contains("_summarySearchProjection.IsPending", summary);
        Assert.Contains("!checkpoint.Unchanged && checkpoint.Cursor.IsCompletedContinuationOf(owner)", summary);
        Assert.Contains("if (!OriginalCurrent() || !SameSummaryProjectionOptions(", summary);
        Assert.Contains("else PublishLoadedSummary(data, prepared, revision, null, result.Checkpoint.Cursor, owner, snapshot,\n                    result.Checkpoint.EnabledKinds, identityReadback);", summary.Replace("\r\n", "\n"));
        Assert.Contains("ReferenceEquals(previousRaw?.Publication,_summaryOrdinarySales?.Publication)", summary);
        Assert.Contains("published && previous is not null && previousRaw is null && raw is null &&", summary);
        Assert.Contains("PublishLoadedSummary(snapshot.Data, snapshot.Prepared!", Source("EstimateView.CostSummary.cs"));
        Assert.Equal(1, summary.Split("RunOwnedSchema32Async", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("LoadCostSummaryAsync", summary);
        Assert.Contains("!_summaryProjection.IsPending", summary);
        Assert.Contains("!_summaryCellWorkerActive && _summaryDeferredRows is null", summary);
        Assert.Contains("ReferenceEquals(previous, _costSummaryData)", summary);
        Assert.Contains("ReferenceEquals(retained, _summaryFeedObserved)", summary);
        Assert.Contains("checkpoint.Cursor.IsCompletedContinuationOf(observed)", summary);
        Assert.Contains("!result.Checkpoint.Cursor.IsCompletedContinuationOf(observed)", summary);
        Assert.Contains("!System.Windows.Interop.ComponentDispatcher.IsThreadModal", summary);
        Assert.Contains("Mouse.LeftButton == MouseButtonState.Released", summary);
        var revoke = summary[summary.IndexOf("private void RevokeScopedSummaryRead()", StringComparison.Ordinal)..
            summary.IndexOf("private bool CanPollScopedSummary(bool foreground = false)", StringComparison.Ordinal)];
        Assert.Contains("_summaryRevision = \"\";", revoke);
        Assert.Contains("_scopedSummaryCursor = _scopedSummaryOwner = null;", revoke);
        Assert.Contains("_scopedSummaryNumbers = null;", revoke);
        Assert.Contains("_scopedSummaryArticles = null;", revoke);
        Assert.Contains("_scopedSummaryTransfer = null;", revoke);
        Assert.DoesNotContain("_summaryFeedObserved = null", revoke);
        var publication = summary[summary.IndexOf("private void PublishLoadedSummary(", StringComparison.Ordinal)..
            summary.IndexOf("private void PublishSummaryEvidence(", StringComparison.Ordinal)];
        var fence = publication.IndexOf("_summaryRevision = \"\";", StringComparison.Ordinal);
        var rebuild = publication.IndexOf("SummaryRebuild(continuePublication: owner is null ? null : ContinuePublication);", StringComparison.Ordinal);
        var evidence = publication.IndexOf("PublishSummaryEvidence(", StringComparison.Ordinal);
        var admit = publication.IndexOf("_summaryRevision = revision;", StringComparison.Ordinal);
        Assert.True(fence >= 0 && rebuild > fence && evidence > rebuild && admit > evidence);
        Assert.Contains("if (owner is not null) UpdateUndoButtons();", publication[admit..]);
        var publishedEvidence = summary[summary.IndexOf("private void PublishSummaryEvidence(", StringComparison.Ordinal)..
            summary.IndexOf("private void RevokeScopedSummaryRead()", StringComparison.Ordinal)];
        var historyFence = publishedEvidence.IndexOf("if (owned?.HistoryLost == true) ClearScopedEstimateHistory();", StringComparison.Ordinal);
        Assert.True(historyFence >= 0 && historyFence < publishedEvidence.IndexOf("_scopedSummaryCursor = cursor;", StringComparison.Ordinal));
        Assert.Contains("ReferenceEquals(_summaryIndexedData, previous)", summary);
        Assert.Contains("ReferenceEquals(_summaryPublishedAmounts?.Data, previous)", summary);
        Assert.Contains("SqlServerCostSummary.TryReuseEqualReadback(previous, data, token)", summary);
        var equalBranch = summary[summary.IndexOf("if (prepared is null)", StringComparison.Ordinal)..
            summary.IndexOf("else PublishLoadedSummary(data, prepared", StringComparison.Ordinal)];
        Assert.Contains("PublishSummaryEvidence(revision, null, result.Checkpoint.Cursor, owner, snapshot, result.Checkpoint.EnabledKinds);", equalBranch);
        Assert.Contains("_scopedSummaryNumbers = owned?.Numbers;", summary);
        Assert.Contains("_scopedSummaryArticles = owned?.Articles;", summary);
        Assert.Contains("includeTransportNote: true", summary);
        Assert.Contains("checkpoint.EnabledKinds", summary);
        Assert.Contains("SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint", summary);
        Assert.Contains("return new OwnedSummarySnapshot(summary, numbers, articles, transfer, checkpoint.HistoryLost, suppliers, rules)", summary);
        Assert.Contains("source?.Data ?? SqlServerCostSummary.Summary(conn, contract, out document, out rules, token,", summary);
        Assert.Contains("financial ??= ReadScopedFinancialBasis(conn, tx, nonce, contract, cursor, enabledKinds, token, summaryPlans: sharedPlans);", summary);
        Assert.Contains("var companyMetadataOwner=SummaryCompanyMetadataHint(_doc,contract,document.MoneyFromStages);",summary);
        Assert.Contains("ReadScopedSummarySnapshot(conn, tx, nonce, contract, locked, checkpoint, ct,ordinaryHint:ordinaryHint,companyMetadataOwner:companyMetadataOwner)", summary);
        Assert.Contains("!checkpoint.Unchanged && checkpoint.Cursor.IsCompletedContinuationOf(owner)",summary);
        Assert.Contains("checkpoint.Cursor.IsCompletedContinuationOf(observed)",summary);
        Assert.Contains("CompanyOpeningMetadataMatches(companyMetadataOwner,financial,summary,metadata,nonce)",summary);
        Assert.Contains("identity.ObjectId!=company.ObjectId || identity.CompanyId!=company.CompanyId || original.FixtureNonce!=nonce",summary);
        Assert.Contains("HasCompleteNativeSnapshot:true,HasLinkedWarmTerms:false,HasOtherContract:false",summary);
        Assert.Contains("locked, cursor.ProtocolEpoch, token, plainProbe ?? borrowedNegatives, document.Kind,", summary);
        Assert.Contains("if (projection.Numbers.Any(n => n.ProtocolEpoch != expectedEpoch))", summary);
        Assert.Contains("supplierTargets,supplierRaw,expectedEpoch,noFactCount,out openedSupplier)", summary);
        Assert.Contains("Copy(SqlPositionFeedProjection.Read(conn, tx, contract,", summary);
        Assert.Contains("SummaryUpdateTransferButton();", equalBranch);
        Assert.Contains("UpdateUndoButtons();", equalBranch);
        Assert.DoesNotContain("SummaryRebuild", equalBranch);
        Assert.Contains("_scopedSummaryCursor = cursor;", summary);
        Assert.Contains("_scopedSummaryOwner = owner;", summary);
        Assert.Contains("MinimumValidVersion = checkpoint.MinimumValidVersion",summary);
        Assert.Contains("RequestExpiredParentReadback(owner,cursor,owned.MinimumValidVersion)",summary);
        Assert.DoesNotContain("SqlServerDatabase.Revision", summary);
    }

    [Fact]
    public void IdleSummaryCanRecoverWithoutAUsableGridSnapshot()
    {
        var summary = Source("EstimateView.ScopedSummaryFeed.cs");
        var gate = summary[summary.IndexOf("private bool CanPollScopedSummary(bool foreground = false)", StringComparison.Ordinal)..
            summary.IndexOf("private async Task PollScopedSummaryAsync(bool foreground = false)", StringComparison.Ordinal)];
        Assert.DoesNotContain("SummarySnapshotReady", gate);
        Assert.Contains("ScopedEstimateReady(estimate)", gate);
        Assert.Contains("!HasGridEdit(SummaryGrid)", gate);
        Assert.Contains("SummaryPanel.IsVisible", gate);
        Assert.Contains("var canProbe = SummarySnapshotReady && previous is not null && ReferenceEquals(basis, displayed);", summary);
        Assert.Contains("probeCursor: observed, probeKinds: kinds, retainedDisplayed: SqlFeedSnapshot.OldestDisplayed(owner,displayed))", summary);
        Assert.Contains(": CaptureSummaryRecoveryCheckpoint(conn, tx, ct, owner, basis, retained);", summary);
        Assert.Contains("ReferenceEquals(document, _estimate)", summary);
        Assert.Contains("_serverRevision == revision && _summaryRevision == initialRevision", summary);
        Assert.Contains("ReferenceEquals(basis, _summaryFeedBasis)", summary);
        Assert.Contains("var published = canProbe &&", summary);
    }

    [Fact]
    public void ReentrantSummaryBindingCannotAdmitOrRevokeAnotherVisitsEvidence()
    {
        var summary = Source("EstimateView.ScopedSummaryFeed.cs");
        var publication = summary[summary.IndexOf("private void PublishLoadedSummary(", StringComparison.Ordinal)..
            summary.IndexOf("private void PublishSummaryEvidence(", StringComparison.Ordinal)];
        Assert.Contains("_summaryFeedVisit == visit && _summaryLoadVersion == load", publication);
        Assert.Contains("ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor)", publication);
        Assert.Contains("ReferenceEquals(view, SummaryView)", publication);
        Assert.Contains("_serverRevision == revision && _scopedReadNonce == nonce", publication);
        Assert.Contains("ReferenceEquals(basis, _summaryFeedBasis)", publication);
        Assert.Contains("basis = observed = cursor;", publication);
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved) && ReferenceEquals(data, _costSummaryData)", publication);
        var rebuild = publication.IndexOf("SummaryRebuild(continuePublication: owner is null ? null : ContinuePublication);", StringComparison.Ordinal);
        var guard = publication.IndexOf("if (!ContinuePublication()) return;", rebuild, StringComparison.Ordinal);
        var evidence = publication.IndexOf("PublishSummaryEvidence(", StringComparison.Ordinal);
        Assert.True(rebuild >= 0 && guard > rebuild && evidence > guard);
        var failedBinding = publication.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
        Assert.True(failedBinding > evidence);
        Assert.Contains("if (!PublicationCurrent()) return;", publication[failedBinding..]);

        var snapshot = summary.IndexOf("else PublishLoadedSummary(data, prepared", StringComparison.Ordinal);
        Assert.True(snapshot >= 0);
        var unchanged = summary.IndexOf("_summaryFeedBasis = _scopedSummaryCursor;", snapshot, StringComparison.Ordinal);
        Assert.True(unchanged > snapshot);
        Assert.Contains("return;", summary[snapshot..unchanged]);
        Assert.Contains("if (!result.Checkpoint.Unchanged) return;", summary[snapshot..unchanged]);
    }

    [Fact]
    public void ExplicitSummaryRecoveryRetainsRevokedDisplayFloorAndRechecksBothObservations()
    {
        var summary = Source("EstimateView.CostSummary.cs");
        Assert.Contains("var summaryBasis = _summaryFeedBasis;", summary);
        var currentStart=summary.IndexOf("bool ScopedReadCurrent(SqlWriteFeedCursor? result)", StringComparison.Ordinal);
        Assert.True(currentStart>=0);
        var currentEnd=summary.IndexOf("try", currentStart, StringComparison.Ordinal);
        Assert.True(currentEnd>currentStart);
        var current=summary[currentStart..currentEnd];
        Assert.Contains("visit == _summaryFeedVisit && ReferenceEquals(document, _estimate)", current);
        Assert.Contains("ReferenceEquals(summaryBasis, _summaryFeedBasis) && ReferenceEquals(observed, _summaryFeedObserved)", current);
        Assert.Contains("ReferenceEquals(displayed, _scopedCursor) && result?.IsCompletedContinuationOf(displayed) == true", current);
        Assert.Contains("if (!ScopedReadCurrent(snapshot.Cursor)) return;", summary);
        Assert.Contains("CaptureSummaryRecoveryCheckpoint(conn, tx, ct, displayed, summaryBasis, observed)", summary);

        var feed = Source("EstimateView.ScopedSummaryFeed.cs");
        var recovery = feed[feed.IndexOf("private static SqlFeedSnapshot.OwnedProjectionCheckpoint CaptureSummaryRecoveryCheckpoint", StringComparison.Ordinal)..
            feed.IndexOf("private void PublishLoadedSummary", StringComparison.Ordinal)];
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(displayed, summaryBasis)", recovery);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(newestDisplay, observed)", recovery);
        Assert.Contains("SqlFeedSnapshot.OldestDisplayed(displayed,summaryBasis)", recovery);
        Assert.Contains("displayed: oldestDisplay, probeCursor: newest", recovery);
        Assert.DoesNotContain("probeKinds:", recovery);
    }

    [Fact]
    public void TabSwitchCancelsOnlyTheRetiredScopedOwnerEvenIfTheTimerKeepsRunning()
    {
        var feed = Source("EstimateView.ScopedFeed.cs");
        var update = feed.IndexOf("private void UpdateScopedEstimatePolling()", StringComparison.Ordinal);
        Assert.True(update >= 0);
        var retired = feed.IndexOf("_scopedEstimatePollOwner is { IsVisible: false }", update, StringComparison.Ordinal);
        Assert.True(retired > update);
        var cancel = feed.IndexOf("_scopedEstimatePollCancellation?.Cancel();", retired, StringComparison.Ordinal);
        Assert.True(cancel > retired);
        var keepTimer = feed.IndexOf("_scopedEstimatePollTimer?.Start();", cancel, StringComparison.Ordinal);
        Assert.True(update >= 0 && retired > update && cancel > retired && keepTimer > cancel);
        Assert.Contains("if (!ReferenceEquals(_scopedEstimatePollCancellation, cancellation)) return;", feed);
        Assert.Contains("BeginScopedEstimatePoll(EstimateTablePanel, cancellation);", feed);
        Assert.Contains("BeginScopedEstimatePoll(SummaryPanel, cancellation);", Source("EstimateView.ScopedSummaryFeed.cs"));
        Assert.Contains("BeginScopedEstimatePoll(MaterialsPanel, cancellation);", Source("EstimateView.ScopedMaterialsFeed.cs"));
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }
}
