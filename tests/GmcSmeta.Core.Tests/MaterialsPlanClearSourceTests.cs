namespace GmcSmeta.Core.Tests;

public sealed class MaterialsPlanClearSourceTests
{
    [Fact]
    public void ExplicitKpPlanClearUsesTheShownGraphAndTheExistingAtomicHistoryRoute()
    {
        var selection = AppResourceSource.ReadSource("EstimateView.Materials.PlanClear.cs");
        Assert.Contains("_materialsMode != \"kp\"", selection);
        Assert.Contains("HasChildren: false", selection);
        Assert.Contains("Fact: null", selection);
        Assert.Contains("original.Fact.Value is not null", selection);
        Assert.Contains("!remaining.Remove(source.Id)", selection);
        Assert.Contains("!MatchesScopedMaterialsMarkup(source.Id, markup)", selection);
        Assert.Contains("TryGetSummaryMaterialClearEvidence(financial.Original, target,", selection);
        Assert.Contains("targets[i] = new(target, source.NativeProcurementId)", selection);
        var view = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var menu = view.IndexOf("private void MaterialsGrid_ContextMenuOpening", StringComparison.Ordinal);
        var key = view.IndexOf("private async void MaterialsGrid_PreviewKeyDown", StringComparison.Ordinal);
        var submit = view.IndexOf("private async Task ClearMaterialsAsync", StringComparison.Ordinal);
        Assert.True(menu >= 0 && key > menu && submit > key);
        Assert.Contains("ScopedMaterialsSelection(scopedClear.Field, clearIds, clearColumn)", view[menu..key]);
        Assert.Contains("MaterialsClearIds(field.Value.Field, column)", view[key..submit]);
        var read = view.IndexOf("private MaterialsRow[]? ScopedMaterialsSelection", StringComparison.Ordinal);
        var capture = view.IndexOf("CaptureMaterialsPlanClear(ids, rows)", read, StringComparison.Ordinal);
        var usual = view.IndexOf("ScopedMaterialsTargets(row, field, visibleRows:", read, StringComparison.Ordinal);
        Assert.True(read >= 0 && capture > read && usual > capture);
        var files = Path.GetDirectoryName(AppResourceSource.AppDirectory())!;
        var policy = File.ReadAllText(Path.Combine(files, "GmcSmeta.Core", "Domain", "MaterialsEditPolicy.cs"));
        var ids = policy[policy.IndexOf("public static long[] ClearIds", StringComparison.Ordinal)..
            policy.IndexOf("public static bool CanContinueWrite", StringComparison.Ordinal)];
        Assert.Contains("row.MemberIds : new[] { row.PositionId }", ids);
        Assert.DoesNotContain("Procurement", ids);
        var branch = view.IndexOf("CaptureMaterialsPlanClear(ids, selection) is { } plan", StringComparison.Ordinal);
        Assert.True(branch >= 0);
        var tail = view[branch..view.IndexOf("if ((clearSalePrice", branch, StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(plan.Financial, _scopedMaterialsFinancial)", tail);
        Assert.Contains("ReferenceEquals(plan.Markup, _scopedMaterialsMarkup) && ownerBeforeAdmission()", tail);
        Assert.Contains("SqlFinancialGraphCommand.CreateSummaryPlanClear(plan.Financial.Original", tail);
        Assert.Contains("SubmitMaterialsMenuEditAsync(cmd, ids, caption, field, input, Current)", tail);
        Assert.Contains("ownerBeforeAdmission: exactClear ? ExactClearCurrent : null", view);
    }
}
