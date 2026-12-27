namespace GmcSmeta.Core.Tests;

public sealed class ScopedHeaderPropertiesCostTabTests
{
    [Fact]
    public void Standalone_kp_properties_and_phase_follow_the_active_financial_panel()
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

        var phase = header[header.IndexOf("private void OpenScopedKpPhase", StringComparison.Ordinal)..];
        Assert.Contains("!CanStartScopedContractHeader(snapshot)", phase);
        Assert.Contains("ScopedContractHeaderPanel() is not { } panel", phase);
        Assert.Contains("var costVisits = (_materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit);", phase);
        Assert.Contains("document.Kind == \"kp\" && ReferenceEquals(document, _doc)", phase);
        Assert.Contains("ReferenceEquals(panel, ScopedContractHeaderPanel())", phase);
        Assert.Contains("costVisits == (_materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit)", phase);
        Assert.Contains("_scopedEstimateVisit == visit", phase);
        Assert.Contains("ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor)", phase);
        Assert.Contains("_scopedReadNonce == nonce && _scopedSession == session && button.IsVisible", phase);
        Assert.Contains("ScopedContractHeaderLifecycleCurrent(snapshot)", phase);
        Assert.Contains("ownerBeforeAdmission: OwnerBeforeAdmission", phase);
        Assert.DoesNotContain("_visibleEstimateMode != \"estimate\"", phase);
        Assert.Contains("bool Current() => OwnerBeforeAdmission() && ScopedContractHeaderCurrent(snapshot);", phase);
        Assert.DoesNotContain("CanTransferDocument", phase);
        Assert.Contains("IsSettledForRead(allowHiddenMaterialsPrewarm: true) && !HasCellRecovery", header);
    }
}
