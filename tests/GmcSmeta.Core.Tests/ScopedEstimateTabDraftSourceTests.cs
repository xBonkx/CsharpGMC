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

    [Theory]
    [InlineData("PreviewMouseLeftButtonDown")]
    [InlineData("PreviewGotKeyboardFocus")]
    public void OnlyScopedNavigationTargetsInterceptInput(string hook)
    {
        var buttons = XDocument.Parse(Read("EstimateView.xaml")).Descendants()
            .Where(e => e.Name.LocalName == "RadioButton" &&
                (string?)e.Attribute(hook) == "EditorTab_PreviewInput");
        Assert.Equal(new[] { "EstimateModeTab", "MaterialsModeTab", "SummaryModeTab", "TotalsModeTab", "ContractActsTab", "ContractMaterialsModeTab", "ContractTotalsModeTab" },
            buttons.Select(e => (string?)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))));
    }

    [Fact]
    public void SourceGridAndRadioBelongToTheActualPageAndDocument()
    {
        var h = Read("EstimateView.xaml.cs").Split("private RadioButton? PinnedEditorTab")[1].Split("private void EditorTab_PreviewInput")[0];
        Assert.Contains("_scopedReadNonce is null || _doc.IsStage || _doc.StageRest || _doc.IsKpArchived", h);
        Assert.Contains("_doc.Kind == \"main\" && _contractTabs.ShowCostNavigation", h);
        Assert.Contains("\"estimate\" when _isKp && (target == MaterialsModeTab || target == SummaryModeTab || target == TotalsModeTab) => (EstimateGrid, EstimateModeTab)", h);
        Assert.Contains("\"summary\" when _isKp && target == EstimateModeTab => (SummaryGrid, SummaryModeTab)", h);
        Assert.Contains("\"materials\" when _isKp && target == EstimateModeTab => (MaterialsGrid, MaterialsModeTab)", h);
        Assert.Contains("\"totals\" when _isKp && target == EstimateModeTab => (TotalsGrid, TotalsModeTab)", h);
        Assert.Contains("\"materials\" when mainCosts && target == ContractTotalsModeTab => (MaterialsGrid, ContractMaterialsModeTab)", h);
        Assert.Contains("\"totals\" when mainCosts && target == ContractMaterialsModeTab => (TotalsGrid, ContractTotalsModeTab)", h);
        Assert.Contains("HasPendingTabWrite(target)", h);
        Assert.Contains("GridEditInteraction.EditingCellContent(grid) is not null", h);
        Assert.DoesNotContain("HasGridEdit(", h); // idle row transactions do not pin tabs
    }

    [Theory]
    [InlineData("materials", "MaterialsGrid")]
    [InlineData("summary", "SummaryGrid")]
    [InlineData("totals", "TotalsGrid")]
    public void DraftRestoresMainCostsRadioNotAnAlreadyCheckedCostSubTab(string section, string grid)
    {
        var src = Read("EstimateView.xaml.cs");
        Assert.Contains($"\"{section}\" when mainCosts && target == ContractActsTab => ({grid}, ContractCostsTab)", src);
        var set = src.Split("private void SetContractWorkspace(string page)")[1].Split("var was =")[0];
        Assert.Contains("if (_restoringEditorTab || page == \"acts\" && RestorePinnedEditorTab(ContractActsTab))", set);
        Assert.Contains("HasScopedCloseBarrier || _summarySupplierReadPending && (_isKp || target == ContractActsTab)", src);
    }

    [Fact]
    public void BothCheckedPathsRestoreBeforeNavigationOrAWrite()
    {
        var h = Read("EstimateView.xaml.cs").Split("private bool _restoringEditorTab;")[1].Split("// Never adopt a revision")[0];
        var preview = h.Split("private void EditorTab_PreviewInput")[1].Split("private bool RestorePinnedEditorTab")[0];
        Assert.Contains("PinnedEditorTab(tab) is null) return;", preview);
        Assert.Contains("e.Handled = true;", preview);
        var restore = h.Split("private bool RestorePinnedEditorTab")[1].Split("private void ViewMode_Checked")[0];
        Assert.Contains("if (_restoringEditorTab) return true;", restore);
        Assert.Contains("if (PinnedEditorTab(tab) is not { } source) return false;", restore);
        Assert.Contains("_restoringEditorTab = true;", restore);
        Assert.Contains("try { source.IsChecked = true; }", restore);
        Assert.Contains("finally { _restoringEditorTab = false; }", restore);
        var kp = h.Split("private void ViewMode_Checked")[1].Split("private void ContractCostMode_Checked")[0];
        Assert.Contains("RestorePinnedEditorTab(tab)) return;", kp.Split("ApplyEstimateMode(")[0]);
        var contract = h.Split("private void ContractCostMode_Checked")[1];
        Assert.Contains("RestorePinnedEditorTab(tab) ||", contract.Split("_contractTabs.SelectCostSection(")[0]);
        Assert.Contains("return;", contract.Split("_contractTabs.SelectCostSection(")[1].Split("ApplyEstimateMode(")[0]);
        Assert.DoesNotContain("CommitEdit", h);
        Assert.DoesNotContain("BeginInvoke", h);
    }
}
