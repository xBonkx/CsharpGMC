namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummarySupplierMarkupRoutingTests
{
    [Fact]
    public void SupplierMarkupNeverFallsThroughToAFinancialWriterWithoutSupplierMembership()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var ready = Between(source, "private bool ScopedSummaryNumericReady", "private static IEnumerable<long> SummaryFullSameIds");
        Assert.Contains("!IsScopedSummarySupplierMarkup(row, column)", ready);
        Assert.Contains("ScopedSummarySupplierWorkMembers(row, column, originals) is not null", ready);

        var ending = Between(source, "internal void SummaryGrid_CellEditEnding", "private sealed record SummaryWriteReceipt");
        var dispatch = Between(ending,
            "if (column == \"markup\")", "var prepared = row.IsTransport");
        Assert.Contains("_ = IsScopedSummarySupplierMarkup(row, column)", dispatch);
        Assert.Contains("? SubmitSupplierSummaryMarkupInputAsync(edit, text)", dispatch);
        Assert.Contains(": SubmitFinancialSummaryMarkupInputAsync(edit, text)", dispatch);
        Assert.Contains("HandedOff(edit,text);", dispatch);
        Assert.Contains("return;", dispatch);
        Assert.DoesNotContain("SubmitScopedCellAsync(", dispatch);
        Assert.DoesNotContain("PrepareScopedSummaryNumeric(", dispatch);
        // Earlier financial-root admission cannot capture a supplier heading,
        // and native ordinary markup excludes the supplier selector.
        var root = Source("EstimateView.CostSummary.FinancialRoot.cs");
        Assert.Contains("row is not {Kind:\"pos\",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,", root);
        Assert.Contains("SupplierMixed:false,SupplierGroupKey:null,MemberIds:[var id]", root);
        var markup = Source("EstimateView.CostSummary.Markup.cs");
        Assert.Contains("mode==\"kp\" && row.Kind==\"system\" && row.SystemId>0 && row.SupplierGroupKey is null", markup);
        Assert.Contains("!IsScopedSummarySupplierMarkup(edit.Row, edit.Field)", markup);
        Assert.Contains("TryQueueSummaryGroupWork(edit,text,()=>HandedOff(edit,text))", dispatch);
        var rate=Between(source,"private static SqlWritePreparedCommand PrepareScopedSummaryRateCommand", "private bool ScopedSummaryTransportReady");
        Assert.Contains("BuildSummarySupplierWorkMembers(plan.SummaryRows,plan.MemberIds,plan.Column,plan.Originals,supplier!)", rate);
        Assert.Contains("if ((plan.SingleSupplier is not null || supplierRate) && supplierMembers is null)",rate);
        Assert.Contains("throw new SqlWriteDependencyException",rate);
        var groupLane=Source("EstimateView.CostSummary.GroupWorkQueue.cs");
        Assert.Contains("if(supplierGroup && (key.Supplier is null || BuildSummarySupplierWorkMembers(data.Rows,members,column,numbers,key.Supplier) is null))",groupLane);
        Assert.Contains("PrepareScopedSummaryRateCommand(plan with {Originals=effective},input,session,independentGroupRates:true)",groupLane);
        Assert.Contains("ownerBeforeAdmission: () => ScopedSummaryInlineAdmissionCurrent(edit)", ending);
        var submissions = ending.Split("SubmitScopedCellAsync(", StringSplitOptions.None).Skip(1).ToArray();
        Assert.Equal(2, submissions.Length);
        Assert.All(submissions, submit => Assert.Contains("ownerBeforeAdmission: () => ScopedSummaryInlineAdmissionCurrent(edit)",submit));
        Assert.Contains("if (originalEdit?.IdentityTextField is not null)",ending);
        Assert.Contains("displayAccepted: row.IsTransport ? () => transportDisplay = BeginSummaryTransportDisplay(edit, prepared) : null",submissions[1]);
    }

    [Fact]
    public void SupplierMarkupBindsFrozenSnapshotAndFullMembershipToTheExistingInverseCapableWriter()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var begin = Between(source, "internal void SummaryGrid_BeginningEdit", "internal void SummaryGrid_PreparingCellForEdit");
        Assert.Contains("_scopedSummaryInlineEdit = returnedScalar ?? CaptureSummaryEdit(row, e.Column, nonce, cursor, owner, observed)",begin);
        var returned=Between(source,"private ScopedSummaryInlineEdit? ContinueReturnedSummaryScalarReadback", "internal void SummaryGrid_BeginningEdit");
        Assert.Contains("column is not (\"m_uprice\" or \"qty\") || _doc.CompanyId is not null",returned);
        Assert.Contains("SupplierGroupKey:null,SupplierRaw.Length:0,MemberIds:[var id]",returned);
        Assert.Contains("!ExactInputReceipt(burst,first)",returned);
        Assert.Contains("row.MemberIds.ToArray()",begin);
        Assert.Contains("_costSummaryData, _scopedSummaryNumbers, _scopedSummaryArticles, ScopedSummaryUnfiltered",begin);
        Assert.Contains("SingleWorkSupplier = SingleSummaryWorkSupplier(row, column)",begin);
        Assert.Contains("Selector = SummaryEditSelector.Capture(row)",begin);
        var admit = Between(source, "private bool ScopedSummaryInlineAdmissionCurrent", "private static string? SummaryInlineText");
        Assert.Contains("ScopedSummaryInlinePublicationCurrent(edit, edit.Row, edit.Column)",admit);
        Assert.Contains("ReferenceEquals(edit.Data, _costSummaryData)",admit);
        Assert.Contains("string.Equals(edit.SingleWorkSupplier, SingleSummaryWorkSupplier(edit.Row, edit.Field), StringComparison.Ordinal)",admit);
        Assert.Contains("ReferenceEquals(edit.NumericOriginals, _scopedSummaryNumbers)", admit);
        var plan=Between(source,"private static SummaryRateInput SummaryRatePlan", "private (IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>");
        Assert.Contains("edit.Selector.SupplierGroup, edit.SingleWorkSupplier, edit.MemberIds, data.Rows, originals",plan);
        var markup = Source("EstimateView.CostSummary.Markup.cs");
        var prepare = Between(markup, "private async Task SubmitSupplierSummaryMarkupInputAsync", "private async Task PrepareAndSubmitSummaryMarkupAsync");
        Assert.Contains("edit.Data is null || edit.Selector.SupplierGroup is not { Length: > 0 }",prepare);
        Assert.Contains("var plan = SummaryRatePlan(edit)", prepare);
        Assert.Contains("()=>PrepareScopedSummaryRateCommand(plan,input,session)",prepare);
        Assert.DoesNotContain("SqlFinancialGraphCommand", prepare);
        var rate=Between(source,"private static SqlWritePreparedCommand PrepareScopedSummaryRateCommand", "private bool ScopedSummaryTransportReady");
        Assert.Contains("BuildSummarySupplierWorkMembers(plan.SummaryRows,plan.MemberIds,plan.Column,plan.Originals,supplier!)",rate);
        Assert.Contains("(plan.SingleSupplier is not null || supplierRate) && supplierMembers is null",rate);
        Assert.Contains("throw new SqlWriteDependencyException",rate);
        Assert.Contains("""(originals.Numbers[(id,"work_sell")],originals.Numbers[(id,"work_cost")])""", markup);
        Assert.Contains("SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost(rows, supplier!, supplierMembers)",rate);
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(plan.Nonce,SummaryNativeMarkupPairs(plan.Originals,plan.MemberIds)",rate);
        Assert.Contains("operation,session,percent,Guid.NewGuid(),group)",rate);
        var proof = Between(source, "private static IReadOnlyDictionary<long, SqlCostGroupOriginal.SummarySupplierMember>? BuildSummarySupplierWorkMembers",
            "private static bool IsScopedSummarySupplierMarkup");
        Assert.Contains("summaryRows.Where(entry => string.Equals(entry.Supplier, supplier, StringComparison.Ordinal))", proof);
        Assert.Contains("CostViewGroups.SummarySupplier.Existing(summaryRows, supplier)",proof);
        Assert.Contains(".Take(limit + 1).ToArray()",proof);
        Assert.Contains("entries.Length is <1 or >limit", proof);
        Assert.Contains("entry.Kids || !entry.ProcurementIdentityKnown || entry.NativeProcurementId is <=0",proof);
        Assert.Contains("entry.NativeCostValues is not {SupplierKnown:true} native",proof);
        Assert.Contains("supplier.Length==0 ? native.SupplierId is not null : entry.NativeProcurementId is not >0 || native.SupplierId is not >0",proof);
        Assert.Contains("!originals.Numbers.TryGetValue((entry.Id,field),out var number)",proof);
        Assert.Contains("number.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false}",proof);
        Assert.Contains("number.ContractId!=first.ContractId || number.Identity.ObjectId!=first.Identity.ObjectId",proof);
        Assert.Contains("number.Identity.ProtocolEpoch!=first.Identity.ProtocolEpoch || number.Identity.NumericOwner!=first.Identity.NumericOwner",proof);
        Assert.Contains("number.Identity.SystemId!=entry.SystemId || SqlPositionNumericPolicy.Column(number.Field)!=field",proof);
        Assert.Contains("!native.MatchesBefore(field,number.Value) || number.FormulaEvidence.Value is not null",proof);
        Assert.Contains("!full.TryAdd(entry.Id,new(entry.NativeProcurementId,native.SupplierId))",proof);
        Assert.Contains("!SqlPlainPositionRead.SameIdentity(number.Identity,cost.Identity) || !native.MatchesBefore(\"work_cost\",cost.Value)",proof);
        Assert.Contains("full.Values.Select(member=>member.SupplierId).Distinct().Count()==1",proof);
        Assert.Contains("full.Values.Where(member=>member.ProcurementId.HasValue).GroupBy(member=>member.ProcurementId).All(g=>g.Count()==1)",proof);
        Assert.Contains("memberIds.Distinct().Count()==memberIds.Length && memberIds.All(full.ContainsKey)",proof);
        // A1000 independent work rates do not depend on material procurement
        // source/invoice amounts, but must bind exact procurement+supplier IDs.
        Assert.DoesNotContain("witness.Source", proof);
        Assert.DoesNotContain("witness.NativeInvoiceFact", proof);
        var group = CoreSource("SqlCostGroupOriginal.cs");
        Assert.Contains("fullMembers.Values.Where(v=>v.ProcurementId.HasValue).GroupBy(v=>v.ProcurementId).Any(g=>g.Count()!=1)",group);
        Assert.Contains("fullMembers.Values.Select(v => v.SupplierId).Distinct().Count() != 1",group);
        Assert.Contains("fullSummaryIds: frozen.Keys, supplierMembers: frozen", group);
        Assert.Contains("long? NativeId(int ordinal)=>reader.IsDBNull(ordinal)?null:SqlInteger.ReadInt64(reader,ordinal)",group);
        Assert.Contains("NativeId(6) != member.ProcurementId || NativeId(7) != member.SupplierId",group);
        Assert.Contains("if (index >= expectedIds.Count || expectedIds[index++] != id)", group);
        Assert.Contains("if(member.ProcurementId is not long procurement)continue",group);
        Assert.Contains("""SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Procurement, procurement, "supplier_id"), SqlWriteLockMode.Shared)""", group);
        Assert.Contains("""SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Supplier, supplier, "name"), SqlWriteLockMode.Shared)""", group);
        var writer = CoreSource("SqlPurchasePriceKeyCommand.cs");
        Assert.Contains(".Concat(displayGroup?.SummarySupplierScopes() ?? [])", writer);
        Assert.Contains("public SqlPurchasePriceKeyCommand CreateInverse(", writer);
        Assert.Contains("!witness.IsProcurementAbsent", source);
    }

    [Fact]
    public void SupplierHeadingMenuReusesExactInlineMarkupAfterConfirmingTheCurrentSelection()
    {
        var menu = Between(Source("EstimateView.CostSummary.cs"),
            "internal void SummaryGrid_ContextMenuOpening", "private long[] SummarySupplierIds");
        Assert.Contains("CreateScopedSummarySupplierMarkupMenuItem(selection, hit, MenuOwnerCurrent)", menu);
        Assert.Contains("supplierBatch is null && supplierMarkup is null", menu);
        Assert.Contains("if (supplierMarkup is not null) menu.Items.Add(supplierMarkup);", menu);
        var markup = Source("EstimateView.CostSummary.Markup.cs");
        var helper = Between(markup,
            "private MenuItem? CreateScopedSummarySupplierMarkupMenuItem", "private async Task SubmitSupplierSummaryMarkupInputAsync");
        Assert.Contains("selection.Length != 1", helper);
        Assert.Contains("IsScopedSummarySupplierMarkup(hit, \"markup\")", helper);
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(SummaryGrid, selection, hit)", helper);
        Assert.Contains("ScopedSummaryInlineAdmissionCurrent(edit)", helper);
        var confirmation = helper.IndexOf("dialog.ShowDialog() != true", StringComparison.Ordinal);
        var handoff = helper.IndexOf("await SubmitSupplierSummaryMarkupInputAsync(edit, dialog.Percent.ToString(CultureInfo.InvariantCulture), Current)", StringComparison.Ordinal);
        Assert.True(confirmation >= 0 && confirmation < handoff);
        Assert.Contains("!Ready()", helper[confirmation..handoff]);
        Assert.Contains("filter == _summaryTransportFilterVersion", helper);
        Assert.Contains("ReferenceEquals(window, Window.GetWindow(this))", helper);
        Assert.Contains("!HasGridEdit(SummaryGrid)", helper);
        Assert.Contains("SummaryCellAllowed(hit, \"markup\")", helper);
        Assert.DoesNotContain("CreateSummaryMarkup(", helper);
        var worker = Between(markup, "private async Task SubmitSupplierSummaryMarkupInputAsync", "private Task SubmitPreparedSummaryMarkupAsync");
        Assert.Contains("session == _scopedSession && selectionCurrent?.Invoke() != false", worker);
        Assert.Contains("ScopedSummaryInlineAdmissionCurrent(edit)", worker);
        Assert.Contains("await PrepareAndSubmitSummaryMarkupAsync(edit,input,percent,edit.RecoveryLabel,Current,",worker);
        Assert.Contains("()=>PrepareScopedSummaryRateCommand(plan,input,session)",worker);
        Assert.Contains("await RunScopedPalettePreparationAsync(()=>",worker);
        var prepare = worker.IndexOf("var prepared=prepare();",StringComparison.Ordinal);
        var frame = worker.IndexOf("display=PrepareSummaryMarkupDisplay(prepared,ids,lookup)",StringComparison.Ordinal);
        var fifo = worker.IndexOf("return SubmitPreparedSummaryMarkupAsync(prepared,ids,caption,input,current,edit.Row,",StringComparison.Ordinal);
        Assert.True(prepare>=0 && frame>prepare && fifo>frame);
        Assert.Contains("},current,prepared=>",worker[frame..fifo]);
        Assert.Contains("preparedDisplay:display,retireEntered:RetireEntered",worker[fifo..]);
        Assert.Single(worker.Split("SubmitPreparedSummaryMarkupAsync(", StringSplitOptions.None).Skip(1));
        Assert.DoesNotContain("CreateSummaryMarkup(", worker);
        var shared = Between(Source("EstimateView.ScopedCells.cs"),
            "private async Task RunScopedPalettePreparationAsync", "private async Task SubmitScopedCellAsync");
        var before = shared.IndexOf("if (!current()) throw", StringComparison.Ordinal);
        var reserve = shared.IndexOf("Interlocked.Increment(ref _pendingWrites)", StringComparison.Ordinal);
        var task = shared.IndexOf("prepared = await Task.Run(prepare)", StringComparison.Ordinal);
        var release = shared.IndexOf("Interlocked.Decrement(ref _pendingWrites)", StringComparison.Ordinal);
        var after = shared.IndexOf("if (!current()) throw", release, StringComparison.Ordinal);
        var submit = shared.IndexOf("await submit(prepared)", StringComparison.Ordinal);
        Assert.True(before >= 0 && before < reserve && reserve < task && task < release && release < after && after < submit);
        Assert.Contains("AttachSaveCloseGuard();", shared[before..reserve]);
        Assert.Contains("finally", shared[task..release]);
        var write = Between(markup,
            "private Task SubmitPreparedSummaryMarkupAsync(SqlWritePreparedCommand",
            "internal static (string Sell, string? Markup)? PreparedSummaryMarkupLabel");
        Assert.Contains("ownerBeforeAdmission: current", write);
        Assert.Contains("if (!current() || displayCurrent?.Invoke() == false) return;",write);
        Assert.Contains("if(!ReferenceEquals(display.Writer,prepared) || display.Prices.Count==0)return;",write);
        Assert.Single(write.Split("SubmitScopedCellAsync(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void SupplierHeadingCanClearDifferentOrZeroWorkPricesThroughItsOwnRateWriter()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var menu = Between(source, "internal void SummaryGrid_ContextMenuOpening", "private long[] SummarySupplierIds");
        Assert.Contains("!IsScopedSummarySupplierHeading(hit)", menu);
        var clear = Between(Source("EstimateView.CostSummary.WorkClear.cs"),
            "private bool IsScopedSummarySupplierHeading", "private void AddScopedSummaryWorkClearItems");
        Assert.Contains("_summaryMode == \"sup\"", clear);
        Assert.Contains("SupplierGroupKey.Length: > 0", clear);
        Assert.Contains("selection.Length != 1 || !ReferenceEquals(selection[0], hit)", clear);
        Assert.Contains("supplierHeading || SingleSummaryWorkSupplier(hit, \"w_ucost\") is not null", clear);
        Assert.Contains("number.Value.Value is not null", clear);
        Assert.Contains("ScopedSummarySupplierWorkMembers(hit, field, edit.NumericOriginals)", clear);
        Assert.Contains("filter == _summaryTransportFilterVersion", clear);
        Assert.Contains("ReferenceEquals(items, SummaryGrid.ItemsSource)", clear);
        Assert.Contains("ScopedSummaryInlineAdmissionCurrent(edit)", clear);
        Assert.Contains("!Ready()) return;", clear);
        Assert.Contains("await SubmitScopedSummarySinglePriceAsync(edit, string.Empty,", clear);
        Assert.Contains("SummaryRatePlan(edit) : null, Current", clear);
    }

    [Fact]
    public void KpSystemHeadingClearsItsVisibleNativeWorkPricesWithExactGroupProof()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var menu = Between(source, "internal void SummaryGrid_ContextMenuOpening", "private long[] SummarySupplierIds");
        Assert.Contains("!IsScopedSummarySystemHeading(hit)", menu);
        Assert.Contains("AddSummaryMaterialClearItems(menu, selection, hit, MenuOwnerCurrent);", menu);
        var clear = Between(Source("EstimateView.CostSummary.WorkClear.cs"),
            "private bool IsScopedSummarySystemHeading", "private void AddScopedSummaryWorkClearItems");
        Assert.Contains("_summaryMode == \"kp\"", clear);
        Assert.Contains("""Kind: "system", SystemId: > 0, IsTransport: false, SupplierGroupKey: null""", clear);
        Assert.Contains("ProcurementIdentityKnown: true, NativeProcurementId: null, Fact: false, Kids: false", clear);
        Assert.Contains("selection.Length != 1 || !ReferenceEquals(selection[0], hit)", clear);
        Assert.Contains("number.Value.Value is not null", clear);
        Assert.Contains("ScopedSummaryInlineAdmissionCurrent(edit)", clear);
        Assert.Contains("!Ready()) return;", clear);
        Assert.Contains("SummaryRatePlan(edit) : null, Current", clear);
        var writer = Between(source, "private static SqlWritePreparedCommand PrepareScopedSummaryRateCommand(",
            "private static SqlTotalsArticle? ScopedSummaryTransportArticle");
        Assert.Contains("FromOwnedSummary(rows, SqlCostGroupMode.System, systemId: plan.SystemId", writer);
        Assert.Contains("CostViewGroups.SummarySystem.Members(plan.SummaryRows, plan.SystemId)", writer);
        Assert.Contains("plan.MemberIds.ToDictionary(id => id, _ => input)", writer);
    }

    private static string Between(string text, string first, string next)
    {
        var start = text.IndexOf(first, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = text.IndexOf(next, start, StringComparison.Ordinal);
        Assert.True(end > start);
        return text[start..end];
    }

    private static string CoreSource(string file) => SourceFile("GmcSmeta.Core", Path.Combine("Db", file));

    private static string Source(string file) => SourceFile("GmcSmeta.App", file);

    private static string SourceFile(string project, string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", project, file);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        throw new FileNotFoundException(file);
    }
}
