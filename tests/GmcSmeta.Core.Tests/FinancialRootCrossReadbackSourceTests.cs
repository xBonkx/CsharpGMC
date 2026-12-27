namespace GmcSmeta.Core.Tests;

public sealed class FinancialRootCrossReadbackSourceTests
{
    [Fact]
    public void SparsePublicationRetiresOnlyCapturedSettledCostIdentityTokens()
    {
        var cost=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseCostReadback.cs");
        var tokens=AppResourceSource.ReadSource("EstimateView.CostTabIdentity.Preview.cs");
        var materials=AppResourceSource.ReadSource("EstimateView.ScopedMaterialsFeed.cs");
        var summary=AppResourceSource.ReadSource("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("CaptureCostTabIdentityReadback(materials:true)",cost);
        Assert.Contains("CaptureCostTabIdentityReadback(materials:false)",cost);
        Assert.Contains("identityReadback:readback.Source.Materials!.IdentityReadback",cost);
        Assert.Contains("identityReadback:readback.Source.Summary!.IdentityReadback",cost);
        Assert.DoesNotContain("ClearCostTabIdentityPreviewForTab(",cost);
        Assert.Contains("p.Settled && p.Materials == materials",tokens);
        Assert.Contains("!ReferenceEquals(current, pending)",tokens);
        Assert.Contains("ReferenceEquals(scoped.Cursor, _scopedMaterialsCursor))",materials);
        Assert.Contains("ClearCostTabIdentityPreview(identityReadback);",materials);
        Assert.Contains("if (ContinuePublication()) ClearCostTabIdentityPreview(identityReadback);",summary);
    }

    [Fact]
    public void ConfirmedActiveCrossUsesExistingOwnerAndFullParentReceiptProofAtPublication()
    {
        var cost=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseCostReadback.cs");
        var parent=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var nav=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        Assert.Contains("Active:true,Sealed:false,Paint:not null,Prefix:{} prefix,TargetWriterOwner:not null",cost);
        Assert.Contains("!ReferenceEquals(parent.Original,read.FinancialRootOriginal)",cost);
        Assert.Contains("!ReferenceEquals(burst.Cursor,floor) || !ReferenceEquals(burst.Document,read.Document)",cost);
        Assert.Contains("!CrossFinancialReservationPrefix(burst,prefix,cross.Target.Mode)",cost);
        Assert.Contains("burst.FinancialReservations is not {Count:>=2} tickets || read.Writes.Length!=tickets.Count",cost);
        Assert.Contains("burst.Accepted.Count!=tickets.Count || !ExactFinancialRootPrefix(burst)",cost);
        Assert.Contains("for(int i=0;i<tickets.Count;i++)",cost);
        Assert.Contains("accepted.Id!=ticket.Position || accepted.Field!=ticket.Field",cost);
        Assert.Contains("!ReferenceEquals(read.Writes[i].Adapter,accepted.Command.Adapter)",cost);
        Assert.Contains("!ReferenceEquals(read.Writes[i].Receipt,accepted.ConfirmedReceipt)",cost);
        Assert.Contains("!ExactFinancialRootPrefix(burst)",cost);
        Assert.Contains("source.CrossTab?source.Parent.Original:source.Tab.Original",cost);
        Assert.Contains("financialRead!.HistoryPage is {} history && financialRead.Writes is [var inverse]",cost);
        Assert.Contains("oldSeries!.AdvanceOwnSelectedHistory(source.Parent.Original,advanced.Original,inverse.Command,inverse.Receipt,",cost);
        Assert.Contains("nativeHistory,source.Session,source.Parent.Cursor,history,verified.Financial.Cursor)",cost);
        Assert.Contains("financialRead.Writes.Length==0 && financialRead.MixedNotes is {} noteOnly?",cost);
        Assert.Contains("oldSeries!.RetainAfterOwnNotes(advanced.Original,noteOnly):oldSeries!.AdvanceOwn(advanced.Original,financialRead.Writes,financialRead.Operands,source.Session)",cost);
        Assert.Contains("return next is not null?advanced with {FinancialRoots=next}",cost);
        Assert.Contains("!readback.Source.ViewCurrent()",cost);
        Assert.Contains("!ReferenceEquals(readback.Parent.Original.Graph,_scopedEstimateFinancial?.Original.Graph)",cost);
        Assert.Contains("financial_root_cross_cost_prepared_exact",parent);
        Assert.Contains("PrepareAddressedCostRead(capturedCost,companySparse,enabled,ct,financialRead:verified,conn:conn,tx:tx)",parent);
        Assert.Contains("!TryPublishAddressedCostReadback(scopedInsert,FocusOwnerCurrent)",nav);
        Assert.Contains("if(!PassiveFinancialCovered(\"summary\")) _ = LoadCostSummaryAsync()",nav);
        Assert.Contains("if(!PassiveFinancialCovered(\"materials\")) _ = LoadMaterialsAsync(stagedDerivedParent:",nav);
        Assert.Contains("!TryPublishParentTotals(scopedInsert, FocusOwnerCurrent) && !PassiveFinancialCovered(\"totals\")) _ = LoadCostTotalsAsync()",nav);
    }

    [Fact]
    public void LiteralSaleHistoryUsesTheSameExactMountedCostSelectedReader()
    {
        var cost=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseCostReadback.cs");
        var gate=cost.Split("private AddressedCostRead? CaptureConfirmedSelectedHistoryRead(")[1]
            .Split("private AddressedCostRead? CaptureAddressedMaterialsRead(")[0];
        foreach(var guard in new[]{"HistoryOwnerCurrent:true","writer.OwnFinancialSelectedHistoryValue(own.Receipt,_scopedSession)",
            "_scopedCellBurst is not null","_scopedCellReadbacks.Count!=0","_scopedStageReadbacks.Count!=0",
            "OrdinaryEstimateMoneyOwner","ReferenceEquals(floor,_scopedCursor)","ReferenceEquals(parent.Cursor,floor)",
            "IsFinancialPlanningField(change.Target.Field)","summary ? _summaryMode!=\"kp\" || _summarySort!=\"kp\"",
            "!ScopedSummaryUnfiltered","!SummaryDisplayOwnerCurrent","work || _visibleEstimateMode!=\"materials\"",
            "_materialsMode!=\"kp\" || _materialsSort!=\"kp\"","ExportFilter() is not {NoCost:false,NoPrice:false,SystemId:null}",
            "cursor.IsSameCompletedCheckpoint(floor)","observed?.IsSameCompletedCheckpoint(floor)",
            "tabKinds?.SetEquals(kinds)","writer.FixtureNonce!=parent.Original.FixtureNonce",
            "CaptureAddressedMaterialsRead(parent,read,session,Owner)",
            "CaptureAddressedSummaryRead(parent,read,floor,session,Owner,financialWork:work)"}) Assert.Contains(guard,gate);
        Assert.DoesNotContain("change.Target.Field==\"price\"",gate);
        var parent=AppResourceSource.ReadSource("EstimateView.FinancialRootReadback.cs");
        var reader=parent.Split("private static OwnFinancialRootRead? ReadOwnSelectedFinancialHistory(")[1]
            .Split("private static OwnFinancialRootRead? ReadOwnFinancialRootReadback(")[0];
        Assert.Contains("source.Summary is null && source.Materials is null",reader);
        Assert.Contains("IsFinancialPlanningField(change.Target.Field) && source.Summary is null",reader);
        Assert.DoesNotContain("change.Target.Field==\"price\" && source.Materials is null",reader);
        foreach(var guard in new[]{"oldSeries!.AdvanceOwnSelectedHistory(source.Parent.Original,advanced.Original",
            "SqlServerCostSummary.PreparedMoneyRows(old.Data,ids,changes,confirmedReadback:ConfirmSummary)",
            "SqlServerCostSummary.OverlaySummaryMoney(old.Data,[money]", "AdvanceOrdinarySummaryPlanRole(ownPlan,source.Tab,verified.Financial)",
            "sameTotals || !sameSmr || !sameRounding || !sameTerms","MatchesRootDisplay(p.Key,p.Value.Qty,p.Value.UPrice,p.Value.Plan,terminal:true)",
            "summary_scoped_financial_root_mixed_sparse"}) Assert.Contains(guard,cost);
        Assert.Contains("page.ProvesCellWrites(floor,[receipt],exactFifo:true)",reader);
        Assert.Contains("ReadCurrent(conn,tx,displayed.Identity.ContractId,[change.Target.Id]",reader);
        Assert.Contains("ReadOwnFinancialSelectedHistory(conn,tx,displayed,writer,receipt,actual",reader);
        Assert.Contains("retained.AdvanceOwnSelectedHistory(displayed,terminal,writer,receipt,actual",reader);
        Assert.Contains("EstimateReader.ReadSparseSqlAsync(conn,contract,document,ids,token,tx,null,",parent);
        Assert.Contains("!EstimateReader.SameFinancialReuseTerms(document,projected)",parent);
    }

    [Fact]
    public void SuccessfulSameSnapshotCostPublicationPreventsOnlyItsOwnDuplicateForceLoad()
    {
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var nav=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        Assert.Contains("PassiveFinancialTerminalCost? TerminalCost",roots);
        Assert.Contains("else RetainFinancialRootPassiveTerminal(scopedInsert,\"materials\")",nav);
        Assert.Contains("else RetainFinancialRootPassiveTerminal(scopedInsert,\"summary\")",nav);
        Assert.Contains("AddressedCostReadback is not {Source.CrossTab:true} published",nav);
        Assert.Contains("!ReferenceEquals(published.Source.Tab,passive.Target.Basis)",nav);
        Assert.Contains("!ReferenceEquals(published.Source.Readback.Document,passive.Burst.Document)",nav);
        Assert.Contains("ReferenceEquals(terminal.Cursor,cursor)",nav);
        Assert.Contains("ReferenceEquals(terminal.Basis.Original.Graph,_scopedEstimateFinancial?.Original.Graph)",nav);
        Assert.Contains("ReferenceEquals(terminal.Cursor,_scopedMaterialsCursor)",nav);
        Assert.Contains("ReferenceEquals(terminal.Cursor,_scopedSummaryCursor)",nav);
        Assert.Contains("ReferenceEquals(terminal.Data,_materialsData)",nav);
        Assert.Contains("ReferenceEquals(terminal.Data,_costSummaryData)",nav);
        Assert.Contains("ReferenceEquals(terminal.Rows,terminal.Grid.ItemsSource)",nav);
        var completion=nav.IndexOf("private void CompleteFinancialRootPassiveParent()",StringComparison.Ordinal);
        var reuse=nav.IndexOf("if(ParentCurrent() && TargetCurrent() && PublishedTerminalCurrent())",completion,StringComparison.Ordinal);
        var fallback=nav.IndexOf("LoadMaterialsAsync(force:true)",completion,StringComparison.Ordinal);
        Assert.True(completion>=0 && reuse>completion && fallback>reuse);
        Assert.Contains("financial_root_cross_cost_terminal_reused",nav);
        Assert.Contains("bool parent=ParentCurrent(),target=TargetCurrent()",nav);
        Assert.Contains("if(parent && target)ClearFinancialRootPassive()",nav);
    }
}
