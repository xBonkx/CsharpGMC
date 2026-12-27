using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class VisibleTotalsTransportSubmitTests
{
    [Fact]
    public void OriginalFromFirstEditSurvivesOnlyToAdmissionOfThatExactCell()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        string App(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
        var edit = App("EstimateView.CostTotals.cs");
        var helper = App("EstimateView.CostTotals.Queue.cs");
        var submit = App("EstimateView.ScopedDiscount.cs");
        Assert.Contains("_totalsTransportInput = CaptureTotalsTransportInput(grid, row, e.Column)", edit);
        Assert.Contains("e.EditingElement.Tag = _totalsTransportInput", edit);
        Assert.Contains("_scopedReadNonce is not null || transport is not null", edit);
        Assert.Contains("ReferenceEquals(transport.Column, e.Column)", edit);
        Assert.Contains("ReferenceEquals(transport.Row, row)", edit);
        Assert.Contains("transport.Current()", edit);
        Assert.Contains("transport.Original", helper);
        Assert.Contains("ownerBeforeAdmission:", helper);
        Assert.Contains("ReferenceEquals(transport, _totalsTransportInput) && transport.Current()", helper);
        Assert.DoesNotContain("TotalsSnapshotReady", helper[helper.IndexOf("bool CurrentOwner() =>", StringComparison.Ordinal)..helper.IndexOf("private Task TotalsCommitAsync", StringComparison.Ordinal)]);
        foreach (var fence in new[] { "ReferenceEquals(row, grid.CurrentCell.Item)", "ReferenceEquals(column, grid.CurrentCell.Column)",
            "ReferenceEquals(original, _scopedTotalsGridOriginal)", "visit == _totalsFeedVisit", "load == _totalsLoadVersion" })
            Assert.Contains(fence, helper);
        Assert.True(submit.IndexOf("if (ownerBeforeAdmission?.Invoke() == false)", StringComparison.Ordinal) <
            submit.LastIndexOf("_scopedOrder.Reserve()", StringComparison.Ordinal));
    }

    [Fact]
    public void PendingValueBelongsOnlyToDisplayedCellAndNeverBecomesSqlInput()
    {
        var helper = AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var pane = AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var view = AppResourceSource.ReadSource("EstimateTotalsPanel.xaml");
        Assert.Contains("""Text="{Binding CostDisplay}" """.TrimEnd(), view);
        Assert.Contains("""Text="{Binding SellDisplay}" """.TrimEnd(), view);
        Assert.Contains("{Binding CostRaw, Mode=OneTime}", view);
        Assert.Contains("{Binding SellRaw, Mode=OneTime}", view);
        Assert.Contains("transport.Original", helper);
        var pendingRoute = helper[helper.IndexOf("private async Task<bool> ShowTotalsPendingAsync", StringComparison.Ordinal)..
            helper.IndexOf("// Extended repeats", StringComparison.Ordinal)];
        const string fence = "if (!IsOwned() || !transport.Current()) return false;";
        var overlay = pendingRoute.IndexOf("transport.Row.SetPendingDisplay(column, display);", StringComparison.Ordinal);
        var firstFence = pendingRoute.IndexOf(fence, StringComparison.Ordinal);
        var preview = pendingRoute.IndexOf("PreviewDirectTotalsTiles(transport, column, value, pending, IsOwned);", StringComparison.Ordinal);
        var lastFence = pendingRoute.LastIndexOf(fence, StringComparison.Ordinal);
        var submit = pendingRoute.IndexOf("await save(IsOwned, Complete);", StringComparison.Ordinal);
        Assert.True(overlay >= 0 && firstFence > overlay && preview > firstFence && lastFence > preview && submit > lastFence);
        Assert.Equal(2, pendingRoute.Split(fence, StringSplitOptions.None).Length - 1);
        Assert.Contains("if (!attempted && transport.Standalone) ResolveRetiredTotalsEditor(transport, input", helper);
        Assert.Contains("outcome == PendingCellOutcome.Rejected) ClearTotalsPendingDisplay(pending)", helper);
        Assert.Contains("outcome == PendingCellOutcome.Uncertain", helper);
        Assert.Contains("_totalsPendingDisplay is { Outcome: not null } settled", pane);
        var publication = pane[pane.IndexOf("private void PublishScopedTotals", StringComparison.Ordinal)..];
        Assert.True(publication.IndexOf("_totalsRevision = revision", StringComparison.Ordinal) <
            publication.IndexOf("ClearTotalsPendingDisplay(pendingDisplay)", StringComparison.Ordinal));
        Assert.Contains("if (!ReferenceEquals(_totalsPendingDisplay, pending)) return;", helper);
        Assert.Contains("!RetainingAcceptedCellTab || !CanRetainTotalsDisplay(pending)",pane);
        Assert.Contains("view.TotalsGrid.Unloaded += (_, _) => ClearTotalsPendingDisplay",pane);
        Assert.Contains("if (pendingDisplay is not null) ClearTotalsPendingDisplay(pendingDisplay);", pane);
        Assert.Contains("""CostDisplay => _pendingCost ?? (_pendingFigures ?? this).CostText""", helper);
        Assert.Contains("""SellDisplay => _pendingSell ?? (_pendingFigures ?? this).SellText""", helper);
    }

    [Fact]
    public void Every_admitted_totals_article_displays_entered_value_before_sql_path()
    {
        var helper = AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var pane = AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var shared = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var show = helper.IndexOf("transport.Row.SetPendingDisplay(column, display);", StringComparison.Ordinal);
        var dispatch = helper.IndexOf("await save(IsOwned, Complete);", StringComparison.Ordinal);
        Assert.True(show >= 0 && dispatch > show);
        Assert.Contains("SqlTotalsArticlePolicy.TryFind(TotalsField(row.Key, column.SortMemberPath), out var article)", helper);
        Assert.Contains("!ScopedArticleAvailable(original, article)", helper);
        Assert.Contains("ApplyScopedArticleAsync(transport.Original", helper);
        Assert.Contains("CurrentOwner()", helper);
        Assert.Contains("cellOutcome: complete", helper);
        Assert.Contains("_totalsPendingDisplay is null || TotalsArticleBurstOpen", pane);
        Assert.Contains("_scopedReadNonce is not null && _totalsBindingIncomplete", pane);
        Assert.Contains("cellOutcome: outcomeCallback", shared);
        Assert.DoesNotContain("⏳", helper);
    }

    [Fact]
    public void DistinctArticleSuffixReusesOnlyItsExactAlreadyPaintedVisit()
    {
        var helper=AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var prior=helper[helper.IndexOf("var priorFigures=",StringComparison.Ordinal)..
            helper.IndexOf("var connection = _sqlConnectionString; var session",helper.IndexOf("var priorFigures=",StringComparison.Ordinal),StringComparison.Ordinal)];
        foreach(var fence in new[]{"firstRoot is null","ReferenceEquals(pending.Writer,burst)","pending.Visit==_totalsFeedVisit",
            "prior.Visit==_totalsFeedVisit","prior.Count==batch.Count","exact()","CanRetainTotalsDisplay(pending)",
            "IsMixedArticleBatch(burst,batch)","prior.Paint.MatchesShownArticle"})
            Assert.Contains(fence,prior);
        Assert.Contains("priorFigures?.Paint ?? root?.Paint,priorFigures?.Count ?? root?.Image.MixedArticleCount",helper);
        Assert.Contains("pending.PreparedFigures=null;",helper);
        Assert.Contains("pending.PreparedFigures=(visit,series.Count,preview)",helper);
    }

    [Fact]
    public void DirectTotalsTilesUseExistingCalculatorWithoutReplacingConfirmedRowsOrOriginals()
    {
        var helper = AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var preview = helper[helper.IndexOf("private void PreviewDirectTotalsTiles", StringComparison.Ordinal)..
            helper.IndexOf("private SqlTotalsArticle? PlainTotalsArticle", StringComparison.Ordinal)];
        Assert.Contains("!transport.Direct && (transport.Original.LegalOwner is null", preview);
        Assert.Contains("PlainTotalsArticle(transport.Row.Key, column) != transport.Article", preview);
        Assert.Contains("!data.MatchesShownArticle(transport.Row.Key, column, transport.Original.Value(transport.Article))", preview);
        Assert.Contains("!shown.SameTotals(data)", preview);
        Assert.Contains("data.PreviewLine(transport.Row.Key, column, value)", preview);
        Assert.Contains("preview.ArticleSubtotals()", preview);
        var restore = preview[preview.IndexOf("pending.RestoreTiles = () =>",StringComparison.Ordinal)..preview.IndexOf("var rowsReady",StringComparison.Ordinal)];
        Assert.Contains("if (!RestoreCurrent()) return;",restore);
        Assert.Contains("RestoreTileSubtotals(data, transport, column, proof)",restore);
        Assert.Contains("RenderTotalsTiles(data, view, oldCost, oldSell, RestoreCurrent)",restore);
        Assert.Contains("(_totalsPendingDisplay is null || isOwned()) && SameDisplay()", preview);
        Assert.DoesNotContain("_costTotalsData =", preview);
        Assert.DoesNotContain("_totalsShownData =", preview);
        Assert.Contains("pending?.RestoreTiles?.Invoke();", helper);
        var paint = helper.IndexOf("PreviewDirectTotalsTiles(transport, column, value, pending, IsOwned)", StringComparison.Ordinal);
        Assert.True(paint >= 0 && paint < helper.IndexOf("await save(IsOwned, Complete);", StringComparison.Ordinal));
    }

    [Fact]
    public void HiddenTotalsKeepDocumentReceiptsButCannotPaintAnotherVisit()
    {
        var scoped=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        var pane=AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var visual=AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var collect=scoped[scoped.IndexOf("private async Task CollectScopedCellReceiptsAsync(",StringComparison.Ordinal)..];
        Assert.True(collect.IndexOf("item.ConfirmedReceipt = confirmed.Receipt",StringComparison.Ordinal) <
            collect.IndexOf("OwnExpense.AppendDirectFifo(",StringComparison.Ordinal));
        var parent=scoped[scoped.IndexOf("private CellReadback? CaptureCellReadback()",StringComparison.Ordinal)..
            scoped.IndexOf("private ScopedCells? ReadCellOriginals(",StringComparison.Ordinal)];
        Assert.Contains("TotalsFifoReadback(burst)",parent);
        var fifo = parent.IndexOf("TotalsFifoReadback(burst)",StringComparison.Ordinal);
        Assert.DoesNotContain("_visibleEstimateMode",parent[Math.Max(0,fifo-140)..fifo]);
        Assert.Contains("ReferenceEquals(burst.Document, document)",parent);
        Assert.Contains("!ReferenceEquals(burst.Cursor, cursor)",parent);
        Assert.Contains("pending.Visit == _totalsFeedVisit",pane);
        Assert.Contains("!RetainingAcceptedCellTab || !CanRetainTotalsDisplay(pending)",pane);
        Assert.Contains("ReferenceEquals(read,_totalsPublishedRead)",visual);
        Assert.Contains("bool Owned() => ReferenceEquals(pending, _totalsPendingDisplay)",visual);
        var settle = visual[visual.IndexOf("item.Outcome = outcome;",StringComparison.Ordinal)..];
        Assert.Contains("if (outcome == PendingCellOutcome.Confirmed) return;",settle);
        Assert.Contains("item.Row.SetPendingDisplay(column, outcome == PendingCellOutcome.Uncertain ? display + \" ?\" : null)",settle);
        Assert.Contains("if (Owned()) pending.RestoreTiles?.Invoke();",settle);
        Assert.Contains("bool CurrentDisplay() => isOwned() && SameDisplay() && transport.OwnerCurrent()",visual);
        Assert.Contains("ReferenceEquals(view.TotalsGrid.ItemsSource, source) && _contractId == contract",visual);
        Assert.DoesNotContain("AppendDirectFifo",visual);
    }

    [Fact]
    public void ExactLocalTotalsPaintSkipsRoutineStatusButNeverSettlesAWrite()
    {
        var helper = AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var pane = AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var gate = helper[helper.IndexOf("private bool QuietTotalsPreview",StringComparison.Ordinal)..
            helper.IndexOf("private void ClearTotalsPendingDisplay",StringComparison.Ordinal)];
        foreach (var fence in new[] {"!_serverConflict", "_saveError is null", "_scopedUnresolved is null",
            "!_totalsBindingIncomplete", "Outcome: null or PendingCellOutcome.Confirmed", "current()"})
            Assert.Contains(fence,gate);
        var paint=helper[helper.IndexOf("private void PreviewDirectTotalsTiles",StringComparison.Ordinal)..
            helper.IndexOf("private SqlTotalsArticle? PlainTotalsArticle",StringComparison.Ordinal)];
        Assert.True(paint.IndexOf("RenderTotalsTiles(preview",StringComparison.Ordinal) <
            paint.IndexOf("pending.ExactFiguresCurrent = ()",StringComparison.Ordinal));
        Assert.Contains("rowsReady &&",paint);
        Assert.Contains("ReferenceEquals(owner,_scopedCursor)",paint);
        Assert.DoesNotContain("TotalsNoticeRequired",pane);
        var scoped = AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        Assert.Contains("if (QuietTotalsPreview || CurrentHeaderPreview is not null) SyncTotalsEditAvailability();", scoped);
        Assert.Contains("else SetStatus(_saveError ??", scoped);
        Assert.DoesNotContain("QuietTotalsPreview",gate[gate.IndexOf("=>",StringComparison.Ordinal)..]);
    }

    [Fact]
    public void VerifiedParentCanPaintTheSameTotalsReadWithoutASecondSqlFetch()
    {
        var pane=AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var parent=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var doc=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var route=pane[pane.IndexOf("private bool TryPublishParentTotals(",StringComparison.Ordinal)..
            pane.IndexOf("private void PublishScopedTotals(",StringComparison.Ordinal)];
        foreach (var fence in new[] {"loaded.FeedHistoryLost","HasGridEdit(TotalsGrid)","!parentCurrent()",
            "ReferenceEquals(OwnExpenseReadback(pending),read.Evidence)", "ReferenceEquals(read.Financial.Parent,_estimate)",
            "ReferenceEquals(read.Financial.Cursor,loaded.ScopedCursor)", "ReferenceEquals(loaded.ScopedCursor,_scopedCursor)",
            "IsCompletedContinuationOf(_totalsFeedObserved)"}) Assert.Contains(fence,route);
        Assert.Contains("PublishScopedTotals(read.Financial,read.Financial.Cursor,loaded.Revision,pending,parentCurrent)",route);
        Assert.DoesNotContain("CaptureOwnedTotalsAsync",route);
        Assert.Contains("if (_visibleEstimateMode == \"totals\" && !TryPublishMixedArticleTerminal(FocusOwnerCurrent) &&\n            !TryPublishParentTotals(scopedInsert, FocusOwnerCurrent) && !PassiveFinancialCovered(\"totals\")) _ = LoadCostTotalsAsync()",doc.ReplaceLineEndings("\n"));
        var cover = doc[doc.IndexOf("private bool PassiveFinancialCovered(string mode)", StringComparison.Ordinal)..
            doc.IndexOf("private void HideFinancialRootPassiveCover()", StringComparison.Ordinal)];
        Assert.Contains("_financialRootPassiveCover is not null && _financialRootPassive is not null", cover);
        Assert.Contains("ReferenceEquals(_financialRootPassiveCoveredPanel,FinancialRootPanel(mode))", cover);
        Assert.Contains("panel.SetCurrentValue(IsEnabledProperty,false)", cover);
        var passive = doc[doc.IndexOf("private void CompleteFinancialRootPassiveParent()", StringComparison.Ordinal)..
            doc.IndexOf("private void PassiveFinancialReadbackFailed()", StringComparison.Ordinal)];
        Assert.Contains("passive.Burst.Nonce!=_scopedReadNonce || passive.Session!=_scopedSession", passive);
        Assert.Contains("ReferenceEquals(document,_estimate) && ReferenceEquals(cursor,_scopedCursor)", passive);
        Assert.Contains("\"totals\"=>ReferenceEquals(_totalsFeedOwner,cursor) && Same(_totalsPublishedCursor) && Same(_totalsFeedObserved)", passive);
        Assert.Contains("else if(mode==\"totals\")await LoadCostTotalsAsync();", passive);
        Assert.Contains("bool parent=ParentCurrent(),target=TargetCurrent();", passive);
        Assert.Contains("if(parent && target)ClearFinancialRootPassive();", passive);
        Assert.Contains("else PassiveFinancialReadbackFailed();", passive);
        Assert.Contains("expenseReadback = new(sparse.Writes, expense, financial, fresh, confirmedReadback?.TotalsInverse?.Input.Visit)",parent);
    }

    [Fact]
    public void Settled_value_can_still_be_published_after_the_first_read_met_an_active_row_editor()
    {
        var pane = AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var poll = pane[pane.IndexOf("private bool CanPollScopedTotals()", StringComparison.Ordinal)..
            pane.IndexOf("// ------------------------------------------------------------------ show", StringComparison.Ordinal)];
        Assert.Contains("_totalsPendingDisplay is not { Outcome: null }", poll);
        Assert.Contains("var pendingDisplay = CaptureTotalsPendingReadback();", poll);
        Assert.Contains("var canReuse = pendingDisplay is null &&", poll);
        Assert.Contains("ReferenceEquals(pendingDisplay, _totalsPendingDisplay)", poll);
        Assert.Contains("PublishScopedTotals(financial, owner, revision, pendingDisplay);", poll);
    }

    [Fact]
    public void LinkedTotals_prepares_full_group_off_dispatcher_before_unchanged_fifo_gate()
    {
        var scoped = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var group = scoped[scoped.IndexOf("private async Task ApplyScopedArticleAsync", StringComparison.Ordinal)..
            scoped.IndexOf("private async Task ApplyScopedModeAsync", StringComparison.Ordinal)];
        var worker = group.IndexOf("prepared = await Task.Run", StringComparison.Ordinal);
        Assert.True(worker >= 0, "The linked Totals plan still builds on the WPF continuation after the read.");
        var finalGate = group.IndexOf("!Current() || ownerBeforeAdmission?.Invoke() == false", worker, StringComparison.Ordinal);
        var submit = group.IndexOf("await SubmitScopedEstimateAsync(prepared", worker, StringComparison.Ordinal);
        Assert.True(finalGate > worker && submit > finalGate);
        Assert.Contains("if (mode == \"totals\")", group[..worker]);
        Assert.Contains("embedded_totals_group_article_plan_worker", group[worker..finalGate]);
        Assert.Contains("return PrepareGroup();", group[worker..finalGate]);
        Assert.Contains("SqlWriteExecutor.Prepare(grouped.Intent, grouped)", group);
        Assert.Contains("ownerBeforeAdmission: ownerBeforeAdmission, cellOutcome: outcomeCallback", group[submit..]);
        Assert.Equal(1, group.Split("CaptureOwnedParentMoneyAsync(", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, group.Split("CaptureOwnedArticleMoneyAsync(", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void Attempting_a_second_edit_during_group_preparation_does_not_replace_first_edit_owner()
    {
        var totals = AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var beginning = totals[totals.IndexOf("private void TotalsGrid_BeginningEdit", StringComparison.Ordinal)..
            totals.IndexOf("private void TotalsGrid_PreparingCellForEdit", StringComparison.Ordinal)];
        var held = beginning.IndexOf("if (_totalsPendingDisplay is not null)", StringComparison.Ordinal);
        var reset = beginning.IndexOf("_totalsTransportInput = null", StringComparison.Ordinal);
        Assert.True(held >= 0 && reset > held, "A rejected second edit must not cause the accepted value to miss FIFO.");
        Assert.Contains("e.Cancel = true; return;", beginning[held..reset]);
    }

    [Fact]
    public void IndependentCostsReuseCellFifoAndOnlySettleFromEveryNativeArticle()
    {
        var helper = AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var pane = AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var readback = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var preflight = pane.IndexOf("!TotalsArticleBurstField(next, e.Column.SortMemberPath)",StringComparison.Ordinal);
        var resume = pane.IndexOf("TryContinueScopedInputReadback(\"totals\")",preflight,StringComparison.Ordinal);
        Assert.True(preflight>=0 && resume>preflight && pane.IndexOf("if (!TotalsArticleBurstOpen)",resume,StringComparison.Ordinal)>resume);
        Assert.Contains("Accepted.Any(i => i.Field == TotalsField(row.Key, column))", helper);
        Assert.Contains("CostTabOwner = transport.OwnerCurrent", helper);
        Assert.Contains("return EnqueueScopedBurstInput(burst, transport.Original.ContractId", helper);
        Assert.Contains("preview = preview.PreviewLine(item.Row.Key", helper);
        Assert.Contains("batch.All(c => c.Outcome.HasValue)", helper);
        Assert.Contains("article.MatchesIndependentArticle(cell.Receipt, observed)", readback);
    }

    [Fact]
    public void AllEightIndependentArticlesCanShareOriginalButCannotShareReceipts()
    {
        var epoch = Guid.NewGuid(); var owner = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        SqlTotalsArticleOriginal Capture(SqlWriteValue[] values, Guid? generation = null, bool locked = false, string mode = "sum") =>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single().Invoke([10L, 20L, generation ?? epoch, SqlWriteValue.From(""), values, SqlWriteValue.From(locked),
                    SqlWriteValue.From(mode), true, null, null, false, false, false, false]);
        var before = Enum.GetValues<SqlTotalsArticle>().Select(_ => SqlWriteValue.From(null)).ToArray();
        var original = Capture(before);
        var selected = SqlTotalsArticlePolicy.Articles.Where(a => a != SqlTotalsArticle.SmrPercent).ToArray();
        Assert.Equal(8, selected.Length);
        var after = before.ToArray();
        var saved = selected.Select((article, i) =>
        {
            var command = SqlTotalsArticleCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), owner,
                new Dictionary<SqlTotalsArticle, decimal?> { [article] = i }); // first NULL -> zero
            var change = Assert.Single(command.Intent.Changes);
            Assert.True(command.IsIndependentArticle(change.Target.Field));
            Assert.DoesNotContain(command.Intent.Expectations, e => e.Target != change.Target && selected.Any(a => original.Target(a) == e.Target));
            after[(int)article] = change.Desired;
            return (command, receipt: new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]));
        }).ToArray();
        var observed = Capture(after);
        foreach (var (command, receipt) in saved)
        {
            Assert.True(command.MatchesIndependentArticle(receipt, observed));
            Assert.False(command.MatchesIndependentArticle(receipt, Capture(after, Guid.NewGuid())));
            Assert.False(command.MatchesIndependentArticle(saved.First(s => s.command != command).receipt, observed));
            var changed = Assert.Single(receipt.Changes);
            var inverse = command.CreateInverse(owner, new(SqlWriteExecutionState.ConfirmedApplied, receipt, alreadyRecorded: true), Guid.NewGuid());
            Assert.Equal(changed.After, Assert.Single(inverse.Intent.Changes).Expected);
            Assert.Equal(changed.Before, Assert.Single(inverse.Intent.Changes).Desired);
        }
        after[(int)selected[0]] = SqlWriteValue.From(null);
        Assert.False(saved[0].command.MatchesIndependentArticle(saved[0].receipt, Capture(after)));
        Assert.True(saved[1].command.MatchesIndependentArticle(saved[1].receipt, Capture(after)));
        var sale = saved.Single(s => s.command.Intent.Changes[0].Target.Field == "transport_amount");
        var smr = saved.Single(s => s.command.Intent.Changes[0].Target.Field == "smr_amount");
        Assert.False(sale.command.MatchesIndependentArticle(sale.receipt, Capture(after, locked: true)));
        Assert.False(smr.command.MatchesIndependentArticle(smr.receipt, Capture(after, mode: "percent")));
        var percent = SqlTotalsArticleCommand.CreateOwnedSchema32(nonce, Capture(before, mode: "percent"), Guid.NewGuid(), owner,
            new Dictionary<SqlTotalsArticle, decimal?> { [SqlTotalsArticle.SmrPercent] = 20 });
        Assert.True(percent.IsIndependentArticle("smr_percent"));
    }

    [Theory]
    [InlineData(123.45)]
    [InlineData(null)]
    public void ClearingManualTransportSendsZeroAndItsInverseRetainsTheNativePreimage(double? before)
    {
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => SqlWriteValue.From(null)).ToArray();
        values[(int)SqlTotalsArticle.TransportAmount] = SqlWriteValue.From(before);
        values[(int)SqlTotalsArticle.PnrAmount] = SqlWriteValue.From(40.75d);
        var original = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke(
                [10L, 20L, Guid.NewGuid(), SqlWriteValue.From(""), values, SqlWriteValue.From(false),
                 SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        var owner = Guid.NewGuid();
        var command = SqlTotalsArticleCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"), original,
            Guid.NewGuid(), owner, new Dictionary<SqlTotalsArticle, decimal?> { [SqlTotalsArticle.TransportAmount] = 0m });
        var change = Assert.Single(SqlWriteExecutor.Prepare(command.Intent, command).Intent.Changes);
        Assert.Equal("transport_amount", change.Target.Field);
        Assert.Equal(SqlWriteValue.From(before), change.Expected);
        Assert.Equal(SqlWriteValue.From(0d), change.Desired);
        var receipt = new SqlWriteReceipt(command.Intent, [new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)]);
        var inverse = command.CreateInverse(owner, new(SqlWriteExecutionState.ConfirmedApplied, receipt, alreadyRecorded: true), Guid.NewGuid());
        var undo = Assert.Single(inverse.Intent.Changes);
        Assert.Equal(change.Target, undo.Target);
        Assert.Equal(change.Desired, undo.Expected);
        Assert.Equal(change.Expected, undo.Desired);
    }
}
