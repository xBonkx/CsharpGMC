using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CostSummaryCommandScopeSourceTests
{
    private static string Source(string file, string project = "GmcSmeta.App")
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", project, file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, file));
    }

    [Fact]
    public void ClearingSummaryTransportCostRestoresTheConfirmedCostAndCalculatorNoteTogether()
    {
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => SqlWriteValue.From(null)).ToArray();
        values[(int)SqlTotalsArticle.TransportCost] = SqlWriteValue.From(41.25d);
        var original = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
            .GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single().Invoke(
                [10L, 20L, Guid.NewGuid(), SqlWriteValue.From(""), values, SqlWriteValue.From(false),
                 SqlWriteValue.From("sum"), true, SqlWriteValue.From("route"), null, false, false, false, false]);
        var owner = Guid.NewGuid();
        var command = SqlTotalsArticleCommand.CreateOwnedSummaryTransportCost(Guid.NewGuid().ToString("N"),
            original, Guid.NewGuid(), owner, amount: null, Guid.NewGuid());
        var changes = SqlWriteExecutor.Prepare(command.Intent, command).Intent.Changes;
        Assert.Equal(2, changes.Count);
        Assert.Equal(SqlWriteValue.From(null), changes.Single(c => c.Target == original.Target(SqlTotalsArticle.TransportCost)).Desired);
        Assert.Equal(SqlWriteValue.From(""), changes.Single(c => c.Target == original.TransportNoteTarget).Desired);
        var receipt = new SqlWriteReceipt(command.Intent, changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var undo = command.CreateInverse(owner, new(SqlWriteExecutionState.ConfirmedApplied, receipt, alreadyRecorded: true), Guid.NewGuid());
        Assert.Equal(SqlWriteValue.From(41.25d), undo.Intent.Changes.Single(c => c.Target == original.Target(SqlTotalsArticle.TransportCost)).Desired);
        Assert.Equal(SqlWriteValue.From("route"), undo.Intent.Changes.Single(c => c.Target == original.TransportNoteTarget).Desired);
    }

    [Fact]
    public void TransportPinsTheFilterVisitEvenWhenBothProjectionsKeepTheSameRows()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var same = source.IndexOf("if (_summarySelectedSystems.SetEquals(selected)) return true;", StringComparison.Ordinal);
        var advance = source.IndexOf("++_summaryTransportFilterVersion;", same, StringComparison.Ordinal);
        var publish = source.IndexOf("SummarySyncSystemFilter();", same, StringComparison.Ordinal);
        Assert.True(same >= 0 && advance > same && advance < publish);
        Assert.Contains("var groupRate = IsScopedSummaryGroupRate(column) && (SummaryGroupKey(row,_summaryMode) is not null || _scopedCellBurst?.SummaryGroupLane is not null);", source);
        Assert.Contains("IsScopedSummaryGroupRate(string column) => IsScopedSummaryRate(column) || column==\"markup\"", Source("EstimateView.CostSummary.Markup.cs"));
        Assert.Contains("var filteredCompanyWork = !ScopedSummaryUnfiltered && column is (\"w_ucost\" or \"w_usell\") &&", source);
        Assert.Contains("CurrentCompanyWorkRoot(row,ScopedSummaryNumericField(column)!) is not null;", source);
        Assert.Contains("row.IsTransport || column == \"supplier\" && _summaryMode == \"sup\" || groupIdentity || groupRate || filteredCompanyWork ? _summaryTransportFilterVersion : null", source);
        Assert.Contains("edit.TransportFilterVersion is null || edit.TransportFilterVersion == _summaryTransportFilterVersion", source);
        Assert.Contains("ownerBeforeAdmission: () => ScopedSummaryInlineAdmissionCurrent(edit)", source);
        var equal = source.IndexOf("if (CostEditorUnchanged(originalEdit?.NativeLiteral,SummaryInlineText(row,column),text))", StringComparison.Ordinal);
        var prepare = source.IndexOf("row.IsTransport ? PrepareScopedSummaryTransport(row, column, text)", StringComparison.Ordinal);
        Assert.True(equal >= 0 && prepare > equal);
        var unchangedReturn = source.IndexOf("return;", equal, StringComparison.Ordinal);
        Assert.True(unchangedReturn > equal && unchangedReturn < prepare);
        Assert.Contains("article == SqlTotalsArticle.TransportAmount ? 0m : (decimal?)null", source);
    }

    [Fact]
    public void DirectSummaryMaterialPricesSelectTheSameTerminalProofAsMaterialsWithoutChangingGroupRouting()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var start = source.IndexOf("private static SqlWritePreparedCommand PrepareScopedSummaryRateCommand", StringComparison.Ordinal);
        var end = source.IndexOf("private static SqlTotalsArticle? ScopedSummaryTransportArticle", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var plan = source[start..end];
        var guarded = plan.IndexOf("var directRootPrice = group is null && (plan.Mode == \"kp\"", StringComparison.Ordinal);
        var dispatch = plan.IndexOf("var command = group is null", StringComparison.Ordinal);
        var terminal = plan.IndexOf("? CreateDirectScopedRootNumber(plan.Nonce,rows[0],operation,session,input,directCostPrice:directRootPrice,", StringComparison.Ordinal);
        var grouped = plan.IndexOf(": SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(", StringComparison.Ordinal);
        Assert.True(guarded >= 0 && dispatch > guarded && terminal > dispatch && grouped > terminal);
        Assert.Contains("plan.Mode == \"sup\" && plan.Kind == \"pos\" && rows.Length == 1 && plan.ScalarSupplier is not null", plan[guarded..dispatch]);
        Assert.Contains("Field: SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice", plan[guarded..dispatch]);
        Assert.Contains("Identity: { ParentId: null, ComponentNumeric: false }", plan[guarded..dispatch]);
        Assert.Contains("estimateFormula:protectFormula,protectCostQuantity:true", plan[terminal..grouped]);
        Assert.Contains("plan.MemberIds.ToDictionary(id => id, _ => input), Guid.NewGuid(), group, requireInEstimate: true", plan[grouped..]);

        // Both editors now reach the same factory. Test the selected proof,
        // not an unrelated occurrence of the adapter anywhere in the UI.
        var common = Source("EstimateView.CostTabIdentity.cs");
        var factoryStart = common.IndexOf("private static SqlPurchasePriceKeyCommand CreateDirectScopedRootNumber(", StringComparison.Ordinal);
        var factoryEnd = common.IndexOf("private SqlWritePreparedCommand? PrepareConfirmedMixedNumber(", StringComparison.Ordinal);
        Assert.True(factoryStart >= 0 && factoryEnd > factoryStart);
        var factory = common[factoryStart..factoryEnd];
        Assert.Contains("Func<string,IDisposable?>? phase=timing is null?null:GridEditInteraction.MeasureEstimateRowInputPhase", factory);
        var direct = factory.IndexOf("directCostPrice?SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,cell,operation,session,input,phase:phase):", StringComparison.Ordinal);
        var ordinary = factory.IndexOf("SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,operation,session,input,requireInEstimate:true,", StringComparison.Ordinal);
        Assert.True(direct >= 0 && ordinary > direct);
        Assert.Contains("formulaCreationFromEstimateEditor:estimateFormula,protectCostTabQuantity:protectCostQuantity,phase:phase", factory[ordinary..]);
        var materials = Source("EstimateView.Materials.cs");
        Assert.Contains(": CreateDirectScopedRootNumber(nonce,rows[0],operation,_scopedSession,value,", materials);
        Assert.Contains("directCostPrice:!clearSalePrice && rows[0].Identity is {ParentId:null,ComponentNumeric:false} &&", materials);
        Assert.Contains("rows[0].Field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice)", materials);
    }

    [Fact]
    public void EmbeddedOwnedSummaryUsesExactNativeNumericOriginalsAndFullSelectors()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var gate = source.IndexOf("private bool ScopedSummaryInputReady", StringComparison.Ordinal);
        var allowed = source.IndexOf("private bool SummaryCellAllowed", StringComparison.Ordinal);
        Assert.True(gate >= 0 && allowed > gate);
        var eligibility = source[gate..allowed];
        Assert.Contains("SummarySnapshotReady", eligibility);
        Assert.Contains("ScopedEstimateReady(estimate)", eligibility);
        Assert.Contains("!_summaryProjection.IsPending && !_summarySearchProjection.IsPending", eligibility);
        Assert.Contains("_summaryDeferredRows is null", eligibility);
        Assert.Contains("originals.Numbers.TryGetValue((id, field)", eligibility);
        Assert.Contains("number.Identity.ProtocolEpoch == summary.ProtocolEpoch", eligibility);
        Assert.Contains("!_summaryMissingOn", eligibility);
        Assert.Contains("_summarySelectedSystems.Count == 0", eligibility);
        Assert.Contains("SummarySearch is {} search && !_summaryMissingOn", eligibility);
        Assert.Contains("string.IsNullOrWhiteSpace(search.Text)", eligibility);
        Assert.Contains("SqlCostGroupMode.System", eligibility);
        Assert.Contains("SqlCostGroupMode.Same", eligibility);
        Assert.Contains("SqlCostGroupMode.Supplier", eligibility);
        Assert.Contains("SummaryFullSameIds", eligibility);
        Assert.Contains("CostViewGroups.SummarySupplier.Members(plan.SummaryRows, groupSupplier).Select(r => r.Id)", eligibility);
        Assert.Contains("CostViewGroups.SummarySystem.Members(plan.SummaryRows, plan.SystemId).Select(r => r.Id)", eligibility);
        Assert.Contains("summaryRows.Where(row => keys.Contains(MaterialsMerge.IdentityKey(row.Name, row.Unit)))", eligibility);
        Assert.Contains("plan.MemberIds.Select(id => plan.Originals.Numbers[(id, plan.Field)])", eligibility);
        Assert.DoesNotContain("return ScopedSummaryUnfiltered &&", eligibility);
        Assert.Contains("CreateOwnedLogicalGroup", eligibility);
        Assert.Contains("CreateOwnedSummaryTransportCost", eligibility);
        Assert.Contains("original.TransportNote is not null", eligibility);
        Assert.Contains("ScopedArticleAvailable(original, article)", eligibility);
        Assert.Contains("ScopedSummaryHasNumber(id, \"work_cost\"", eligibility);
        var markupAdmission=Source("EstimateView.CostSummary.Markup.cs");
        var supplier=markupAdmission[markupAdmission.IndexOf("private async Task SubmitSupplierSummaryMarkupInputAsync(", StringComparison.Ordinal)..
            markupAdmission.IndexOf("private Task SubmitPreparedSummaryMarkupAsync(", StringComparison.Ordinal)];
        Assert.Contains("session == _scopedSession && selectionCurrent?.Invoke() != false &&",supplier);
        Assert.Contains("ScopedSummaryInlineAdmissionCurrent(edit)",supplier);
        Assert.Contains("!Current() || !IsScopedSummarySupplierMarkup(edit.Row, edit.Field)",supplier);
        Assert.Contains("edit.Data is null || edit.Selector.SupplierGroup is not { Length: > 0 }", supplier);
        Assert.Contains("var plan = SummaryRatePlan(edit)",supplier);
        Assert.Contains("await PrepareAndSubmitSummaryMarkupAsync(edit,input,percent,edit.RecoveryLabel,Current,",supplier);
        Assert.Contains("()=>PrepareScopedSummaryRateCommand(plan,input,session),()=>handedOff=true,plan",supplier);
        var rate = eligibility[eligibility.IndexOf("private static SqlWritePreparedCommand PrepareScopedSummaryRateCommand", StringComparison.Ordinal)..
            eligibility.IndexOf("private static SqlTotalsArticle? ScopedSummaryTransportArticle", StringComparison.Ordinal)];
        Assert.Contains("plan.MemberIds.Select(id => plan.Originals.Numbers[(id, plan.Field)])", rate);
        Assert.Contains("BuildSummarySupplierWorkMembers(plan.SummaryRows,plan.MemberIds,plan.Column,plan.Originals,supplier!)", rate);
        Assert.Contains("(plan.SingleSupplier is not null || supplierRate) && supplierMembers is null", rate);
        Assert.Contains("FromOwnedSummarySupplierWorkCost(rows, supplier!, supplierMembers)", rate);
        Assert.Contains("CreateOwnedLogicalMarkup(plan.Nonce,SummaryNativeMarkupPairs(plan.Originals,plan.MemberIds),",rate);
        Assert.Contains("operation,session,percent,Guid.NewGuid(),group", rate);
        var sharedMarkup = markupAdmission[markupAdmission.IndexOf("private async Task PrepareAndSubmitSummaryMarkupAsync(",StringComparison.Ordinal)..
            markupAdmission.IndexOf("private sealed record SummaryMarkupDisplayFrame(",StringComparison.Ordinal)];
        Assert.Contains("RunScopedPalettePreparationAsync",sharedMarkup);
        Assert.Contains("},current,prepared=>",sharedMarkup);
        Assert.Contains("SubmitPreparedSummaryMarkupAsync(prepared,ids,caption,input,current,edit.Row,",sharedMarkup);
        Assert.Contains("preparedDisplay:display,retireEntered:RetireEntered",sharedMarkup);
        foreach (var column in new[] { "qty", "m_ucost", "m_uprice", "w_ucost", "w_usell" })
            Assert.Contains(column, source[source.IndexOf("private static string? ScopedSummaryNumericField", StringComparison.Ordinal)..gate]);
        var commit = source.IndexOf("internal void SummaryGrid_CellEditEnding", allowed, StringComparison.Ordinal);
        var owned = source.IndexOf("if (_scopedReadNonce is not null)", commit, StringComparison.Ordinal);
        var legacy = source.IndexOf("_ = SummaryCommitAsync(column, ids, text, _summaryRevision);", commit, StringComparison.Ordinal);
        Assert.True(owned > commit && legacy > owned);
        Assert.Contains("if (!SummaryCellAllowed(row, column))", source[commit..owned]);
        Assert.Contains("PrepareScopedSummaryNumeric(row,column,text)", source[owned..legacy]);
        Assert.Contains("_ = IsScopedSummarySupplierMarkup(row, column)", source[owned..legacy]);
        Assert.Contains("? SubmitSupplierSummaryMarkupInputAsync(edit, text)",source[owned..legacy]);
        Assert.Contains(": SubmitFinancialSummaryMarkupInputAsync(edit, text)", source[owned..legacy]);
        Assert.Contains("PrepareScopedSummaryTransport(row, column, text)", source[owned..legacy]);
        Assert.Contains("SubmitScopedCellAsync(prepared, ids", source[owned..legacy]);
        Assert.Contains("return;", source[owned..legacy]);
        var readback = Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("pending?.Adapter is SqlPurchasePriceKeyCommand planning", readback);
        Assert.Contains("if (planning.HasMarkupCostDependency) field |= SqlPositionFeedFields.WorkCost;", readback);
        Assert.Contains("number.MatchesOwnedReadback(pending.Receipt, cells.Numbers)", readback);
        Assert.Contains("pending.Intent.Changes.Select(change => change.Target.Id)", readback);
        Assert.Contains("includeTransportNote: transportReadback", readback);
        Assert.Contains("change.After.Equals(articles.TransportNote)", readback);
        var markup = source[source.IndexOf("private bool ScopedSummaryMarkupReady", StringComparison.Ordinal)..
            source.IndexOf("private string? _summaryTransferredSystemsRevision", StringComparison.Ordinal)];
        // Bulk markup moved from the numeric group writer to the full native
        // financial graph. Preserve the exact selector, current visit and
        // admission proof, and verify the graph's before/after CAS itself.
        Assert.Contains("var selected=allRows ? null : capturedRows ?? GridSelectionScope.Rows(SummaryGrid);",markup);
        Assert.Contains("new HashSet<long>(ids).SetEquals(allRows ? SummaryRecs.Select(row => row.Id) : SummarySelectedIds(selected!))", markup);
        Assert.Contains("var planIds = ids.ToArray()", markup);
        Assert.Contains("SummaryMarkupSelectionCurrent(selection, selectedIds)",markup);
        Assert.Contains("current.SequenceEqual<object>(expected, ReferenceEqualityComparer.Instance)",source);
        Assert.Contains("ids.SetEquals(SummarySelectedIds(current))",source);
        Assert.Contains("SqlFinancialGraphCommand.CreateSummaryMarkup(financial!.Original, planIds, percent,", markup);
        Assert.Contains("var pairs=SummaryNativeMarkupPairs(native,planIds);",markup);
        Assert.Contains("CreateOwnedLogicalMarkup(nonce,pairs,Guid.NewGuid(),session,percent,Guid.NewGuid(),group)",markup);
        Assert.Contains("ReferenceEquals(financial, _scopedSummaryFinancial) && ReferenceEquals(originals, _scopedSummaryNumbers)", markup);
        Assert.Contains("ReferenceEquals(cursor, _scopedSummaryCursor)", markup);
        Assert.Contains("nonce == _scopedReadNonce && visit == _summaryFeedVisit && load == _summaryLoadVersion && mode == _summaryMode", markup);
        Assert.Contains("var owner = _scopedCursor;", markup);
        Assert.Contains("var session = _scopedSession;", markup);
        Assert.Contains("ReferenceEquals(estimate, _estimate) && _estimate is { Locked: false }", markup);
        Assert.Contains("contractId == _contractId && connection == _sqlConnectionString && session == _scopedSession", markup);
        Assert.Contains("ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(owner, _scopedSummaryOwner)", markup);
        Assert.Contains("ReferenceEquals(data, _costSummaryData)", markup);
        Assert.Contains("bool Ready() => !_scopedWritePending && ScopedSummaryInputReady(estimate) && OwnerCurrent()", markup);
        Assert.Contains("await SubmitPreparedSummaryMarkupAsync(prepared, planIds, caption, input, OwnerCurrent,", markup);
        Assert.Contains("await ApplyScopedSummaryMarkupAsync(ids, allRows)", markup);
        Assert.Contains("SummaryNativeMarkupPairs(",markupAdmission);
        Assert.Contains("(originals.Numbers[(id,\"work_sell\")],originals.Numbers[(id,\"work_cost\")])).ToArray()",markupAdmission);
        Assert.Contains("edit.Selector.Name, edit.Selector.Unit, edit.Selector.SupplierGroup, edit.SingleWorkSupplier, edit.MemberIds, data.Rows, originals,",source);
        Assert.Contains("SubmitScopedCellAsync(prepared, ids, caption, \"markup\", input, ownerBeforeAdmission: current", markupAdmission);
        var graph=Source("Db/SqlFinancialGraphCommand.cs", "GmcSmeta.Core");
        Assert.Contains("WorkPriceBatchPolicy.ValidateSelection(o.Identity.ContractId,selected,0m)", graph);
        Assert.Contains("Own(o,id)", graph);
        Assert.Contains("witnesses:selected.Select(id=>", graph);
        Assert.Contains("ReadCurrentIdentity(conn,tx)!=original.Identity", graph);
        Assert.Contains("!SqlLinkedFinancialGraph.Same(original.Graph,SqlLinkedFinancialGraph.Read(conn,tx,original.Identity.ContractId))", graph);
        Assert.Contains("!SqlLinkedFinancialGraph.Same(expected,SqlLinkedFinancialGraph.Read(conn,tx,original.Identity.ContractId))", graph);
    }

    [Fact]
    public void SummaryMarkupModalPassesExactOwnedSelectionFenceIntoTheFinalFifoHandoff()
    {
        var source=Source("EstimateView.CostSummary.cs");
        var modal=source[source.IndexOf("private async Task ApplyScopedSummaryMarkupAsync(",StringComparison.Ordinal)..
            source.IndexOf("private async Task SummaryMarkupAsync(",StringComparison.Ordinal)];
        Assert.Contains("SubmitPreparedSummaryMarkupAsync(prepared, planIds, caption, input, OwnerCurrent,",modal);
        var owner=modal[modal.IndexOf("bool OwnerCurrent()",StringComparison.Ordinal)..
            modal.IndexOf("bool Ready()",StringComparison.Ordinal)];
        Assert.DoesNotContain("ScopedSummaryInputReady",owner);
        Assert.Contains("ReferenceEquals(data, _costSummaryData)",owner);
        Assert.Contains("ReferenceEquals(owner, _scopedSummaryOwner)",owner);
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved)",owner);
        Assert.Contains("currentObserved.Version == observed.Version && currentObserved.IsCompletedContinuationOf(observed)",owner);
        Assert.Contains("!HasGridEdit(SummaryGrid) && filter == _summaryTransportFilterVersion",owner);
        Assert.Contains("ReferenceEquals(items, SummaryGrid.ItemsSource)",owner);
        Assert.Contains("SummaryPanel.IsVisible",owner);
        Assert.Contains("!_summarySearchProjection.IsPending",owner);
        Assert.Contains("allRows ||",owner);
        Assert.Contains("SummaryMarkupSelectionCurrent(selection, selectedIds)",owner);
        Assert.Contains("current.SequenceEqual<object>(expected, ReferenceEqualityComparer.Instance)",source);
        Assert.Contains("ids.SetEquals(SummarySelectedIds(current))",source);
        var plan=modal.IndexOf("var planIds = ids.ToArray()",StringComparison.Ordinal);
        var dialog=modal.IndexOf("dialog.ShowDialog()",StringComparison.Ordinal);
        var prepareNative=modal.IndexOf("CreateOwnedLogicalMarkup(nonce,pairs,Guid.NewGuid(),session,percent,Guid.NewGuid(),group)",StringComparison.Ordinal);
        var prepare=modal.IndexOf("CreateSummaryMarkup(financial!.Original, planIds",StringComparison.Ordinal);
        Assert.Contains("prepared = await Task.Run",modal);
        Assert.True(prepareNative>dialog && prepare>prepareNative);
        var recheck=modal.LastIndexOf("if (!Ready())",StringComparison.Ordinal);
        var dispatch=modal.IndexOf("SubmitPreparedSummaryMarkupAsync(prepared, planIds",StringComparison.Ordinal);
        Assert.True(plan>=0 && dialog>plan && prepare>dialog && recheck>prepare && dispatch>recheck);
    }

    [Fact]
    public void SummaryGroupedClientPriceUsesOwnedJournalBeforeTerminalEvidence()
    {
        var executor=Source("Db/SqlWriteExecutor.cs", "GmcSmeta.Core");
        var arm=executor.IndexOf("SqlPurchasePriceKeyCommand { RequiresOwnedSummarySaleJournalProof: true }",StringComparison.Ordinal);
        var record=executor.IndexOf(".ApplyAndRecordOwnedPurchaseGroup(conn, tx, intent)",StringComparison.Ordinal);
        Assert.True(arm>=0 && record>arm);
        var command=Source("Db/SqlPurchasePriceKeyCommand.cs", "GmcSmeta.Core");
        var classifier=command[command.IndexOf("internal bool RequiresOwnedSummarySaleJournalProof",StringComparison.Ordinal)..
            command.IndexOf("internal bool IsIndependentSummaryWorkGroup",StringComparison.Ordinal)];
        Assert.Contains("FixtureNonce is not null &&",classifier);
        Assert.Contains("RequiresInEstimate && Intent.AtomicGroupId is not null &&",classifier);
        Assert.Contains("displayGroup?.SupportsOwnedSummaryNumericPrice(Field)==true",classifier);
        var selector = Source("Db/SqlCostGroupOriginal.cs", "GmcSmeta.Core");
        var numericSupport = selector[selector.IndexOf("internal bool SupportsOwnedSummaryNumericPrice(",StringComparison.Ordinal)..
            selector.IndexOf("private readonly HashSet<string>? estimateColorKeys;",StringComparison.Ordinal)];
        Assert.Contains("=> IsOwnedSummary &&",numericSupport);
        Assert.Contains("field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell)",numericSupport);
        Assert.Contains("Mode is SqlCostGroupMode.Same or SqlCostGroupMode.System || IsOwnedMaterialSupplierSame &&",numericSupport);
        Assert.Contains("field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice)",numericSupport);
        Assert.Contains("displayGroup?.RequireCurrent(connection, transaction);",command);
        var sql=Source("Db/SqlPurchasePriceWriteSql.cs", "GmcSmeta.Core");
        var physical=sql.IndexOf("SELECT id,bp,bf FROM @actual ORDER BY id;",StringComparison.Ordinal);
        var check=sql.IndexOf("witness.Matches(reader, 2, edit.Formulas.Expected)",StringComparison.Ordinal);
        var journal=sql.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)",StringComparison.Ordinal);
        var terminal=sql.IndexOf("replay + finalRead + terminalGroup!.BindCurrent(cmd)",StringComparison.Ordinal);
        Assert.True(physical>=0 && check>physical && journal>check && terminal>journal);
        Assert.Contains("PlainOwnedRootReceiptEligibility",sql);
        Assert.Contains("var summarySaleGroup = terminalGroup?.SupportsOwnedSummaryNumericPrice(field)==true;",sql);
        Assert.Contains("terminalGroup?.IsOwnedMaterialSupplierSame==true && (!independentMaterialPriceGroup ||",sql);
        Assert.Contains("!intent.Expectations.Contains(terminalGroup.Evidence)",sql);
        var markupStart=sql.IndexOf("var independentSummaryMarkup = markup && recordTerminalGroup && logicalKey &&",StringComparison.Ordinal);
        var guardStart=sql.IndexOf("if (summarySaleGroup && (!recordTerminalGroup || !logicalKey || markup && !independentSummaryMarkup || intent.AtomicGroupId is null ||",StringComparison.Ordinal);
        Assert.True(markupStart>=0 && guardStart>markupStart);
        var markupGuard=sql[markupStart..guardStart];
        Assert.Contains("intent.Kind==SqlPurchasePriceKeyCommand.FixtureKind && intent.AtomicGroupId is not null",markupGuard);
        Assert.Contains("edits.All(e=>e.Original.Identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false})",markupGuard);
        Assert.Contains("terminalGroup is null || terminalGroup.PositionIds.SequenceEqual(edits.Select(e=>e.Original.PositionId))",markupGuard);
        var guardEnd=sql.IndexOf("if (materialsSaleGroup",StringComparison.Ordinal);
        Assert.True(guardStart>=0 && guardEnd>guardStart);
        var guard=sql[guardStart..guardEnd];
        Assert.Contains("edits.Any(e => e.Original.Identity is not { Schema32Fixture: true, ParentId: null, ComponentNumeric: false })",guard);
        Assert.Contains("!terminalGroup!.PositionIds.SequenceEqual(edits.Select(e => e.Original.PositionId))",guard);
        Assert.Contains("throw new ArgumentException",guard);

        // Always run the terminal batch for owned groups, including no-op
        // changes, and attach the complete selector AFTER writing the journal.
        var inputStart=sql.IndexOf("var terminalInput = recordTerminalGroup &&",StringComparison.Ordinal);
        var inputEnd=sql.IndexOf("if (changedCount > 0)",inputStart,StringComparison.Ordinal);
        Assert.True(inputStart>=0 && inputEnd>inputStart);
        Assert.Contains("|| materialsSaleGroup || summarySaleGroup || summaryWorkDirect || independentSummaryMarkup || clipboardPrice || materialPlan is not null ||",sql[inputStart..inputEnd]);
        var membershipStart=sql.IndexOf("var verifyTerminalGroup =",StringComparison.Ordinal);
        var membershipEnd=sql.IndexOf("var finalRead =",StringComparison.Ordinal);
        Assert.True(membershipStart>=0 && membershipEnd>membershipStart);
        Assert.Contains("verifyUnchangedMaterialsPurchase || materialsSaleGroup || summarySaleGroup || summaryWorkDirect || independentSummaryMarkup;",sql[membershipStart..membershipEnd]);
        var terminalDecode=sql.IndexOf("Actual(reader, verifyGroup: true)",terminal,StringComparison.Ordinal);
        var actualScope=sql.IndexOf("if (verifyGroup)",terminalDecode,StringComparison.Ordinal);
        var members=sql.IndexOf("terminalGroup!.ReadCurrentResult(reader);",actualScope,StringComparison.Ordinal);
        Assert.True(terminalDecode>terminal && actualScope>terminalDecode && members>actualScope);
        Assert.Contains("!witness.Matches(reader, 2, afterPrice)",sql[terminalDecode..actualScope]);
        Assert.Contains("!witness.Matches(reader, 4, afterMap)",sql[terminalDecode..actualScope]);
        Assert.Contains("if (!reader.NextResult()) throw new InvalidDataException",sql[actualScope..members]);
    }

    [Fact]
    public void ProcurementBackedSupplierWorkScalarsKeepExactMembersAcrossCaptureWriteAndReadback()
    {
        var feed = Source("EstimateView.ScopedSummaryFeed.cs");
        var selection=Source("Db/SqlServerCostSummary.Read.cs","GmcSmeta.Core");
        Assert.Contains("SummarySupplierWorkTargets(summary,suppliers,contract,locked,enabledKinds)",feed);
        Assert.Contains("summary.Rows.Where(row => !string.IsNullOrEmpty(row.Supplier))",selection);
        Assert.Contains("group.All(row => !row.Kids && suppliers.TryGetValue(row.Id, out var witness)",selection);
        Assert.Contains("witness.NativeInvoiceFact.HasValue == row.Fact",selection);
        Assert.Contains("ReadSummarySupplierWork(conn, tx,", feed);
        var ui = Source("EstimateView.CostSummary.cs");
        Assert.Contains("var supplier = plan.Mode == \"sup\" && plan.Kind == \"system\" ? plan.GroupSupplier : plan.SingleSupplier", ui);
        Assert.Contains("BuildSummarySupplierWorkMembers(plan.SummaryRows,plan.MemberIds,plan.Column,plan.Originals,supplier!)", ui);
        var scope=ui[ui.IndexOf("private static IReadOnlyDictionary<long, SqlCostGroupOriginal.SummarySupplierMember>? BuildSummarySupplierWorkMembers(",StringComparison.Ordinal)..
            ui.IndexOf("private static bool IsScopedSummarySupplierRateHeader(",StringComparison.Ordinal)];
        Assert.Contains("!entry.ProcurementIdentityKnown",scope);
        Assert.Contains("(supplier.Length==0 ? native.SupplierId is not null : entry.NativeProcurementId is not >0 || native.SupplierId is not >0)",scope);
        Assert.Contains("entry.NativeCostValues is not {SupplierKnown:true} native",scope);
        Assert.Contains("!native.MatchesBefore(field,number.Value)",scope);
        Assert.Contains("!full.TryAdd(entry.Id,new(entry.NativeProcurementId,native.SupplierId))",scope);
        Assert.Contains("number.Identity.ProtocolEpoch!=first.Identity.ProtocolEpoch || number.Identity.NumericOwner!=first.Identity.NumericOwner",scope);
        Assert.Contains("!SqlPlainPositionRead.SameIdentity(number.Identity,cost.Identity)",scope);
        Assert.Contains("FromOwnedSummarySupplierWorkCost(rows, supplier!, supplierMembers)", ui);
        Assert.Contains("memberIds.All(full.ContainsKey)", ui);
        Assert.Contains("full.Values.Select(member=>member.SupplierId).Distinct().Count()==1", scope);
        Assert.Contains("full.Values.Where(member=>member.ProcurementId.HasValue).GroupBy(member=>member.ProcurementId).All(g=>g.Count()==1)",scope);
        Assert.Contains("var supplierRate= supplier is not null && plan.Column is (\"w_ucost\" or \"w_usell\" or \"markup\")",ui);
        Assert.Contains("(plan.SingleSupplier is not null || supplierRate) && supplierMembers is null", ui);
        Assert.Contains("supplierMembers is null)", ui);
        Assert.Contains("string.Equals(edit.SingleWorkSupplier, SingleSummaryWorkSupplier(edit.Row, edit.Field)", ui);
        var proof = Source("Db/SqlCostGroupOriginal.cs", "GmcSmeta.Core");
        // Independent planning SMR does not own material invoice values.
        // The supplier selector still fences every exact physical member.
        var evidence=proof[proof.IndexOf("summary_supplier_work_members_v3:",StringComparison.Ordinal)..
            proof.IndexOf(": colorKeys is not null",StringComparison.Ordinal)];
        Assert.Contains("foreach (var id in ids) writer.Write(id);",evidence);
        Assert.Contains("supplierMembers.OrderBy(pair => pair.Key)",evidence);
        Assert.Contains("writer.Write(position);",evidence);
        Assert.Contains("writer.Write(member.ProcurementId!.Value);",evidence);
        Assert.Contains("writer.Write(member.ProcurementId.HasValue);",evidence);
        Assert.Contains("writer.Write(member.SupplierId!.Value);",evidence);
        Assert.Contains("writer.Write(member.SupplierId.HasValue);",evidence);
        Assert.DoesNotContain("member.Source",evidence);
        Assert.DoesNotContain("member.InvoiceFact",evidence);
        Assert.Contains("long? NativeId(int ordinal)=>reader.IsDBNull(ordinal)?null:SqlInteger.ReadInt64(reader,ordinal)",proof);
        Assert.Contains("NativeId(6) != member.ProcurementId || NativeId(7) != member.SupplierId", proof);
        var terminal=proof[proof.IndexOf("internal Guid ReadCurrentResult(",StringComparison.Ordinal)..];
        Assert.Contains("!summarySupplierMembers.TryGetValue(id, out var member)",terminal);
        Assert.Contains("expectedIds[index++] != id",terminal);
        Assert.Contains("index != expectedIds.Count || epoch is null || reader.NextResult()",terminal);
        Assert.DoesNotContain("member.Source",terminal);
        Assert.DoesNotContain("member.InvoiceFact",terminal);
        var writer = Source("Db/SqlPurchasePriceKeyCommand.cs", "GmcSmeta.Core");
        Assert.Contains("displayGroup?.SummarySupplierScopes()", writer);
        Assert.Contains("IsOwnedSummarySupplierWorkCost || IsIndependentSummaryWork ? ReadCurrentSummaryWork", writer);
        Assert.Contains("displayGroup?.RequireCurrent(conn, tx);",writer);
        Assert.Contains("ReadCurrentSummaryWork(conn, tx, token, readback: true)",writer);
        Assert.Contains("if(!MatchesOwnedReadback(receipt,cells))return false;",writer);
        Assert.Contains("|| IsOwnedSummarySupplierWorkCost ? displayGroup", writer);
        Assert.Contains("ApplyAndRecordOwnedSummarySupplier(conn, tx, intent)", Source("Db/SqlWriteExecutor.cs", "GmcSmeta.Core"));
        var sql = Source("Db/SqlPurchasePriceWriteSql.cs", "GmcSmeta.Core");
        Assert.Contains("changedCount > 0 || verifyUnchangedSummary", sql);
        var journal = sql.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal >= 0 && sql.IndexOf("finalRead + terminalGroup!.BindCurrent(cmd)", StringComparison.Ordinal) > journal);
        Assert.Contains("MatchesSummarySupplierWorkCostReadback", Source("EstimateView.ScopedDiscount.cs"));
    }

    [Fact]
    public void MountedSupplierMarkupSharesScalarProofOnlyInInlineSupplierGroup()
    {
        var feed = Source("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("SqlServerCostSummary.AppendSupplierWorkNumbers(stagedNumbers,native,contract,cursor.ProtocolEpoch,token)", feed);
        var append=Source("Db/SqlServerCostSummary.Read.cs", "GmcSmeta.Core");
        Assert.Contains("var key = (row.PositionId, SqlPositionNumericPolicy.Column(row.Field))", append);
        Assert.Contains("row.ProtocolEpoch != epoch", append);
        Assert.Contains("staged.ContainsKey(key) || !additions.TryAdd(key,SqlScopedNumericCell.From(row))", append);
        var ui = Source("EstimateView.CostSummary.cs");
        Assert.Contains("column is not (\"w_ucost\" or \"w_usell\" or \"markup\")", ui);
        Assert.Contains("ScopedSummaryNumericField(column) is not {} field", ui);
        Assert.Contains("!originals.Numbers.TryGetValue((entry.Id,field),out var number)", ui);
        Assert.Contains("!originals.Numbers.TryGetValue((entry.Id,\"work_cost\"),out var cost)", ui);
        Assert.Contains("!SqlPlainPositionRead.SameIdentity(number.Identity,cost.Identity) || !native.MatchesBefore(\"work_cost\",cost.Value)", ui);
        Assert.Contains("row.MemberIds.Any(id => suppliers.TryGetValue(id, out var witness) && !witness.IsProcurementAbsent)", ui);
        Assert.Contains("!estimate.Locked && ScopedSummarySupplierWorkMembers(row, column, originals) is not null", ui);
        var read = Source("Db/SqlPlainPositionRead.cs", "GmcSmeta.Core");
        Assert.Contains("field is null ? SupplierWorkPair(identity,Native(6),Native(11))", read);
        Assert.Contains("new(identity,cost,SqlWriteValue.From(null),SqlPositionNumericField.WorkCost)", read);
        Assert.Contains("new(identity,sell,SqlWriteValue.From(null),SqlPositionNumericField.WorkSell)", read);
        Assert.Contains("reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal)", read);
        var proof = Source("Db/SqlCostGroupOriginal.cs", "GmcSmeta.Core");
        Assert.Contains("row.Field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell)", proof);
        var writer = Source("Db/SqlPurchasePriceKeyCommand.cs", "GmcSmeta.Core");
        Assert.Contains("readback && markup ? null : Field", writer);
        Assert.Contains("includeMarkupCost: markup && !readback", writer);
        Assert.Contains("row => (row.PositionId, SqlPositionNumericPolicy.Column(row.Field))", writer);
        Assert.Contains("includeMarkupCost ? Native(11) : null", read);
        Assert.Contains("original.MarkupCost!.Equals(cost.Value)", writer);
        var sql = Source("Db/SqlPurchasePriceWriteSql.cs", "GmcSmeta.Core");
        Assert.Contains("field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) && terminalGroup?", sql);
    }

    [Fact]
    public void EmbeddedMarkupDoesNotTreatIneligibleSelectionAsAllRows()
    {
        var source = Source("EstimateView.CostSummary.cs");
        Assert.Contains("SummaryCommandPolicy.ExactPositionSelection", source);
        Assert.Contains("item is SummaryRow { IsTransport: false } row", source);
        Assert.Contains("ids.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions", source);
        Assert.Contains("ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Count", source);
        Assert.Contains("var selected=allRows ? null : capturedRows ?? GridSelectionScope.Rows(SummaryGrid);",source);
        Assert.Contains("SetEquals(allRows ? SummaryRecs.Select(row => row.Id) : SummarySelectedIds(selected!))", source);
        Assert.Contains("SummaryMarkupAsync(ids, allRows: false)", source);
    }

    [Fact]
    public void EmbeddedMarkupRechecksSelectionAndOwnerBeforeWrite()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var start=source.IndexOf("private async Task ApplyScopedSummaryMarkupAsync",StringComparison.Ordinal);
        var end=source.IndexOf("private async Task SummaryMarkupAsync",start,StringComparison.Ordinal);
        Assert.True(start>=0 && end>start);
        var body=source[start..end];
        Assert.Contains("ReferenceEquals(estimate, _estimate) && _estimate is { Locked: false }",body);
        Assert.Contains("session == _scopedSession",body);
        Assert.Contains("ReferenceEquals(owner, _scopedCursor)",body);
        Assert.Contains("ReferenceEquals(cursor, _scopedSummaryCursor)",body);
        Assert.Contains("SummaryMarkupSelectionCurrent(selection, selectedIds)",body);
        var modal=body.IndexOf("if (dialog.ShowDialog() != true) return;",StringComparison.Ordinal);
        var worker=body.IndexOf("await Task.Run",modal,StringComparison.Ordinal);
        var submit=body.IndexOf("await SubmitPreparedSummaryMarkupAsync",worker,StringComparison.Ordinal);
        Assert.True(modal>=0&&worker>modal&&submit>worker);
        Assert.Contains("if (!Ready())",body[modal..worker]);
        Assert.Contains("if (!Ready())",body[worker..submit]);
        Assert.Contains("input, OwnerCurrent",body[submit..]);
    }

    [Fact]
    public void ExportCapturesDisplayedValuesBeforeModal()
    {
        var source=Source("EstimateView.SummaryExcel.cs");
        var snapshot=source.IndexOf("SummaryRow[] snapshot = calculation ? [] : rows.Select",StringComparison.Ordinal);
        var save=source.IndexOf("await ContractDocumentSave.XlsxAsync",StringComparison.Ordinal);
        Assert.True(snapshot>=0&&save>snapshot);
        Assert.Contains("MemberIds = row.MemberIds.ToArray()",source[snapshot..save]);
        Assert.Contains("ReferenceEquals(rows, SummaryGrid?.ItemsSource)",source[..snapshot]);
        Assert.Contains("SummaryDisplayedExcel.Create(snapshot, token)",source[save..]);
        Assert.Contains("isCurrent: nonce is null ? null : CurrentExport",source[save..]);
        Assert.Contains("requireFresh: nonce is null ? null : RequireFresh",source[save..]);
        Assert.DoesNotContain("SummaryGrid.Items",source[save..]);
    }

    [Fact]
    public void ScopedSummarySystemTransferPreparesAQuietDetachedCommandButRechecksTheCapturedOwnerAtFifo()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var start = source.IndexOf("private async Task ApplyScopedSummaryTransferAsync()", StringComparison.Ordinal);
        var end = source.IndexOf("internal async void SummaryTransferSmr_Click", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var body = source[start..end];
        var confirm = body.IndexOf("SummaryTransferConfirmDialog.Confirm(", StringComparison.Ordinal);
        var pending = body.IndexOf("_scopedWritePending = true;", StringComparison.Ordinal);
        var prepare = body.IndexOf("await Task.Run(() =>", StringComparison.Ordinal);
        var release = body.IndexOf("_scopedWritePending = false;", StringComparison.Ordinal);
        var submit = body.IndexOf("await SubmitScopedEstimateAsync(", StringComparison.Ordinal);
        Assert.True(confirm >= 0 && pending > confirm && prepare > pending && release > prepare && submit > release);
        Assert.Contains("ownerBeforeAdmission: OwnerCurrent", body[submit..]);
        Assert.Contains("ReferenceEquals(estimateOwner, _scopedCursor)", body);
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved)", body);
        var worker = body[prepare..release];
        Assert.Contains("SqlSystemSmrTransferCommand.CreateOwnedSchema32(nonce, original", worker);
        Assert.Contains("SqlWriteExecutor.Prepare(command.Intent, command)", worker);
        Assert.DoesNotContain("_scopedSession", worker);
        Assert.DoesNotContain("SetStatus(", worker);
        Assert.DoesNotContain("Подготовка переноса СМР", body);
        Assert.DoesNotContain("Сохранение…", body);
    }

    [Fact]
    public void EmbeddedSummaryUsesStyledConfirmationAndExplainsStaleOrBlockedCommands()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var start = source.IndexOf("internal async void SummaryTransferSmr_Click", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("/// <summary>Диалог наценки", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var transfer = source[start..end];
        Assert.Contains("SummaryTransferConfirmDialog.Confirm", transfer);
        Assert.Contains("if (_scopedReadNonce is null && !SummaryPilotWritable())", transfer);
        Assert.Contains("if (!SummaryWriteReady || _summaryCellWorkerActive)", transfer);
        Assert.Contains("if (!SummarySnapshotReady || _summaryCellWorkerActive ||", transfer);
        Assert.Contains("Данные сводной изменились во время подтверждения", transfer);
        Assert.DoesNotContain("MessageBox.Show", transfer);
        Assert.Contains("await ApplyScopedSummaryTransferAsync();", transfer);
        var scoped = source[source.IndexOf("private async Task ApplyScopedSummaryTransferAsync()", StringComparison.Ordinal)..start];
        Assert.Contains("ReferenceEquals(original, _scopedSummaryTransfer)", scoped);
        Assert.Contains("ReferenceEquals(cursor, _scopedSummaryCursor)", scoped);
        Assert.Contains("SummaryTransferConfirmDialog.Confirm", scoped);
        Assert.Contains("SqlSystemSmrTransferCommand.CreateOwnedSchema32", scoped);
        Assert.Contains("SubmitScopedEstimateAsync", scoped);
        var readback = Source("EstimateView.ScopedStructure.cs");
        Assert.Contains("pending.Adapter is SqlSystemSmrTransferCommand", readback);
        Assert.Contains("current.Identity.SmrMode", readback);
        // Direct system amount uses the same admitted adapter and readback
        // but owns a single system, not the aggregate transfer or its mode.
        Assert.Contains("directSystemId: smr.DirectSystemId", readback);
        Assert.Contains("if (!smr.MatchesReadbackScope(current)) return null;", readback);
        Assert.DoesNotContain("smr.DirectSystemId is not null && !smr.MatchesReadbackScope(current)", readback);
        Assert.Contains("if (smr.DirectSystemId is null)", readback);
        var directStart = readback.IndexOf("private async Task EditScopedSystemAmountAsync", StringComparison.Ordinal);
        var directEnd = readback.IndexOf("private async Task RenameScopedSectionAsync", directStart, StringComparison.Ordinal);
        Assert.True(directStart >= 0 && directEnd > directStart);
        var direct = readback[directStart..directEnd];
        var capture = direct.IndexOf("SqlSystemSmrTransferOriginal.Read", StringComparison.Ordinal);
        var prompt = direct.IndexOf("prompt.ShowDialog()", StringComparison.Ordinal);
        var submit = direct.IndexOf("SqlSystemSmrTransferCommand.CreateOwnedDirect", StringComparison.Ordinal);
        Assert.True(capture >= 0 && prompt > capture && submit > prompt);
        Assert.Contains("!captured.Cursor.IsCompletedContinuationOf(context.Cursor)", direct);
        Assert.Contains("entry.DirectParent != context.Row.Source.ParentSystemId", direct);
        Assert.Contains("!ScopedSystemAmountReady(context)", direct[prompt..submit]);
        var retainedInput = direct.IndexOf("input = prompt.Value.Trim()", StringComparison.Ordinal);
        var revalidate = direct.IndexOf("!ScopedSystemAmountReady(context)", prompt, StringComparison.Ordinal);
        Assert.True(retainedInput > prompt && revalidate > retainedInput && submit > revalidate);
        Assert.Contains("_cellRecovery.BeginContract(context.Snapshot.ContractId", direct);
        Assert.Contains("context.Row.Source.SystemId", direct);
        Assert.Contains("ScheduleCellRecoveryReport()", direct);
        Assert.Contains("SubmitScopedEstimateAsync", direct);
        Assert.Contains("finally { _scopedSystemAmountPromptBusy = false; }", direct);
        Assert.Contains("writeGuard: ScopedSystemSmrReady", Source("EstimateView.TemporaryView.cs"));
        var history = Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("transfer.CreateInverse(_scopedSession, previous.Result, operation)", history);
        var nativeRead = Source("Db/SqlSystemSmrTransfer.cs", "GmcSmeta.Core");
        Assert.Contains("if (directSystemId is not null && tx.IsolationLevel == IsolationLevel.ReadCommitted)\n            includeTransportNote = true;", nativeRead.Replace("\r\n", "\n"));
        Assert.Contains("ReadCurrentResult(reader, contractId, token, schema32Fixture,\n                includeTransportNote, stageGroup: schema32Fixture)", nativeRead.Replace("\r\n", "\n"));
        Assert.Contains("identity.LegalOwner is not { } owner", nativeRead);
        Assert.Contains("!SqlSystemSmrTransferOriginal.SupportsDirectOwner(owner)", nativeRead);
        Assert.Contains("owner.StageOf is null && identity.StageGroupAllocated", nativeRead);
        Assert.Contains("var captureLegalCollateral = legalDirect && tx.IsolationLevel == IsolationLevel.ReadCommitted", nativeRead);
        Assert.Contains("(captureLegalCollateral ? LegalFinancialSql : \"\")", nativeRead);
        var writer = Source("Db/SqlSystemSmrTransferCommand.cs", "GmcSmeta.Core");
        var directWrite = writer[writer.IndexOf("private SqlWriteReceipt ApplyDirect", StringComparison.Ordinal)..];
        var audit = directWrite.IndexOf("SqlSmrModeCommand.ApplyModeAndAudit", StringComparison.Ordinal);
        var finalRead = directWrite.IndexOf("var final = SqlSystemSmrTransferOriginal.Read", StringComparison.Ordinal);
        var noteProof = directWrite.IndexOf("!noteBefore.Equals(final.Identity.TransportNote)", StringComparison.Ordinal);
        var receipt = directWrite.IndexOf("return receipt;", StringComparison.Ordinal);
        var journal = directWrite.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        Assert.True(audit >= 0 && journal > audit && finalRead > journal && noteProof > finalRead && receipt > noteProof);
        Assert.Contains("if (unchanged && !recordReceipt)", directWrite);
        var executor = Source("Db/SqlWriteExecutor.cs", "GmcSmeta.Core");
        var terminal = executor.IndexOf("directSystem.ApplyAndRecordDirect(conn, tx, intent)", StringComparison.Ordinal);
        var generic = executor.IndexOf("receipt = adapter.Apply(conn, tx, intent)", StringComparison.Ordinal);
        Assert.True(terminal >= 0 && generic > terminal);
        var directBranch=executor.IndexOf("if (adapter is SqlSystemSmrTransferCommand { DirectSystemId: not null } directSystem)",StringComparison.Ordinal);
        Assert.True(directBranch>=0 && terminal>directBranch);
        Assert.Contains("return (SqlWriteJournalResult.Recorded(directSystem.ApplyAndRecordDirect(conn, tx, intent)), false);",executor[directBranch..generic]);
        Assert.Contains("current.Identity.TransportNote is not { } noteBefore", directWrite);
        Assert.Contains("sy.parent_id,c.discount_percent", nativeRead);
        Assert.Contains("ReadValue(reader, 4)", nativeRead);
        Assert.Contains("entry.DirectDiscount is not { } discountBefore", directWrite);
        var discountProof = directWrite.IndexOf("!discountBefore.Equals(final.Entries.Single().DirectDiscount)", StringComparison.Ordinal);
        Assert.True(discountProof > finalRead && receipt > discountProof);
        var sourceProof = writer[writer.IndexOf("internal bool SameSource", StringComparison.Ordinal)..
            writer.IndexOf("public sealed class SqlSystemSmrTransferCommand", StringComparison.Ordinal)];
        Assert.DoesNotContain("DirectDiscount", sourceProof);
        Assert.Contains("sy.[order],sy.heading,sy.source_num", nativeRead);
        Assert.Contains("new SystemMetadata(reader.IsDBNull(5) ? null : SqlInteger.ReadInt64(reader, 5)", nativeRead);
        Assert.Contains("reader.IsDBNull(6) ? null : reader.GetString(6)", nativeRead);
        Assert.Contains("reader.IsDBNull(7) ? null : reader.GetString(7)", nativeRead);
        Assert.Contains("FROM dbo.systems sy WITH (UPDLOCK,HOLDLOCK) JOIN", nativeRead);
        Assert.Contains("if (directSystemId is not null && tx.IsolationLevel == IsolationLevel.ReadCommitted)\n            amountsSql = amountsSql.Replace", nativeRead.Replace("\r\n", "\n"));
        Assert.Contains("entry.DirectSystemMetadata is not { } metadataBefore", directWrite);
        var metadataProof = directWrite.IndexOf("!metadataBefore.Equals(final.Entries.Single().DirectSystemMetadata)", StringComparison.Ordinal);
        Assert.True(metadataProof > finalRead && receipt > metadataProof);
        Assert.DoesNotContain("DirectSystemMetadata", sourceProof);
    }

    [Fact]
    public void TransferDialogUsesApplicationTypographyAndSafeCancelDefault()
    {
        var source = Source("SummaryTransferConfirmDialog.cs");
        Assert.Contains("DynamicFormLayout.Apply(this)", source);
        Assert.Contains("UiFontFamily", source);
        Assert.Contains("PythonToolbarButton", source);
        Assert.Contains("PythonToolbarPrimary", source);
        Assert.Contains("IsCancel = true, IsDefault = true", source);
        Assert.Contains("IsDefault = false", source);
    }

    [Fact]
    public void ConfirmedSummaryWorkUsesOnlyActualReceiptAndNativeSelectedReadback()
    {
        var src=Source("EstimateView.ScopedSummaryAckReadback.cs");
        var proof=src.Split("private static AddressedCostReadback? PrepareConfirmedSummaryWorkRead(")[1].Split("// WPF's row transaction")[0];
        foreach(var fragment in new[]{"page.ProvesCellWrites(source.Parent.Cursor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true)",
            "SqlServerCostSummary.ReadFinancialRootRows","SqlServerCostSummary.TryPatchPlanningRows",
            "updatedNumbers[(id,column)]=now","RetainSummaryTransfer(old,projected,owner,kinds,changes.Values,token)","SqlServerCostSummary.MatchesNativeSummaryWork(row,delta,before:true,allowWorkNamed:supplierGroupRows.Contains(id))",
            "SqlServerCostSummary.MatchesNativeSummaryWork(row,delta,before:false,allowWorkNamed:supplierGroupRows.Contains(row.Id))","!before.Graph.Cells.ContainsKey(delta.Target)",
            "!changes.TryAdd(delta.Target,delta)","fields[delta.Target.Id]=previous|mask","ExactSummaryPlanningOwner(conn,nonce,source,terminal,document)"})
            Assert.Contains(fragment,proof);
        var core=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db","SqlServerCostSummary.Delta.cs"));
        Assert.Contains("NativeComponents:{Complete:true,Count:0}",core);
        Assert.Contains("native.MatchesBefore(change.Target.Field,before?change.Before:change.After)",core);
        Assert.Contains("!OwnCellReceipt(burst,item)",src);
        Assert.Contains("!targets.Add(delta.Target)",src);
        Assert.Contains("(previous & mask)!=0",proof);
        Assert.Contains("Transfer=transfer,DeferredTransfer=deferredTransfer",proof);
        var feed=Source("EstimateView.ScopedSummaryFeed.cs");
        var transfer=feed[feed.IndexOf("private static (SqlSystemSmrTransferOriginal? Transfer,DeferredSummaryTransfer? Deferred) RetainSummaryTransfer(",StringComparison.Ordinal)..
            feed.IndexOf("private static (long ObjectId,long CompanyId)? SummaryCompanyMetadataHint(",StringComparison.Ordinal)];
        Assert.Contains("if(affected.Length==0)return (old.Transfer,old.DeferredTransfer)",transfer);
        Assert.Contains("identity.LegalOwner!=owner || identity.ProtocolEpoch!=owner.ProtocolEpoch",transfer);
        Assert.Contains("!SqlSystemSmrTransferOriginal.SupportsDirectOwner(owner)",transfer);
        Assert.Contains("return (null,new(identity,hasSources))",transfer);
        Assert.Contains("!MatchesTerminal(\"work_cost\")",proof);
        Assert.Contains("!MatchesTerminal(\"work_sell\")",proof);
        Assert.Contains("ReferenceEquals(burst.Cursor,floor)",src);
        Assert.Contains("writes[i]=(writer,receipt)",src);
        Assert.Contains("!ReferenceEquals(old.Financial,source.Tab)",src);
        Assert.DoesNotContain("EnqueueScoped",proof);
        var parent=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("CaptureConfirmedSummaryPlanningRead(displayedFinancial,requiredDisplayed,pendingReadback)",parent);
        Assert.Contains("workWriter.IsOwnedSummarySupplierWorkCost?supplierWorkNative:independentWorkReceipt is not null?independentWorkNative:cells?.Numbers",parent);
        Assert.Contains("verifiedGroup:summaryGroupProof,verifiedIndependentWork:independentWorkReceipt",parent);
    }

    [Fact]
    public void ConfirmedSummarySupplierRegroupRebuildsTheCompleteCurrentNativeWorkMap()
    {
        var src=Source("EstimateView.ScopedSummaryAckReadback.cs");
        var window=src.Split("private static bool ExactSummaryProcurementReceipt(")[1]
            .Split("private static AddressedCostReadback? PrepareConfirmedSummaryFactRead(")[0];
        Assert.Contains("!page.HasSilentJournalEntries",window);
        Assert.Contains("notification.RequestFingerprint==receipt.RequestFingerprint",window);
        var proof=src.Split("private static AddressedCostReadback? PrepareConfirmedSummarySupplierRead(")[1].Split("// WPF's row transaction")[0];
        foreach(var fragment in new[]{"IsOwnedSummarySupplier:true","ExactSummaryProcurementReceipt",
            "witness.Matches(before","next.Matches(after","SqlServerCostSummary.ReadFinancialRootRows","SqlServerCostSummary.TryPatchPlanningRows",
            "SummarySupplierWorkTargets(baseline,originalSuppliers","SummarySupplierWorkTargets(projected,suppliers",
            "oldTargets.Contains(key.Id)","ReadSummarySupplierWorkOpening(conn,tx,nextTargets.Keys,nextTargets.FactKeys,token)",
            "SqlServerCostSummary.AppendSupplierWorkNumbers","Suppliers=suppliers","SqlLinkedFinancialGraph.Same(source.Parent.Original.Graph,terminal.Original.Graph)"})
            Assert.Contains(fragment,proof);
        Assert.DoesNotContain("EnqueueScoped",proof);
        var parent=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("materialAck.Receipt, ct,out summarySupplierNative",parent);
        Assert.Contains("SqlMaterialSupplierCreateCommand {IsOwnedSummaryReassignment:true} when structural is not null",parent);
        Assert.Contains("out summarySupplierNative)",parent);
        var generated=Source("Db/SqlMaterialSupplierCreateCommand.cs","GmcSmeta.Core");
        Assert.Contains("MatchesReassignment(conn, tx, delete ? old : AssignedToAll(proof.Supplier),out var current)",generated);
        Assert.Contains("ConfirmedSummaryReassignment(ownedReceipt,payload,current)",generated);
        Assert.Contains("generated.AsSpan().SequenceEqual(payload)",generated);
        Assert.Contains("delete?before.WithConfirmed(SqlWriteValue.From(proof.Supplier.Id)",generated);
        Assert.Contains("PrepareConfirmedSummarySupplierRead(conn,tx,nonce,summaryPlanning,planningTerminal,document,page,enabled,summarySupplierNative,ct)",parent);
    }

    [Fact]
    public void ConfirmedSummaryCreationUsesProtectedNativeReadbackAndCurrentRoleReadersNotFullSummary()
    {
        var source=Source("EstimateView.ScopedSummaryAckReadback.cs");
        var proof=source.Split("private static AddressedCostReadback? PrepareConfirmedSummaryCreationRead(")[1].Split("// WPF's row transaction")[0];
        foreach(var guard in new[]{"IsOwnedSummaryCreation:true","ExactSummaryProcurementReceipt","ExactSummaryPlanningOwner(conn,nonce,source,terminal,document,rebuildRoles:true)",
            "witness!=(native.Delete?present:absent)","SummaryProcurementRowMatches","procurementTransitions:transitions","ReadFinancialRootRows",
            "ReadScopedSummaryNumbers","SummarySupplierWorkTargets","AppendExactRegroupedSummaryWork","SummaryPlanCandidates","ReadScopedSummaryPlans",
            "WithFinancialRootSeries","AdvanceOrdinarySummaryPlanRole","CaptureOrdinarySales","CarrySummaryPlanningSales"})Assert.Contains(guard,proof);
        Assert.DoesNotContain("SqlServerCostSummary.Summary(",proof);
        var writer=Source("Db/SqlMaterialSupplierCreateCommand.cs","GmcSmeta.Core");
        Assert.Contains("!generated.AsSpan().SequenceEqual(payload)",writer);
        Assert.Contains("creation=ConfirmedCreation(ownedReceipt,mixedPayload,current)",writer);
        Assert.Contains("creation=ConfirmedCreation(ownedReceipt,batchPayload)",writer);
        Assert.Contains("creation=ConfirmedCreation(ownedReceipt,payload)",writer);
        var parent=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("out summarySupplierNative,out supplierCreationNative",parent);
        Assert.Contains("PrepareConfirmedSummaryCreationRead(conn,tx,nonce,summaryPlanning,planningTerminal,document,page,enabled,supplierCreationNative,ct)",parent);
    }

}
