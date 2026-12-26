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
        Assert.Contains("column == \"markup\" && !IsScopedSummarySupplierMarkup(row, column)", ending);
        Assert.Contains("SubmitFinancialSummaryMarkupInputAsync(edit, text)", ending);
        Assert.Contains("? PrepareScopedSummarySupplierMarkup(edit, text)", ending);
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
        Assert.Contains("IsScopedSummarySupplierMarkup(row, column) || row.SupplierGroupKey is not null && column is (\"w_ucost\" or \"w_usell\")", begin);
        Assert.Contains("SingleSummaryWorkSupplier(row, column) is not null ? _scopedSummarySuppliers : null", begin);
        var admit = Between(source, "private bool ScopedSummaryInlineAdmissionCurrent", "private static string? SummaryInlineText");
        Assert.Contains("ReferenceEquals(edit.SupplierMarkupWitnesses, _scopedSummarySuppliers)", admit);
        Assert.Contains("ReferenceEquals(edit.NumericOriginals, _scopedSummaryNumbers)", admit);
        var prepare = Between(source, "private SqlWritePreparedCommand PrepareScopedSummarySupplierMarkup", "private static SqlTotalsArticle? ScopedSummaryTransportArticle");
        Assert.Contains("ScopedSummarySupplierWorkMembers(row, \"markup\", originals)", prepare);
        Assert.Contains("edit.MemberIds.Select", prepare);
        Assert.Contains("\"work_sell\"", prepare);
        Assert.Contains("\"work_cost\"", prepare);
        Assert.Contains("FromOwnedSummarySupplierWorkCost", prepare);
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup", prepare);
        Assert.DoesNotContain("SqlFinancialGraphCommand", prepare);
        var proof = Between(source, "private IReadOnlyDictionary<long, SqlCostGroupOriginal.SummarySupplierMember>? ScopedSummarySupplierWorkMembers",
            "private bool ScopedSummaryNumericReady");
        Assert.Contains("summaryRows.Where(entry", proof);
        Assert.Contains("memberIds.All(full.ContainsKey)", proof);
        Assert.Contains("witness.ProcurementId, supplierId, witness.Source", proof);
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
        var helper = Between(Source("EstimateView.CostSummary.Markup.cs"),
            "private MenuItem? CreateScopedSummarySupplierMarkupMenuItem", "private Task QueueSummaryMarkupAsync");
        Assert.Contains("selection.Length != 1", helper);
        Assert.Contains("IsScopedSummarySupplierMarkup(hit, \"markup\")", helper);
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(SummaryGrid, selection, hit)", helper);
        Assert.Contains("ScopedSummaryInlineAdmissionCurrent(edit)", helper);
        var confirmation = helper.IndexOf("dialog.ShowDialog() != true", StringComparison.Ordinal);
        var prepare = helper.IndexOf("PrepareScopedSummarySupplierMarkup(edit, input)", StringComparison.Ordinal);
        var fifo = helper.IndexOf("await SubmitPreparedSummaryMarkupAsync(edit, prepared, input, Current)", StringComparison.Ordinal);
        Assert.True(confirmation >= 0 && confirmation < prepare && prepare < fifo);
        var submit = helper.IndexOf("private Task SubmitPreparedSummaryMarkupAsync", StringComparison.Ordinal);
        Assert.True(submit > fifo);
        Assert.Contains("ownerBeforeAdmission: current", helper[submit..]);
        Assert.Contains("if (!current()) return;", helper[submit..]);
        Assert.Contains("!Ready()", helper[confirmation..prepare]);
        Assert.Contains("dialog.Percent.ToString(CultureInfo.InvariantCulture)", helper[confirmation..prepare]);
        Assert.DoesNotContain("CreateSummaryMarkup(", helper);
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
            "private SqlWritePreparedCommand PrepareScopedSummarySupplierMarkup");
        Assert.Contains("FromOwnedSummary(rows, SqlCostGroupMode.System, systemId: plan.SystemId", writer);
        Assert.Contains("plan.SummaryRows.Where(r => r.SystemId == plan.SystemId)", writer);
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

    private static string Source(string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", "GmcSmeta.App", file);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        throw new FileNotFoundException(file);
    }
}
