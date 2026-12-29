namespace GmcSmeta.Core.Tests;

public sealed class FinancialRootCrossReadbackSourceTests
{
    [Fact]
    public void UnchangedDisjointEstimateGroupSkipsSqlWhileAnotherGroupAwaitsReadback()
    {
        var source=AppResourceSource.ReadSource("EstimateView.CostSummary.GroupWorkQueue.cs");
        var begin=source.IndexOf("private bool? TryQueueCompanyEstimateGroup(",StringComparison.Ordinal);
        var end=source.IndexOf("var burst=_scopedCellBurst??new ScopedCellBurst",begin,StringComparison.Ordinal);
        var admission=source[begin..end];
        Assert.Contains("CompanyEstimateGroupContext(row,field)",admission);
        Assert.Contains("opening.CompanyProjectedOriginals??numbers",admission);
        Assert.Contains("!SqlPositionNumericPolicy.Unchanged(cell.Field,cell.Value,cell.FormulaEvidence,input)",admission);
        Assert.Contains("!displayedNumbers.Numbers.TryGetValue((id,field),out var cell) || !cell.GroupMaterialPriceOnly",admission);
        var policy=File.ReadAllText(Path.Combine(Path.GetDirectoryName(AppResourceSource.AppDirectory())!,"GmcSmeta.Core","Db","SqlPositionNumericPolicy.cs"));
        var compare=policy.Split("internal static bool Unchanged(")[1].Split("internal static (SqlWriteValue Value, SqlWriteValue Formula) Prepare(")[0];
        Assert.Contains("var desired=Prepare(field,value,formula,input)",compare);
        Assert.Contains("desired.Value.Equals(value) && desired.Formula.Equals(formula)",compare);
        Assert.Contains("identity.Group(key.Name).SequenceEqual(ids.Order())",admission);
        Assert.Contains("if(Owner() && NativeNoEffect() && CompanyEstimateGroupOpeningCurrent(opening) && Owner())",admission);
        Assert.Contains("live_ui_estimate_group_exact_no_effect",admission);
        Assert.DoesNotContain("_scopedCellBurst is null",admission);
    }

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
    public void NewerMountedCostCutsShareOnlyExistingExclusiveSelectedPriceWriter()
    {
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var common=roots.Split("private bool CostCurrentPriceOwner(")[1].Split("private bool FinancialRootBasisCurrent(")[0];
        foreach(var guard in new[]{"!ScopedEstimateReady(document)","_scopedWritePending","_scopedConfirmedReadback is not null",
            "_scopedUnresolved is null","_scopedCellBurst is null","_inputReadback is not null","_financialRootPassive is not null",
            "session==_scopedSession","connection==_sqlConnectionString","nonce==_scopedReadNonce",
            "cursor.Version>owner.Version","cursor.IsCompletedContinuationOf(owner)","ReferenceEquals(parent,owner)",
            "ReferenceEquals(cursor,displayedBasis)","ReferenceEquals(openedObserved,observed)","observed?.IsSameCompletedCheckpoint(cursor)==true",
            "costKinds?.SetEquals(kinds)==true","ReferenceEquals(_scopedIdentityCursor,owner)","cost.Original.Identity==identity.Owner",
            "cost.Original.SummaryLink is null","ReferenceEquals(operand,native)","procurement is not >0","operand.Fact.Value is not null",
            "Money.FromDouble(quantity)!=shownQty","field is not (\"price\" or \"purchase_price\" or \"qty\")","series.TryProject(cost.Original,id,field,input,null,out var ticket)"})
            Assert.Contains(guard,common);
        var fifo=roots.Split("private bool FinancialRootBasisCurrent(")[1].Split("private bool FinancialRootAvailable(")[0];
        Assert.Contains("basis.Cursor.Version!=floor.Version",fifo);
        Assert.Contains("!basis.Cursor.IsCompletedContinuationOf(floor)",fifo);
        var materials=AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var gate=materials.Split("CaptureCostCurrentLiteralPrice(ScopedMaterialsEditor editor,string input)")[1]
            .Split("private async Task SubmitScopedMaterialsFinancialPriceAsync(")[0];
        foreach(var guard in new[]{"editor.Field is not (\"price\" or \"purchase_price\" or \"qty\")","editor.FinancialRoot is not null","_materialsSalePreviews.Count!=0",
            "editor.FinancialPlan is not {Derived:null}","current.Derived is not null",
            "ReferenceEquals(plan.Snapshot,markup)","ReferenceEquals(plan.Original,operand)",
            "ReferenceEquals(current.Financial,cost)","ReferenceEquals(current.Original,operand)",
            "HasChildren:false,HasFact:false","IsAreaSummary:false,Fact:null,NativeProcurementId:>0",
            "ReferenceEquals(shown,source)","ReferenceEquals(markup.Cursor,editor.Cursor)","!MatchesScopedMaterialsMarkup(id,markup)",
            "CaptureCostCurrentPriceTicket(cost,editor.Cursor,editor.ParentCursor,editor.Observed,_materialsFeedBasis,_materialsFeedObserved",
            "_materialsFeedKinds,editor.Nonce,editor.Connection,editor.Session,id,operand,source.NativeProcurementId,source.Qty,editor.Field,input)"})
            Assert.Contains(guard,gate);
        var submit=materials.Split("private async Task SubmitScopedMaterialsFinancialPriceAsync(")[1]
            .Split("// One admission/target planner")[0];
        Assert.Contains("selected=CaptureCostCurrentLiteralPrice(editor,input)",submit);
        Assert.Contains("ReferenceEquals(exact.Markup,_scopedMaterialsMarkup)",submit);
        Assert.Contains("CostCurrentPriceOwner(exact.Cost,editor.Cursor,editor.ParentCursor,editor.Observed",submit);
        Assert.Contains("OwnsReservation(exact.Cost.Original,exact.Ticket,null)",submit);
        Assert.Contains("FinancialRoots!.Prepare(exact.Cost.Original,exact.Ticket,Guid.NewGuid(),session)",submit);
        Assert.True(submit.IndexOf("var command = selected is {} exact",StringComparison.Ordinal)<
            submit.IndexOf("SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase",StringComparison.Ordinal));
        Assert.Contains("await SubmitScopedCellAsync(prepared",submit);
        Assert.DoesNotContain("QueueFinancialRoot(",submit);
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var sumGate=summary.Split("CaptureCostCurrentLiteralPrice(ScopedSummaryInlineEdit edit,string input)")[1]
            .Split("private async Task SubmitScopedSummarySinglePriceAsync(")[0];
        foreach(var guard in new[]{"edit.Field is not (\"m_uprice\" or \"m_ucost\" or \"qty\")","edit.FinancialRoot is not null","edit.IsComplexGroup",
            "!ScopedSummaryInlineAdmissionCurrent(edit)","!ScopedSummaryUnfiltered","_summarySalePreviewOwner is not null",
            "_summaryMoneyDrafts.Count!=0","_summaryPaintedGroups.Count!=0","!ReferenceEquals(cost,_scopedSummaryFinancial)",
            "ScopedSummarySingleSaleBasis(edit.Row,edit.Field,document)","ReferenceEquals(edit.SinglePlanOriginal,operand)",
            "ScopedSummarySinglePlanOriginal(edit.Row,edit.Field,document)","row.NativeCostValues is not {SupplierKnown:true}",
            "costs.MatchesBefore(\"purchase_price\",operand.Plan.Price)","costs.MatchesBefore(\"cost_price\",operand.Fact)",
            "SupplierGroupKey:null,SupplierMixed:false",
            "SqlEstimateIdentityOriginal.Summary(parentRow)","identity.HasChildren(id)",
            "CostRowPreview.TryGetUniqueById(SummaryDisplayLookup(data).Rows,id","NativeProcurementId:>0,Fact:false,FactPrice:null,Kids:false,Work:false",
            "NativeComponents:{Complete:true,Count:0}","row.NativeReadValues?.SalePair is not {} raw",
            "operand.Quantity?.MatchesNative(raw.Qty)!=true","CaptureCostCurrentPriceTicket(cost,edit.Cursor,edit.Owner,edit.Observed,_summaryFeedBasis,_summaryFeedObserved",
            "_summaryFeedKinds,edit.Nonce,edit.Connection,edit.Session,id,operand,row.NativeProcurementId,row.Qty,",
            "sale?\"price\":\"purchase_price\",input)"})
            Assert.Contains(guard,sumGate);
        var sumSubmit=summary.Split("private async Task SubmitScopedSummarySinglePriceAsync(")[1]
            .Split("private static string? SummaryInlineText(")[0];
        Assert.Contains("if(native is null)selected=CaptureCostCurrentLiteralPrice(edit,input)",sumSubmit);
        Assert.Contains("exact.Ticket.Field==field && ReferenceEquals(exact.Plans,_scopedSummaryPlans)",sumSubmit);
        Assert.True(sumSubmit.IndexOf("var command = selected is {} exact",StringComparison.Ordinal)<
            sumSubmit.IndexOf("SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase",StringComparison.Ordinal));
        Assert.Contains("CostCurrentPriceOwner(cost,edit.Cursor,edit.Owner,edit.Observed",sumSubmit);
        Assert.Contains("OwnsReservation(cost.Original,exact.Ticket,null)",sumSubmit);
        Assert.Contains("FinancialRoots!.Prepare(basis.Original,exact.Ticket,Guid.NewGuid(),session)",sumSubmit);
        Assert.Contains("await SubmitScopedCellAsync(prepared",sumSubmit);
        Assert.Contains("FinancialRoot = root, Session = _scopedSession",summary);
        var reader=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("InvalidateSparseReadback(); // structural financial edit: full reload",reader);
        Assert.Contains("ConfirmFinancialRootFullRead(conn,tx,nonce,fullRoot,fullFloor,historyWindow",reader);
    }

    [Fact]
    public void LiteralSaleHistoryUsesTheSameExactMountedCostSelectedReader()
    {
        var cost=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseCostReadback.cs");
        var gate=cost.Split("private AddressedCostRead? CaptureConfirmedSelectedHistoryRead(")[1]
            .Split("private AddressedCostRead? CaptureAddressedMaterialsRead(")[0];
        foreach(var guard in new[]{"HistoryOwnerCurrent:true","graph is not null && ReferenceEquals(own.Command.Intent,graph.Intent)?graph.OwnFinancialSelectedHistoryValue(own.Receipt,_scopedSession):null",
            "_scopedCellBurst is not null","_scopedCellReadbacks.Count!=0","_scopedStageReadbacks.Count!=0",
            "OrdinaryEstimateMoneyOwner","ReferenceEquals(floor,_scopedCursor)","ReferenceEquals(parent.Cursor,floor)",
            "IsFinancialPlanningField(change.Target.Field)","summary ? _summaryMode!=\"kp\" || _summarySort!=\"kp\"",
            "!ScopedSummaryUnfiltered","!SummaryDisplayOwnerCurrent","work || _visibleEstimateMode!=\"materials\"",
            "_materialsMode!=\"kp\" || _materialsSort!=\"kp\"","ExportFilter() is not {NoCost:false,NoPrice:false,SystemId:null}",
            "cursor.IsSameCompletedCheckpoint(floor)","observed?.IsSameCompletedCheckpoint(floor)",
            "tabKinds?.SetEquals(kinds)","own.Command.FixtureNonce!=parent.Original.FixtureNonce || own.Command.FixtureNonce!=tab.Original.FixtureNonce",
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
            "nativeProjected??SqlServerCostSummary.OverlaySummaryMoney(baseline,", "labels is null?[money]:[money,labels.Rows]", "AdvanceOrdinarySummaryPlanRole(ownPlan,source.Tab,verified.Financial)",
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
