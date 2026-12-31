using GmcSmeta.Core.Db;
using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySystemPriceJournalProofTests
{
    static SqlScopedNumericCell Row(long id, double? native, bool formula,
        SqlPositionNumericField field = SqlPositionNumericField.SalePrice, long system = 14, string name = "Фланец")
    {
        var b=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string name, object value)=>typeof(SqlNoteWriteBaseline)
            .GetField($"<{name}>k__BackingField", BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(b,value);
        Set(nameof(b.Schema32Fixture),true); Set(nameof(b.ProtocolEpoch),new Guid("11111111-2222-3333-4444-555555555555"));
        Set(nameof(b.ObjectId),13L); Set(nameof(b.ContractId),12L); Set(nameof(b.SystemId),system);
        Set(nameof(b.PositionId),id); Set(nameof(b.Field),"note"); Set(nameof(b.Name),SqlWriteValue.From(name));
        Set(nameof(b.Unit),SqlWriteValue.From("шт")); Set(nameof(b.CatalogId),SqlWriteValue.From(null)); Set(nameof(b.Form),SqlWriteValue.From(""));
        var column = SqlPositionNumericPolicy.Column(field);
        var formulas = formula
            ? "{\"" + column + "\":\"=10+2\",\"qty\":\"=2+2\"}"
            : "{\"qty\":\"=2+2\"}";
        return new(b,field,SqlWriteValue.From(native),SqlPositionNumericPolicy.HasFormula(field)
            ? SqlFormulaKeyEvidence.Read(SqlWriteValue.From(formulas),column) : SqlWriteValue.From(null));
    }
    static SqlCostGroupOriginal Group(SqlScopedNumericCell cell, SqlCostGroupMode mode,long hidden)=>
        mode == SqlCostGroupMode.System ? SqlCostGroupOriginal.FromOwnedSummary([cell],mode,systemId:14,fullGroupIds:[15,hidden]) :
        SqlCostGroupOriginal.FromOwnedSummary([cell],mode,name:"Фланец",unit:"шт",fullGroupIds:[15,hidden]);
    static SqlPurchasePriceKeyCommand Build(SqlScopedNumericCell cell,SqlCostGroupOriginal g)=>
        SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Guid.NewGuid().ToString("N"),[cell],Guid.NewGuid(),Guid.NewGuid(),
            new Dictionary<long,string>{{15,"44.25"}},Guid.NewGuid(),g,requireInEstimate:true);
    static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c)=>new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
    [Fact]
    public void SummaryMenuReusesExactSelectedWorkClearCommandWithConfirmation()
    {
        var entry = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var menuStart = entry.IndexOf("internal void SummaryGrid_ContextMenuOpening(", StringComparison.Ordinal);
        var menuEnd = entry.IndexOf("private long[] SummarySupplierIds(IEnumerable<object>? capturedRows=null)", menuStart, StringComparison.Ordinal);
        Assert.True(menuStart >= 0 && menuEnd > menuStart);
        var menu = entry[menuStart..menuEnd];
        Assert.Contains("AddScopedSummaryWorkClearItems(menu, selection, hit, MenuOwnerCurrent);", menu);
        var clear = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        Assert.Contains("AddSummaryMaterialClearItems(menu, selection, hit, MenuOwnerCurrent);", menu);
        var material = clear[..clear.IndexOf("private void AddScopedSummaryWorkClearItems", StringComparison.Ordinal)];
        Assert.Contains("""Add("w_ucost",""", material);
        Assert.Contains("""Add("w_usell",""", material);
        Assert.Contains("ScopedSummarySupplierWorkMembers(hit, field, edit.NumericOriginals)", material);
        Assert.Contains("selection.Length != 1", material);
        Assert.Contains("""if (!hit.IsFact && supplierSale is null && plainMaterialPlanGroup) Add("m_ucost",""",material);
        Assert.Contains("row is not { ProcurementIdentityKnown: true, NativeProcurementId: null, Fact: false, Kids: false }",material);
        Assert.Contains("""Add("m_uprice",""", material);
        Assert.Contains("CaptureSummaryEdit(hit, column, nonce, cursor, owner, observed)", material);
        Assert.Contains("SubmitScopedSummarySinglePriceAsync(edit, string.Empty", material);
        Assert.Contains("edit.SingleSaleBasis is null ? SummaryRatePlan(edit) : null, Current", material);
        Assert.Contains("selectionCurrent?.Invoke() != false", entry);
        clear = clear[material.Length..];
        Assert.Contains("Очистить закуп СМР", clear);
        Assert.Contains("Очистить розницу СМР", clear);
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(SummaryGrid, selection, hit)", clear);
        Assert.Contains("MessageBoxResult.No", clear);
        var confirm = clear.IndexOf("MessageBox.Show", StringComparison.Ordinal);
        var prepare = clear.IndexOf("await Task.Run", StringComparison.Ordinal);
        var submit = clear.IndexOf("await SubmitScopedEstimateAsync", StringComparison.Ordinal);
        Assert.True(confirm >= 0 && prepare > confirm && submit > prepare);
        Assert.Contains("if (!Ready())", clear[confirm..prepare]);
        Assert.Contains("if (!Ready())", clear[prepare..submit]);
        Assert.Contains("ownerBeforeAdmission: Current", clear[submit..]);
        Assert.Contains("record.SystemId == system", clear);
        Assert.Contains("SqlCostGroupOriginal.FromOwnedSummary(targets, SqlCostGroupMode.System", clear);
        Assert.Contains("fullGroupIds: fullGroupIds", clear);
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup", clear);
        Assert.Contains("targets.ToDictionary(cell => cell.PositionId, _ => string.Empty)", clear);
        Assert.DoesNotContain("SetWorkUnitPrices", clear);
    }

    [Fact]
    public void SummaryClearFallbacksShareOneLazyLookupOfTheOpeningRows()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        var scoped = source[source.IndexOf("private void AddScopedSummaryWorkClearItems", StringComparison.Ordinal)..];
        const string lookup = "data.Rows.ToLookup(row => row.Id)";
        const string use = "var displayed = DisplayedById();";
        Assert.Contains("ILookup<long, CostSummaryRow>? displayedById = null;", scoped);
        Assert.Contains("ILookup<long, CostSummaryRow> DisplayedById() => displayedById ??= " + lookup, scoped);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(scoped, System.Text.RegularExpressions.Regex.Escape(lookup)).Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(scoped, System.Text.RegularExpressions.Regex.Escape(use)).Count);
        var work = scoped[scoped.IndexOf("void AddWorkClear(", StringComparison.Ordinal)..
            scoped.IndexOf("bool Add(string field, string caption, string prompt)", StringComparison.Ordinal)];
        var plan = scoped[scoped.IndexOf("void AddFinancialPlanClear(", StringComparison.Ordinal)..
            scoped.IndexOf("void AddFinancialSaleClear(", StringComparison.Ordinal)];
        Assert.Contains(use, work);
        Assert.Contains(use, plan);
        var workGuard = work.IndexOf("!FinancialBasisCurrent(basis, cursor)) return;", StringComparison.Ordinal);
        var planGuard = plan.IndexOf("if (!hasPurchase) return;", StringComparison.Ordinal);
        Assert.True(workGuard >= 0 && workGuard < work.IndexOf(use, StringComparison.Ordinal));
        Assert.True(planGuard >= 0 && planGuard < plan.IndexOf(use, StringComparison.Ordinal));
        Assert.Contains("displayed[target.Position].Take(2).ToArray()", work);
        Assert.Contains("displayed[groupIds is null ? row.PositionId : groupIds[i]].Take(2).ToArray()", plan);
        Assert.Contains("visible is not [{ Kids: false } record]", work);
        Assert.Contains("visible is not [{ ProcurementIdentityKnown: true, Fact: false, Kids: false } record]", plan);
    }

    [Fact]
    public void SingleKpWorkClearFallbackRequiresExactUngroupedProcurementWithoutSupplier()
    {
        var clear = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        var fallback = clear[clear.IndexOf("void AddWorkClear(", StringComparison.Ordinal)..
            clear.IndexOf("bool Add(string field, string caption, string prompt)", StringComparison.Ordinal)];
        Assert.Contains("var singleKp = !main && selection.Length == 1;", fallback);
        Assert.Contains("SupplierId: null, SupplierName: null", fallback);
        Assert.Contains("witness.ProcurementId == record.NativeProcurementId", fallback);
        Assert.Contains("cost && (row.IsFact || !record.ProcurementIdentityKnown || record.Fact)", fallback);
        Assert.Contains("new(target, cost ? record.NativeProcurementId : null)", fallback);
        Assert.Contains("TryGetSummaryWorkClearEvidence", fallback);
        Assert.Contains("MatchesSingleProcurement", fallback);
    }

    [Fact]
    public void SummaryMenuMassMaterialClearUsesTheExistingFullSelectionRoute()
    {
        var entry = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var menuStart = entry.IndexOf("internal void SummaryGrid_ContextMenuOpening(", StringComparison.Ordinal);
        var menuEnd = entry.IndexOf("private long[] SummarySupplierIds(IEnumerable<object>? capturedRows=null)", menuStart, StringComparison.Ordinal);
        Assert.True(menuStart >= 0 && menuEnd > menuStart);
        var menu = entry[menuStart..menuEnd];
        Assert.Contains("AddScopedSummaryWorkClearItems(menu, selection, hit, MenuOwnerCurrent);", menu);

        var clear = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        var ordinary = clear[..clear.IndexOf("private void AddSummaryMaterialClearItems", StringComparison.Ordinal)];
        Assert.Contains("IsTransport: false, IsFact: false, HasKids: false", ordinary);
        Assert.Contains("SupplierMixed: false, SupplierGroupKey: null, SupplierRaw.Length: 0", ordinary);
        Assert.Contains("row.MemberIds is [var member] && member == row.PositionId", ordinary);
        var scoped = clear[clear.IndexOf("private void AddScopedSummaryWorkClearItems", StringComparison.Ordinal)..];
        Assert.Contains("""Add("price",""", scoped);
        Assert.Contains("if (selection.Length > 1)", scoped);
        Assert.Contains("""if (!familyClear && !Add("purchase_price", purchase, purchase)) AddFinancialPlanClear(purchase);""", scoped);
        Assert.Contains("selection.Length < 1 ||", scoped);
        Assert.Contains("var large = selection.Length > SqlPurchasePriceKeyCommand.MaxOwnedPositions", scoped);
        Assert.Contains("linkedGroup && !sameGroup || large", scoped);
        Assert.Contains("SqlFinancialGraphCommand.CreateSummaryFamilyClear(basis.Original, data, roots, complete", scoped);
        var family = scoped.IndexOf("if (familyClear) AddFamilyClear", StringComparison.Ordinal);
        var stop = scoped.IndexOf("if (extendedOnly ||", StringComparison.Ordinal);
        var ordinaryPurchase = scoped.IndexOf("""!Add("purchase_price", purchase, purchase)""", StringComparison.Ordinal);
        Assert.True(family >= 0 && family < stop && stop < ordinaryPurchase);
        Assert.Contains("row.PositionId <= 0 || !ids.Add(row.PositionId)", scoped);
        Assert.Contains("IsOrdinarySummaryWorkRow(row) &&", scoped);
        Assert.Contains("!originals.Numbers.TryGetValue((row.PositionId, field), out var number)", scoped);
        Assert.Contains("number.Identity is not { ParentId: null, StageSourceId: null, ComponentNumeric: false }", scoped);
        Assert.Contains("procurement?.GetValueOrDefault(row.PositionId) is not { IsProcurementAbsent: false }", scoped);
        Assert.Contains("RowMatches(row, number)) return false;", scoped);
        Assert.Contains("!selection.Where((row, i) => !RowMatches(row, targets[i])).Any()", scoped);
        Assert.Contains("""$"{prompt} у выбранных позиций: {targets.Length}? Остальные цены не изменятся.""", scoped);
        Assert.Contains(
            """var item = new MenuItem { Header = targets.Length > 1 ? $"{caption} ({targets.Length})" : caption };""",
            scoped);
        Assert.Contains("SqlCostGroupOriginal.FromOwnedSummary(targets, SqlCostGroupMode.System", scoped);
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup", scoped);
        Assert.Contains("targets.ToDictionary(cell => cell.PositionId, _ => string.Empty)", scoped);
        Assert.Contains("ownerBeforeAdmission: Current", scoped);
        Assert.DoesNotContain("SaveSummaryCells", scoped);
        Assert.DoesNotContain("SetWorkUnitPrices", scoped);

        var history = AppResourceSource.ReadSource("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("Field: SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice", history);
        Assert.Contains("number.RequiresOwnedSummarySaleJournalProof", history);
        Assert.Contains("number.MatchesOwnedReadback(receipt, numbers.Numbers)", history);
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost)]
    [InlineData(SqlPositionNumericField.WorkSell)]
    public void SupplierClearAcrossSystemsWritesOnlySelectedRowsAndOwnUndoRestoresNullAndZero(SqlPositionNumericField field)
    {
        SqlScopedNumericCell Work(long id, double? value, long system = 14) =>
            new(Row(id, null, false, system: system).Identity, field, SqlWriteValue.From(value), SqlWriteValue.From(null));
        var selected = new[] { Work(15, 0d), Work(16, 48.375, 23), Work(17, null) };
        var full = new Dictionary<long, SqlCostGroupOriginal.SummarySupplierMember>
        {
            [15] = new(101, 501, "buy"), [16] = new(102, 501, "buy"), [17] = new(103, 501, "buy"),
            [18] = new(104, 501, "buy")
        };
        var group = SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost(selected, "Снабжение", full);
        var session = Guid.NewGuid();
        var clear = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Guid.NewGuid().ToString("N"),
            selected.Reverse(), Guid.NewGuid(), session, selected.ToDictionary(x => x.PositionId, _ => ""),
            Guid.NewGuid(), group, requireInEstimate: true);
        Assert.True(clear.IsOwnedSummarySupplierWorkCost);
        Assert.Equal(new long[] { 15, 16, 17 }, clear.Intent.Changes.Select(x => x.Target.Id));
        Assert.All(clear.Intent.Changes, x => { Assert.Equal(SqlPositionNumericPolicy.Column(field), x.Target.Field); Assert.Null(x.Desired.Value); });
        var undo = clear.CreateInverse(session, Confirm(clear), Guid.NewGuid());
        Assert.Contains(group.Evidence, undo.Intent.Expectations);
        Assert.Equal(selected.Select(x => x.Value), undo.Intent.Changes.Select(x => x.Desired));
        Assert.Equal(clear.Intent.Changes.ToArray(), undo.CreateInverse(session, Confirm(undo), Guid.NewGuid()).Intent.Changes.ToArray());
        var wrongSupplier = new Dictionary<long, SqlCostGroupOriginal.SummarySupplierMember>(full) { [18] = full[18] with { SupplierId = 999 } };
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost(selected, "Снабжение", wrongSupplier));
        full.Remove(16);
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost(selected, "Снабжение", full));
    }

    [Fact]
    public void MultiRowSupplierClearBuildsFullNativeWitnessWithoutSelectingHiddenPeers()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        Assert.Contains("BuildSummarySupplierWorkMembers(data.Rows,", source);
        Assert.Contains("FromOwnedSummarySupplierWorkCost(targets, supplier, supplierMembers)", source);
        Assert.Contains("selection.Length > 1", source);
        Assert.Contains("SingleSummaryWorkSupplier", source);
        Assert.Contains("member.InvoiceFact.HasValue == row.IsFact", source);
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost, false)]
    [InlineData(SqlPositionNumericField.WorkSell, true)]
    [InlineData(SqlPositionNumericField.PurchasePrice, false)]
    [InlineData(SqlPositionNumericField.SalePrice, true)]
    public void CrossSystemClearUsesAllNameUnitGroupsButMutatesOnlySelectedIds(
        SqlPositionNumericField field, bool requiresUnsigned)
    {
        SqlScopedNumericCell Native(long id, double? value, long system, string name, bool formula) =>
            SqlPositionNumericPolicy.HasFormula(field) ? Row(id, value, formula, field, system, name) :
                new(Row(id, null, false, system: system, name: name).Identity, field,
                    SqlWriteValue.From(value), SqlWriteValue.From(null));

        var selected = new[] { Native(15, 0d, 14, "Фланец", true), Native(16, 5.125, 23, "Отвод", true),
            Native(17, null, 23, "Фланец", false) };
        (string Name, string Unit)[] keys = [("Фланец", "шт"), ("Отвод", "шт")];
        var group = SqlCostGroupOriginal.FromOwnedSummarySameSelection(selected, keys, [15, 16, 17, 18, 19]);
        Assert.Equal(requiresUnsigned, group.RequiresUnsigned);
        Assert.True(group.Matches(14, "Фланец", "шт", null));
        Assert.True(group.Matches(23, "Отвод", "шт", null));
        Assert.False(group.Matches(14, "Отвод", "м", null));
        Assert.NotEqual(group.Evidence, SqlCostGroupOriginal.FromOwnedSummarySameSelection(
            selected, keys, [15, 16, 17, 18, 20]).Evidence);
        Assert.Equal(group.Evidence, SqlCostGroupOriginal.FromOwnedSummarySameSelection(
            selected.Reverse().ToArray(), keys.Reverse(), [19, 17, 16, 15, 18]).Evidence);
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummarySameSelection(selected, keys, [15, 17, 18, 19]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummarySameSelection(
            selected, [("Фланец", "шт")], [15, 16, 17, 18, 19]));

        var session = Guid.NewGuid();
        var column = SqlPositionNumericPolicy.Column(field);
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Guid.NewGuid().ToString("N"),
            selected, Guid.NewGuid(), session, selected.ToDictionary(x => x.PositionId, _ => ""),
            Guid.NewGuid(), group, requireInEstimate: true);
        var prices = command.Intent.Changes.Where(x => x.Target.Field == column).ToArray();
        Assert.Equal(new long[] { 15, 16, 17 }, prices.Select(x => x.Target.Id));
        Assert.All(command.Intent.Changes, change => Assert.Contains(change.Target.Id, group.PositionIds));
        Assert.All(prices, x => Assert.Equal(SqlWriteValue.From(field == SqlPositionNumericField.SalePrice ? 0d : (double?)null), x.Desired));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.Contains(group.Evidence, undo.Intent.Expectations);
        Assert.Equal(selected.Select(x => x.Value), undo.Intent.Changes.Where(x => x.Target.Field == column).Select(x => x.Desired));
        if (SqlPositionNumericPolicy.HasFormula(field))
            Assert.Equal(selected.Select(x => x.FormulaEvidence), undo.Intent.Changes.Where(
                x => x.Target.Field == SqlPositionNumericPolicy.FormulaTarget(field)).Select(x => x.Desired));
    }

    [Fact]
    public void CrossSystemClearUsesTheUnfilteredNativeOwnerForMembershipAndExistingFifo()
    {
        var clear = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        Assert.Contains("selection.Any(row => row.SystemId != system)", clear);
        Assert.Contains("SummaryFullSameIds(data.Rows, groups)", clear);
        Assert.Contains("FromOwnedSummarySameSelection(targets, groups", clear);
        Assert.Contains("procurement?.GetValueOrDefault(row.PositionId) is not { IsProcurementAbsent: false }", clear);
        Assert.Contains("ownerBeforeAdmission: Current", clear);
    }

    [Fact]
    public void SummaryCustomerClearFallsBackToOneGraphCommandForTheWholeSelection()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        Assert.Contains("""if (!Add("price", sale, sale)) AddFinancialSaleClear(sale);""", source);
        var fallback = source[source.IndexOf("void AddFinancialSaleClear", StringComparison.Ordinal)..
            source.IndexOf("async Task ClearAsync", StringComparison.Ordinal)];
        Assert.Contains("!SqlFinancialGraphCommand.TryGetSummarySaleClearEvidence", fallback);
        Assert.Contains("return; // the whole selection must have price/formula evidence", fallback);
        Assert.Contains("CreateSummarySaleClear(basis.Original, targets", fallback);
        Assert.Contains("ReferenceEquals(basis, _scopedSummaryFinancial)", fallback);
        Assert.Contains("linked: true", fallback);
        Assert.DoesNotContain("IsProcurementAbsent", fallback);
    }

    [Fact]
    public void SummaryPlanClearUsesOnePreciseFallbackAndDoesNotSkipInvoiceRows()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        var fallback = source[source.IndexOf("void AddFinancialPlanClear", StringComparison.Ordinal)..
            source.IndexOf("void AddFinancialSaleClear", StringComparison.Ordinal)];
        Assert.Contains("row.IsFact || !ids.Add(target.Position)", fallback);
        Assert.Contains("ProcurementIdentityKnown: true, Fact: false, Kids: false", fallback);
        Assert.Contains("record.NativeProcurementId", fallback);
        Assert.Contains("CreateSummaryPlanClear(original, targets", fallback);
        Assert.Contains("ReferenceEquals(basis, _scopedSummaryFinancial)", fallback);
        var core = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlFinancialGraphCommand.cs");
        Assert.Contains("summaryPlan is not null ? (conn,tx) => RequireSummaryPlanClearFacts(conn,tx,summaryPlan)", core);
        Assert.Contains("summaryPlanClear:summaryPlanClear", core);
    }

    [Fact]
    public void LegalMainHeadingUsesItsFrozenVisibleMembersForOnlyTheExistingPlanClear()
    {
        var menu = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("!IsScopedSummaryLegalMainSystemHeading(hit)", menu);
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        Assert.Contains("var legalMainSystem = IsScopedSummaryLegalMainSystemHeading(hit)", source);
        Assert.Contains("selection.Length != 1", source);
        Assert.Contains("if (groupedPlan)", source);
        var start = source.IndexOf("void AddFinancialPlanClear", StringComparison.Ordinal);
        var fallback = source[start..source.IndexOf("void AddFinancialSaleClear", start, StringComparison.Ordinal)];
        Assert.Contains("groupedPlan ? hit.MemberIds.ToArray() : null", fallback);
        Assert.Contains("record.SystemId == system", fallback);
        Assert.Contains("ProcurementIdentityKnown: true, Fact: false, Kids: false", fallback);
        Assert.Contains("groupIds.AsSpan().SequenceEqual(hit.MemberIds)", fallback);
        Assert.Contains("CreateSummaryPlanClear(original, targets", fallback);
        Assert.Contains("ReferenceEquals(basis, _scopedSummaryFinancial)", fallback);
    }

    [Fact]
    public void PurchasedGroupClearUsesOnlyTheFrozenSystemOrSameNameAndUnitSelection()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        Assert.Contains("var groupedPlan = legalMainSystem || kpSystem || sameGroup", source);
        Assert.Contains("if (groupedPlan)", source);
        Assert.Contains("record.SystemId == system", source);
        Assert.Contains("MaterialsMerge.IdentityKey(record.Name, record.Unit) == priceKey", source);
        Assert.Contains("if (!InGroup(record)) continue;", source);
        Assert.Contains("if (!hasPurchase) return;", source);
        Assert.Contains("groupIds.AsSpan().SequenceEqual(hit.MemberIds)", source);
        Assert.Contains("hit.Unit == groupUnit", source);
    }

    [Fact]
    public void ClearingMaterialPricesUsesTheExactSystemOrSameNameAndUnitShownInSummary()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.WorkClear.cs");
        var clear = source[..source.IndexOf("private void AddScopedSummaryWorkClearItems", StringComparison.Ordinal)];
        Assert.Contains("var materialGroup = systemHeading || sameGroup", clear);
        Assert.Contains("MaterialsMerge.IdentityKey(row.Name, row.Unit) == materialKey", clear);
        Assert.Contains("ProcurementIdentityKnown: true, NativeProcurementId: null, Fact: false, Kids: false", clear);
        Assert.Contains("number.FormulaEvidence.Value is not null", clear);
        Assert.Contains("""field == "m_uprice" ? number.Value.Value is double amount && amount != 0d""", clear);
        Assert.Contains("hit.Name == name && hit.Unit == unit", clear);
        Assert.Contains("SummaryRatePlan(edit) : null, Current", clear);

        var writer = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("FromOwnedSummary(rows, SqlCostGroupMode.Same, name: plan.Name, unit: plan.Unit", writer);
        Assert.Contains("SummaryFullSameIds(plan.SummaryRows, [(plan.Name, plan.Unit)])", writer);
    }

    [Theory]
    [InlineData(SqlPositionNumericField.PurchasePrice, SqlCostGroupMode.System)]
    [InlineData(SqlPositionNumericField.SalePrice, SqlCostGroupMode.System)]
    [InlineData(SqlPositionNumericField.PurchasePrice, SqlCostGroupMode.Same)]
    [InlineData(SqlPositionNumericField.SalePrice, SqlCostGroupMode.Same)]
    public void ClearingMaterialGroupKeepsFormulaAndOtherPricesInOwnInverse(
        SqlPositionNumericField field, SqlCostGroupMode mode)
    {
        var column = SqlPositionNumericPolicy.Column(field);
        var formulaKey = SqlPositionNumericPolicy.FormulaTarget(field);
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        var originals = new[]
        {
            Row(15, 0d, true, field),
            Row(16, 42.375d, true, field, system: mode == SqlCostGroupMode.Same ? 21 : 14, name: " фланец "),
            Row(17, null, false, field)
        };
        SqlCostGroupOriginal GroupOf(long[] ids) => mode == SqlCostGroupMode.System
            ? SqlCostGroupOriginal.FromOwnedSummary(originals, mode, systemId: 14, fullGroupIds: ids)
            : SqlCostGroupOriginal.FromOwnedSummary(originals, mode, name: "Фланец", unit: "шт", fullGroupIds: ids);
        var group = GroupOf([15, 16, 17, 18]);
        var clear = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, originals.Reverse(),
            Guid.NewGuid(), session, originals.ToDictionary(cell => cell.PositionId, _ => string.Empty),
            Guid.NewGuid(), group, requireInEstimate: true);

        Assert.True(clear.RequiresOwnedSummarySaleJournalProof);
        Assert.False(clear.HasMarkupCostDependency);
        Assert.Contains(group.Evidence, clear.Intent.Expectations);
        var prices = clear.Intent.Changes.Where(change => change.Target.Field == column).ToArray();
        Assert.Equal(new long[] { 15, 16, 17 }, prices.Select(change => change.Target.Id));
        var cleared = SqlWriteValue.From(field == SqlPositionNumericField.SalePrice ? 0d : (double?)null);
        Assert.All(prices, change => Assert.Equal(cleared, change.Desired));
        var formulas = clear.Intent.Changes.Where(change => change.Target.Field == formulaKey).ToArray();
        Assert.Equal(new long[] { 15, 16, 17 }, formulas.Select(change => change.Target.Id));
        Assert.Equal(originals.Select(cell => cell.FormulaEvidence), formulas.Select(change => change.Expected));
        Assert.All(formulas, change => Assert.Equal(SqlWriteValue.From(null), change.Desired));
        Assert.All(clear.Intent.Changes, change =>
            Assert.Contains(change.Target.Field, new[] { column, formulaKey }));
        Assert.Throws<InvalidOperationException>(() => clear.Apply(null!, null!, clear.Intent));

        var confirmed = Confirm(clear);
        var after = new Dictionary<(long Id, string Field), SqlScopedNumericCell>();
        foreach (var cell in originals)
            after[(cell.PositionId, column)] = new(cell.Identity, field,
                cleared, SqlWriteValue.From(null));
        Assert.True(clear.MatchesOwnedReadback(confirmed.Receipt!, after));
        after[(16, column)] = new(originals[1].Identity, field,
            SqlWriteValue.From(Math.BitIncrement(42.375d)), SqlWriteValue.From(null));
        Assert.False(clear.MatchesOwnedReadback(confirmed.Receipt!, after));

        var undo = clear.CreateInverse(session, confirmed, Guid.NewGuid());
        Assert.True(undo.RequiresOwnedSummarySaleJournalProof);
        Assert.Contains(group.Evidence, undo.Intent.Expectations);
        Assert.Equal(originals.Select(cell => cell.Value.Value),
            undo.Intent.Changes.Where(change => change.Target.Field == column).Select(change => change.Desired.Value));
        Assert.Equal(originals.Select(cell => cell.FormulaEvidence),
            undo.Intent.Changes.Where(change => change.Target.Field == formulaKey).Select(change => change.Desired));
        Assert.Throws<InvalidOperationException>(() => undo.Apply(null!, null!, undo.Intent));
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(clear.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        Assert.DoesNotContain(redo.Intent.Changes, change => change.Target.Id == 18);
        Assert.Throws<SqlWriteDependencyException>(() => GroupOf([15, 16, 18]));
    }

    [Fact]
    public void SummaryScalarGroupStreamsItsPreimageInTheSameIdOrderAsTheReceiptDecoder()
    {
        var sql = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db", "SqlPurchasePriceWriteSql.cs"));
        var start = sql.IndexOf("if (preimageOnly)", StringComparison.Ordinal);
        var query = sql[start..sql.IndexOf("cmd.CommandText", start, StringComparison.Ordinal)];
        Assert.Contains("if ((summarySaleGroup || companyEstimateMaterialGroup) && hasFormula || clipboardPrice) sql.AppendLine(\"SELECT id,bp,bf FROM @actual ORDER BY id;\");",query);
        Assert.Contains("else if (summarySaleGroup || independentSummaryMarkup) sql.AppendLine(\"SELECT id,bp FROM @actual ORDER BY id;\");", query);
        Assert.Contains("reader.GetInt64(0) != change.Target.Id", sql);
        Assert.Contains("!witness.Matches(reader, 1, change.Expected)",sql);
        Assert.Contains("exactPreimageFormula && !witness.Matches(reader, 2, edit.Formulas.Expected)",sql);
        Assert.Contains("if (reader.Read() || reader.NextResult()) throw WrongPreimage();",sql);
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost, "work_cost")]
    [InlineData(SqlPositionNumericField.WorkSell, "work_sell")]
    public void ClearingAnExactVisibleSubsetPreservesNativeZeroNullAndOtherColumnsInOneInverse(
        SqlPositionNumericField field, string column)
    {
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        var originals = new[] { Row(15, 0d, false), Row(16, 42.375d, false), Row(17, null, false) }
            .Select(cell => new SqlScopedNumericCell(cell.Identity, field, cell.Value, SqlWriteValue.From(null))).ToArray();
        var group = SqlCostGroupOriginal.FromOwnedSummary(originals, SqlCostGroupMode.System,
            systemId: 14, fullGroupIds: [15, 16, 17, 18]);
        var mixed = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, originals.Reverse(), Guid.NewGuid(), session,
            originals.ToDictionary(cell => cell.PositionId, _ => string.Empty), Guid.NewGuid(), group, requireInEstimate: true);

        Assert.True(mixed.RequiresOwnedSummarySaleJournalProof);
        Assert.False(mixed.HasMarkupCostDependency);
        Assert.NotNull(mixed.Intent.AtomicGroupId);
        Assert.Equal(new long[] { 15, 16, 17 }, mixed.Intent.Changes.Select(x => x.Target.Id));
        Assert.All(mixed.Intent.Changes, change =>
        {
            Assert.Equal(column, change.Target.Field);
            Assert.Null(change.Desired.Value);
        });
        Assert.Contains(group.Evidence, mixed.Intent.Expectations);
        Assert.Throws<InvalidOperationException>(() => mixed.Apply(null!, null!, mixed.Intent));
        var receipt = Confirm(mixed);
        Assert.Equal(0d, receipt.Receipt!.Changes[0].Before.Value);
        Assert.Equal(42.375d, receipt.Receipt.Changes[1].Before.Value);
        Assert.Null(receipt.Receipt.Changes[2].Before.Value);
        var inverse = mixed.CreateInverse(session, receipt, Guid.NewGuid());
        Assert.Equal(originals.Select(cell => cell.Value.Value), inverse.Intent.Changes.Select(change => change.Desired.Value));
        Assert.All(inverse.Intent.Changes, change => Assert.Equal(column, change.Target.Field));
        Assert.True(inverse.RequiresOwnedSummarySaleJournalProof);
        Assert.Contains(group.Evidence, inverse.Intent.Expectations);
        Assert.Throws<InvalidOperationException>(() => mixed.CreateInverse(Guid.NewGuid(), receipt, Guid.NewGuid()));
        var redo = inverse.CreateInverse(session, Confirm(inverse), Guid.NewGuid());
        Assert.Equal(mixed.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        Assert.DoesNotContain(redo.Intent.Changes, change => change.Target.Id == 18);
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummary(
            originals, SqlCostGroupMode.System, systemId: 14, fullGroupIds: [15, 16, 18]));
    }

    [Fact]
    public void FilteredSystemOwnsMembershipWithSameCountReplacementButOnlyWritesVisibleId()
    {
        var cell=Row(15,null,true); var ab=Group(cell,SqlCostGroupMode.System,16); var ac=Group(cell,SqlCostGroupMode.System,19);
        var c=Build(cell,ab);
        Assert.True(SummaryCommandPolicy.CanEdit("system","m_uprice",false,false,1,0,false));
        Assert.False(SummaryCommandPolicy.CanEdit("system","m_uprice",false,false,1,0,true));
        Assert.Equal("fixture32_position_numeric",c.Kind);
        Assert.Equal(new long[]{15},ab.PositionIds.ToArray()); Assert.Equal(ab.PositionIds,ac.PositionIds);
        Assert.NotEqual(ab.Evidence,ac.Evidence); Assert.Contains(ab.Evidence,c.Intent.Expectations);
        Assert.All(c.Intent.Changes,x=>Assert.Equal(15L,x.Target.Id));
        var undo=c.CreateInverse(c.Intent.ClientSessionId,Confirm(c),Guid.NewGuid());
        var redo=undo.CreateInverse(c.Intent.ClientSessionId,Confirm(undo),Guid.NewGuid());
        Assert.Contains(ab.Evidence,undo.Intent.Expectations); Assert.Contains(ab.Evidence,redo.Intent.Expectations);
        Assert.Equal(cell.Value,undo.Intent.Changes.Single(x=>x.Target.Field=="price").Desired);
        Assert.Equal(cell.FormulaEvidence,undo.Intent.Changes.Single(x=>x.Target.Field=="formula_price").Desired);
        Assert.Equal(c.Intent.Changes.ToArray(),redo.Intent.Changes.ToArray());
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PublishedReceiptWouldDetectOneUlpAtSameDisplayedKopeck(bool noop)
    {
        var cell=Row(15,noop?44.25d:null,!noop); var c=Build(cell,Group(cell,SqlCostGroupMode.System,16)); var receipt=Confirm(c).Receipt!;
        Assert.Equal(noop,c.Intent.Changes.All(x=>x.Expected.Equals(x.Desired)));
        var exact=Row(15,44.25d,false); var changed=Row(15,Math.BitIncrement(44.25d),false);
        Assert.Equal($"{(double)exact.Value.Value!:F2}",$"{(double)changed.Value.Value!:F2}");
        var map=new Dictionary<(long,string),SqlScopedNumericCell>{{(15,"price"),exact}};
        Assert.True(c.MatchesOwnedReadback(receipt,map)); map[(15,"price")]=changed; Assert.False(c.MatchesOwnedReadback(receipt,map));
    }
    [Fact]
    public void SystemRequiresABoundActiveSelectorAndExactFullMembership()
    {
        var cell = Row(15, 44.25d, false);
        Assert.Throws<ArgumentException>(() => SqlCostGroupOriginal.FromOwnedSummary(
            [cell], SqlCostGroupMode.System, systemId: 0));
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummary(
            [cell], SqlCostGroupMode.System, systemId: 17));
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummary(
            [cell], SqlCostGroupMode.System, systemId: 14, fullGroupIds: [15, 16, 16]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummary(
            [cell], SqlCostGroupMode.System, systemId: 14, fullGroupIds: [16, 19]));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.SalePrice, true, true)]
    [InlineData(SqlPositionNumericField.WorkCost, true, true)]
    [InlineData(SqlPositionNumericField.WorkSell, true, true)]
    [InlineData(SqlPositionNumericField.PurchasePrice, true, true)]
    [InlineData(SqlPositionNumericField.PurchasePrice, false, false)]
    [InlineData(SqlPositionNumericField.SalePrice, false, false)]
    // Work fields have no stored formula, so their existing out_of_kp dependency
    // always binds them to the estimate even when the caller omits the flag.
    [InlineData(SqlPositionNumericField.WorkCost, false, true)]
    [InlineData(SqlPositionNumericField.WorkSell, false, true)]
    public void SystemProofAdmitsOnlyOwnedPriceFieldsInEstimate(SqlPositionNumericField field, bool inEstimate, bool expected)
    {
        var native = Row(15, 44.25d, false);
        var cell = new SqlScopedNumericCell(native.Identity, field, native.Value, SqlWriteValue.From(null));
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            Guid.NewGuid().ToString("N"), [cell], Guid.NewGuid(), Guid.NewGuid(), new Dictionary<long, string> { [15] = "44.25" },
            Guid.NewGuid(), Group(cell, SqlCostGroupMode.System, 16), requireInEstimate: inEstimate);
        Assert.Equal(expected, command.RequiresOwnedSummarySaleJournalProof);
        if (expected) Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost)]
    [InlineData(SqlPositionNumericField.WorkSell)]
    public void DirectSummaryWorkPriceRequiresTerminalJournalProof(SqlPositionNumericField field)
    {
        var native = Row(15, 44.25d, false);
        var cell = new SqlScopedNumericCell(native.Identity, field, native.Value, SqlWriteValue.From(null));
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"), cell,
            Guid.NewGuid(), Guid.NewGuid(), "55", requireInEstimate: true);
        Assert.False(command.RequiresOwnedSummarySaleJournalProof);
        Assert.True(command.RequiresOwnedSummaryWorkJournalProof);
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        var undo = command.CreateInverse(command.Intent.ClientSessionId, Confirm(command), Guid.NewGuid());
        Assert.True(undo.RequiresOwnedSummaryWorkJournalProof);
        Assert.Throws<InvalidOperationException>(() => undo.Apply(null!, null!, undo.Intent));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost,SqlPositionNumericField.WorkCost,false)]
    [InlineData(SqlPositionNumericField.WorkCost,SqlPositionNumericField.WorkSell,false)]
    [InlineData(SqlPositionNumericField.WorkSell,SqlPositionNumericField.WorkCost,false)]
    [InlineData(SqlPositionNumericField.WorkSell,SqlPositionNumericField.WorkSell,false)]
    [InlineData(SqlPositionNumericField.WorkCost,SqlPositionNumericField.WorkCost,true)]
    [InlineData(SqlPositionNumericField.WorkCost,SqlPositionNumericField.WorkSell,true)]
    [InlineData(SqlPositionNumericField.WorkSell,SqlPositionNumericField.WorkCost,true)]
    [InlineData(SqlPositionNumericField.WorkSell,SqlPositionNumericField.WorkSell,true)]
    public void DistinctOrdinarySystemWorkGroupsUseTheExactNativeFieldScopes(
        SqlPositionNumericField firstField,SqlPositionNumericField nextField,bool filtered)
    {
        const long contract=12,owner=13,systemA=14,systemB=24;
        var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        (SqlPurchasePriceKeyCommand Command,SqlWritePreparedCommand Prepared,SqlScopedNumericCell[] Originals)
            Make(long system,long[] ids,SqlPositionNumericField field,string input)
        {
            // The planning fields have no formula key. Reuse the same native
            // identity fixture as the existing direct/group planning tests.
            var cells=ids.Select((id,i)=>
            {
                var native=Row(id,i==0?null:0d,false,system:system,name:"P"+id);
                return new SqlScopedNumericCell(native.Identity,field,native.Value,SqlWriteValue.From(null));
            }).ToArray();
            Assert.All(cells,c=>Assert.Null(c.FormulaEvidence.Value));
            long[] full=filtered?[..ids,system+100]:ids;
            var group=SqlCostGroupOriginal.FromOwnedSummary(cells,SqlCostGroupMode.System,systemId:system,fullGroupIds:full);
            var writer=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,cells,Guid.NewGuid(),session,
                cells.ToDictionary(c=>c.PositionId,_=>input),Guid.NewGuid(),group,requireInEstimate:true);
            Assert.True(writer.RequiresOwnedSummarySaleJournalProof);
            Assert.True(writer.MatchesOwnedGroupComposition(ids));
            Assert.Contains(group.Evidence,writer.Intent.Expectations);
            Assert.Equal(system,writer.OwnedSummarySystemWorkId);
            Assert.Equal(!filtered,writer.IsOwnedSummarySystemWorkGroup);
            Assert.True(writer.MatchesOwnedSummarySystemWorkSelection(system,ids,full));
            Assert.False(writer.MatchesOwnedSummarySystemWorkSelection(system+1,ids,full));
            Assert.False(writer.MatchesOwnedSummarySystemWorkSelection(system,ids,full.Append(999L)));
            Assert.False(writer.MatchesOwnedSummarySystemWorkSelection(system,ids.Take(1),full));
            if(filtered)Assert.False(writer.MatchesOwnedSummarySystemWorkSelection(system,ids,ids));
            return (writer,SqlWriteExecutor.Prepare(writer.Intent,writer),cells);
        }
        var a=Make(systemA,[15,16],firstField,"7");
        var b=Make(systemB,[25,26],nextField,"9");
        Assert.Empty(a.Command.PositionIds.Intersect(b.Command.PositionIds));
        Assert.Empty(a.Command.Intent.Changes.Select(x=>x.Target).Intersect(b.Command.Intent.Changes.Select(x=>x.Target)));
        Assert.False(a.Prepared.DomainScope.ConflictsWith(b.Prepared.DomainScope));
        Assert.False(b.Prepared.DomainScope.ConflictsWith(a.Prepared.DomainScope));
        Assert.False(a.Prepared.ExecutionScope.ConflictsWith(b.Prepared.ExecutionScope));

        // The real domain plans share owner state/structure/membership and
        // exact selector expectations, not an exclusive document-wide total.
        // Count and compare every intersecting resource, not just write keys.
        var common=a.Prepared.DomainScope.Requests.Join(b.Prepared.DomainScope.Requests,
            x=>x.Key,x=>x.Key,(x,y)=>(Left:x,Right:y)).ToArray();
        Assert.All(common,p=>
        {
            Assert.Equal(SqlWriteLockMode.Shared,p.Left.Mode);
            Assert.Equal(SqlWriteLockMode.Shared,p.Right.Mode);
        });
        var commonKeys=new HashSet<SqlWriteScopeKey>{
            new(SqlWriteEntity.Object,owner,SqlWriteScopeRole.State),
            new(SqlWriteEntity.Object,owner,SqlWriteScopeRole.Field,"archived"),
            new(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.State),
            new(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.Structure),
            new(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.Membership)
        };
        foreach(var field in new[]{"object_id","kind","form","company_id","agreement_id","annex_number",
            "agreement_mapping_present","stage_rest","stage_of","base_contract_id","kp_archived","display_group"})
            commonKeys.Add(new(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.Field,field));
        if(SqlPositionNumericPolicy.RequiresUnsigned(firstField)&&SqlPositionNumericPolicy.RequiresUnsigned(nextField))
            commonKeys.Add(new(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.Field,"locked"));
        Assert.True(commonKeys.SetEquals(common.Select(p=>p.Left.Key)),
            "Actual shared intersection: "+string.Join(", ",common.Select(p=>p.Left.Key.Resource)));
        foreach(var current in new[]{a,b})
        {
            Assert.Equal(2,current.Command.Intent.Changes.Count);
            Assert.All(current.Command.Intent.Changes,change=>Assert.Contains(current.Prepared.DomainScope.Requests,
                r=>r.Key==SqlWriteScopeKey.ForField(change.Target)&&r.Mode==SqlWriteLockMode.Exclusive));
        }

        // Real source protection keys (structural owners, state and form).
        // Construct the opposing exclusive resource directly to check the
        // native groups' conflict semantics, not to simulate a SQL write.
        SqlWriteScopePlan Exclusive(SqlWriteEntity entity,long id,SqlWriteScopeRole role,string? field=null)=>
            new([new(new(entity,id,role,field),SqlWriteLockMode.Exclusive)]);
        foreach(var guard in new[]{
            Exclusive(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.State),
            Exclusive(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.Structure),
            Exclusive(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.Membership),
            Exclusive(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.Field,"form")})
        {
            Assert.True(a.Prepared.DomainScope.ConflictsWith(guard));
            Assert.True(b.Prepared.DomainScope.ConflictsWith(guard));
        }
        var moveSystemA=Exclusive(SqlWriteEntity.System,systemA,SqlWriteScopeRole.Structure);
        Assert.True(a.Prepared.DomainScope.ConflictsWith(moveSystemA));
        Assert.False(b.Prepared.DomainScope.ConflictsWith(moveSystemA));
        var same=Make(systemA,[15,16],firstField,"11");
        Assert.True(a.Prepared.DomainScope.ConflictsWith(same.Prepared.DomainScope));
        var oppositeField=firstField==SqlPositionNumericField.WorkCost?SqlPositionNumericField.WorkSell:SqlPositionNumericField.WorkCost;
        var overlapping=Make(systemA,[15,16],oppositeField,"11");
        // Even when these exact different field locks are compatible, this
        // input lane needs a separate full-member disjointness witness.
        Assert.False(a.Prepared.DomainScope.ConflictsWith(overlapping.Prepared.DomainScope));
        Assert.Equal(new[]{15L,16L},a.Command.PositionIds.Intersect(overlapping.Command.PositionIds).Order());

        // Both actual immutable group receipts retain all their physical
        // originals and independently restore null vs zero. No scalar
        // AdvanceOwnedLogical or first-ID shortcut is a group proof.
        var ownA=Confirm(a.Command);var ownB=Confirm(b.Command);
        var all=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var item in new[]{(a,ownA),(b,ownB)})
        {
            var write=item.Item1.Command;var column=SqlPositionNumericPolicy.Column(write.Field);
            foreach(var original in item.Item1.Originals)
            {
                var change=item.Item2.Receipt!.Changes.Single(x=>x.Target.Id==original.PositionId);
                all.Add((original.PositionId,column),new(original.Identity,write.Field,change.After,SqlWriteValue.From(null)));
            }
        }
        Assert.True(a.Command.MatchesOwnedReadback(ownA.Receipt!,all));
        Assert.True(b.Command.MatchesOwnedReadback(ownB.Receipt!,all));
        Assert.False(a.Command.MatchesOwnedReadback(ownB.Receipt!,all));
        var undoA=a.Command.CreateInverse(session,ownA,Guid.NewGuid());
        var undoB=b.Command.CreateInverse(session,ownB,Guid.NewGuid());
        Assert.All(new[]{undoA,undoB},undo=>
        {
            Assert.True(undo.RequiresOwnedSummarySaleJournalProof);
            Assert.Null(undo.Intent.Changes[0].Desired.Value);
            Assert.Equal(0d,undo.Intent.Changes[1].Desired.Value);
        });
        Assert.False(SqlWriteExecutor.Prepare(undoA.Intent,undoA).DomainScope.ConflictsWith(
            SqlWriteExecutor.Prepare(undoB.Intent,undoB).DomainScope));
        Assert.Throws<InvalidOperationException>(()=>b.Command.CreateInverse(Guid.NewGuid(),ownB,Guid.NewGuid()));
        var moved=Row(26,9d,false,system:99,name:"P26");
        all[(26,SqlPositionNumericPolicy.Column(nextField))]=new(moved.Identity,nextField,moved.Value,SqlWriteValue.From(null));
        Assert.False(b.Command.MatchesOwnedReadback(ownB.Receipt!,all));
        Assert.True(a.Command.MatchesOwnedReadback(ownA.Receipt!,all));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost,false)]
    [InlineData(SqlPositionNumericField.WorkCost,true)]
    [InlineData(SqlPositionNumericField.WorkSell,false)]
    [InlineData(SqlPositionNumericField.WorkSell,true)]
    public void OwnedSystemMembershipSqlBoundsTheCompleteGroupAndInverse(SqlPositionNumericField field,bool filtered)
    {
        var cells=new[]{Row(15,null,false,field:field,name:"Panel"),Row(16,0d,false,field:field,name:"Panel"),
            Row(18,9d,false,field:field,name:"Panel")};
        var ids=new[]{15L,16L,18L};
        long[] full=filtered?[15L,16L,17L,18L]:ids;
        var group=SqlCostGroupOriginal.FromOwnedSummary(cells,SqlCostGroupMode.System,systemId:14,fullGroupIds:full);
        using var sql=new Microsoft.Data.SqlClient.SqlCommand();
        var query=group.BindOwnedSummarySystemMembership(sql);
        Assert.Equal(full.Length+1,(int)sql.Parameters["@groupScanLimit"].Value);
        Assert.Equal(14L,(long)sql.Parameters["@system"].Value);
        Assert.Equal(12L,(long)sql.Parameters["@contract"].Value);
        Assert.Equal(SqlPositionNumericPolicy.RequiresUnsigned(field),(bool)sql.Parameters["@unsigned"].Value);
        Assert.Equal(8192,(int)sql.Parameters["@groupKeyBytes"].Value);
        Assert.Contains("SELECT TOP (@groupScanLimit) p.id,p.system_id,pm.epoch,",query);
        Assert.Contains("DATALENGTH(p.name)>@groupKeyBytes OR DATALENGTH(p.unit)>@groupKeyBytes",query);
        Assert.Contains("THEN 1 ELSE 0 END AS bit) AS oversized_key",query);
        Assert.Contains("WHERE pm.id=1 AND pm.protocol_version=2 AND sy.contract_id=@contract AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0",query);
        Assert.Contains("AND sy.id=@system",query);
        Assert.Contains("AND (@unsigned=0 OR EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.id=sy.contract_id AND c.locked=0))",query);
        Assert.Contains("ORDER BY p.id",query);
        Assert.DoesNotContain("LEFT JOIN",query);
        Assert.DoesNotContain("dbo.procurement",query);
        Assert.DoesNotContain("@system IS NULL",query);
        Assert.DoesNotContain("@readNames",query);
        Assert.DoesNotContain("THEN p.name",query);

        var session=Guid.NewGuid();
        var command=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Guid.NewGuid().ToString("N"),cells,Guid.NewGuid(),session,
            ids.ToDictionary(id=>id,_=>"7"),Guid.NewGuid(),group,requireInEstimate:true);
        Assert.Equal(ids,command.PositionIds);
        var inverse=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        var retained=typeof(SqlPurchasePriceKeyCommand).GetField("displayGroup",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(inverse);
        Assert.Same(group,retained);
        Assert.Equal(ids,inverse.PositionIds);
        using var undoSql=new Microsoft.Data.SqlClient.SqlCommand();
        Assert.Equal(query,((SqlCostGroupOriginal)retained!).BindOwnedSummarySystemMembership(undoSql));
        Assert.Equal(full.Length+1,(int)undoSql.Parameters["@groupScanLimit"].Value);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("missing-hidden")]
    [InlineData("wrong-hidden")]
    [InlineData("extra")]
    [InlineData("duplicate")]
    [InlineData("unordered")]
    [InlineData("wrong-system")]
    [InlineData("stale-epoch")]
    [InlineData("empty-epoch")]
    [InlineData("oversized-hidden")]
    [InlineData("invalid-flag")]
    [InlineData("empty")]
    [InlineData("extra-result")]
    [InlineData("wrong-shape")]
    public void OwnedSystemMembershipDecoderRequiresEveryHiddenIdAndNativeWitness(string mode)
    {
        var cells=new[]{Row(15,null,false,field:SqlPositionNumericField.WorkSell),
            Row(16,0d,false,field:SqlPositionNumericField.WorkSell),Row(18,9d,false,field:SqlPositionNumericField.WorkSell)};
        var group=SqlCostGroupOriginal.FromOwnedSummary(cells,SqlCostGroupMode.System,systemId:14,fullGroupIds:[15L,16L,17L,18L]);
        var epoch=cells[0].Identity.ProtocolEpoch;
        var data=new long[]{15,16,17,18}.Select(id=>new object?[]{id,14L,epoch,false}).ToArray();
        if(mode=="wrong-hidden")data[2][0]=19L;
        if(mode=="wrong-system")data[2][1]=99L;
        if(mode=="stale-epoch")data[2][2]=Guid.NewGuid();
        if(mode=="empty-epoch")data[2][2]=Guid.Empty;
        if(mode=="oversized-hidden")data[2][3]=true;
        if(mode=="invalid-flag")data[2][3]=null;
        if(mode=="missing-hidden")data=[data[0],data[1],data[3]];
        if(mode=="duplicate")data=[data[0],data[1],data[1],data[2],data[3]];
        if(mode=="unordered")(data[1],data[2])=(data[2],data[1]);
        if(mode=="extra")data=[..data,[19L,14L,epoch,false]];
        if(mode=="empty")data=[];
        var names=new[]{"id","system_id","epoch","oversized_key"};
        var sets=new List<(string[],object?[][])>{(mode=="wrong-shape"?names[..^1]:names,data)};
        if(mode=="extra-result")sets.Add((["extra"],[]));
        using var reader=ScriptedReader.Of(sets.ToArray());
        if(mode=="exact")Assert.Equal(epoch,group.ReadCurrentResult(reader));
        else if(mode=="wrong-shape")Assert.Throws<InvalidDataException>(()=>group.ReadCurrentResult(reader));
        else Assert.Throws<SqlWriteDependencyException>(()=>group.ReadCurrentResult(reader));
    }

    [Theory]
    [InlineData(4096,true)]
    [InlineData(4097,false)]
    public void BoundedSystemBudgetMatchesGenericUtf16LengthGuard(int characters,bool accepted)
    {
        var cell=Row(15,null,false,field:SqlPositionNumericField.WorkSell,name:"P");
        var unit=(string)cell.Identity.Unit.Value!;
        var header=SqlCostGroupOriginal.FromOwnedSummary([cell],SqlCostGroupMode.System,systemId:14,fullGroupIds:[15L,16L]);
        // Other modes remain on the existing six-column name/unit decoder.
        var generic=SqlCostGroupOriginal.FromOwnedSummary([cell],SqlCostGroupMode.Same,name:"P",unit:unit,fullGroupIds:[15L,16L]);
        using var unsupported=new Microsoft.Data.SqlClient.SqlCommand();
        Assert.Throws<ArgumentException>(()=>generic.BindOwnedSummarySystemMembership(unsupported));
        var epoch=cell.Identity.ProtocolEpoch;
        string raw="P"+new string(' ',characters-1);
        using var legacy=ScriptedReader.Of((["id","system_id","name","unit","supplier","epoch"],
            [[15L,14L,"P",unit,null,epoch],[16L,14L,raw,unit,null,epoch]]));
        // The narrow SQL transmits the exact limit bit, not the LOB. Native
        // nvarchar DATALENGTH counts two bytes per UTF-16 code unit, including
        // trailing whitespace; the old reader's GetChars returned raw length.
        bool tooLong=System.Text.Encoding.Unicode.GetByteCount(raw)>8192;
        using var bounded=ScriptedReader.Of((["id","system_id","epoch","oversized_key"],
            [[15L,14L,epoch,false],[16L,14L,epoch,tooLong]]));
        if(accepted)
        {
            Assert.Equal(epoch,generic.ReadCurrentResult(legacy));
            Assert.Equal(epoch,header.ReadCurrentResult(bounded));
        }
        else
        {
            Assert.Throws<SqlWriteDependencyException>(()=>generic.ReadCurrentResult(legacy));
            Assert.Throws<SqlWriteDependencyException>(()=>header.ReadCurrentResult(bounded));
        }
    }

    [Fact]
    public void BoundedSystemReadDoesNotAdmitSupplierOrSummaryAllSelectors()
    {
        var cell=Row(15,null,false,field:SqlPositionNumericField.WorkSell,name:"P");
        var unit=(string)cell.Identity.Unit.Value!;var epoch=cell.Identity.ProtocolEpoch;
        var full=SqlCostGroupOriginal.FromOwnedSummary([cell],SqlCostGroupMode.SummaryAll);
        var supplier=SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost([cell],"Vendor",
            new Dictionary<long,SqlCostGroupOriginal.SummarySupplierMember>{{15,new(81,7,"native")},{16,new(82,7,"native")}});
        using var rejectedSql=new Microsoft.Data.SqlClient.SqlCommand();
        Assert.Throws<ArgumentException>(()=>full.BindOwnedSummarySystemMembership(rejectedSql));
        Assert.Throws<ArgumentException>(()=>supplier.BindOwnedSummarySystemMembership(rejectedSql));
        Assert.Empty(rejectedSql.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>());
        using var ordinary=ScriptedReader.Of((["id","system_id","name","unit","supplier","epoch"],[[15L,14L,null,null,null,epoch]]));
        Assert.Equal(epoch,full.ReadCurrentResult(ordinary));
        // The supplier selector owns physical procurement/supplier membership;
        // source and invoice fact are no longer fields of this result shape.
        string[] names=["id","system_id","name","unit","supplier","epoch","procurement","supplier_id"];
        object?[] a=[15L,14L,"P",unit,"Vendor",epoch,81L,7L];
        object?[] b=[16L,14L,"P",unit,"Vendor",epoch,82L,7L];
        using var exact=ScriptedReader.Of((names,[a,b]));
        Assert.Equal(epoch,supplier.ReadCurrentResult(exact));
        b[6]=83L; // same visible supplier caption, different physical procurement record
        using var stale=ScriptedReader.Of((names,[a,b]));
        Assert.Throws<SqlWriteDependencyException>(()=>supplier.ReadCurrentResult(stale));
        b[6]=82L; b[7]=8L; // same visible caption, different native supplier identity
        using var wrongSupplier=ScriptedReader.Of((names,[a,b]));
        Assert.Throws<SqlWriteDependencyException>(()=>supplier.ReadCurrentResult(wrongSupplier));
        string[] retiredNames=[..names,"source","fact"];
        object?[] retiredA=[..a,"native",null];
        object?[] retiredB=[..b,"native",null];
        using var retired=ScriptedReader.Of((retiredNames,[retiredA,retiredB]));
        Assert.Throws<System.IO.InvalidDataException>(()=>supplier.ReadCurrentResult(retired));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost,SqlCostGroupMode.System,false,true)]
    [InlineData(SqlPositionNumericField.WorkSell,SqlCostGroupMode.System,false,true)]
    [InlineData(SqlPositionNumericField.WorkCost,SqlCostGroupMode.System,true,false)]
    [InlineData(SqlPositionNumericField.WorkSell,SqlCostGroupMode.System,true,false)]
    [InlineData(SqlPositionNumericField.WorkCost,SqlCostGroupMode.Same,false,false)]
    [InlineData(SqlPositionNumericField.SalePrice,SqlCostGroupMode.System,false,false)]
    [InlineData(SqlPositionNumericField.SalePrice,SqlCostGroupMode.System,true,false)]
    public void OnlyCompleteSystemWorkSelectorsOwnTheDistinctReadbackMarker(SqlPositionNumericField field,
        SqlCostGroupMode mode,bool filtered,bool expected)
    {
        var row=Row(15,4d,false,name:"P");
        var cell=new SqlScopedNumericCell(row.Identity,field,row.Value,SqlWriteValue.From(null));
        var group=mode==SqlCostGroupMode.System
            ?SqlCostGroupOriginal.FromOwnedSummary([cell],mode,systemId:14,fullGroupIds:filtered?new[]{15L,16L}:null)
            :SqlCostGroupOriginal.FromOwnedSummary([cell],mode,name:"P",unit:cell.Identity.Unit.Value as string);
        var command=Build(cell,group);
        Assert.Equal(expected,command.IsOwnedSummarySystemWorkGroup);
        Assert.Equal(expected || filtered && mode==SqlCostGroupMode.System &&
            field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell)?14L:(long?)null,command.OwnedSummarySystemWorkId);
        var filteredDisplay=filtered && mode==SqlCostGroupMode.System && field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell);
        Assert.Equal(filteredDisplay,command.MatchesOwnedFilteredSummarySystemWorkGroup(14,[15L]));
        Assert.False(command.MatchesOwnedFilteredSummarySystemWorkGroup(99,[15L]));
        Assert.False(command.MatchesOwnedFilteredSummarySystemWorkGroup(14,[16L]));
        Assert.False(command.MatchesOwnedFilteredSummarySystemWorkGroup(14,[15L,16L]));
        var inverse=command.CreateInverse(command.Intent.ClientSessionId,Confirm(command),Guid.NewGuid());
        Assert.Equal(expected,inverse.IsOwnedSummarySystemWorkGroup);
        Assert.Equal(command.OwnedSummarySystemWorkId,inverse.OwnedSummarySystemWorkId);
        Assert.Equal(filteredDisplay,inverse.MatchesOwnedFilteredSummarySystemWorkGroup(14,[15L]));
        Assert.Equal(command.HasDisplayedGroup,inverse.HasDisplayedGroup);
    }


    // Domain contract only: WPF/SQL must also exercise two gestures before A's ACK.
    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost,SqlCostGroupMode.System,false,false)]
    [InlineData(SqlPositionNumericField.WorkSell,SqlCostGroupMode.System,true,false)]
    [InlineData(SqlPositionNumericField.WorkCost,SqlCostGroupMode.Same,true,true)]
    [InlineData(SqlPositionNumericField.WorkCost,SqlCostGroupMode.System,false,true)]
    [InlineData(SqlPositionNumericField.WorkSell,SqlCostGroupMode.Same,false,true)]
    public void RepeatedLiteralWorkMustChainTheExactSameSelectorAndNativeOperands(
        SqlPositionNumericField field,SqlCostGroupMode mode,bool filtered,bool company)
    {
        var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        long[] full=filtered?[15L,16L,17L]:[15L,16L];
        SqlPurchasePriceKeyCommand Write(double? left,double? right,string input,long[] members,Guid actor,long? companyId)
        {
            SqlScopedNumericCell Cell(long id,double? value)
            {
                var cell=Row(id,value,false,field,name:"Panel");var identity=cell.Identity;
                if(companyId is long co)identity=identity.WithNumericOwner(new(12,13,identity.ProtocolEpoch,"","kp",co,null,null,"",null,null,null,false,true));
                return new(identity,field,cell.Value,SqlWriteValue.From(null));
            }
            SqlScopedNumericCell[] cells=[Cell(15,left),Cell(16,right)];
            var group=mode==SqlCostGroupMode.System
                ?SqlCostGroupOriginal.FromOwnedSummary(cells,mode,systemId:14,fullGroupIds:members)
                :SqlCostGroupOriginal.FromOwnedSummary(cells,mode,name:"Panel",unit:(string)cells[0].Identity.Unit.Value!,fullGroupIds:members);
            return SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,cells,Guid.NewGuid(),actor,
                cells.ToDictionary(c=>c.PositionId,_=>input),Guid.NewGuid(),group,requireInEstimate:true);
        }
        long? owner=company?2L:null;
        // A changes the first native NULL to zero but preserves the second member's real zero.
        var a=Write(null,0d,"0",full,session,owner);
        var b=Write(0d,0d,"9",full,session,owner);
        Assert.True(a.IsIndependentSummaryWorkGroup && b.IsIndependentSummaryWorkGroup);
        Assert.False(b.CanComposeIndependentSummaryGroupWith(a));
        Assert.False(Write(null,0d,"9",full,session,owner).FollowsOwnedSummaryGroup(a));
        Assert.False(Write(0d,0d,"9",[..full,99L],session,owner).FollowsOwnedSummaryGroup(a));
        Assert.False(Write(0d,0d,"9",full,Guid.NewGuid(),owner).FollowsOwnedSummaryGroup(a));
        Assert.False(Write(0d,0d,"9",full,session,company?3L:2L).FollowsOwnedSummaryGroup(a));
        Assert.True(b.FollowsOwnedSummaryGroup(a));
        var net=SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([a,b]);
        Assert.NotNull(net);
        Assert.Collection(net!.OrderBy(c=>c.Target.Id),
            c=>{Assert.Equal(15L,c.Target.Id);Assert.Null(c.Expected.Value);Assert.Equal(9d,c.Desired.Value);},
            c=>{Assert.Equal(16L,c.Target.Id);Assert.Equal(0d,c.Expected.Value);Assert.Equal(9d,c.Desired.Value);});
        var zero=Write(9d,9d,"0",full,session,owner);
        var clear=Write(0d,0d,"",full,session,owner);
        Assert.True(zero.FollowsOwnedSummaryGroup(b));
        Assert.True(clear.FollowsOwnedSummaryGroup(zero));
        Assert.False(clear.FollowsOwnedSummaryGroup(b));
        Assert.All(zero.ProjectOwnedSummaryGroupNumbers()!,cell=>Assert.Equal(0d,cell.Value.Value));
        Assert.All(clear.ProjectOwnedSummaryGroupNumbers()!,cell=>Assert.Null(cell.Value.Value));
        var back=SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([a,b,zero,clear]);
        Assert.NotNull(back);
        Assert.Collection(back!.OrderBy(c=>c.Target.Id),
            c=>{Assert.Null(c.Expected.Value);Assert.Null(c.Desired.Value);},
            c=>{Assert.Equal(0d,c.Expected.Value);Assert.Null(c.Desired.Value);});
        var sparse=SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseCohorts([a,b]);
        if(company && !filtered)
        {
            Assert.Equal(new[]{a,b},Assert.Single(sparse!));
            Assert.Equal(new[]{a,b,zero},SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups([a,b,zero]));
            Assert.Null(SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups([b,a]));
            Assert.Null(SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups([a,Write(null,0d,"9",full,session,owner)]));
            Assert.Null(SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups([a,Write(0d,0d,"9",full,Guid.NewGuid(),owner)]));
            Assert.Null(SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups([a,Write(0d,0d,"9",full,session,3L)]));
            Assert.Null(SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups([a,Write(0d,0d,"9",[..full,99L],session,owner)]));
            Assert.Null(SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups([a,a]));
            Assert.Null(SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups([a,b,zero,clear])); // terminal NULL keeps existing full reader
            Assert.True(a.MatchesCompanySystemWorkSparseReceipt(Confirm(a).Receipt!,session));
            Assert.False(a.MatchesCompanySystemWorkSparseReceipt(Confirm(b).Receipt!,session));
            // Real own history adapter for returning to the previously
            // confirmed non-NULL rate. The initial inverse restoring NULL
            // still uses the established full reader.
            var inverse=b.CreateInverse(session,Confirm(b),Guid.NewGuid());
            Assert.True(inverse.MatchesCompanySystemWorkSparseHistoryReceipt(Confirm(inverse).Receipt!,session));
            Assert.False(inverse.MatchesCompanySystemWorkSparseHistoryReceipt(Confirm(b).Receipt!,session));
            Assert.False(inverse.MatchesCompanySystemWorkSparseHistoryReceipt(Confirm(inverse).Receipt!,Guid.NewGuid()));
            var original=a.CreateInverse(session,Confirm(a),Guid.NewGuid());
            Assert.False(original.MatchesCompanySystemWorkSparseHistoryReceipt(Confirm(original).Receipt!,session));
        }
        else Assert.Null(sparse);
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost,false)]
    [InlineData(SqlPositionNumericField.WorkSell,false)]
    [InlineData(SqlPositionNumericField.WorkCost,true)]
    [InlineData(SqlPositionNumericField.WorkSell,true)]
    public void CompleteSystemLiteralWorkCanInterleaveOppositeKeysButChainsOnlyItsOwnConfirmedField(
        SqlPositionNumericField first,bool company)
    {
        var opposite=first==SqlPositionNumericField.WorkCost?SqlPositionNumericField.WorkSell:SqlPositionNumericField.WorkCost;
        var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        long? owner=company?2L:null;
        SqlScopedNumericCell Cell(long id,SqlPositionNumericField field,double? value,long? companyId)
        {
            var cell=Row(id,value,false,field,name:"Panel");
            var identity=companyId is long co?cell.Identity.WithNumericOwner(
                new(12,13,cell.Identity.ProtocolEpoch,"","kp",co,null,null,"",null,null,null,false,true)):cell.Identity;
            return new(identity,field,cell.Value,SqlWriteValue.From(null));
        }
        SqlPurchasePriceKeyCommand Write(SqlPositionNumericField field,double? left,double? right,string input,
            SqlCostGroupMode mode=SqlCostGroupMode.System,long[]? full=null,Guid? actor=null,long? foreignCompany=null,Guid? atom=null)
        {
            SqlScopedNumericCell[] cells=[Cell(15,field,left,foreignCompany??owner),Cell(16,field,right,foreignCompany??owner)];
            var group=mode==SqlCostGroupMode.System
                ?SqlCostGroupOriginal.FromOwnedSummary(cells,mode,systemId:14,fullGroupIds:full??[15L,16L])
                :SqlCostGroupOriginal.FromOwnedSummary(cells,mode,name:"Panel",unit:"шт",fullGroupIds:full??[15L,16L]);
            return SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,cells,Guid.NewGuid(),actor??session,
                cells.ToDictionary(c=>c.PositionId,_=>input),atom??Guid.NewGuid(),group,requireInEstimate:true);
        }
        var a=Write(first,null,0d,"7");
        var b=Write(opposite,null,0d,"9");
        var c=Write(first,7d,7d,"0");
        var clear=Write(first,0d,0d,"");
        Assert.All(new[]{a,b,c,clear},writer=>Assert.True(writer.IsOrderedCompleteSummarySystemWorkRate));
        Assert.True(b.CanComposeIndependentSummaryGroupWith(a));
        Assert.True(c.CanComposeIndependentSummaryGroupWith(b));
        Assert.True(c.FollowsOwnedSummaryGroup(a));
        Assert.False(c.FollowsOwnedSummaryGroup(b));
        ContractCellSaveQueue.Receipt Ack(SqlPurchasePriceKeyCommand writer)=>
            new(true,"",null){ScopedIntent=writer.Intent,ScopedResult=Confirm(writer)};
        Assert.True(c.FollowsConfirmedOwnedSummaryGroup(a,Ack(a)));
        Assert.False(c.FollowsConfirmedOwnedSummaryGroup(b,Ack(b)));
        Assert.False(c.FollowsConfirmedOwnedSummaryGroup(a,Ack(b)));
        Assert.Equal(new[]{a,b,c},Assert.Single(SqlPurchasePriceKeyCommand.IndependentSummaryGroupCohorts(
            [a,b,c],includeOrderedMaterialPrices:true)!));
        var net=SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([a,b,c]);
        Assert.NotNull(net);
        Assert.Equal(4,net!.Length);
        foreach(var change in net)
        {
            if(change.Target.Id==15)Assert.Null(change.Expected.Value);
            else Assert.Equal(0d,change.Expected.Value);
            Assert.Equal(change.Target.Field==SqlPositionNumericPolicy.Column(first)?0d:9d,change.Desired.Value);
        }
        var terminal=SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([a,b,c,clear]);
        Assert.NotNull(terminal);
        Assert.All(terminal!.Where(change=>change.Target.Field==SqlPositionNumericPolicy.Column(first)),
            change=>Assert.Null(change.Desired.Value));
        Assert.Null(SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups([a,b,c]));
        Assert.Null(SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([a,b,Write(first,null,0d,"0")]));
        Assert.Null(SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([a,b,Write(first,7d,7d,"0",actor:Guid.NewGuid())]));
        Assert.Null(SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([a,b,Write(first,7d,7d,"0",foreignCompany:company?3L:2L)]));
        Assert.Null(SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([a,b,Write(first,7d,7d,"0",atom:b.Intent.AtomicGroupId)]));
        Assert.Null(SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([a,b,Write(first,7d,7d,"0",full:[15L,16L,17L])]));
        foreach(var mode in new[]{SqlCostGroupMode.System,SqlCostGroupMode.Same})
        {
            long[] full=mode==SqlCostGroupMode.System?[15L,16L,17L]:[15L,16L];
            Assert.Null(SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([
                Write(first,null,0d,"7",mode,full),Write(opposite,null,0d,"9",mode,full),
                Write(first,7d,7d,"0",mode,full)]));
        }
        var pairs=new[]{15L,16L}.Select(id=>(Sell:Cell(id,SqlPositionNumericField.WorkSell,0d,owner),
            Cost:Cell(id,SqlPositionNumericField.WorkCost,7d,owner))).ToArray();
        var markup=SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(nonce,pairs,Guid.NewGuid(),session,10m,Guid.NewGuid(),
            SqlCostGroupOriginal.FromOwnedSummary(pairs.Select(p=>p.Sell).ToArray(),SqlCostGroupMode.System,systemId:14,fullGroupIds:[15L,16L]));
        Assert.False(markup.IsOrderedCompleteSummarySystemWorkRate);
        Assert.Null(SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges([a,markup,c]));
    }

    [Theory]
    [InlineData(SqlCostGroupMode.System)]
    [InlineData(SqlCostGroupMode.Same)]
    public void CompanyRepeatedWorkSparseUsesAllOwnReceiptsButOnlyTerminalNativeOperands(SqlCostGroupMode mode)
    {
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        long[] ids=[15,16];var epoch=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        var owner=new SqlSectionIdentity(12,13,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var operands=new Dictionary<long,SqlMaterialMarkupOriginal>();
        void Put(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        Put(SqlWriteEntity.Object,13,"archived",false);Put(SqlWriteEntity.Contract,12,"name","KP");
        Put(SqlWriteEntity.Contract,12,"kind","kp");Put(SqlWriteEntity.Contract,12,"stage_of",null);
        Put(SqlWriteEntity.System,14,"contract_id",12L);Put(SqlWriteEntity.System,14,"stage_sys_src",null);Put(SqlWriteEntity.System,14,"name","system");
        foreach(var id in ids)
        {
            using var table=new System.Data.DataTable();
            Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
                typeof(double),typeof(string),typeof(string),typeof(string),typeof(double),typeof(string),typeof(long),typeof(double),typeof(long)];
            for(var i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
            table.Rows.Add(epoch,14L,13L,"Panel","m",DBNull.Value,12d,"KP","system","",4d,"{}",id+500,DBNull.Value,id);
            using var reader=table.CreateDataReader();Assert.True(reader.Read());
            var identity=new SqlNoteWriteBaseline(reader,12,id,schema32Fixture:true);
            var cost=V(id==15?null:0d);
            operands[id]=new(new(identity,V(12d),V("{}"),SqlPositionNumericField.SalePrice),
                new(identity,V(4d),V("{}"),SqlPositionNumericField.PurchasePrice),null,V(null))
                {Quantity=V(8d),WorkCost=cost,WorkSell=V(3d)};
            void P(string field,object? value)=>Put(SqlWriteEntity.Position,id,field,value);
            P("system_id",14L);P("parent_id",null);P("stage_src",null);P("out_of_kp",false);P("name","Panel");P("unit","m");
            P("price",12d);P("purchase_price",4d);P("qty",8d);P("formulas","{}");P("work_cost",cost.Value);P("work_sell",3d);
        }
        var parent=new SqlFinancialGraphOriginal(nonce,owner,new(12,cells)){EstimateCells=true,IndependentCompanyQuantities=ids.ToHashSet()};
        var display=parent with {EstimateCells=false};
        var parentRoots=SqlFinancialGraphCommand.FinancialRootSeries.Capture(parent,operands)!;
        var roots=SqlFinancialGraphCommand.FinancialRootSeries.Capture(display,operands)!;
        Assert.NotNull(roots);Assert.NotNull(parentRoots);
        Assert.Equal(2,roots.Operands.Count);Assert.Equal(2,parentRoots.Operands.Count);
        var rows=ids.Select(id=>new SqlEstimateIdentityOriginal.Row(id,14,null,null,false,V("Panel"),V("m"),V(null),V(8d),V(null),V(null),V("{}"))).ToArray();
        var source=new SqlEstimateIdentityOriginal(nonce,owner,rows){EstimateCells=true};
        SqlPurchasePriceKeyCommand Write(bool first,string input)
        {
            var numbers=ids.Select(id=>new SqlScopedNumericCell(operands[id].Sale.Identity.WithNumericOwner(owner),SqlPositionNumericField.WorkCost,
                first?operands[id].WorkCost!:V(7d),V(null))).ToArray();
            var group=mode==SqlCostGroupMode.System?SqlCostGroupOriginal.FromOwnedSummary(numbers,mode,systemId:14,fullGroupIds:ids):
                SqlCostGroupOriginal.FromOwnedSummary(numbers,mode,name:"Panel",unit:"m",fullGroupIds:ids);
            return SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,numbers,Guid.NewGuid(),session,
                numbers.ToDictionary(c=>c.PositionId,_=>input),Guid.NewGuid(),group,requireInEstimate:true);
        }
        var a=Write(true,"7");var b=Write(false,"9");
        var firstReceipt=Confirm(a).Receipt!;var secondReceipt=Confirm(b).Receipt!;
        var actual=operands.ToDictionary(p=>p.Key,p=>p.Value with {WorkCost=V(9d)});
        var nativeRows=rows.ToDictionary(r=>r.Id);
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,12,1,7);
        SqlWriteNotification Event(SqlWriteReceipt receipt,long version)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(receipt,epoch),receipt.OperationId,session,epoch,receipt.RequestFingerprint,version);
        var page=new SqlWriteFeedPage(end,[Event(firstReceipt,11),Event(secondReceipt,12)]);
        var expected=parent.Graph;
        foreach(var d in a.Intent.Changes.Concat(b.Intent.Changes))expected=expected.ProjectCell(d);
        var queries=new List<Guid>();int terms=0;
        SqlFinancialGraphCommand.FinancialIdentityLabelsRead? Read(SqlWriteFeedPage received,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> terminal,
            bool current=true) => SqlFinancialGraphCommand.AfterOwnFinancialSystemWorkGroups(display,roots,source,[(a,firstReceipt),(b,secondReceipt)],
                nativeRows,terminal,session,floor,received,end,parent,parentRoots,graph=>{terms++;return SqlLinkedFinancialGraph.Same(graph,expected);},
                (command,receipt)=>{queries.Add(command.Intent.OperationId);return current && ReferenceEquals(command,b) && ReferenceEquals(receipt,secondReceipt);});
        var verified=Read(page,actual);
        Assert.NotNull(verified);Assert.Equal(new[]{b.Intent.OperationId},queries);Assert.Equal(1,terms);
        Assert.True(verified!.Operations.SetEquals([a.Intent.OperationId,b.Intent.OperationId]));
        Assert.True(SqlLinkedFinancialGraph.Same(expected,verified.Original.Graph));
        Assert.True(SqlLinkedFinancialGraph.Same(expected,verified.ParentOriginal.Graph));
        Assert.All(verified.Roots.Operands.Values,op=>Assert.Equal(V(9d),op.WorkCost));
        Assert.All(verified.ParentRoots.Operands.Values,op=>Assert.Equal(V(3d),op.WorkSell));
        queries.Clear();terms=0;
        Assert.Null(Read(new(end,[Event(secondReceipt,11),Event(firstReceipt,12)]),actual));
        Assert.Empty(queries);Assert.Equal(0,terms);
        var stale=actual.ToDictionary(p=>p.Key,p=>p.Value with {WorkCost=V(7d)});
        Assert.Null(Read(page,stale));Assert.Empty(queries);
        var opposite=actual.ToDictionary(p=>p.Key,p=>p.Value with {WorkSell=V(4d)});
        Assert.Null(Read(page,opposite));Assert.Empty(queries);
        Assert.Null(Read(page,actual,current:false));Assert.Equal(new[]{b.Intent.OperationId},queries);
    }

    [Fact]
    public void MixedDirectPlanningReceiptsCheckTheirOwnNativeRowAndField()
    {
        var nonce = Guid.NewGuid().ToString("N"); var session = Guid.NewGuid();
        SqlPurchasePriceKeyCommand Write(long id, SqlPositionNumericField field, string input)
        {
            var row = Row(id, 12.5d, false);
            var cell = new SqlScopedNumericCell(row.Identity, field, row.Value, SqlWriteValue.From(null));
            return SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce, cell, Guid.NewGuid(), session, input, requireInEstimate: true);
        }
        var cost = Write(15, SqlPositionNumericField.WorkCost, "");
        var sell = Write(16, SqlPositionNumericField.WorkSell, "0");
        var first = Confirm(cost); var second = Confirm(sell);
        var cells = new Dictionary<(long,string), SqlScopedNumericCell> {
            [(15, "work_cost")] = cost.AdvanceOwnedLogical(session, first),
            [(16, "work_sell")] = sell.AdvanceOwnedLogical(session, second) };
        Assert.Null(cells[(15, "work_cost")].Value.Value);
        Assert.Equal(0d, cells[(16, "work_sell")].Value.Value);
        Assert.True(cost.MatchesOwnedReadback(first.Receipt!, cells));
        Assert.True(sell.MatchesOwnedReadback(second.Receipt!, cells));
        Assert.False(cost.MatchesOwnedReadback(second.Receipt!, cells));
        cells[(16, "work_sell")] = new(Row(16, null, false, system: 99).Identity,
            SqlPositionNumericField.WorkSell, SqlWriteValue.From(0d), SqlWriteValue.From(null));
        Assert.True(cost.MatchesOwnedReadback(first.Receipt!, cells));
        Assert.False(sell.MatchesOwnedReadback(second.Receipt!, cells));
        Assert.ThrowsAny<Exception>(() => sell.CreateInverse(Guid.NewGuid(), second, Guid.NewGuid()));
        Assert.True(cost.CreateInverse(session, first, Guid.NewGuid()).RequiresOwnedSummaryWorkJournalProof);
    }

    [Theory]
    [InlineData(SqlCostGroupMode.Same,"save")]
    [InlineData(SqlCostGroupMode.System,"save")]
    [InlineData(SqlCostGroupMode.System,"unchanged")]
    [InlineData(SqlCostGroupMode.System,"undo")]
    [InlineData(SqlCostGroupMode.System,"redo")]
    public void GenericApplyMustRejectThisPriceBeforeItRequestsADatabase(SqlCostGroupMode mode,string phase)
    {
        var noop=phase=="unchanged"; var cell=Row(15,noop?44.25d:null,!noop);
        var c=Build(cell,Group(cell,mode,16)); var session=c.Intent.ClientSessionId;
        if(phase is "undo" or "redo") c=c.CreateInverse(session,Confirm(c),Guid.NewGuid());
        if(phase=="redo") c=c.CreateInverse(session,Confirm(c),Guid.NewGuid());
        var err=Assert.Throws<InvalidOperationException>(()=>c.Apply(null!,null!,c.Intent));
        Assert.Contains("requires terminal journal proof",err.Message);
    }
}
