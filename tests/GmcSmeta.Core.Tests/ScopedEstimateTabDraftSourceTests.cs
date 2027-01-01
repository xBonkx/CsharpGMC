using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedEstimateTabDraftSourceTests
{
    private static string Read(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.App", name));
    }

    [Fact]
    public void SharedPurchaseAcquiresOwnerBeforeSwitchAndRetiresWithoutAnotherWriteOrRecalculation()
    {
        var nav = Read("EstimateView.xaml.cs").Split("private void ApplyEstimateMode(string mode)")[1];
        Assert.Contains("ShareCostPriceWithEstimate(accepted)", nav.Split("CancelInactiveCostReads(mode);")[0]);
        var share = Read("EstimateView.PricePreview.cs").Split("private void ShareCostPriceWithEstimate(")[1]
            .Split("private Action? _clearPreparedGroupPricePreview")[0];
        foreach (var guard in new[] { "CostPricePaintCurrent(", "LiteralRootPrice(item.Command)", "basis.Value.Equals(change.Expected)",
            "CurrentMaterialMoneyPair(", "ReferenceEquals(draft.RootWriter, item.Command)", "ReferenceEquals(token, s.DisplayedPrice(sale))",
            "PendingOrConfirmedPrice(item)", "SameFloor(sourceCursor)", "target.ShareCostPrice(token, Current, frame?.After, frame?.OrdinarySale)" })
            Assert.Contains(guard, share);
        foreach (var prohibited in new[] { "Enqueue", "BeginNumericPreview", "LoadMaterialsAsync", "SetDocument(", "ComposeSummaryPriceInputs" })
            Assert.DoesNotContain(prohibited, share);
        Assert.Contains("_acceptedCellTab?.RetireSharedPrice();",
            Read("EstimateView.ScopedCells.cs").Split("private void InvalidateScopedBurstMoney(")[1].Split("InvalidateMaterialsComponentBurstMoney(burst);")[0]);
    }

    [Fact]
    public void SharedSaleReusesTheInFlightCostCalculationAndPublishesOnlyItsCurrentFrame()
    {
        var materials = Read("EstimateView.Materials.Aggregates.cs");
        var summary = Read("EstimateView.CostSummary.Aggregates.cs");
        foreach (var adapter in new[] { materials, summary })
        {
            Assert.Contains("BeginSaleCalculation(estimate!", adapter);
            Assert.Contains("share:Capture", adapter);
            Assert.Contains("void Capture(EstimateDocument result)", adapter);
            Assert.Contains("ready?.Capture(result)", adapter);
            Assert.Contains("KeepAcceptedMoney(tab, image", adapter);
            Assert.Contains("finally { ready?.Complete(false); }", adapter);
        }
        Assert.Contains("ready?.Complete(computed.Contract is not null && SameContractBasis()", summary);
        Assert.Contains("request.IsCurrent && SameContractBasis() && AllPending()", materials);
        Assert.Contains("ReferenceEquals(calculation, draft.EstimateSale)", Read("EstimateView.PricePreview.cs"));
        var share = Read("EstimateView.PricePreview.cs").Split("private void ShareCostPriceWithEstimate(")[1]
            .Split("private Action? _clearPreparedGroupPricePreview")[0];
        Assert.Contains("var image = await calculation;", share);
        Assert.Contains("if (!left && Current() && SharedSaleLayout && PreparedGroupMoneyReady", share);
        Assert.Contains("frame.Before != target.Source", share);
        Assert.Contains("section?.Source != frame.SectionBefore", share);
        Assert.Contains("PublishCellMoneyTotals(frame.Header, preserveEditor: true)", share);
        Assert.DoesNotContain("Task.Run", share);
        Assert.DoesNotContain("EstimateEditPreview.TryCreate", share);
    }

    [Fact]
    public void SummaryTotalsReturnUsesExactAcceptedDisplayAndNeverRebasesWriterVisit()
    {
        var summary=Read("EstimateView.CostSummary.Aggregates.cs");
        var frame=summary.Split("bool SameAcceptedFrame()")[1].Split("bool FailedHiddenSource()")[0];
        foreach(var guard in new[]{"ReferenceEquals(tab,NavigableCellTab)","ReferenceEquals(tab.Rows,source)",
            "ReferenceEquals(tab.Burst.Cursor,owner)","SameSource() && SameContractBasis()", "session==_scopedSession",
            "ReferenceEquals(native,_scopedSummaryNumbers)","ReferenceEquals(suppliers,_scopedSummarySuppliers)",
            "seen.IsCompletedContinuationOf(owner)","burst.Accepted.Count==_summaryMoneyDrafts.Count", "PendingOrConfirmedPrice(a)",
            "ReferenceEquals(own.Inputs,a.Command.Intent.Changes)","ArmAcceptedCostVisits(ownTab,\"summary\",SameAcceptedFrame,allCostPages:true)"})
            Assert.Contains(guard,frame);
        var resume=Read("EstimateView.AcceptedMoney.cs").Split("if(mode==tab.Mode)")[1].Split("if (tab.Display")[0];
        Assert.Contains("tab.SummaryOriginReturn?.Invoke()==true",resume);
        Assert.Contains("tab.RestoreSummaryAggregate?.Invoke()",resume);
        Assert.Contains("tab.RestoreSummaryAggregate=()=>Apply(afterIdle:false)",summary);
        Assert.DoesNotContain("Enqueue",resume);
        Assert.DoesNotContain("Task.Run",resume);
        // Both failure restorations act on the old owned display even while the
        // sibling is visible; no invalid native input/receipt is revived.
        Assert.Contains("SameSource() && (_serverConflict || !tab.Burst.Accepted.All(PendingOrConfirmedPrice))",summary);
        Assert.Contains("Current() || FailedHiddenSource()",summary);
        var totals=Read("EstimateView.CostTotals.Queue.cs").Split("private Action<PendingCellOutcome> BeginTotalsArticlePreview")[1]
            .Split("private void PreviewDirectTotalsTiles")[0];
        Assert.Contains("if (!Owned()) return;",totals);
        Assert.Contains("if (outcome == PendingCellOutcome.Confirmed) return;",totals);
        Assert.DoesNotContain("TotalsGrid?.IsVisible",totals);
    }

    [Fact]
    public void FailedActsEntryRestoresOnlyTheSameWorkspaceAndLeavesActsRetryable()
    {
        var entry = Read("EstimateView.xaml.cs").Split("private void SetContractWorkspace(string page)")[1]
            .Split("private bool _restoringEditorTab;")[0];
        Assert.Contains("var openingDocument = _estimate;", entry);
        Assert.Contains("page == \"acts\" && was != page", entry);
        Assert.Contains("ReferenceEquals(openingCursor, _scopedCursor) && _activeContractWorkspace == page", entry);
        Assert.Contains("ContractActsTab.IsChecked != true", entry);
        Assert.Contains("try { previousTab.IsChecked = true; }", entry);
        Assert.Contains("finally { _restoringEditorTab = false; }", entry);
        Assert.Contains("SetContractWorkspace(was);", entry);
    }

    [Theory]
    [InlineData("PreviewMouseLeftButtonDown")]
    [InlineData("PreviewGotKeyboardFocus")]
    public void OnlyScopedNavigationTargetsInterceptInput(string hook)
    {
        var buttons = XDocument.Parse(Read("EstimateView.xaml")).Descendants()
            .Where(e => e.Name.LocalName == "RadioButton" &&
                (string?)e.Attribute(hook) == "EditorTab_PreviewInput");
        Assert.Equal(new[] { "EstimateModeTab", "MaterialsModeTab", "SummaryModeTab", "TotalsModeTab", "ContractEstimateTab", "ContractCostsTab", "ContractActsTab", "ContractMaterialsModeTab", "ContractSummaryModeTab", "ContractTotalsModeTab" },
            buttons.Select(e => (string?)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))));
    }

    [Fact]
    public void SourceGridAndRadioBelongToTheActualPageAndDocument()
    {
        var h = Read("EstimateView.xaml.cs").Split("private RadioButton? PinnedEditorTab")[1].Split("private void EditorTab_PreviewInput")[0];
        Assert.Contains("_scopedReadNonce is null || _estimate is null || _detached", h);
        Assert.Contains("_isKp && (target == EstimateModeTab || target == MaterialsModeTab ||", h);
        Assert.Contains("target == SummaryModeTab || target == TotalsModeTab)", h);
        Assert.Contains("_isContract && (target == ContractEstimateTab || target == ContractCostsTab || target == ContractActsTab)", h);
        Assert.Contains("_contractTabs.ShowCostNavigation",h);
        Assert.Contains("if (!kpTab && !mainTab && !costTab) return null;", h);
        Assert.Contains("if (source is null || target == source) return null;", h);
        Assert.Contains("if (HasPendingTabWrite(target)) return source;",h);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)",h);
        Assert.Contains("ReferenceEquals(grid, SourceGrid())",h);
        Assert.Contains("ReferenceEquals(actEditor, ContractActsControl?.ActiveActTabEditor)",h);
        Assert.Contains("CancelEstimateTabDraft(Owner) : GridEditInteraction.TryCancelTabEditor(grid, Owner)",h);
        Assert.Contains("HasScopedCloseBarrier && !CanNavigateDeferredLinkedPassive(PassiveFinancialMode(target)) && (target == ContractActsTab ? PendingContractActsNote is null :",h);
        Assert.Contains("!(target==ContractEstimateTab && _coveredContractActs is {} covered && CoveredContractActsCurrent(covered))",h);
        Assert.Contains("(NavigableCellTab is null && CompanySummaryDisplayFor(CompanySummaryMode(target)) is null &&",h);
        Assert.Contains("|| _coveredContractActs is not null))",h);
        Assert.Contains("!CanNavigateFinancialRootPassive(PassiveFinancialMode(target))",h);
        Assert.Contains("HasDetachedActTabWrite == true",h);
    }

    [Fact]
    public void LinkedDeferredWarmMoveKeepsExactOwnerAndOnlyProjectedMoneyAuthority()
    {
        var shell=Read("EstimateView.xaml.cs");
        var route=Read("EstimateView.DeferredLinkedNavigation.cs");
        var drain=Read("EstimateView.DeferredFinancialCell.cs");
        Assert.Contains("DeferredFinancialPending && !CanNavigateDeferredLinkedPassive(PassiveFinancialMode(target))",shell);
        foreach(var fence in new[]{"mode is (\"materials\" or \"summary\")&&_isKp&&_visibleEstimateMode==\"estimate\"", "_deferredFinancialReadback is null&&_deferredFinancialDrain is null",
            "Running:true,LinkedQuantities:{},DeferredFinancial:{} origin", "ScopedCellBurstCurrent(burst)&&_scopedConfirmedReadback is null",
            "costCursor.IsSameCompletedCheckpoint(cursor)", "cost.Original.Identity==parent.Original.Identity",
            "ReferenceEquals(costCursor,_materialsFeedBasis)", "!HasGridEdit(MaterialsGrid)&&_materialsSalePreviews.Count==0",
            "GridEditInteraction.EditingCellContent(EstimateGrid) is null", "DeferredNavigationOriginCurrent(nav)&&nav.Visits.Current",
            "!ShowFinancialRootPassiveCover(panel)", "RetainingAcceptedCellTab=true", "_visibleEstimateMode=mode",
            "!DeferredFinancialPending", "ReferenceEquals(cursor,_scopedCursor)", "MaterialsPreparedCurrent&&_scopedMaterialsCursor?.IsSameCompletedCheckpoint(cursor)==true"})
            Assert.Contains(fence,route);
        Assert.Contains("if(!DeferredOriginVisitCurrent(tail))",drain);
        Assert.Contains("DeferredWriterRowCurrent(entry.Burst,row)",drain);
        Assert.Contains("reservation.MatchesUnchangedTarget(basis.Original,doc,row.Source)",drain);
        Assert.Contains("DeferredWriterParentCurrent(entry.Burst)",drain);
        Assert.DoesNotContain("TryQueueMaterialsFinancialRoot",route); // never a second native writer
        foreach(var fence in new[]{"DeferredLinkedNavigationCovered(nav.Mode)||nav.Active", "ReferenceEquals(nav.Cost,_scopedMaterialsFinancial)",
            "ReferenceEquals(nav.Rows,MaterialsGrid?.ItemsSource)", "raw.MatchesSaleBefore(change.Target.Field,change.Expected)",
            "SupplierKnown:true,SupplierId:null", "ProjectFinancialRootMaterialMoney([change],change.Target.Field,source,row)",
            "_materialsKpCounts is {ExactDeltaSafe:true}", "exactOnly:true", "prepared.Any(p=>p is null)",
            "field is not (\"qty\" or \"price\" or \"purchase_price\")", "DeferredMaterialsQuantityRoot(nav,row,parent)", "ReserveDeferredLinkedQuantity(draft.Parent,input,Owner", "TryDeferredFinancialEditor(parent,field,out var offer,out _,linkedCost:true)", "!costs.MatchesBefore(field,before)",
            "ReserveDeferredFinancialCell(draft.Parent,input,Owner", "linkedCost:true,linkedCostPaint:r=>PaintChange(r.Change)", "DeferredMaterialsAggregate(nav,nav.Paints.Select(p=>p.Batch).Append(next.Batch))", "PaintDeferredMaterials(nav,next,aggregate)", "ShowFinancialRootPassiveCover(MaterialsPanel)",
            "paint.Release(PendingCellOutcome.Rejected)", "ResetMaterialsAggregate(restoreTiles:true)"})
            Assert.Contains(fence,route);
        Assert.Contains("SealDeferredLinkedMaterials();",shell);
        var summary=Read("EstimateView.DeferredLinkedSummary.cs");
        foreach(var fence in new[]{"ReferenceEquals(_scopedSummaryOwner,cursor)","ReferenceEquals(costCursor,_summaryFeedBasis)",
            "SummaryDisplayOwnerCurrent", "ReferenceEquals(baseline.AmountSnapshot.Data,data)","_summaryMode==\"kp\"&&_summarySort==\"kp\"&&ScopedSummaryUnfiltered",
            "ReferenceEquals(client.Basis,f.OpeningClient)","ReferenceEquals(f.Baseline,_summaryAggregateBaseline)","SummaryOptionsStillCurrent(f.Options)",
            "f.Paints.All(p=>GridSelectionScope.IsCurrentRow(SummaryGrid,p.Key)&&p.Key.OwnsCrossFinancialMoney(p.Value))",
            "f.Scopes.Values.All(s=>CrossSummaryHeaderCurrent(s,SummaryGrid))","native.NativeSaleValues is not {} raw||!raw.MatchesSaleBefore(change.Target.Field,change.Expected)",
            "SupplierKnown:true,SupplierId:null","!costs.MatchesBefore(change.Target.Field,change.Expected)","client.MatchesRow(opening,displayOnly:true)",
            "client.TryProjectLiteral(change", "projected.Native is null", "client.TryAdvance", "DocumentTotals=client.Document",
            "PrepareCrossSummarySparse(f.Image.Projection,next,scope", "PublishCrossSummaryMoney(step.Image.Projection,step.Image.Missing,step.Image.Labels,step.Client.Document,Owner)",
            "TryDeferredFinancialEditor(parent,field,out var offer,out _,linkedCost:true)","ReserveDeferredFinancialCell(draft.Parent,input,Owner", "linkedCost:true,linkedCostPaint:Paint",
            "ShowFinancialRootPassiveCover(SummaryPanel)","p.Key.OwnsCrossFinancialMoney(p.Value)","ClearSummaryAggregateLabels()"})
            Assert.Contains(fence,summary);
        Assert.DoesNotContain("TryQueueSummaryFinancialRoot",summary);
        foreach(var fence in new[]{"CanMoveDeferredLinkedCost(mode)||", "_deferredLinkedNavigation is {Active:true} nav&&nav.Mode!=mode",
            "ReferenceEquals(origin,nav.Origin)", "DeferredMaterialsActiveCurrent(nav)&&GridEditInteraction.EditingCellContent(MaterialsGrid) is null",
            "DeferredSummaryActiveCurrent(nav)&&GridEditInteraction.EditingCellContent(SummaryGrid) is null",
            "nav.Visits.Begin(from,mode,()=>DeferredNavigationOriginCurrent(nav))", "SealDeferredLinkedMaterials();",
            "ShowFinancialRootPassiveCover(panel)", "nav.Mode=mode;nav.Data=null;nav.Cost=null;nav.Rows=null;nav.Summary=null",
            "if(mode==\"materials\")TryExposeDeferredMaterials(nav);else TryExposeDeferredSummary(nav);"})
            Assert.Contains(fence,route);
        Assert.Contains("(!items.IsEditingItem||DeferredLinkedIdleRow(grid,items.CurrentEditItem))",shell);
        foreach(var fence in new[]{"CanReturnDeferredLinkedParent(mode)||CanMoveDeferredLinkedCost(mode)",
            "Mode:\"materials\" or \"summary\",Active:false,ReturnFromVisit:null", "DeferredLinkedNavigationCovered(nav.Mode)",
            "ReferenceEquals(drain.Origin,nav.Origin)", "DeferredDrainAdmissionCurrent(drain,parent)", "!_estimateReadbackPublicationPending&&!_estimateProjectionPublishing",
            "nav.Visits.Begin(nav.Mode,\"estimate\",()=>DeferredNavigationOriginCurrent(nav))", "nav.ReturnFromVisit=_scopedEstimateVisit",
            "DeferredLinkedNavigationCurrent(burst)&&ReferenceEquals(nav.Origin.Burst,burst)", "TotalsFooterPanel.Visibility=Visibility.Collapsed"})
            Assert.Contains(fence,route);
        foreach(var fence in new[]{"CanReturnDeferredLinkedParentBeforeAck()||CanReturnDeferredLinkedParentDuringDrain()",
            "Mode:\"materials\" or \"summary\",ReturnFromVisit:null,Draft:null,SummaryDraft:null",
            "DeferredLinkedAnchorTicketCurrent(origin,burst)||!ScopedCellBurstCurrent(burst)", "nav.SourceVisit!=origin.Visit||!DeferredOriginVisitCurrent(origin)",
            "ReferenceEquals(origin.Items,EstimateGrid.ItemsSource)", "prior.PricePreview is null", "e.Row.OwnsPendingNumericEdit(e.Field,token)&&Display(e.Row,e.Change)",
            "EstimateGrid.GetValue(WaitingTextProperty) is not null","grid.GetValue(WaitingTextProperty) is not null",
            "nav.Paints.Count==ids.Length", "f.Paints.Count==ids.Length", "nav.Active||!DeferredLinkedNavigationCovered(nav.Mode)||!DeferredLinkedParentPrefixCurrent(nav)", "return StayCovered()", "PublishDeferredLinkedParentReturn(nav,ownFinish,beforeAck:true)",
            "deferred_linked_return_parent_before_ack"}) Assert.Contains(fence,route);
        Assert.Contains("DeferredWriterVisitCurrent(tail.Burst,visit)",drain);
        Assert.Contains("DeferredWriterVisitCurrent(entry.Burst,visit)",drain);
        var writer=Read("EstimateView.FinancialGraph.cs");
        Assert.Contains("visit == _scopedEstimateVisit || deferred is not null&&OwnsDeferredFinancialDrain(deferred)",writer);
        Assert.Contains("_deferredFinancialDrain is {} drain&&DeferredWriterVisitCurrent(drain.Origin.Burst,visit)",writer);
        Assert.Contains("if (_visibleEstimateMode == \"summary\" && !DeferredLinkedNavigationCovered(\"summary\"))",shell);
    }

    [Theory]
    [InlineData("materials", "Materials")]
    [InlineData("summary", "Summary")]
    [InlineData("totals", "Totals")]
    public void SiblingRestoreUsesTheSourceGridAndTheRadioInItsOwnStrip(string section, string name)
    {
        var src = Read("EstimateView.xaml.cs");
        Assert.Contains($"\"{section}\" => {name}Grid", src);
        Assert.Contains($"\"{section}\" => kpTab ? {name}ModeTab : mainTab ? ContractCostsTab : Contract{name}ModeTab", src);
    }

    [Fact]
    public void MainNavigationRestoresActualMainRadioAndDoesNotDetachPendingLinkedAct()
    {
        var src = Read("EstimateView.xaml.cs");
        Assert.Contains("\"acts\" when mainTab => ContractActsTab",src);
        Assert.Contains("\"acts\" => ContractActsControl?.ActiveActTabEditor?.ActTabGrid",src);
        var set = src.Split("private void SetContractWorkspace(string page)")[1].Split("var was =")[0];
        Assert.Contains("RestorePinnedEditorTab(requested)",set);
        Assert.Contains("wasChecked && requested.IsChecked != true",set);
        Assert.Contains("EditorGroupHost.Content is ActsEditorView { HasActTabWriteBarrier: true }",Read("ContractActsWorkspace.xaml.cs"));
    }

    [Fact]
    public void BothCheckedPathsCancelTheExactLocalDraftBeforeNavigationOrAWrite()
    {
        var h = Read("EstimateView.xaml.cs").Split("private bool _restoringEditorTab;")[1].Split("// Never adopt a revision")[0];
        var preview = h.Split("private void EditorTab_PreviewInput")[1].Split("private bool RestorePinnedEditorTab")[0];
        Assert.Contains("PinnedEditorTab(tab) is null) return;", preview);
        Assert.Contains("e.Handled = true;", preview);
        var restore = h.Split("private bool RestorePinnedEditorTab")[1].Split("private void ViewMode_Checked")[0];
        Assert.Contains("if (_restoringEditorTab) return true;", restore);
        Assert.Contains("(_cancelingEditorTabSource ?? PinnedEditorTab(tab)) is not { } source",restore);
        Assert.Contains("_restoringEditorTab = true;", restore);
        Assert.Contains("try { source.IsChecked = true; }", restore);
        Assert.Contains("finally { _restoringEditorTab = false; }", restore);
        var kp = h.Split("private void ViewMode_Checked")[1].Split("private void ContractCostMode_Checked")[0];
        Assert.Contains("RestorePinnedEditorTab(tab) || tab.IsChecked != true", kp.Split("ApplyEstimateMode(")[0]);
        var contract = h.Split("private void ContractCostMode_Checked")[1];
        Assert.Contains("RestorePinnedEditorTab(tab) || tab.IsChecked != true", contract.Split("_contractTabs.SelectCostSection(")[0]);
        Assert.DoesNotContain("CommitEdit", h);
        Assert.DoesNotContain("BeginInvoke", h);
        var interaction=Read("GridEditInteraction.cs");
        var cancel=interaction.Split("internal static bool TryCancelTabEditor(")[1].Split("// The application original belongs")[0];
        Assert.Contains("ReferenceEquals(grid.ItemsSource, source)",cancel);
        Assert.Contains("ReferenceEquals(EditingCellContent(grid), editor)",cancel);
        Assert.Contains("!grid.CancelEdit(DataGridEditingUnit.Cell)",cancel);
        Assert.Contains("EditingCellContent(grid) is not null) return false;",cancel);
        Assert.DoesNotContain("CommitEdit",cancel);
        Assert.Contains("ownerCurrent() && grid.IsLoaded && grid.IsVisible",cancel);
        Assert.Contains("if (!SameEditor()) return false;",cancel);
        Assert.Contains("GetBindingExpression(TextBox.TextProperty)?.UpdateTarget()",cancel);
        Assert.Contains("!SameEditor() || !grid.CancelEdit(DataGridEditingUnit.Cell) || !SameContext()",cancel);
        Assert.Contains("return FinishIdleRowEdit(grid, SameContext);",cancel);
        // Only a separately proven, already accepted native editor may be finished.
        var finish=interaction.Split("private static bool FinishAcceptedCurrentEditor(")[1].Split("private static bool HasTrackedEditingCell")[0];
        Assert.Contains("if(AcceptedCurrentEditor(grid) is not {} ticket || ownerCurrent?.Invoke()==false)return false;",finish);
        Assert.Contains("SameCell() && ReferenceEquals(AcceptedCurrentEditor(grid),ticket)",finish);
        var edit=Read("EstimateView.Cells.cs").Split("if (e.EditAction == DataGridEditAction.Cancel && _cancelingEstimateTabDraft")[1].Split("if (_scopedReadNonce is not null")[0];
        Assert.Contains("ReferenceEquals(draft.Element, e.EditingElement)",edit);
        Assert.DoesNotContain("TryReuseAuthoritative",edit);
        Assert.DoesNotContain("RequestRefresh",edit);
        Assert.Contains("DiscardHeaderTabDraft(Owner)",h);
        Assert.Contains("DiscardActChargeTabDraft(Owner)",h);
    }

    [Fact]
    public void RepeatedNumberEditorUsesExactLatestCellAndIndependentInterveningPrefixWithinTheFifoBudget()
    {
        var src = Read("EstimateView.ScopedCells.cs");
        var gate = src.Split("private ScopedCellInput? RepeatEstimateNumber(")[1].Split("private ScopedCellInput? FollowingEstimateNumber(")[0];
        Assert.Contains("field is not (\"price\" or \"qty\")",gate);
        Assert.Contains("!ScopedCellBurstCurrent(burst)",gate);
        Assert.Contains("CanProjectIndependentLeaf(row.Source,entry.Field,basis)",gate);
        Assert.Contains("HasPublishedIndependentLeaf(entry.Id,burst.Cursor,burst.Nonce)",gate);
        Assert.Contains("var priorIndex = burst.Accepted.Count - 1;",gate);
        Assert.Contains("!burst.Pending.Contains((id,field)) && !burst.Numbers.ContainsKey((id,field))",gate);
        Assert.Contains("while (priorIndex >= 0 && (burst.Accepted[priorIndex].Id != id || burst.Accepted[priorIndex].Field != field))",gate);
        Assert.Contains("prior.NumericSuccessor is not null || !PendingOrConfirmedPrice(prior)",gate);
        Assert.Contains("!atTail || prior.ProjectedNumber is null",gate);
        Assert.Contains("!ReferenceEquals(burst.Accepted[priorIndex-1].NumericSuccessor,prior)",gate);
        Assert.Contains("!ReferenceEquals(previous.NumericSuccessor,entry)",gate);
        Assert.Contains("!command.FollowsProjectedEstimateNumber(previousNumber!)",gate);
        Assert.Contains("!command.AllowsIndependentRepeatOf(number)",gate);
        Assert.Contains("entry.Command.DomainScope.ConflictsWith(prior.Command.DomainScope)",gate);
        Assert.Contains("!PendingOrConfirmedPrice(entry)",gate);
        Assert.Contains("!ReferenceEquals(previous,prior)",gate);
        var leaf = src.Split("private bool CanProjectIndependentLeaf(")[1].Split("private bool HasPublishedIndependentLeaf(")[0];
        Assert.Contains("row.Amount != GmcSmeta.Core.Money.Amount(row.Qty,row.Price)",leaf);
        Assert.Contains("n.FormulaEvidence.Value is null",leaf);
        Assert.Contains("field == \"qty\" && Published(\"work_price\",row.WorkPrice)",leaf);
        Assert.Contains("Published(\"area_manual\",null)",leaf);
        Assert.Contains("Area.AutoArea(row.Name,row.Unit).Value is null",leaf);
        Assert.Contains("burst.Accepted.Count < SqlWriteQueueMode.MaxPendingCommands",src);
        Assert.Contains("if (predecessor is not null) predecessor.NumericSuccessor = accepted;",src.Split("predecessor?.Command.Adapter is SqlPurchasePriceKeyCommand prior")[1]);
    }

    [Fact]
    public void OwnOrdinaryHistoryPresentationDisablesOnlyAtActualFifoOrMandatoryReadbackFence()
    {
        var src=Read("EstimateView.ScopedCells.cs");
        var start=src.Split("private void StartCellBurst(")[1].Split("private async Task CollectScopedCellReceiptsAsync(")[0];
        var busy=start.IndexOf("Interlocked.Increment(ref _pendingWrites);",StringComparison.Ordinal);
        var disable=start.IndexOf("if (burst.Accepted.Count != 0) DisableOrdinaryEstimateHistoryWhileBusy();",StringComparison.Ordinal);
        Assert.True(busy>=0 && disable>busy);
        var collector=src.Split("private async Task CollectScopedCellReceiptsAsync(")[1].Split("private bool ScopedEstimateEditorReadbackPending")[0];
        var awaiting=collector.IndexOf("_saveAwaitingReadback = true;",StringComparison.Ordinal);
        var pending=collector.IndexOf("DisableOrdinaryEstimateHistoryWhileBusy();",StringComparison.Ordinal);
        Assert.True(awaiting>=0 && pending>awaiting);
        var undo=Read("EstimateView.Undo.cs");
        var visual=undo.Split("private void DisableOrdinaryEstimateHistoryWhileBusy()")[1].Split("private void UpdateUndoButtons()")[0];
        Assert.Contains("!OrdinaryEstimateMoneyOwner",visual);
        Assert.Contains("OwnsProcurementHistoryToolbar || _blankBurst is { StartsWithSection:true }",visual);
        Assert.Contains("UndoButton.IsEnabled = false;",visual);
        Assert.Contains("RedoButton.IsEnabled = false;",visual);
        Assert.DoesNotContain("IsEnabled = true",visual);
        Assert.DoesNotContain("UpdateUndoButtons",visual);
        Assert.DoesNotContain("UndoRedoAsync",visual);
        Assert.Contains("UndoButton.IsEnabled = ScopedHistoryReady(true);",undo);
        Assert.Contains("RedoButton.IsEnabled = ScopedHistoryReady(false);",undo);
        var reload=Read("EstimateView.xaml.cs").Split("private async Task ReloadDocumentAsync(")[1];
        var finish=reload.IndexOf("if (ReferenceEquals(_reloadCancellation, cancellation))",StringComparison.Ordinal);
        Assert.True(finish>=0);
        var tail=reload[finish..];
        Assert.True(tail.IndexOf("_reloadCancellation = null;",StringComparison.Ordinal)>=0 &&
            tail.IndexOf("_reloadCancellation = null;",StringComparison.Ordinal) <
            tail.IndexOf("UpdateUndoButtons();",StringComparison.Ordinal));
    }

    [Fact]
    public void OpposingRootNumbersRetainExactOriginalAndAwaitTheirPredecessorsAck()
    {
        var cells=Read("EstimateView.ScopedCells.cs");
        var gate=cells.Split("private ScopedCellInput? FollowingEstimateNumber(")[1].Split("private WarmEstimateArrival? WarmEstimateTarget(")[0];
        foreach(var part in new[]{"!ScopedCellBurstCurrent(burst)", "burst.Accepted is not [var prior]", "prior.Id != row.Id",
            "!PendingOrConfirmedPrice(prior)", "HasPublishedIndependentLeaf(row.Id,burst.Cursor,burst.Nonce)",
            "CanProjectIndependentLeaf(row.Source,\"qty\",cells)", "number.CanFollowLiteralEstimateField(other)"})
            Assert.Contains(part,gate);
        Assert.Contains("!nextField.FollowsLiteralEstimateField(firstField,otherFieldOriginal!)",cells);
        Assert.Contains("predecessor: precedingField ?? RepeatEstimateNumber(burst,row.Id,field)",cells);
        Assert.Contains("queue.EnqueueAfterOwnEstimateNumber(prepared, reservation, prior, predecessor.Completion,otherFieldOriginal)",cells);
        Assert.Contains("exactFifo:sparse.Journal is not null",Read("EstimateView.ScopedDiscount.cs"));
    }

    [Fact]
    public void SameRootWarmCostSalePassesOnlyItsOwnTwoNativeScalarsAndPreparedRow()
    {
        var cells=Read("EstimateView.ScopedCells.cs");
        var gate=cells.Split("private WarmEstimateArrival? WarmEstimateTarget(")[1].Split("private bool ScopedCellInputReady(")[0];
        foreach(var part in new[]{"prefix is WarmEstimateNumber scalar && prefix.Input.Id==row.Id", "field!=scalar.Input.Field",
            "ReferenceEquals(scalar.Source,row)", "prefix.Image.Rows[row.Source.SortKey]==scalar.After", "scalar.SameRootNative()",
            "first.CanFollowLiteralEstimateField(other)"}) Assert.Contains(part,gate);
        Assert.Contains("requiredPrefix is WarmEstimateNumber sale && ReferenceEquals(sale.Input,a)",cells);
        Assert.Contains("second.FollowsLiteralEstimateField(first,otherFieldOriginal)",cells);
        Assert.Contains("ReferenceEquals(warmSaleEntry.NumericSuccessor,warmQtyEntry)",cells);
        Assert.Contains("burst.Accepted.All(a=>OwnCellReceipt(burst,a))",cells);
        Assert.Contains("ExactOpposingPrefix(burst) && ExactIndependentRootTail(burst)",cells);
        Assert.Contains("for(int i=opposing?2:1;i<burst.Accepted.Count;i++)",cells);
        Assert.Contains("!ids.Add(a.Id)",cells);
        Assert.Contains("a.NumericSuccessor is not null || a.OtherFieldOriginal is not null || !DirectInput(a.Command)",cells);
        Assert.Contains("burst.Accepted.Take(i).Any(prior=>prior.Command.DomainScope.ConflictsWith(a.Command.DomainScope))",cells);
        Assert.Contains("ExactIndependentRootTail(burst) && (field==\"price\" || ExactOpposingPrefix(burst))",cells);
        var paint=Read("EstimateView.PricePreview.cs");
        Assert.Contains("ReferenceEquals(originals,_scopedMaterialsCells) && SameNativeRoot(originals)",paint);
        Assert.Contains("ReferenceEquals(numbers,_scopedSummaryNumbers) && SameNativeRoot(numbers)",paint);
        Assert.Contains("SameWarmRootNumbers(cells,native,item.Id,burst.Cursor.ProtocolEpoch)",paint);
        Assert.Contains("Same(\"qty\") && Same(\"price\")",cells);
        Assert.Contains("kp.Value.Equals(cost.Value)",cells);
    }

    [Fact]
    public void SameRootWarmSummarySaleUsesTheBorrowedQuantityWithoutChangingItsNativePriceOriginal()
    {
        var cells=Read("EstimateView.ScopedCells.cs");
        Assert.Contains("Dictionary<(long Id,string Field),(object Row,Func<ScopedCellInput,bool,bool,bool> Exact)> Paints",cells);
        Assert.Contains("prefix.Paints.TryGetValue((entry.Id,entry.Field),out var own)",cells);
        Assert.Contains("ReferenceEquals(First.NumericSuccessor?.Command,cmd)",cells);
        Assert.Contains("ReferenceEquals(row.ShownMoney.Value,firstRoot?_joint??Money:ownMoney)",cells);
        Assert.Contains("requiredPrefix is WarmRootArrival quantity && ReferenceEquals(quantity.First,a)",cells);
        var summary=Read("EstimateView.CostSummary.cs");
        Assert.Contains("ReferenceEquals(warm.Row,row) && WarmOpposingNumber(transfer,warm,id,source)",summary);
        Assert.Contains("!nextScalar.FollowsLiteralEstimateField(firstScalar,native)",summary);
        Assert.Contains("PreparedMoneyRows(dependent?warm.Amounts.Data:edit.Data",summary);
        Assert.Contains("predecessor:dependent?warm.First:null,otherFieldOriginal:sameField",summary);
    }

    [Fact]
    public void WarmMaterialSameRootUsesTheCanonicalJointOperandsAndRetainedQuantitySnapshot()
    {
        var cells=Read("EstimateView.ScopedCells.cs");
        Assert.Contains("ReferenceEquals(native?.Numbers.GetValueOrDefault((id,field)),other)",cells);
        Assert.Contains("kp.Value.Equals(cost.Value)",cells);
        Assert.Contains("var quantity=cell is null or MaterialDisplayCell.Quantity",cells);
        Assert.Contains("Paints.TryAdd((row.PositionId,quantity?\"qty\":plan?\"purchase_price\":\"price\")",cells);
        var material=Read("EstimateView.Materials.cs");
        Assert.Contains("ReferenceEquals(frozen.Row,row) && WarmOpposingNumber(series,frozen,source.Id,cell)",material);
        Assert.Contains("!nextScalar.FollowsLiteralEstimateField(firstScalar,dependentNative)",material);
        Assert.Contains("firstBatch=prefix.Batch with { Scalar=prefix.First.Field==\"qty\"?MaterialDisplayCell.Quantity:MaterialDisplayCell.Sale }",material);
        Assert.Contains("combined=row.ComposeScalarPrice(firstBatch,incoming)",material);
        Assert.Contains("predecessor:dependent?prefix.First:null,otherFieldOriginal:sameField",material);
        var aggregate=Read("EstimateView.Materials.Aggregates.cs");
        Assert.Contains("price.FollowsLiteralEstimateField(quantity,saleOriginal)",aggregate);
        Assert.Contains("quantity.FollowsLiteralEstimateField(price,qtyOriginal)",aggregate);
        Assert.Contains("MatchesLiteralRootNumber(qty,source,other,\"qty\") ? sale with { Qty=other.Qty }",aggregate);
        Assert.Contains("tab!.Burst.AdoptedPrefix!.NativeImage : data",aggregate);
        Assert.Contains("PreviewMaterialsContract(basis.Image,suffixMaterials,suffix",aggregate);
        var warm=Read("EstimateView.AcceptedMoney.cs");
        Assert.Contains("nativeImage=updated",warm);
        Assert.Contains("batch,firstImage,image,Basis",warm);
        Assert.Contains("{Prepared=(1,image,Basis)}",warm);
        Assert.Contains("WarmInputPrefix material=>material.CanonicalInitialImage",warm);
    }

    [Fact]
    public void WarmOrdinaryWorkPlanAdmitsNativeInputBeforeCanonicalWorkerButNeverBorrowsAnOldImage()
    {
        var money=Read("EstimateView.AcceptedMoney.cs");
        var capture=money.Split("private WarmInputPrefix? CaptureNativeWarmWorkPlanPrefix(")[1]
            .Split("private bool BindNativeWarmWorkPlanImage(")[0];
        foreach(var guard in new[]{"Accepted:[var first]","first.Field!=\"work_price\"","first.Completion.IsCompleted",
            "HasMixedRootDraft(first,allowWaiting:true)","UnsignedMaterialOwner(first.Command,_contractId)",
            "burst.Document.SmrMode!=\"pos\"","SameFinancialReuseTerms(burst.Document,burst.Document)",
            "AgreementId:null,BaseContractId:null,StageOf:null","Parent:null,StageSource:null,SourceOwner:null",
            "HasPublishedIndependentLeaf(first.Id,floor,burst.Nonce)","ExactKpWorkValue(burst,first,source.Source,kp,out var desired)",
            "source.OwnsRootNumberPreview(\"work_price\",desired)","NativeProcurementId:null,Fact:null",
            "SameWarmMaterialPlanNative(burst,source.Source,cost)","matFloor.IsSameCompletedCheckpoint(floor)",
            "CaptureWarmThirdMaterials(burst,source.Source","generation==_cellMoneyGeneration",
            "ReferenceEquals(source.Source,original)","ReferenceEquals(row.Source,cost)",
            "MaterialMoneyBatch(unchanged,unchanged)","batch,data,null,Basis,Owns","WorkPlan=new(MatchesCanonical)"})
            Assert.Contains(guard,capture);
        Assert.DoesNotContain("Task.Run",capture);
        Assert.DoesNotContain("EstimateEditPreview.TryCreate",capture);
        var show=money.Split("private async Task ShowAcceptedMoneyAsync(")[1];
        var native=show.IndexOf("ShowNativeWarmWorkPlan(tab)",StringComparison.Ordinal);
        var image=show.IndexOf("if (tab.Image is not { } image",StringComparison.Ordinal);
        Assert.True(native>=0 && image>native);
        var bind=money.Split("private bool BindNativeWarmWorkPlanImage(")[1].Split("private bool ShowNativeWarmWorkPlan(")[0];
        Assert.Contains("!current() || !prefix.Basis() || !plan.Matches(image)",bind);
        Assert.Contains("if(plan.Image is {} known)return ReferenceEquals(known,image)",bind);
        Assert.Contains("prefix.Prepared=(1,image,()=>current() && prefix.Basis())",bind);
        var complete=money.Split("private void CompleteNativeWarmWorkPlan(")[1].Split("private async Task ShowAcceptedMoneyAsync(")[0];
        Assert.Contains("!ExactWarmPlanTail(tab.Burst)",complete);
        Assert.Contains("ArmAcceptedPairReturn(tab)",complete);
        Assert.Contains("QueueMaterialsAggregate()",complete);
        Assert.Contains("CompleteNativeWarmWorkPlan(result,()=>generation==_cellMoneyGeneration && !_cellMoneyUnknown)",
            Read("EstimateView.CellMoneyPreview.cs"));
        var aggregate=Read("EstimateView.Materials.Aggregates.cs");
        Assert.Contains("Burst.AdoptedPrefix:{WorkPlan:{Image:null}}",aggregate);
        Assert.Contains("ExactWarmPlanTail(deferred.Burst))return",aggregate);
        var cells=Read("EstimateView.ScopedCells.cs");
        Assert.Contains("CanonicalInitialImage => InitialImage ?? WorkPlan?.Image",cells);
        Assert.Contains("ExactWarmPaints(tab,prefix,confirmed,carried:false)",cells);
        var guardSource=Read("EstimateView.Materials.PricePreview.cs").Split("private bool WarmOrdinaryMaterialPlanOriginReady(")[1]
            .Split("private bool MaterialsComponentBurstReady(")[0];
        Assert.Contains("_scopedCellBurst is null && PreparedGroupMoneyReady",guardSource);
        Assert.Contains("WarmMaterialPlanPeer(burst,prefix,native)",guardSource);
        Assert.Contains("identity.Owner==_scopedStructureIdentity",guardSource);
        var targets=Read("EstimateView.Materials.cs").Split("private long[]? ScopedMaterialsTargets(")[1]
            .Split("private bool MaterialsBurstScalarReady(")[0];
        var candidate=targets.IndexOf("field==\"purchase_price\" && active.Accepted is [{Field:\"work_price\"}]",StringComparison.Ordinal);
        var sameBurst=targets.IndexOf("NavigableCellTab is {InputPrefix:WarmInputPrefix {WorkPlan:not null}} planTab && ReferenceEquals(planTab.Burst,active)",StringComparison.Ordinal);
        var full=targets.IndexOf("MaterialsBurstScalarReady(row, field)",sameBurst,StringComparison.Ordinal);
        Assert.True(candidate>=0 && sameBurst>candidate && full>sameBurst);
        Assert.Contains("WarmSiblingInput(burst,\"materials\") is WarmInputPrefix prefix && WarmMaterialNumber(burst,prefix)",Read("EstimateView.Materials.cs"));
    }

    [Fact]
    public void NativeCostQuantityOffersOpposingEstimatePriceOnlyFromTheActualBorrowedRowAndReceipt()
    {
        var paint=Read("EstimateView.PricePreview.cs").Split("private void OfferWarmEstimateQuantity(")[1]
            .Split("private Action? _clearPreparedGroupPricePreview;")[0];
        foreach(var part in new[]{"quantity.ProjectLiteralEstimateNumber()", "QuantityPreviews.TryGetValue(costRow",
            "slot.OwnsPaint(token.Edit,false)", "CurrentMaterialMoneyPair(material,m,first",
            "ReferenceEquals(draft.RootWriter,first.Command)", "SummaryQuantityMoney.TryGetValue(token.Edit",
            "SameWarmRootNumbers(cells,costCells,first.Id,burst.Cursor.ProtocolEpoch)",
            "tab.EstimateArrival==CostToEstimateVisit(tab.Mode)", "new WarmEstimateNumber(first,target,pair.After.Qty"})
            Assert.Contains(part,paint);
        Assert.Contains("OfferWarmEstimateQuantity(tab,delta,index,Owns)",Read("EstimateView.AcceptedMoney.cs"));
        var materials=Read("EstimateView.Materials.cs");
        Assert.Contains("CreateDirectScopedRootNumber(nonce,rows[0],operation,_scopedSession,value,",materials);
        Assert.Contains("estimateFormula:ProtectedOrdinaryCostQuantity(rows[0],\"materials\"),protectCostQuantity:true,clearPrice:clearSalePrice",materials);
        Assert.Contains("CreateDirectScopedRootNumber(plan.Nonce,rows[0],operation,session,input,directCostPrice:directRootPrice,estimateFormula:protectFormula,protectCostQuantity:true)",Read("EstimateView.CostSummary.cs"));
        var shared=Read("EstimateView.CostTabIdentity.cs");
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,operation,session,input,requireInEstimate:true",shared);
        Assert.Contains("clearMaterialsPrice:clearPrice,formulaCreationFromEstimateEditor:estimateFormula,protectCostTabQuantity:protectCostQuantity",shared);
        var cell=Read("EstimateView.ScopedCells.cs");
        Assert.Contains("BeginScopedPricePreview(scalarPrefix.Source,scalarPrefix.Input.Field",cell);
        Assert.Contains("_bulkMoneyBasis=scalarPrefix.Image",cell);
    }

    [Fact]
    public void WarmEstimateSaleThenSummaryQuantityUsesTheSameRootNativeKeysAndAcceptedMoney()
    {
        var gate=Read("EstimateView.ScopedCells.cs");
        Assert.Contains("field is (\"qty\" or \"price\") && field!=prefix.First.Field",gate);
        Assert.Contains("scalar.CanFollowLiteralEstimateField(other)",gate);
        Assert.Contains("CanProjectIndependentLeaf(prefix.Source.Source,field,kp)",gate);
        Assert.Contains("Row.OwnsSalePaint(paint,settled) || carried && settled && Row.OwnsSalePaint(paint,false)",gate);
        Assert.Contains("ReferenceEquals(row.ShownMoney.Value,firstRoot?_joint??Money:ownMoney)",gate);
        Assert.Contains("prefix.Paints.Count!=burst.Accepted.Count || !prefix.ExactCount(this,burst) || !ExactIndependentRootTail(burst)",gate);
        Assert.Contains("RootSource(allowSale:true)",Read("EstimateView.AcceptedMoney.cs"));
        var summary=Read("EstimateView.CostSummary.cs");
        Assert.Contains("qty.ProjectLiteralEstimateNumber() is not {Field:SqlPositionNumericField.Quantity}",summary);
        Assert.Contains("post.UPrice!=priorRow.Price",summary);
        Assert.Contains("warm.First.PricePreview+=firstPaint",summary);
        Assert.Contains("warm.RetainFirstSale()",summary);
        Assert.Contains("warm.RetainQuantity(this,burst.Accepted[^1],edit.Row)",summary);
        Assert.Contains("rec.OrdinarySaleCents=SummaryDisplayRawCents(edit.Data,id,post,[warm.First.Command,prepared],out var rawRequired)",summary);
        Assert.Contains("WithSummaryAggregate(BeginCostTabIdentityPreview(edit.Row,\"qty\",joint.QtyText,",summary);
        Assert.Contains("rawRequired && rec.OrdinarySaleCents is null?null:new(()=>joint))",summary);
    }

    [Fact]
    public void WarmEstimateSaleThenMaterialsQuantityRetainsTwoRealTokensAndOneNativeRowImage()
    {
        var material=Read("EstimateView.Materials.cs");
        Assert.Contains("field is (\"qty\" or \"price\")",material);
        Assert.Contains("WarmOtherRootNumber(series,frozen,source.Id,field)",material);
        Assert.Contains("MaterialMoneyBatch.MatchesLiteralRootNumber(prepared,targetNative,after,\"qty\")",material);
        Assert.Contains("sameField=incoming.OtherFieldOriginal=dependentNative",material);
        Assert.Contains("if(field==\"qty\") settle+=BeginCostTabIdentityPreview(row,\"qty\",money.QtyText)",material);
        var cells=Read("EstimateView.ScopedCells.cs");
        Assert.Contains("ReferenceEquals(qty,view._costTabPreviews.GetValueOrDefault(qty.Display))",cells);
        Assert.Contains("ReferenceEquals(qty.Display.Current,qty.Edit) && HoldsSettlement(qty.Settled,settled,carried)",cells);
        var aggregate=Read("EstimateView.Materials.Aggregates.cs");
        Assert.Contains("b.OtherFieldOriginal is {} qtyOriginal && a.OtherFieldOriginal is null",aggregate);
        Assert.Contains("quantity.FollowsLiteralEstimateField(price,qtyOriginal) && MatchesLiteralRootNumber(sell,source,sale,\"price\")",aggregate);
        Assert.Contains("field==\"qty\" ? source.Qty==old && painted==(source with {Qty=next})",aggregate);
        var accepted=Read("EstimateView.AcceptedMoney.cs");
        Assert.Contains("grouping==\"kp\" && RootSource(allowSale:true,allowWork:true)",accepted);
    }

    [Fact]
    public void ExactSameRootPairCanCarryOnlyItsCanonicalDisplayBackAcrossObservedVisits()
    {
        var money=Read("EstimateView.AcceptedMoney.cs");
        var capture=money.Split("private void CaptureWarmPairReturn(")[1].Split("private async Task OfferRetainedMixedRootAsync(")[0];
        foreach(var part in new[]{"series.Length==2 && first.Id==second.Id", "ReferenceEquals(first.NumericSuccessor,second)",
            "!successor.FollowsLiteralEstimateField(predecessor,other)", "WarmPaintPrefix(tab,tab.Mode,_scopedCellReadbacks.Count)",
            "HasMixedRootDraft(first)", "row.OwnsRootNumberPreview(first.Field,firstValue)",
            "CaptureWarmLiteralRoots(burst,series,index,kp,cost)",
            "ExactWarmPaints(tab,prefix,_scopedCellReadbacks.Count,carried:true)", "tab.Image is null ||",
            "expected.Values.All(root=>root.Matches(tab.Image))",
            "visits.Current && OwnedVisit()", "visits.Begin(from,to,OwnedVisit)", "retired=true", "return static ()=>{}"})
            Assert.Contains(part,capture);
        Assert.Contains("tab.WarmPairReturn=(firstImage,Owner)",capture);
        Assert.Contains("tab.ImageCurrent=Owner",capture);
        Assert.Contains("CaptureWarmThird(tab,prefix.Source.Source,kp)",capture);
        Assert.Contains("WarmCostOrigin(AcceptedCellTab tab)=>tab.ReverseCost?.Mode ?? tab.Mode",capture);
        Assert.Contains("var origin=WarmCostOrigin(tab)",capture);
        Assert.Contains("WarmCostOrigin(tab)!=mode && tab.WarmPairReturn?.Owner()==true",capture);
        Assert.Contains("var thirdPair=WarmPairThirdOwner(tab,mode)",money);
        Assert.Contains("if(returning is not null || WarmPairThirdOwner(tab,mode))",money);
        var common=capture.Split("private WarmThirdCost? CaptureWarmThird(")[1].Split("private WarmThirdCost? CaptureWarmThirdSummary(")[0];
        foreach(var guard in new[]{"SameWarmRootNumbers(kp,numbers,root.Id,burst.Cursor.ProtocolEpoch)",
            "ReferenceEquals(cursor,summary?_summaryFeedBasis:_materialsFeedBasis)", "Same(seen)", "!HasGridEdit(grid)",
            "CaptureWarmThirdSummary(burst,root,kp,numbers,Owner):CaptureWarmThirdMaterials(burst,root,Owner)"})
            Assert.Contains(guard,common);
        var third=capture.Split("private WarmThirdCost? CaptureWarmThirdSummary(")[1].Split("private void ArmWarmPairVisits(")[0];
        foreach(var guard in new[]{"ReferenceEquals(baseline.AmountSnapshot,amounts)", "data.DocumentTotals!=burst.Document.Totals",
            "SameSummarySalePeer(root,burst,numbers,kp)", "_summaryMoneyDrafts.Count==0", "position.Plan!=root.PurchasePrice",
            "ReferenceEquals(publication,MaterialsWarmNumericPublication(data))", "_materialsSalePreviews.Count==0", "filter==CaptureMaterialsFilter()",
            "!_materialsAggregatePainted", "!_materialsViewProjection.IsPending"})
            Assert.Contains(guard,third);
        var materialPublication=Read("EstimateView.Materials.KpPatch.cs").Split("private object? MaterialsWarmNumericPublication(")[1].Split("private void RememberMaterialsOrdered")[0];
        foreach(var guard in new[]{"_materialsMode!=\"kp\" || _materialsKpContract!=_contractId", "!ReferenceEquals(data,_materialsData)",
            "ReferenceEquals(data,_materialsKpPublished) && _materialsKpCounts is {} grouped", "ReferenceEquals(grouped.Source,data.Positions)",
            "ReferenceEquals(ordered.Counts.Source,data.Positions)", "ordered.FlatRowsFor(data,_contractId,_materialsMode,_materialsSort,_materialsOrderVersion,ordered.Counts)",
            "_materialsBuilt) ? ordered : null"})
            Assert.Contains(guard,materialPublication);
        Assert.Contains("!thirdActive || third?.Owner()==true",capture);
        Assert.DoesNotContain("SqlFeedSnapshot",common+third);

        Assert.Contains("row.ShareCostPrice(null,Owns,next)",money);
        Assert.Contains("row.DisplayAmount!=next.DisplayAmount",money);
        Assert.Contains("section.OwnsSectionAmountPreview(priorSection.Amount)",money);
        var cells=Read("EstimateView.ScopedCells.cs");
        Assert.Contains("ExactWarmPaints(tab,prefix,confirmed,carried:false)?prefix:null",cells);
        Assert.Contains("settled ? !ExactInputReceipt(burst,entry)",cells);
        Assert.Contains("carried ? !PendingOrConfirmedPrice(entry) : entry.Completion.IsCompleted",cells);
        Assert.Contains("ArmAcceptedPairReturn(tab)",cells);
        var materials=Read("EstimateView.Materials.Aggregates.cs");
        Assert.Contains("CarriedWarmPair(tab,tab?.Burst.AdoptedPrefix)",materials);
        Assert.Contains("basis.Owns() || Carried()",materials);
        Assert.Contains("if (!Current() || !CurrentGroupDrafts() || warm && !Publishable()",materials);
        var summary=Read("EstimateView.CostSummary.Aggregates.cs");
        Assert.Contains("ReferenceEquals(tab.WarmPairReturn?.First,arrival.Image) && CarriedWarmPair(tab,arrival)",summary);
        Assert.Contains("if (!Current() || !SameSummaryProjectionOptions",summary);
    }

    [Fact]
    public void ReverseCostReturnsShareActualFifoAndPreparedPairWithoutAnotherWriter()
    {
        var money=Read("EstimateView.AcceptedMoney.cs");
        var capture=money.Split("private WarmCostReturn? CaptureReverseCost(")[1].Split("private WarmMaterialReturn? CaptureReverseMaterials(")[0];
        foreach(var guard in new[]{"ReferenceEquals(prior.InputPrefix,prefix)", "ReferenceEquals(first.NumericSuccessor,second)",
            "successor.FollowsLiteralEstimateField(predecessor,other)", "SameWarmRootNumbers(kp,native,first.Id,burst.Cursor.ProtocolEpoch)",
            "OwnCellReceipt(burst,first)"})
            Assert.Contains(guard,capture);
        var materials=money.Split("private WarmMaterialReturn? CaptureReverseMaterials(")[1].Split("private WarmSummaryReturn? CaptureReverseSummary(")[0];
        Assert.Contains("ReferenceEquals(batch.NativeWriter,first.Command)",materials);
        Assert.Contains("OwnsLiteralSaleToken",materials);
        Assert.Contains("owner() && _materialsMode",materials);
        var summary=money.Split("private WarmSummaryReturn? CaptureReverseSummary(")[1].Split("private void ArmReverseCostReturn(")[0];
        foreach(var guard in new[]{"ReferenceEquals(prior.SummaryAmounts,aggregate.Result.AmountSnapshot)","ReferenceEquals(draft.RootWriter,first.Command)",
            "ReferenceEquals(draft.Inputs,first.Command.Intent.Changes)","SameSummarySalePeer(prefix.Source.Source,prior.Burst,native,kp)",
            "ReferenceEquals(money,row.OwnMoney)","OwnsSalePaint","OwnsPaint(qty.Edit",
            "owner() && _summaryMode","SameSummaryProjectionOptions"})
            Assert.Contains(guard,summary);
        var frame=money.Split("private void ArmReverseCostReturn(")[1].Split("private async Task OfferRetainedMixedRootAsync(")[0];
        foreach(var guard in new[]{"ReferenceEquals(_bulkMoneyBasis,prefix.Image)", "generation==_cellMoneyGeneration", "tab.Image is null ||",
            "number.ProjectLiteralEstimateNumber()", "PendingOrConfirmedPrice(second)", "OwnCellReceipt(burst,second)",
            "RootPainted(first) && RootPainted(second)", "root.Row.OwnsRootNumberPreview(input.Field,input.Field==\"qty\"?root.Qty:root.Price)",
            "expected.Values.All(root=>root.Matches(tab.Image)", "root.Row.DisplayAmount==tab.Image.Rows[root.Row.Source.SortKey].DisplayAmount",
            "ArmWarmPairVisits(tab,prefix.Image,returning.Mode,Stable,first.Id==second.Id?CaptureWarmThird(tab,prefix.Source.Source,kp):null)"})
            Assert.Contains(guard,frame);
        Assert.DoesNotContain("Enqueue",frame);
        var cells=Read("EstimateView.ScopedCells.cs");
        Assert.Contains("else accepted.PricePreview = beginPreview();",cells);
        Assert.Contains("ArmAcceptedPairReturn(tab)",cells);
        Assert.Contains("var carried=tab.WarmPairReturn?.Owner",money);
        Assert.Contains("if(carried?.Invoke()==false) return",money);
        Assert.Contains("tab.ImageCurrent = carried ?? current",money);
        Assert.Contains("retained?.First?.Tiles ?? baseline.Value",money);
        Assert.Contains("PaintMaterialsContractPreview(image.Totals,image)",money);
        Assert.Contains("PaintSummaryTileValues(returning.First.Result,returning.First.Missing)",money);
        Assert.Contains("PaintSummaryContractPreview(image.Totals)",money);
        var prices=Read("EstimateView.CostSummary.SalePreview.cs");
        Assert.Contains("ShownMoney => new(UnknownPrice ? this : SharedMoney ?? OwnMoney)",prices);
        Assert.Contains("internal SummaryRow OwnMoney => UnknownPrice ? this : Prices?.Burst",prices);
    }

    [Fact]
    public void AlreadyAdmittedIndependentMaterialsWritesKeepTheirCanonicalReturnFrameWithoutAnotherWriter()
    {
        var money=Read("EstimateView.AcceptedMoney.cs");
        var roots=money.Split("private Dictionary<long,WarmLiteralRoot>? CaptureWarmLiteralRoots(")[1]
            .Split("private void CaptureWarmPairReturn(")[0];
        foreach(var guard in new[]{"!fields.Add((entry.Id,entry.Field))","!HasPublishedIndependentLeaf(entry.Id,burst.Cursor,burst.Nonce)",
            "var plan=entry.Field==\"purchase_price\" && pair",
            "!CanProjectIndependentLeaf(row.Source,plan?\"price\":entry.Field,kp)","!SameWarmRootNumbers(kp,native,entry.Id,burst.Cursor.ProtocolEpoch)",
            "(plan || work) && (!_materialsById.TryGetValue(entry.Id,out var cost) || !SameWarmMaterialPlanNative(burst,row.Source,cost))",
            "before with {Qty=value}:before with {Price=value}"}) Assert.Contains(guard,roots);
        var capture=money.Split("private void CaptureWarmPairReturn(")[1].Split("private WarmThirdCost? CaptureWarmThird(")[0];
        foreach(var guard in new[]{"!sameRootPair && tab.Mode!=\"materials\"","series.Length==burst.Accepted.Count",
            "ReferenceEquals(entry,burst.Accepted[i])","ExactWarmPaints(tab,prefix,_scopedCellReadbacks.Count,carried:true)",
            "matFilter==ExportFilter()","sameRootPair?CaptureWarmThird(tab,prefix.Source.Source,kp):null"})
            Assert.Contains(guard,capture);
        var reverse=money.Split("private WarmCostReturn? CaptureReverseCost(")[1].Split("private WarmMaterialReturn? CaptureReverseMaterials(")[0];
        foreach(var guard in new[]{"!prefix.SamePeer(target.Source)", "first.Command.DomainScope.ConflictsWith(second.Command.DomainScope)",
            "!SameWarmRootNumbers(kp,native,second.Id,burst.Cursor.ProtocolEpoch)"}) Assert.Contains(guard,reverse);
        var aggregate=Read("EstimateView.Materials.Aggregates.cs");
        foreach(var guard in new[]{"tab.MaterialsOriginReturn=ArmAcceptedCostVisits(tab,\"materials\",Stable)",
            "ReferenceEquals(a,tab.Burst.Accepted[i])","PendingOrConfirmedPrice(a)","OwnCellReceipt(tab.Burst,a)",
            "filter==ExportFilter()","ReferenceEquals(tab.Rows,tab.Grid.ItemsSource)",
            "ReferenceEquals(tab?.WarmPairReturn?.First,tab?.Burst.AdoptedPrefix?.CanonicalInitialImage)",
            "PublishMaterialsAggregate(aggregate,aggregate.Tiles,Owner)"}) Assert.Contains(guard,aggregate);
        Assert.Contains("WarmInputPrefix material=>material.CanonicalInitialImage",money);
        var share=Read("EstimateView.PricePreview.cs").Split("private void ShareCostPriceWithEstimate(")[1]
            .Split("// The common accepted-money frame")[0];
        Assert.Contains("displayOnly:retained",share);
        Assert.Contains("if (mayOfferInput &&",share);
        Assert.Contains("tab.MaterialsOriginReturn?.Invoke()==true",share);
        Assert.DoesNotContain("Enqueue",roots+capture+reverse+share);
        var settlement=Read("EstimateView.Materials.PricePreview.cs");
        Assert.Contains("owner.Contract!=_contractId",settlement);
        Assert.Contains("ReferenceEquals(owner.Snapshot,_materialsData)",settlement);
    }

    [Fact]
    public void StandaloneMaterialGroupCanBorrowTheWarmEstimateOnlyBetweenItsRealAdmissionAndReceipt()
    {
        var dispatch=Read("EstimateView.ScopedDiscount.cs").Split("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync(")[1];
        var enqueue=dispatch.IndexOf("completion = queue.EnqueueScoped(prepared, reservation);",StringComparison.Ordinal);
        var capture=dispatch.IndexOf("admitted?.Invoke(completion);",StringComparison.Ordinal);
        var receipt=dispatch.IndexOf("var receipt = await completion;",StringComparison.Ordinal);
        var withdraw=dispatch.IndexOf("Withdraw();",receipt,StringComparison.Ordinal);
        Assert.True(enqueue >= 0 && enqueue < capture && capture < receipt && receipt < withdraw);
        var lease=Read("EstimateView.AcceptedMoney.cs").Split("private void CaptureAdmittedMaterialGroup(")[1].Split("// One immutable calculation")[0];
        Assert.Contains("!completion.IsCompleted",lease);
        Assert.Contains("ReferenceEquals(batch.Inputs,writer.Intent.Changes)",lease);
        Assert.Contains("ReferenceEquals(observed,_materialsFeedObserved) && Same(observed)",lease);
        Assert.Contains("ready.Result is not { } delta",lease);
        Assert.Contains("ReferenceEquals(own.Command,writer)",lease);
        Assert.DoesNotContain("_scopedCellBurst =",lease);
        Assert.DoesNotContain("EnqueueScoped",lease);
        var materials=Read("EstimateView.Materials.Aggregates.cs");
        Assert.Contains("ReferenceEquals(oneBatch.Inputs,entry.Command.Intent.Changes)",materials);
        Assert.Contains("AcceptedMoneyImage.Create(estimate!,result,[groupInput],request.Token)",materials);
    }

    [Fact]
    public void OnlyTheActuallyPaintedAdmittedDiscountCanShareAlreadyWarmMatchingCostSnapshots()
    {
        var code=Read("EstimateView.AcceptedMoney.cs");
        var discount=code.Split("private void CaptureAdmittedDiscount(")[1].Split("private void RetireStandaloneMoney(")[0];
        foreach(var guard in new[]{"!ReferenceEquals(projection.Money,_paintedDiscountMoney)", "ReferenceEquals(graph.Original,_scopedEstimateFinancial?.Original)",
            "ReferenceEquals(matSeen,_materialsFeedObserved) && Same(matSeen)", "ReferenceEquals(sumSeen,_summaryFeedObserved) && Same(sumSeen)",
            "!completion.IsCompleted","ReferenceEquals(tab,NavigableCellTab)","AcceptedMoneyImage.FromSmrDiscount(doc,graph,projection,token)"})
            Assert.Contains(guard,discount);
        foreach(var forbidden in new[]{"PreviewEstimatePriceDiscount(", "EstimateEditPreview.TryCreate", "EnqueueScoped", "RunOwnedSchema32Async"})
            Assert.DoesNotContain(forbidden,discount);
        Assert.Contains("tab.WarmDiscountTarget?.Invoke(mode) != false",code);
        Assert.Contains("tab?.DiscountPreparation?.Cancel();",Read("EstimateView.xaml.cs"));
        Assert.Contains("ReferenceEquals(tab.Burst.Document,source) && ReferenceEquals(tab.Image,money)",Read("EstimateView.PriceDiscountPreview.cs"));
    }

    [Fact]
    public void DiscountOnlyReservesItsOwnSynchronousPanelSwitchAndNeverSuppressesFeedVisits()
    {
        var owned=Read("EstimateView.AcceptedMoney.cs").Split("private void CaptureAdmittedDiscount(")[1]
            .Split("private void RetireStandaloneMoney(")[0];
        Assert.Contains("tab.BeginOwnMove=(from,to) => visits.Begin(from,to,()=>Owner() && ReferenceEquals(tab,_acceptedCellTab)",owned);
        Assert.Contains("bool Owns() => visits.Current && Owner();",owned);
        var nav=Read("EstimateView.xaml.cs").Split("private void ApplyEstimateMode(string mode)")[1];
        var reserve=nav.IndexOf("accepted!.BeginOwnMove!",StringComparison.Ordinal);
        var show=nav.IndexOf("EstimateTablePanel.Visibility =",StringComparison.Ordinal);
        var end=nav.IndexOf("RetainingAcceptedCellTab = false; finish?.Invoke()",StringComparison.Ordinal);
        Assert.True(nav.IndexOf("CancelInactiveCostReads(mode);",StringComparison.Ordinal)<reserve && reserve<show && show<end);
        var feed=Read("EstimateView.ScopedFeed.cs");
        foreach(var (panel,visit) in new[]{("EstimateTablePanel","_scopedEstimateVisit"),("MaterialsPanel","_materialsFeedVisit"),("SummaryPanel","_summaryFeedVisit")})
            Assert.StartsWith("++"+visit+";",feed.Split(panel+".IsVisibleChanged +=")[1].Split('{',2)[1].TrimStart());
    }

    [Fact]
    public void ColdDiscountLoadsReadOnlySiblingsButNeverPaintsAGraphOnlyOverAnIndependentInvoice()
    {
        var money=Read("EstimateView.AcceptedMoney.cs");
        Assert.Contains("coldMat=cold && ColdAcceptedAvailable(\"materials\")",money);
        Assert.Contains("coldSum=cold && ColdAcceptedAvailable(\"summary\")",money);
        Assert.Contains("coldTotal=cold && ColdAcceptedAvailable(\"totals\")",money);
        Assert.Contains("if (painted) RestoreColdView();",money);
        Assert.Contains("target.SameReadBasis",money);
        Assert.Contains("if (ReprojectAcceptedColdTarget(\"summary\")) return;",Read("EstimateView.CostSummary.cs"));
        Assert.Contains("if (ReprojectAcceptedColdTarget(\"materials\")) return;",Read("EstimateView.Materials.cs"));
        var paint=money.Split("private async Task ShowAcceptedMoneyAsync")[1];
        Assert.True(paint.IndexOf("ReferenceEquals(invoice.Tab,tab)",StringComparison.Ordinal) <
            paint.IndexOf("var lease = tab.Display",StringComparison.Ordinal));
        var material=paint.Split("CaptureMaterialsRecoveryCheckpoint(")[1].Split("tab.ColdMaterials = data")[0];
        Assert.Contains("Checked(checkpoint)",material);
        Assert.Contains("var native=cached ?? SqlMaterialsSnapshotRead.Read(conn, tx, image.ContractId, ct, true, false,",material);
        Assert.Contains("openingSales:SqlOrdinarySaleOpening.Begin(tx,image.ContractId,burst.Nonce,checkpoint.Cursor,ordinaryHint)).Data",material);
        Assert.Contains("RebindSameCompletedCheckpoint(cached,checkpoint.Cursor,burst.Nonce)",material);
        Assert.Contains("ReuseAcceptedColdRead(tab.ColdMaterialsRead,burst.Cursor,kinds,visit)",paint);
        var summary=paint.Split("CaptureSummaryRecoveryCheckpoint(")[1].Split("tab.ColdSummary = source")[0];
        Assert.Contains("if (!Checked(checkpoint)) return null",summary);
        Assert.Contains("retained?.BorrowSummary(conn,burst.Nonce,image.ContractId,burst.Document.Locked,checkpoint)",summary);
        Assert.Contains("CostSummaryOrigin.Matches(baseline,conn,image.ContractId)",summary);
        Assert.DoesNotContain("EnqueueScoped",paint);
        Assert.DoesNotContain("ApplyScoped",paint);
    }

    [Fact]
    public void AllColdAcceptedMoneyTablesUseTheDestinationLeaseThroughBothWorkersAndTailCleanup()
    {
        var code=Read("EstimateView.AcceptedMoney.cs");
        var owner=code.Split("private AcceptedColdTarget? CaptureAcceptedColdTarget(")[1].Split("private async Task ShowAcceptedMoneyAsync")[0];
        foreach(var mode in new[]{"materials","summary","totals"})
        {
            var target=owner.Split($"if (mode == \"{mode}\"")[1].Split("return new(mode",2)[0];
            var prefix=mode=="materials" ? "_materials" : mode=="summary" ? "_summary" : "_totals";
            Assert.Contains($"load == {prefix}LoadVersion",target);
            Assert.Contains($"visit == {prefix}FeedVisit",target);
            Assert.Contains($"{prefix}FeedObserved is null",target);
            Assert.Contains("ReferenceEquals(",target);
        }
        Assert.Contains("filter == ExportFilter()",owner);
        Assert.Contains("SummaryOptionsStillCurrent(options)",owner);
        var paint=code.Split("private async Task ShowAcceptedMoneyAsync")[1];
        Assert.True(paint.IndexOf("CaptureAcceptedColdTarget(mode",StringComparison.Ordinal) < paint.IndexOf("await tab.Delta",StringComparison.Ordinal));
        Assert.Equal(2,paint.Split("mounted: MountCold").Length-1);
        Assert.Contains("PaintAcceptedColdTotals(cold,originalTotals,projected,ColdCurrent,RestoreColdTiles,undo,MountCold,ColdInput)",paint);
        var shared=code.Split("private async Task<bool> PaintAcceptedColdTotals(")[1].Split("private async Task PaintCompanySummaryTotals(")[0];
        Assert.Contains("BindOpeningRows(cold.Grid,rows,current,undo,mounted:mount,interacted:input)",shared);
        Assert.Contains("!cold.Painted || !current()",shared);
        Assert.Contains("tilesPainted && restoreTiles()",shared);
        Assert.Contains("undo.Push(() => KeepAcceptedColdView(target, burst))", paint);
        Assert.Contains("target.OwnsMountedSource", code);
        Assert.Contains("_scopedCursor?.IsCompletedContinuationOf(saved.Cursor) == true", code);
        Assert.Contains("SupersedeAcceptedColdView(\"summary\", grid)", AppResourceSource.ReadSource("EstimateView.CostSummary.cs"));
        Assert.Contains("SupersedeAcceptedColdView(\"materials\", grid)", AppResourceSource.ReadSource("EstimateView.Materials.OpeningViewport.cs"));
        Assert.Contains("BindOpeningRows(coldGrid, prepared.visible, ColdCurrent",paint);
        Assert.Contains("BindOpeningRows(cold.Grid, projection.Result.Rows, ColdCurrent",paint);

        Assert.Contains("if (!ColdCurrent() || !cold.Empty) return;",paint.Split("var before = ReferenceEquals(prior?.Data,source) ? prior! : await Task.Run(")[1]);
        Assert.Contains("publicationCurrent: RestoreColdTiles",paint);
        Assert.Contains("cold is not null && !cold.Painted",paint);
        foreach(var (file,mode) in new[]{("EstimateView.Materials.cs","materials"),("EstimateView.CostSummary.cs","summary"),("EstimateView.CostTotals.cs","totals")})
            Assert.Contains($"RetireChangedAcceptedColdTarget(\"{mode}\", changedOnly: false)",Read(file));
        Assert.Contains("ColdDisplay = null;",Read("EstimateView.xaml.cs"));
    }

    [Fact]
    public void ARealOpenNoteEditorUsesItsCapturedWarmSourceAndSecondTicketNotTheDisplayLease()
    {
        var money=Read("EstimateView.AcceptedMoney.cs");
        Assert.Contains("checkedInverseBasis is null && doc.SmrMode==\"sum\" && ready.material is not null && Mat()",money);
        Assert.Contains("{ offer.Painted=lease; offer.Sales=discountBatch; }",money);
        var mat=Read("EstimateView.Materials.cs");
        Assert.Contains("DiscountNote = MaterialNoteAfterDiscount(scopedRow,field)",mat);
        Assert.Contains("ReferenceEquals(ack.Receipt,offer.Prefix.Completion.Result.ScopedResult?.Receipt)",mat);
        Assert.Contains("!offer.Image.AllowsMaterialNote(offer.Prefix.Command,note,original,editor.Row.Source,editor.OpenedSale)",mat);
        Assert.Contains("OpenedSale = field==\"cost_note\" ? scopedRow.LinkedSaleSource : null",mat);
        Assert.Contains("!ReferenceEquals(linked,opened)",mat);
        var write=mat.Split("private bool SubmitDiscountMaterialNote(")[1].Split("private bool TrySubmitScopedMaterialsCell(")[0];
        Assert.Contains("return EnqueueStandaloneMaterialTail(offer,editor,input,note,(entry,completion)=>", write);
        Assert.Contains("entry.PricePreview=BeginMaterialsPreparedPreview(editor,input,note)", write);
        var enqueue = write.Split("private bool EnqueueStandaloneMaterialTail(")[1];
        var reserve = enqueue.IndexOf("var ticket=_scopedOrder.Reserve();", StringComparison.Ordinal);
        var admit = enqueue.IndexOf("offer.Queue.EnqueueScoped(note,ticket)", StringComparison.Ordinal);
        var accepted = enqueue.IndexOf("tail.Accepted.Add(entry)", StringComparison.Ordinal);
        var paint = enqueue.IndexOf("paint(entry,completion)", StringComparison.Ordinal);
        Assert.True(reserve >= 0 && admit > reserve && accepted > admit && paint > accepted);
        Assert.Contains("unknownCommit:true", enqueue);
        Assert.Contains("CollectScopedCellReceiptsAsync(tail,offer.Queue)",write);
        var dispatch=Read("EstimateView.ScopedDiscount.cs");
        Assert.True(dispatch.IndexOf("RecordScopedFinancialHistory(prepared, confirmed, historyDirection",StringComparison.Ordinal) <
            dispatch.IndexOf("CollectDiscountNoteAfter(prepared)",StringComparison.Ordinal));
        Assert.Contains("ConfirmMaterialNoteSeries(materialNoteTail",dispatch);
        Assert.Contains("note.MatchesSingleMaterialNoteReadback(receipt,originals)",mat);
    }

    [Fact]
    public void FixedDiscountSharesOnlyItsExactPreparedPairAndVerifiedHistoryBasisAfterAdmission()
    {
        var path=Read("EstimateView.AcceptedMoney.cs").Split("private void CaptureAdmittedDiscount(")[1]
            .Split("private void RetireStandaloneMoney(")[0];
        foreach(var anchor in new[]{"!ReferenceEquals(graph,projection.Command)", "!ReferenceEquals(doc,projection.Source)",
            "ReferenceEquals(checkedInverseBasis,_scopedEstimateFinancial?.Original)", "!ReferenceEquals(projection.Money,_paintedDiscountMoney)",
            "StartStandaloneMoney(doc,owner,nonce", "AcceptedMoneyImage.FromSmrDiscount(doc,graph,projection,token)",
            "if (ready.summary is not null && Sum()) tab.AcceptedSummarySource=sum!.Data;",
            "KeepAcceptedMoney(tab,projection.Money,Owns,tab.AcceptedSummarySource is not null ? ready.summary : null)"}) Assert.Contains(anchor,path);
        var submit=Read("EstimateView.ScopedDiscount.cs");
        Assert.Contains("historyDirection==0 && _visibleEstimateMode == \"materials\"",submit);
        Assert.Contains("discountImage is not null && (historyDirection==0 || checkedInverseBasis is not null)",submit);
        var dispatch=submit.Split("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync(")[1];
        Assert.True(dispatch.IndexOf("queue.EnqueueScoped(prepared, reservation);",StringComparison.Ordinal)
            < dispatch.IndexOf("admitted?.Invoke(completion);",StringComparison.Ordinal));
        Assert.Contains("var receipt = await completion;\n            Withdraw();",dispatch.Replace("\r\n","\n"));
        Assert.Contains("discount.MatchesReadback(basis.Original) ? inverse.PreviewEstimatePriceDiscount(document) : null",
            Read("EstimateView.PriceDiscountPreview.cs"));
    }

    [Fact]
    public void OnlyAnAlreadyAcceptedSameDocumentFifoMayNavigateWhileSaveOrReadbackIsPending()
    {
        var cells = Read("EstimateView.ScopedCells.cs");
        var enqueue = cells.Split("queue.EnqueueScoped(prepared, reservation);")[1];
        Assert.Contains("queue.EnqueueAfterOwnEstimateNumber(prepared, reservation, prior, predecessor.Completion)", cells[..cells.IndexOf("burst.Accepted.Add(accepted);")]);
        Assert.Contains("burst.Accepted.Add(accepted);",enqueue);
        Assert.Contains("CaptureAcceptedCellTab(burst,reverse as WarmEstimateNumber ?? retainedPlan);",enqueue);
        Assert.Contains("ReferenceEquals(planOwner.Burst,burst)",enqueue);
        var src = Read("EstimateView.xaml.cs");
        var proof = src.Split("private AcceptedCellTab? CurrentAcceptedCellTab =>")[1].Split("private AcceptedCellTab? NavigableCellTab =>")[0];
        Assert.Contains("NavigableCellTab => CurrentAcceptedCellTab is {Burst:{LinkedPriceSeries:null,FinancialRootBasis:null}}", src);
        var company = src.Split("private AcceptedCellTab? CompanySummaryDisplayFor(string? mode) =>")[1].Split("private string? CompanySummaryMode")[0];
        Assert.Contains("mode is (\"summary\" or \"totals\")", company);
        Assert.Contains("CurrentAcceptedCellTab is {CompanySummaryTotals:{} proof} tab && proof.Current()", company);
        foreach (var fence in new[] { "ReferenceEquals(burst, _scopedCellBurst)", "ReferenceEquals(burst.Document, _estimate)",
            "ReferenceEquals(burst.Cursor, _scopedCursor)", "burst.Nonce == _scopedReadNonce", "burst.Connection == _sqlConnectionString",
            "_scopedStageReadbacks.Count == 0", "_scopedConfirmedReadback is null", "_scopedUnresolved is null", "!_serverConflict",
            "_saveError is null", "_scopedQueue is { Blocked: false }", "(burst.Running || _saveAwaitingReadback)" })
            Assert.Contains(fence, proof);
        Assert.Contains("HasScopedCloseBarrier && !CanNavigateDeferredLinkedPassive(PassiveFinancialMode(target)) && (target == ContractActsTab ? PendingContractActsNote is null :",src);
        Assert.Contains("!(target==ContractEstimateTab && _coveredContractActs is {} covered && CoveredContractActsCurrent(covered))",src);
        var note=src.Split("private AcceptedCellTab? PendingContractActsNote =>")[1].Split("private bool CoveredContractActsCurrent")[0];
        foreach(var fence in new[]{"_isContract && _visibleEstimateMode==\"estimate\" && _activeContractWorkspace==\"estimate\"",
            "CostTabOwner:null,Arrival:null,StageSnapshot:null", "GroupLane:null,CompanyRows:null,PurchasePair:null,LinkedQuantities:null,FinancialRootBasis:null",
            "CrossNotesJoined:false", "ReferenceEquals(tab.Grid,EstimateGrid) && ReferenceEquals(tab.Rows,EstimateGrid.ItemsSource)",
            "burst.Preparation.IsCompletedSuccessfully && burst.Accepted.Count>0",
            "a.Field==\"note\" && a.Command.Adapter is SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true}",
            "a.Command.Intent.Changes is [{Target:{Entity:SqlWriteEntity.Position,Field:\"note\"} target}] && target.Id==a.Id",
            "ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch)",
            "!a.Completion.IsCompleted || OwnCellReceipt(burst,a)"})
            Assert.Contains(fence,note);
        var cover=src.Split("private bool CoveredContractActsCurrent(")[1].Split("private void BindContractActsWorkspace")[0];
        Assert.Contains("ReferenceEquals(source,_coveredContractActs)",cover);
        Assert.Contains("ReferenceEquals(_financialRootPassiveCoveredPanel,ContractActsPanel)",cover);
        Assert.Contains("source.DisplaySession==_scopedSession && source.Burst.Document.ContractId==_contractId",cover);
        Assert.Contains("source.Burst.Nonce==_scopedReadNonce && source.Burst.Connection==_sqlConnectionString",cover);
        var reveal=src.Split("private void CompleteCoveredContractActs()")[1].Split("private ",2)[0];
        Assert.Contains("ScopedEstimateReady(document) || HasScopedCloseBarrier",reveal);
        Assert.Contains("_scopedCellBurst is not null || _estimateReadbackPublicationPending",reveal);
        Assert.Contains("_scopedCursor?.IsCompletedContinuationOf(source.Burst.Cursor)!=true",reveal);
        Assert.Contains("!CanNavigateFinancialRootPassive(PassiveFinancialMode(target))",src);
        var pin = src.Split("bool SameAcceptedRow()")[1].Split("private bool HasPendingTabWrite")[0];
        Assert.Contains("ReferenceEquals(grid.ItemsSource, accepted.Rows)", pin);
        Assert.Contains("ReferenceEquals(items.CurrentEditItem, accepted.Row)", pin);
        Assert.Contains("GridEditInteraction.FinishIdleRowEdit(grid, SameAcceptedRow)", pin);
        Assert.DoesNotContain("TryCommitEditor", pin);
    }

    [Fact]
    public void SiblingClickPaintsShellWithoutReplacingSourceWhileAuthoritativeReadbackStillRefreshesVisiblePage()
    {
        var src = Read("EstimateView.xaml.cs");
        var apply = src.Replace("\r\n","\n").Split("private void ApplyEstimateMode(string mode)")[1];
        var retained = apply.Split("if (accepted is not null)\n        {", 2)[1].Split("if (_visibleEstimateMode", 2)[0];
        Assert.Contains("EnsureSummaryView(SummaryPanel, this)", retained);
        Assert.Contains("EnsureMaterialsView()", retained);
        Assert.Contains("EnsureTotalsView()", retained);
        Assert.Contains("return;", retained);
        Assert.DoesNotContain("LoadCost", retained);
        var publish = src.Split("private bool SetDocument(")[1].Split("private void ToggleSection_Click")[0];
        Assert.Contains("LoadMaterialsAsync(stagedDerivedParent:", publish);
        Assert.Contains("FocusOwnerCurrent() ? CaptureStagedDerivedMaterialsParent(scopedInsert,est,focusCursor):null", publish);
        foreach (var load in new[] { "LoadCostSummaryAsync()", "LoadCostTotalsAsync()" })
            Assert.Contains(load, publish);
        Assert.Contains("if (_serverConflict || _scopedUnresolved is not null || _saveError is not null) RetireAcceptedCellTab();", src);
        Assert.Contains("++_scopedEstimateVisit;", Read("EstimateView.ScopedFeed.cs"));
    }
    [Fact]
    public void EveryNewCostLoanVerifiesItsCheckpointAndOwnerBeforePaintAndRetiresForNativePublication()
    {
        var money=Read("EstimateView.AcceptedMoney.cs");
        var nav=Read("EstimateView.xaml.cs");
        var company=Read("EstimateView.CompanySummaryTotals.cs");
        Assert.Contains("own.Visit==visit && own.Checkpoint.MatchesDisplayFloor(floor,kinds)",money);
        Assert.Contains("ReuseAcceptedColdRead(tab.ColdMaterialsRead,burst.Cursor,kinds,visit)",money);
        Assert.Contains("ReuseAcceptedColdRead(coldTotals ? tab.ColdTotalsRead : tab.ColdSummaryRead",money);
        Assert.Contains("if (checkedCold || verifyCold || coldTotals && tab.ColdTotals is null",money);
        Assert.Contains("ck.MatchesDisplayFloor(burst.Cursor,kinds)",money);
        Assert.Contains("a.Command.Intent.ClientSessionId==session && a.Command.Intent.ProtocolEpoch==burst.Cursor.ProtocolEpoch",money);
        Assert.Contains("a.Command.FixtureNonce==burst.Nonce && kinds!.Contains(a.Command.Intent.Kind)",money);
        Assert.Contains("SameKinds(_materialsFeedKinds)",money);
        Assert.Contains("SameKinds(_summaryFeedKinds)",money);
        Assert.Contains("SameKinds(_totalsFeedKinds) && SameKinds(read.EnabledKinds)",money);
        Assert.Contains("DisplayKinds=previous?.DisplayKinds ?? _scopedFeedKinds",nav);
        Assert.Contains("tab.DisplaySession==_scopedSession",nav);
        Assert.Contains("kinds.SetEquals(liveKinds)",nav);
        Assert.Contains("_scopedSummaryCursor?.IsSameCompletedCheckpoint(burst.Cursor)!=true",company);
        Assert.Contains("_totalsFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)!=true",company);
        Assert.Contains("_summaryFeedKinds?.SetEquals(kinds)==true && _totalsFeedKinds?.SetEquals(kinds)==true",company);
        var opening=money[money.IndexOf("private async Task ShowAcceptedMoneyAsync",StringComparison.Ordinal)..];
        Assert.DoesNotContain("EnqueueScoped",opening);
        Assert.Contains("if (read is null) { PendingCold(); return; }",opening);
        Assert.Contains("if (!ColdCurrent()) return;",opening);
        var parent=nav[nav.IndexOf("private bool SetDocument(",StringComparison.Ordinal)..];
        var retire=parent.IndexOf("RetireAcceptedCellTab();",StringComparison.Ordinal);
        Assert.True(retire>=0 && retire<parent.IndexOf("ResetCellMoneyPreview();",StringComparison.Ordinal));
        foreach(var method in new[]{"LoadMaterialsAsync()","LoadCostSummaryAsync()","LoadCostTotalsAsync()"})
            Assert.True(parent.IndexOf(method,StringComparison.Ordinal)>retire);
        var totals=Read("EstimateView.CostTotals.cs");
        Assert.Contains("ReferenceEquals(owner, _scopedCursor)",totals);
        Assert.Contains("_costTotalsData = data = financial.Totals;",totals);
        Assert.Contains("_totalsPublishedCursor = financial.Cursor;",totals);
        var summary=Read("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("_costSummaryData = data;",summary);
        Assert.Contains("PublishSummaryEvidence(revision, baseline, cursor, owner, owned, kinds);",summary);
        var material=Read("EstimateView.ScopedMaterialsFeed.cs");
        Assert.Contains("PublishScopedMaterialsEvidence(scoped);",material);
    }

    [Fact]
    public void WarmMaterialPlanUsesExactNativeTokenAndOnlyTheDisjointSalePair()
    {
        var cells=Read("EstimateView.ScopedCells.cs");
        var proof=cells.Split("private bool ExactPendingMaterialPlan(")[1].Split("// A repeat may start")[0];
        foreach(var fence in new[]{"!prior.Completion.IsCompleted","IsSameCompletedCheckpoint(burst.Cursor)",
            "CurrentMaterialMoneyPair(paint,row,prior","MatchesRootPriceSnapshot(prior.Command,before,after)",
            "row.OwnsLiteralPriceToken(MaterialDisplayCell.Cost,paint.Token,false)","source.OwnsBorrowedPurchaseToken(paint.Token)",
            "SqlPlainPositionRead.SameIdentity(p.Identity,c.Identity)","p.FormulaEvidence.Value is null && c.FormulaEvidence.Value is null && p.Value.Equals(c.Value)"})
            Assert.Contains(fence,proof);
        var materials=Read("EstimateView.Materials.cs");
        Assert.Contains("field==\"purchase_price\" ? WarmMaterialPlanPeer(series,frozen,source)",materials);
        Assert.Contains("!purchase.AllowsEstimatePriceAfterMaterialPurchase(estimateSale)",materials);
        Assert.Contains("prefix.First.Command.DomainScope.ConflictsWith(prepared.DomainScope)",materials);
        Assert.Contains("ExactWarmPlanTail(burst)",cells);
        Assert.Contains("!ExactWarmPlanTail(burst) && !prefix.Contains(id)",cells);
        Assert.Contains("Capture(basis.Image); total=basis.Image.Totals;",Read("EstimateView.Materials.Aggregates.cs"));
    }

    [Fact]
    public void WarmPositionWorkAndPlanShareCanonicalHeaderAndRealNativeTokensInBothDirections()
    {
        var cells=Read("EstimateView.ScopedCells.cs");
        foreach(var guard in new[]{"burst.Document.SmrMode!=\"pos\"","!raw.Value.Equals(change.Expected)",
            "MaterialPlanPairCommands(plan,sale)","Source.OwnsRootNumberPreview(\"work_price\",desired)",
            "CaptureForwardPlanReturn(planTab,planRow,plan)","ownPlan.Input.PricePreview+=BeginScopedPricePreview"})Assert.Contains(guard,cells);
        var accepted=Read("EstimateView.AcceptedMoney.cs");
        Assert.Contains("RootSource(allowSale:true,allowWork:true)",accepted);
        Assert.Contains("returning.Prefix.Input.Field==\"purchase_price\" && exact.Source?.Plan!=returning.Prefix.After.PurchasePrice",accepted);
        Assert.Contains("ArmWarmPairVisits(tab,prefix.Image,returning.Mode,Stable",accepted);
        Assert.Contains("if(adopt && prefix.First.Field==\"work_price\") prefix.RetainWork(this,burst)",Read("EstimateView.Materials.cs"));
        Assert.Contains("ReferenceEquals(planBatch.Inputs,ownPlan.Command.Intent.Changes)",Read("EstimateView.Materials.Aggregates.cs"));
    }

}
