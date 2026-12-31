namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryBulkMarkupOwnershipTests
{
    [Fact]
    public void FillEmptyWorkRetailIsScopedToOriginallySelectedNativeNullsBeforeTheExistingMarkupHandoff()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var helpers = AppResourceSource.ReadSource("EstimateView.CostSummary.Markup.cs");
        var menu = source[source.IndexOf("internal void SummaryGrid_ContextMenuOpening(", StringComparison.Ordinal)..
            source.IndexOf("private long[] SummarySupplierIds(", StringComparison.Ordinal)];
        Assert.Contains("Заполнить пустую розницу СМР", menu);
        Assert.Contains("ApplyScopedSummaryMarkupAsync(ids, allRows: false, onlyEmpty: true)", menu);
        Assert.Contains("MenuCurrent() && new HashSet<long>(ids).SetEquals(SummarySelectedIds())", menu);
        Assert.Contains("original.Graph.Cells[new(SqlWriteEntity.Position, id, \"work_sell\")].Value is null", helpers);
        var scope = helpers[helpers.IndexOf("private bool ScopedSummaryFillEmptyMarkupScope", StringComparison.Ordinal)..
            helpers.IndexOf("private MenuItem? CreateScopedSummarySupplierMarkupMenuItem", StringComparison.Ordinal)];
        Assert.Contains("""_doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false }""", scope);
        Assert.Contains("Kind: \"pos\", HasKids: false, IsTransport: false", scope);
        Assert.Contains("SupplierMixed: false, SupplierGroupKey: null", scope);
        Assert.Contains("row.MemberIds is [var id] && id == row.PositionId", scope);
        Assert.Contains("SqlFinancialGraphCommand.TryGetSummaryWorkClearEvidence(original,", scope);
        Assert.Contains("""new(id, row.SystemId, row.Name, row.Unit), "work_sell", out _)""", scope);
        Assert.DoesNotContain("IsOrdinarySummaryWorkRow", scope);
        Assert.DoesNotContain("_scopedSummaryNumbers", scope);
        Assert.DoesNotContain("_scopedSummarySuppliers", scope);
        Assert.DoesNotContain("row.IsFact", scope);
        var owner = BulkMarkup();
        var capture = owner.IndexOf("var selectedIds = planIds.ToHashSet()", StringComparison.Ordinal);
        var filter = owner.IndexOf("planIds = native is not null ? planIds.Where", StringComparison.Ordinal);
        var prompt = owner.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var compute = owner.IndexOf("CreateSummaryMarkup(financial!.Original, planIds, percent", StringComparison.Ordinal);
        var fifo = owner.IndexOf("SubmitPreparedSummaryMarkupAsync(prepared, planIds", StringComparison.Ordinal);
        var nativeCompute = owner.IndexOf("SummaryNativeMarkupPairs(native,planIds)", StringComparison.Ordinal);
        Assert.True(capture >= 0 && filter > capture && prompt > filter &&
            nativeCompute > prompt && compute > nativeCompute && fifo > compute);
        Assert.Contains("allRows || financial is null || !ScopedSummaryFillEmptyMarkupScope(selection, selectedIds.Count, financial.Original)", owner[..filter]);
        Assert.Contains("""planIds.Where(id=>native.Numbers[(id,"work_sell")].Value.Value is null).ToArray()""", owner[filter..prompt]);
        Assert.Contains("EmptySummaryWorkSellTargets(financial.Original, planIds).ToArray()", owner[filter..prompt]);
        Assert.Contains("if (planIds.Length == 0) return;", owner[filter..prompt]);
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(nonce,pairs,", owner[nativeCompute..compute]);
        Assert.Contains("return SqlWriteExecutor.Prepare(markup.Intent,markup);", owner[nativeCompute..compute]);
        Assert.Contains("ReferenceEquals(originals, _scopedSummaryNumbers)", owner[filter..fifo]);
        Assert.Contains("ScopedSummaryFillEmptyMarkupScope(selection, selectedIds.Count, financial.Original)", owner[filter..fifo]);
        Assert.Contains("SummaryMarkupSelectionCurrent(selection, selectedIds)", owner[filter..fifo]);
        AssertExactMarkupSelection(source);
        Assert.Contains("ReferenceEquals(financial, _scopedSummaryFinancial)", owner[filter..fifo]);
        Assert.Contains("onlyEmpty && prepared.Intent.Changes.All", owner[compute..fifo]);
        Assert.DoesNotContain("ApplySmrMarkupWithRevision", owner);
    }

    [Fact]
    public void OrdinaryMarkupPairsUseOneUniqueMembershipPassWithoutRelaxingNativeAdmission()
    {
        var source=AppResourceSource.ReadSource("EstimateView.CostSummary.Markup.cs");
        var start=source.IndexOf("private bool OrdinarySummaryMarkupPairsReady(",StringComparison.Ordinal);
        var end=source.IndexOf("private static (SqlScopedNumericCell Sell,SqlScopedNumericCell Cost)[] SummaryNativeMarkupPairs",StringComparison.Ordinal);
        Assert.True(start>=0 && end>start);
        var gate=source[start..end];
        Assert.Contains("OrdinaryEstimateMoneyOwner &&",gate);
        Assert.Contains("_scopedSummaryCursor is {IsPartial:false} cursor && originals is not null",gate);
        Assert.Contains("_summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)==true",gate);
        Assert.Contains("ids.Count is >=1 and <=SqlPurchasePriceKeyCommand.MaxOwnedPositions && SummaryMarkupPairsAll(ids,id=>",gate);
        Assert.Contains("""originals.Numbers.TryGetValue((id,"work_sell"),out var sell) &&""",gate);
        Assert.Contains("""originals.Numbers.TryGetValue((id,"work_cost"),out var cost) &&""",gate);
        Assert.Contains("sell.ContractId==_contractId && sell.Identity.ObjectId==_objectId && sell.Identity.ProtocolEpoch==cursor.ProtocolEpoch",gate);
        Assert.Contains("sell.Identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false}",gate);
        Assert.Contains("_doc.CompanyId is null ? sell.Identity.NumericOwner is null : sell.Identity.NumericOwner is {} owner",gate);
        Assert.Contains("owner.CompanyId==_doc.CompanyId && SqlNoteWriteBaseline.IsIndependentNumericOwner(owner)",gate);
        Assert.Contains("SqlPlainPositionRead.SameIdentity(sell.Identity,cost.Identity)",gate);
        Assert.Contains("ids is long[] || ids.GetType()==typeof(List<long>)",gate);
        Assert.Contains("? UniqueSummaryMarkupMembers(ids,ids.Count,ready)",gate);
        Assert.Contains(": ids.Distinct().Count()==ids.Count && ids.All(ready)",gate);
        Assert.Contains("HashSet<long>? seen=count<=1 ? null : new(count)",gate);
        Assert.Contains("if(++visited>count || seen is not null && !seen.Add(id) || !ready(id))return false",gate);
        Assert.Contains("return visited==count;",gate);
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var financial=AppResourceSource.ReadSource("EstimateView.FinancialGraph.cs");
        Assert.Contains("OrdinarySummaryMarkupPairsReady(row.MemberIds,_scopedSummaryNumbers)",summary);
        Assert.Contains("OrdinarySummaryMarkupPairsReady(ids,_scopedSummaryNumbers)",summary);
        Assert.Contains("OrdinarySummaryMarkupPairsReady(ids,originals)",summary);
        Assert.Contains("OrdinarySummaryMarkupPairsReady(ids,edit.NumericOriginals)",financial);
        AssertExactMarkupSelection(summary);
    }

    [Fact]
    public void ConfirmedMarkupReservesEditorDuringWorkerPreparationAndReleasesItBeforeOneFifoWrite()
    {
        var owner = BulkMarkup();
        var accepted = owner.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var reserve = owner.IndexOf("Interlocked.Increment(ref _pendingWrites)", StringComparison.Ordinal);
        var worker = owner.IndexOf("await Task.Run", StringComparison.Ordinal);
        var prepare = owner.IndexOf("SqlFinancialGraphCommand.CreateSummaryMarkup(financial!.Original, planIds, percent", StringComparison.Ordinal);
        var native = owner.IndexOf("SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(nonce,pairs,", StringComparison.Ordinal);
        var release = owner.IndexOf("Interlocked.Decrement(ref _pendingWrites)", StringComparison.Ordinal);
        var queue = owner.IndexOf("SubmitPreparedSummaryMarkupAsync(prepared, planIds", StringComparison.Ordinal);
        Assert.True(accepted >= 0 && accepted < reserve && reserve < worker && worker < prepare &&
            native > worker && native < prepare && prepare < release && release < queue);
        Assert.Contains("AttachSaveCloseGuard();", owner[accepted..reserve]);
        Assert.Contains("_scopedWritePending = true;", owner[accepted..reserve]);
        Assert.Contains("finally", owner[prepare..release]);
        Assert.Contains("_scopedWritePending = false;", owner[prepare..release]);
        Assert.Contains("if (!Ready())", owner[release..queue]);
        Assert.Single(owner.Split("SubmitPreparedSummaryMarkupAsync(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void RecreatedObserverAtSameWatermarkIsHarmlessButPeerOrSelectionChangeDoesNotPass()
    {
        var markup = BulkMarkup();
        var start = markup.IndexOf("bool OwnerCurrent()", StringComparison.Ordinal);
        var end = markup.IndexOf("bool Ready()", StringComparison.Ordinal);
        var owner = markup[start..end];
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved)", owner);
        Assert.Contains("currentObserved.Version == observed.Version", owner);
        Assert.Contains("currentObserved.IsCompletedContinuationOf(observed)", owner);
        Assert.Contains("ReferenceEquals(financial, _scopedSummaryFinancial)", owner);
        Assert.Contains("ReferenceEquals(cursor, _scopedSummaryCursor)", owner);
        Assert.Contains("ReferenceEquals(owner, _scopedSummaryOwner)", owner);
        Assert.Contains("ReferenceEquals(data, _costSummaryData)", owner);
        Assert.Contains("SummaryMarkupSelectionCurrent(selection, selectedIds)", owner);
        AssertExactMarkupSelection(AppResourceSource.ReadSource("EstimateView.CostSummary.cs"));
        Assert.DoesNotContain("ScopedSummaryInputReady", owner);
    }

    private static void AssertExactMarkupSelection(string source)
    {
        var helper=source[source.IndexOf("private bool SummaryMarkupSelectionCurrent(",StringComparison.Ordinal)..
            source.IndexOf("private bool ScopedSummaryMarkupReady(",StringComparison.Ordinal)];
        Assert.Contains("var current = GridSelectionScope.Rows(SummaryGrid)",helper);
        Assert.Contains("current.SequenceEqual<object>(expected, ReferenceEqualityComparer.Instance)",helper);
        Assert.Contains("ids.SetEquals(SummarySelectedIds(current))",helper);
    }

    private static string BulkMarkup()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.CostSummary.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var summary = File.ReadAllText(Path.Combine(root!.FullName, relative));
        return summary[summary.IndexOf("private async Task ApplyScopedSummaryMarkupAsync(", StringComparison.Ordinal)..
            summary.IndexOf("private async Task SummaryMarkupAsync(", StringComparison.Ordinal)];
    }
}
