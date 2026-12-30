namespace GmcSmeta.Core.Tests;

public sealed class SharedCostTabReadLifecycleSourceTests
{
    private static string Read(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Theory]
    [InlineData("EstimateView.Materials.cs", "materials", "LoadMaterialsAsync")]
    [InlineData("EstimateView.CostSummary.cs", "summary", "LoadCostSummaryAsync")]
    [InlineData("EstimateView.CostTotals.cs", "totals", "LoadCostTotalsAsync")]
    public void ReadUsesSharedSlotAndFrozenDocumentIdentity(string file, string tab, string method)
    {
        var source = Read(file);
        Assert.Contains("GridSearchRequestSlot _" + tab + "LoadRequest", source);
        Assert.Contains("_" + tab + "LoadRequest.Cancel();", source);
        Assert.DoesNotContain("_" + tab + "LoadCancellation", source);
        var start = source.IndexOf("private async Task " + method, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("\n    private ", start + 20, StringComparison.Ordinal);
        Assert.True(end > start);
        var load = source[start..end];
        var worker = load.IndexOf(tab == "summary" ? "var read = Task.Run(async () =>" : "await Task.Run(async () =>", StringComparison.Ordinal);
        Assert.True(worker >= 0);
        var legacyOpen = load.IndexOf("SqlServerDatabase.OpenAsync(connection, token)", worker, StringComparison.Ordinal);
        Assert.True(legacyOpen > worker);
        var workerEnd = load.IndexOf("}, token);", legacyOpen, StringComparison.Ordinal);
        Assert.True(workerEnd > worker);
        // The owned branch publishes separately before the legacy worker.
        // Match the corresponding legacy publication, not that earlier guard.
        var ownership = "CostReadCurrent(request, version, _" + tab + "LoadVersion, contract, connection)";
        if (tab == "summary") Assert.Contains("bool ReadCurrent() => " + ownership, load[..worker]);
        var publication = load.IndexOf(tab == "summary" ? "if (!ReadCurrent()) return;" : "!" + ownership,
            workerEnd, StringComparison.Ordinal);
        Assert.True(worker >= 0 && workerEnd > worker && publication > workerEnd);
        if (tab == "summary")
        {
            // A read-only viewport may paint while SQL is pending. The authoritative
            // publication still waits for the same worker before testing the owner.
            var pending = load.IndexOf("pendingRead = read;",workerEnd,StringComparison.Ordinal);
            var waited = load.IndexOf("var snapshot = await read;",workerEnd,StringComparison.Ordinal);
            Assert.True(pending > workerEnd && waited > pending && publication > waited);
            Assert.Contains("if (!ScopedReadCurrent(snapshot.Cursor)) return;",load[publication..]);
        }
        Assert.Contains("var contract = _contractId;", load[..worker]);
        Assert.Contains("var connection = _sqlConnectionString;", load[..worker]);
        Assert.Contains("using var request = _" + tab + "LoadRequest.Begin();", load[..worker]);
        Assert.Contains("SqlServerDatabase.OpenAsync(connection, token)", load[worker..workerEnd]);
        Assert.DoesNotContain("_contractId", load[worker..workerEnd]);
        Assert.DoesNotContain("_sqlConnectionString", load[worker..workerEnd]);
        Assert.Contains("!ConfirmCostTabRevision(expected,", load[publication..]);
        Assert.Contains("if (request.IsCurrent)", load[publication..]);
        Assert.Contains("request.Dispose();", load[publication..]);
    }

    [Theory]
    [InlineData("EstimateView.Materials.cs", "Materials", "materials")]
    [InlineData("EstimateView.CostSummary.cs", "Summary", "summary")]
    public void WarmCostTabWaitsForRetiredPollAndUsesOnlyItsOwnVisit(string file, string owner, string tab)
    {
        var source = Read(file);
        int request = source.IndexOf($"RunForegroundScopedCostProbeAsync({owner}Panel,", StringComparison.Ordinal);
        int load = source.LastIndexOf("private async Task Load", request < 0 ? 0 : request, StringComparison.Ordinal);
        Assert.True(request > load && load >= 0);
        Assert.DoesNotContain("_scopedEstimatePollCancellation is null", source[load..request]);
        int probe = source.IndexOf($"PollScoped{owner}Async(foreground: true)", request, StringComparison.Ordinal);
        int full = source.IndexOf("var expected = _serverRevision;", request, StringComparison.Ordinal);
        Assert.True(probe > request && full > probe);
        Assert.Contains($"probeVisit == _{tab}FeedVisit", source[request..probe]);
        Assert.Contains("ReferenceEquals(probeOwner, _scopedCursor)", source[request..probe]);
        Assert.Contains("ReferenceEquals(probeDocument, _estimate)", source[request..probe]);
        Assert.Contains($"CanPollScoped{owner}(foreground: true)", source[request..probe]);

        var shared = Read("EstimateView.ScopedFeed.cs");
        int begin = shared.IndexOf("private void BeginScopedEstimatePoll", StringComparison.Ordinal);
        int end = shared.IndexOf("private void EndScopedEstimatePoll", begin, StringComparison.Ordinal);
        int wait = shared.IndexOf("private async Task RunForegroundScopedCostProbeAsync", end, StringComparison.Ordinal);
        Assert.True(begin >= 0 && end > begin && wait > end);
        Assert.Contains("TaskCreationOptions.RunContinuationsAsynchronously", shared[begin..end]);
        int release = shared.IndexOf("_scopedEstimatePollCancellation = null;", end, StringComparison.Ordinal);
        int signal = shared.IndexOf("drained.SetResult();", end, StringComparison.Ordinal);
        Assert.True(release > end && signal > release && wait > signal);
        int awaitDrain = shared.IndexOf("await drained.Task;", wait, StringComparison.Ordinal);
        int run = shared.IndexOf("if (current()) await poll();", wait, StringComparison.Ordinal);
        Assert.True(awaitDrain > wait && run > awaitDrain);
        Assert.Contains("if (!current()) return;", shared[wait..awaitDrain]);
        Assert.Contains("ReferenceEquals(_scopedEstimatePollOwner, panel)", shared[wait..awaitDrain]);
        Assert.Contains("!active.IsCancellationRequested", shared[wait..awaitDrain]);
    }

    [Fact]
    public void ScopedTotalsFullRecoveryRetainsBothHistoryWitnesses()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerCostTotals.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var capture = source.IndexOf(" CaptureOwnedTotalsAsync(", StringComparison.Ordinal);
        var poll = source.IndexOf(" PollOwnedTotalsAsync(", capture, StringComparison.Ordinal);
        var end = source.IndexOf("private static OwnedTotals ReadOwnedTotals", poll, StringComparison.Ordinal);
        Assert.Contains("displayed: displayed, probeCursor: observed, retainedDisplayed: published", source[capture..poll]);
        // A newer complete observation is not permission to reuse when the
        // UI no longer owns a published projection (passed kinds == null).
        var polling = source[poll..end];
        Assert.Contains("kinds is not null && observed?.IsCompletedContinuationOf(owner) == true", polling);
        Assert.Contains("displayed: canProbe ? null : owner,", polling);
        Assert.Contains("probeCursor: observed,", polling);
        Assert.Contains("published is null || observed.IsCompletedContinuationOf(published)",polling);
        Assert.Contains("MinimumValidVersion = checkpoint.MinimumValidVersion",source);
        Assert.Contains("probeKinds: canProbe ? kinds : null, retainedDisplayed: canProbe ? SqlFeedSnapshot.OldestDisplayed(owner,published) : published ?? owner", polling);
    }

    [Fact]
    public void TotalsOnlyAdvancesPublishedHistoryBasisAfterBindingRealRows()
    {
        var source = Read("EstimateView.CostTotals.cs");
        int bind = source.IndexOf("TotalsShow(preserveRows: true, publicationCurrent: PublicationCurrent);", StringComparison.Ordinal);
        int check = source.IndexOf("if (!PublicationCurrent()) return;", bind, StringComparison.Ordinal);
        int next = source.IndexOf("_totalsPublishedCursor = financial.Cursor;", StringComparison.Ordinal);
        int poll = source.IndexOf("private async Task PollScopedTotalsAsync()", StringComparison.Ordinal);
        Assert.True(bind >= 0 && check > bind && next > check && poll > next);
        Assert.DoesNotContain("_totalsPublishedCursor =", source[poll..]);
        // A failed first load or invalidated view has no usable rows. It must
        // take the existing full read next time, not leave the visible tab blank.
        Assert.Contains("var previous = _costTotalsData;", source[poll..]);
        Assert.Contains("var canReuse = pendingDisplay is null && previous is not null && published is not null", source[poll..]);
        Assert.DoesNotContain("_costTotalsData is not { } previous) return;", source[poll..]);
    }

    [Fact]
    public void TotalsOpeningCannotPublishWriterEvidenceOrRetainForeignRows()
    {
        var load = Read("EstimateView.CostTotals.cs");
        var opening = Read("EstimateView.CostTotals.OpeningViewport.cs");
        Assert.Contains("expense is null && ColdOwner() && view.TotalsGrid.ItemsSource is null", load);
        Assert.Contains("_totalsPendingDisplay is null && !_totalsProjection.IsPending", load);
        Assert.Contains("_costTotalsData is null && _scopedTotalsGridOriginal is null", load);
        Assert.Contains("!opening.Complete || !ReferenceEquals(TotalsGrid?.ItemsSource, opening.Source)", load);
        Assert.Contains("!ReferenceEquals(financial.Totals, opening.Data)", load);
        Assert.Contains("!ReferenceEquals(financial.Cursor, opening.Cursor)", load);
        Assert.Contains("opening.Retain = HeldOpening() && ReferenceEquals(financial, _totalsPublishedRead)", load);
        Assert.Contains("ClearTotalsOpening(version);", load);
        Assert.Contains("cursor.IsCompletedContinuationOf(floor)", opening);
        Assert.Contains("ReferenceEquals(data, read.Result.Totals) && ReferenceEquals(cursor, read.Result.Cursor)", opening);
        Assert.Contains("BuildTotalsRows(data, cost, sell)", opening);
        Assert.Contains("BindOpeningRows(grid, rows, Live, opening.Undo,", opening);
        Assert.Contains("OpeningGridRows.RowHeightBound(grid)", opening);
        Assert.Contains("GridViewportOffsets.FindViewport(view.TotalsScroll)", opening);
        // The pending SQL offer can paint immutable figures, but must never
        // install an editable original or mark those figures as confirmed.
        int confirmation = opening.IndexOf("private bool TryConfirmTotalsOpening(", StringComparison.Ordinal);
        int inputs = opening.IndexOf("public sealed partial class TotalsRow", StringComparison.Ordinal);
        Assert.True(confirmation >= 0 && inputs > confirmation);
        var offer = opening[..confirmation];
        Assert.Contains("rows.Any(row => row.CostEditable || row.SellEditable)) return await read;", offer);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, opening.Source)", offer);
        Assert.Contains("ReferenceEquals(view, TotalsView)", offer);
        Assert.Contains("opening.FiguresCurrent = () => SameSource() && TileImage() == painted;", offer);
        Assert.Contains("opening.Complete = await paint;", offer);
        Assert.DoesNotContain("_totalsShownData =", offer);
        Assert.DoesNotContain("ApplyOpeningInputs(", offer);
        // Neither the offer nor the confirmation publishes writer evidence.
        Assert.DoesNotContain("_scopedTotalsGridOriginal =", opening);
        Assert.DoesNotContain("_totalsRevision =", opening);
        Assert.DoesNotContain("_totalsPublishedCursor =", opening);
        Assert.DoesNotContain("_totalsPublishedRead =", opening);

        // Only the native publication, behind its owner/visit fence and after
        // installing the authoritative original, can grant input permissions.
        int publication = load.IndexOf("private void PublishScopedTotals(", StringComparison.Ordinal);
        int install = load.IndexOf("_scopedTotalsGridOriginal = original = financial.Original;", publication, StringComparison.Ordinal);
        int confirm = load.IndexOf("TryConfirmTotalsOpening(financial, PublicationCurrent)", install, StringComparison.Ordinal);
        int finish = load.IndexOf("if (!PublicationCurrent()) return;", confirm, StringComparison.Ordinal);
        int published = load.IndexOf("_totalsPublishedCursor = financial.Cursor;", confirm, StringComparison.Ordinal);
        Assert.True(publication >= 0 && install > publication && confirm > install && finish > confirm && published > finish);
        Assert.Contains("_totalsFeedVisit == visit && _totalsLoadVersion == load", load[publication..install]);
        Assert.Contains("ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor)", load[publication..install]);
        Assert.Contains("if (!PublicationCurrent()) return;", load[publication..install]);
        Assert.Contains("if (!PublicationCurrent()) return;", load[finish..published]);

        var confirmed = opening[confirmation..inputs];
        int apply = confirmed.IndexOf("source[i].ApplyOpeningInputs(", StringComparison.Ordinal);
        int shown = confirmed.IndexOf("_totalsShownData = opening.Data;", StringComparison.Ordinal);
        Assert.True(apply >= 0 && shown > apply);
        var proof = confirmed[..apply];
        Assert.Contains("Complete: true, Source: { } source, PaintedRows: { } rows", proof);
        Assert.Contains("opening.Version != _totalsLoadVersion || read.HistoryLost", proof);
        Assert.Contains("!ReferenceEquals(read.Cursor, opening.Cursor) || !ReferenceEquals(read.Totals, opening.Data)", proof);
        Assert.Contains("_totalsPendingDisplay is not null || _totalsProjection.IsPending", proof);
        Assert.Contains("!owner() || !figures() || !source.SequenceEqual(rows, ReferenceEqualityComparer.Instance)", proof);
        Assert.Contains("if (!Current() || !ReferenceEquals(source[i], rows[i])) return false;", proof);
        Assert.Contains("TotalsArticleInputs(line)", proof);
        Assert.Contains("if (!Current() || !source.SequenceEqual(rows, ReferenceEqualityComparer.Instance)) return false;", confirmed[apply..shown]);
    }

    [Fact]
    public void MixedTerminalUsesAlreadyCapturedWindowAndOnlyPublishesAfterBothNativeReadbacks()
    {
        var source=Read("EstimateView.ScopedDiscount.cs");
        var proof=source.IndexOf("checkpoint.Window?.ProvesMixedRootWrites(",StringComparison.Ordinal);
        var native=source.IndexOf("ReadCellOriginals(conn,tx,nonce",proof,StringComparison.Ordinal);
        var financial=source.IndexOf("SqlServerCostTotals.TryReadMixedRoot(",native,StringComparison.Ordinal);
        var parent=source.IndexOf("EstimateReader.LiteralDisplayRow.WithTotals(",financial,StringComparison.Ordinal);
        var ready=source.IndexOf("mixedFinancial=mixedRead with { Parent=mixedParent }",parent,StringComparison.Ordinal);
        Assert.True(proof>=0 && native>proof && financial>native && parent>financial && ready>parent);
        Assert.DoesNotContain("ReadCompleteWindow(",source[proof..ready]);
        Assert.DoesNotContain("CaptureOwnedTotalsAsync(",source[proof..ready]);
        Assert.Contains("literalFinancial:true",source[native..financial]);
        Assert.Contains("rows,ct)",source[financial..parent]);
        var graph=Read("../GmcSmeta.Core/Db/SqlFinancialArticleSnapshot.cs");
        var shared=graph.IndexOf("if (mixedRoot is { } exact)",StringComparison.Ordinal);
        var fallback=graph.IndexOf("else observedRows = SqlServerCostSummary.ReadFinancialRootRows(",shared,StringComparison.Ordinal);
        var patch=graph.IndexOf("TryPatchPlanningRows(",fallback,StringComparison.Ordinal);
        Assert.True(shared>=0 && fallback>shared && patch>fallback);
        Assert.Contains("FinalizeRow(observed.Summary",graph[shared..fallback]);
        Assert.DoesNotContain("ReadFinancialRootRows(",graph[shared..fallback]);
    }

    [Fact]
    public void TotalsReentryReusesRowsOnlyAfterOwnedUnchangedProbe()
    {
        var source = Read("EstimateView.CostTotals.cs");
        var load = source[source.IndexOf("private async Task LoadCostTotalsAsync()", StringComparison.Ordinal)..
            source.IndexOf("private void PublishScopedTotals(", StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(displayed, _totalsFeedOwner)", load);
        Assert.Contains("!HasUnsettledCacheWrites", load);
        var probe = load.IndexOf("await SqlServerCostTotals.PollOwnedTotalsAsync", StringComparison.Ordinal);
        Assert.True(probe >= 0);
        var unchanged = load.IndexOf("checkedTotals.Checkpoint.Unchanged", probe, StringComparison.Ordinal);
        var admit = load.IndexOf("_totalsRevision = expected;", probe, StringComparison.Ordinal);
        Assert.True(unchanged > probe && admit > unchanged);
        Assert.Contains("!ScopedContextCurrent()", load[probe..admit]);
        Assert.Contains("checkedTotals.Checkpoint.Cursor.IsCompletedContinuationOf(displayed)", load[probe..admit]);
        Assert.DoesNotContain("TotalsShow(", load[probe..admit]);
        Assert.Contains("CaptureOwnedTotalsAsync", load[admit..]);
    }

    [Fact]
    public void ScopedTotalsRebindsOnlyWhenTheReadDiffersFromTheBoundRows()
    {
        var source = Read("EstimateView.CostTotals.cs");
        var publication = source[source.IndexOf("private void PublishScopedTotals(", StringComparison.Ordinal)..
            source.IndexOf("private bool CanPollScopedTotals()", StringComparison.Ordinal)];
        int admitted = publication.IndexOf("_costTotalsData = data = financial.Totals;", StringComparison.Ordinal);
        int keep = publication.IndexOf("if (!TotalsRowsCurrent(data))", admitted, StringComparison.Ordinal);
        int bind = publication.IndexOf("TotalsShow(preserveRows: true, publicationCurrent: PublicationCurrent);",
            keep, StringComparison.Ordinal);
        Assert.True(admitted >= 0 && keep > admitted && bind > keep);
        // The article inputs are compared with the new write original in place.
        Assert.True(publication.IndexOf("_scopedTotalsGridOriginal = original = financial.Original;", StringComparison.Ordinal) < admitted);

        var current = source[source.IndexOf("private bool TotalsRowsCurrent(", StringComparison.Ordinal)..
            source.IndexOf("private bool CanEditTotalsArticle(", StringComparison.Ordinal)];
        // Equal figures alone are not enough: the rows also carry the article
        // inputs of the write original, and a posted projection must still run.
        Assert.Contains("_totalsShownData is not { } shown || !shown.SameTotals(next) || _totalsProjection.IsPending", current);
        Assert.Contains("TotalsGrid?.ItemsSource is not ObservableCollection<TotalsRow> source", current);
        Assert.Contains("row.Key != line.Key || row.CostEditable != costEditable ||", current);
        Assert.Contains("row.SellEditable != sellEditable || row.CostRaw != costRaw) return false;", current);
        // One projection of the original feeds both the bound rows and the comparison.
        Assert.Equal(2, source.Split("TotalsArticleInputs(line)").Length - 1);

        // Only TotalsShowCurrent writes what the rows hold: nothing before the
        // first patch, the figures only after the last tile.
        Assert.Equal(4, source.Split("_totalsShownData").Length - 1);
        var show = source[source.IndexOf("private void TotalsShowCurrent(", StringComparison.Ordinal)..
            source.IndexOf("private bool TotalsRowsCurrent(", StringComparison.Ordinal)];
        int dropped = show.IndexOf("_totalsShownData = null;", StringComparison.Ordinal);
        int patched = show.IndexOf("source[i].ApplyPresentation(rows[i]);", StringComparison.Ordinal);
        int lastTile = show.IndexOf("RenderTotalsTiles(d, view, costSum, sellSum, Current)", StringComparison.Ordinal);
        int held = show.IndexOf("_totalsShownData = d;", StringComparison.Ordinal);
        Assert.True(dropped >= 0 && patched > dropped && lastTile > patched && held > lastTile);
    }

    [Fact]
    public void FirstScopedTotalsRequiresPublishedAuthoritativeSummaryAndKeepsExistingPublicationFence()
    {
        var summary = Read("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("out document, out rules, token", summary);
        Assert.Contains("_scopedSummaryTotalsRules = owned?.Rules;", summary);
        var source = Read("EstimateView.CostTotals.cs");
        int candidate = source.IndexOf("var firstTotalsVisit=",StringComparison.Ordinal);
        int start = source.IndexOf("_totalsLoading = true;", candidate < 0 ? 0 : candidate, StringComparison.Ordinal);
        Assert.True(candidate >= 0 && start > candidate);
        var cache = source[candidate..start];
        Assert.Contains("observedHistory is null && published is null", cache);
        Assert.Contains("ScopedEstimateReady(document)", cache);
        Assert.Contains("!HasUnsettledCacheWrites", cache);
        Assert.Contains("_summarySalePreviewOwner is null", cache);
        Assert.Contains("ReferenceEquals(summaryPublished, _summaryFeedBasis)", cache);
        Assert.Contains("ReferenceEquals(amounts.Data, cachedSummary)", cache);
        Assert.Contains("ReferenceEquals(displayed, _scopedSummaryOwner)",cache);
        Assert.Contains("(firstTotalsVisit || retiredCompanyId is not null)",cache);
        Assert.Contains("if(!firstTotalsVisit && summarySource?.CoversRetiredTotals(nonce,displayed!,observedHistory,published)!=true)",cache);
        Assert.Contains("summarySource=null;",cache);
        Assert.Contains("priorTotals is null && priorOriginal is null && _totalsPublishedRead is null && _totalsFeedOwner is null",cache);
        int read = source.IndexOf("published, summarySource, expense,",start,StringComparison.Ordinal);
        int fence = source.IndexOf("!ScopedContextCurrent()", read < 0 ? 0 : read, StringComparison.Ordinal);
        int publish = source.IndexOf("PublishScopedTotals(financial, displayed, expected, pendingDisplay, opening is null ? null : HeldOpening);", StringComparison.Ordinal);
        Assert.True(read > start && fence > read && publish > fence);
    }

    [Fact]
    public void ScopedTotalsDoesNotReadOrPublishForRetiredDocumentOwner()
    {
        var source = Read("EstimateView.CostTotals.cs");
        Assert.Contains("nonce is null ? CapturePublishedCostBaseline(expected, false) : null", source);
        Assert.Contains("ReferenceEquals(document, _estimate) && ReferenceEquals(displayed, _scopedCursor)", source);
        var guard = source.IndexOf("if (!ScopedContextCurrent() || displayed is null) return;", StringComparison.Ordinal);
        var read = source.IndexOf("var read = SqlServerCostTotals.CaptureOwnedTotalsAsync", guard, StringComparison.Ordinal);
        var publish = source.IndexOf("PublishScopedTotals(financial, displayed, expected, pendingDisplay, opening is null ? null : HeldOpening);", read, StringComparison.Ordinal);
        Assert.True(guard >= 0 && read > guard && publish > read);
        Assert.Contains("!financial.Cursor.IsCompletedContinuationOf(displayed)", source[read..publish]);
        Assert.Contains("await ReadTotalsWithOpeningAsync(read, offer.Task, view, ColdOwner, displayed, version, token)", source[read..publish]);
        Assert.Contains("bool HeldOpening() => opening is null || ReferenceEquals(opening, _totalsOpening)", source[read..publish]);
        Assert.Contains("displayed, token, observedHistory, published, summarySource, expense,",source[read..publish]);
        Assert.Contains("visit == _totalsFeedVisit && ReferenceEquals(observedHistory, _totalsFeedObserved)", source);
        Assert.DoesNotContain("_totalsFeedObserved = null", source);
        Assert.Contains("observed, canReuse ? _totalsFeedKinds : null, token, published, expense,ordinaryHint)", source);
        Assert.Contains("!result.Checkpoint.Cursor.IsCompletedContinuationOf(observed)", source);
        Assert.Contains("if (nonce is not null ? ScopedContextCurrent() :", source);
        Assert.Contains("ReferenceEquals(_totalsFeedOwner, _scopedCursor)", source);
        var poll = source[source.IndexOf("private async Task PollScopedTotalsAsync()", StringComparison.Ordinal)..
            source.IndexOf("// ------------------------------------------------------------------ show", StringComparison.Ordinal)];
        Assert.Contains("CanPollScopedTotals()", poll);
        Assert.Contains("_totalsFeedVisit == visit", poll);
        Assert.Contains("ReferenceEquals(original, _scopedTotalsGridOriginal)", poll);
        Assert.Contains("ReferenceEquals(observed, _totalsFeedObserved)", poll);
        Assert.Contains("if (!Current()) return;", poll);
        Assert.Contains("ReferenceEquals(pendingDisplay, _totalsPendingDisplay)", poll);
        Assert.Contains("ReferenceEquals(expense,OwnExpenseReadback(pendingDisplay))", poll);
        Assert.Contains("PublishScopedTotals(financial, owner, revision, pendingDisplay)", poll);
        Assert.Contains("_totalsFeedObserved = result.Checkpoint.Cursor;", poll);
        Assert.Contains("_scopedTotalsGridOriginal = null;", poll);
        var publication = source[source.IndexOf("private void PublishScopedTotals(", StringComparison.Ordinal)..
            source.IndexOf("private bool CanPollScopedTotals()", StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor)", publication);
        Assert.Contains("_totalsFeedVisit == visit && _totalsLoadVersion == load", publication);
        var bind = publication.IndexOf("TotalsShow(preserveRows: true, publicationCurrent: PublicationCurrent);", StringComparison.Ordinal);
        var settled = publication.IndexOf("if (!PublicationCurrent()) return;", bind, StringComparison.Ordinal);
        Assert.Contains("RequestExpiredParentReadback(owner,financial.Cursor,financial.MinimumValidVersion)",publication);
        var fence = publication.IndexOf("if (financial.HistoryLost) ClearScopedEstimateHistory();", StringComparison.Ordinal);
        var admit = publication.IndexOf("_totalsFeedObserved = observed = financial.Cursor;", StringComparison.Ordinal);
        Assert.True(bind >= 0 && settled > bind && fence > settled && admit > fence);
        Assert.Contains("if (PublicationCurrent()) UpdateUndoButtons();", publication[admit..]);
        Assert.Contains("if (!PublicationCurrent()) return;", publication[publication.IndexOf("catch (Exception ex)", StringComparison.Ordinal)..]);
        Assert.Equal(2, source.Split("await _totalsReadGate.WaitAsync(token)").Length - 1);
        Assert.Equal(2, source.Split("finally { _totalsReadGate.Release(); }").Length - 1);
        Assert.Contains("TotalsPanel.IsVisibleChanged", Read("EstimateView.ScopedFeed.cs"));
        Assert.Contains("await PollScopedTotalsAsync();", Read("EstimateView.ScopedFeed.cs"));
    }

    [Fact]
    public void ScopedSummaryUsesActualCursorAndNeverOpensLegacyWriteBaseline()
    {
        var summary = Read("EstimateView.CostSummary.cs");
        var start = summary.IndexOf("if (nonce is not null)", StringComparison.Ordinal);
        var end = summary.IndexOf("using var conn = await SqlServerDatabase.OpenAsync", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var scoped = summary[start..end];
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32OnWorker", scoped);
        Assert.Contains("CaptureSummaryRecoveryCheckpoint(conn, tx, ct, displayed, summaryBasis, observed)", scoped);
        Assert.Contains("ReadScopedSummarySnapshot(conn, tx, nonce, contract, locked, checkpoint, ct,", scoped);
        var admission = summary.Split("bool ScopedReadCurrent(")[1].Split("try")[0];
        Assert.Contains("visit == _summaryFeedVisit && ReferenceEquals(document, _estimate)", admission);
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved)", admission);
        Assert.Contains("ReferenceEquals(_scopedEstimatePollOwner, SummaryPanel)", summary);
        var sharedReader=Read("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("transaction: tx, rehearsalSchema: 32", sharedReader);
        Assert.DoesNotContain("ReadCellWriteBaseline",sharedReader);
        Assert.Contains("return (owned.Data, Owned: owned, Cursor: checkpoint.Cursor, Kinds: checkpoint.EnabledKinds)", scoped);
        Assert.Contains("Baseline: (CellWriteBaseline?)null", scoped);
        Assert.DoesNotContain("RevisionAsync", scoped);
        Assert.DoesNotContain("ReadCellWriteBaseline", scoped);
        var projection = scoped.IndexOf("early = Task.Run(() =>", StringComparison.Ordinal);
        Assert.True(projection >= 0);
        var native = scoped.IndexOf("var owned = ReadScopedSummarySnapshot(", projection, StringComparison.Ordinal);
        Assert.True(native > projection);
        Assert.Contains("PrepareSummaryProjection(data, options, previewToken, exactCache,",scoped[projection..native]);
        Assert.Contains("borrowedAmounts is null ? cache : cache with { Amounts = borrowedAmounts }",scoped[projection..native]);
        Assert.Contains("offer.TrySetResult((data, checkpoint.Cursor, rows))",scoped[projection..native]);
        Assert.Contains("formatted.TrySetResult(projection)",scoped[projection..native]);
        Assert.Contains("TaskCompletionSource<PreparedSummaryProjection>",summary);
        Assert.Contains("ReferenceEquals(prepared.Input.Data, lease.Data)",summary);
        Assert.Contains("ReferenceEquals(prepared.Result.AmountSnapshot.Data, lease.Data)",summary);
        Assert.Contains("SummaryOptionsStillCurrent(prepared.RequestedOptions)",summary);
        var completed = scoped.IndexOf("}, token);", native, StringComparison.Ordinal);
        var settled = scoped.IndexOf("var scopedPrepared = early is null ?", completed, StringComparison.Ordinal);
        Assert.True(projection >= 0 && completed > projection && settled > completed);
        Assert.Contains("await early.ConfigureAwait(false)", scoped[settled..]);
        Assert.Contains("!ReferenceEquals(scopedPrepared.Input.Data, scopedData.Data)",scoped[settled..]);
        Assert.Contains("if (!ScopedReadCurrent(snapshot.Cursor)) return;", summary);
        Assert.Contains("result?.IsCompletedContinuationOf(displayed) == true", admission);
        Assert.Contains("ReferenceEquals(_scopedSummaryOwner, _scopedCursor)", summary);
        Assert.Contains("_scopedSummaryCursor = _scopedSummaryOwner = null;", summary);
        Assert.Contains("!HasGridEdit(SummaryGrid)", admission);
        Assert.Contains("SummaryWriteReady => _scopedReadNonce is null", summary);
        var roundTrip = Read("EstimateView.SummaryRoundTrip.cs");
        Assert.Contains("if (_scopedReadNonce is not null)", roundTrip);
        Assert.Contains("SummaryExcel_Click(sender, e);", roundTrip);
        Assert.Contains("if (_scopedReadNonce is not null || _summaryExcelCancellation", roundTrip);
    }

    [Fact]
    public void SharedOwnershipChecksKeepMutationReadbackSeparate()
    {
        var shared = Read("EstimateView.CostTabQueue.cs");
        Assert.Contains("request.IsCurrent && version == currentVersion && contract == _contractId", shared);
        Assert.Contains("connection == _sqlConnectionString;", shared);
        Assert.Contains("if (_materialsBusy || !_materialsLoading) return;", Read("EstimateView.Materials.cs"));
        var editor=Read("EstimateView.xaml.cs");
        Assert.Contains("if (active != \"summary\" && retainedFinancialMode!=\"summary\" && !_summaryBusy) CancelSummaryRead();", editor);
        Assert.Contains("retainedFinancialMode:_financialRootPassive is {Active:true} sourceFinancial",editor);
        Assert.Contains("(passive || mode==_visibleEstimateMode) ? sourceFinancial.Target.Mode:null",editor);
        Assert.Contains("if (_totalsLoading) SupersedeTotalsRead();", Read("EstimateView.CostTotals.cs"));
    }
}
