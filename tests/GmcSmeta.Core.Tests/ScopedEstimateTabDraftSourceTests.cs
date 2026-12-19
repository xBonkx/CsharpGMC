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
        Assert.Equal(new[] { "EstimateModeTab", "MaterialsModeTab", "SummaryModeTab", "TotalsModeTab", "ContractActsTab", "ContractMaterialsModeTab", "ContractSummaryModeTab", "ContractTotalsModeTab" },
            buttons.Select(e => (string?)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))));
    }

    [Fact]
    public void SourceGridAndRadioBelongToTheActualPageAndDocument()
    {
        var h = Read("EstimateView.xaml.cs").Split("private RadioButton? PinnedEditorTab")[1].Split("private void EditorTab_PreviewInput")[0];
        Assert.Contains("_scopedReadNonce is null || _doc.IsStage || _doc.StageRest || _doc.IsKpArchived", h);
        Assert.Contains("_doc.Kind == \"main\" && _contractTabs.ShowCostNavigation", h);
        Assert.Contains("_isKp && (target == EstimateModeTab || target == MaterialsModeTab ||", h);
        Assert.Contains("target == SummaryModeTab || target == TotalsModeTab)", h);
        Assert.Contains("!kpTab && !toActs && !(mainCosts && (target == ContractMaterialsModeTab ||", h);
        Assert.Contains("target == ContractSummaryModeTab || target == ContractTotalsModeTab)", h);
        Assert.Contains("\"estimate\" when kpTab => (EstimateGrid, EstimateModeTab)", h);
        Assert.Contains("grid is null || target == source ||", h);
        Assert.Contains("!HasPendingTabWrite(target) && GridEditInteraction.EditingCellContent(grid) is null", h);
        Assert.DoesNotContain("HasGridEdit(", h); // idle row transactions do not pin tabs
    }

    [Theory]
    [InlineData("materials", "Materials")]
    [InlineData("summary", "Summary")]
    [InlineData("totals", "Totals")]
    public void SiblingRestoreUsesTheSourceGridAndTheRadioInItsOwnStrip(string section, string name)
    {
        var src = Read("EstimateView.xaml.cs");
        Assert.Contains($"\"{section}\" => ({name}Grid, kpTab ? {name}ModeTab : Contract{name}ModeTab)", src);
    }

    [Fact]
    public void DraftRestoresMainCostsRadioNotAnAlreadyCheckedCostSubTab()
    {
        var src = Read("EstimateView.xaml.cs");
        Assert.Contains("var toActs = mainCosts && target == ContractActsTab;", src);
        Assert.Contains("return toActs ? ContractCostsTab : source;", src);
        var set = src.Split("private void SetContractWorkspace(string page)")[1].Split("var was =")[0];
        Assert.Contains("if (_restoringEditorTab || page == \"acts\" && RestorePinnedEditorTab(ContractActsTab))", set);
        Assert.Contains("(_isKp || _visibleEstimateMode == \"summary\" || target == ContractActsTab)", src);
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
