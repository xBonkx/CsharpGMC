namespace GmcSmeta.Core.Tests;

public sealed class ScopedHeaderPropertiesCostTabTests
{
    [Fact]
    public void Standalone_kp_properties_follow_the_active_financial_panel_but_phase_stays_in_estimate()
    {
        var app = AppResourceSource.AppDirectory();
        var header = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedContractHeader.cs"));
        var menu = File.ReadAllText(Path.Combine(app, "EstimateView.DocumentActions.cs"));

        Assert.Contains("ScopedContractHeaderPanel() => _visibleEstimateMode switch", header);
        Assert.Contains(""" "materials" when _doc.Kind == "kp" => MaterialsPanel""".TrimStart(), header);
        Assert.Contains(""" "summary" when _doc.Kind == "kp" => SummaryPanel""".TrimStart(), header);
        Assert.Contains(""" "totals" when _doc.Kind == "kp" => TotalsPanel""".TrimStart(), header);
        Assert.Contains("DocumentHeaderLayout.IsVisible", header);
        Assert.Contains("BaseContractId: null, LegalIdentity: { AgreementId: null, AnnexNumber: \"\" }", header);
        Assert.Contains("ownerPanel.IsVisibleChanged += LostEstimate", header);
        Assert.Contains("ownerPanel.IsVisibleChanged -= LostEstimate", header);
        Assert.Contains("ReferenceEquals(ownerPanel, ScopedContractHeaderPanel())", header);
        Assert.Contains("var propertiesPanel = ScopedContractHeaderPanel()", menu);
        Assert.Contains("ReferenceEquals(propertiesPanel, ScopedContractHeaderPanel())", menu);
        Assert.Contains("await Task.Run(() =>", header);

        var phase = header[header.IndexOf("private async Task OpenScopedKpPhaseAsync", StringComparison.Ordinal)..];
        Assert.Contains("_visibleEstimateMode != \"estimate\"", phase);
        Assert.Contains("!CanStartScopedContractHeader(snapshot)", phase);
        Assert.Contains("bool Current() => OwnerBeforeAdmission() && ScopedContractHeaderCurrent(snapshot);", phase);
        Assert.DoesNotContain("CanTransferDocument", phase);
        Assert.Contains("IsSettledForRead(allowHiddenMaterialsPrewarm: true) && !HasCellRecovery", header);
    }
}
