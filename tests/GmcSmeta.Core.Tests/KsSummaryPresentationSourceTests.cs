using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class KsSummaryPresentationSourceTests
{
    [Fact]
    public void SummaryKeepsAllDataWithSeparateCompactAndDetailedColumnProfiles()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.App", "ContractActsWorkspace.xaml");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var doc = XDocument.Load(Path.Combine(root.FullName, path));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => Assert.Single(doc.Descendants().Where(e => (string?)e.Attribute(x + "Name") == name));
        var toggle = Named("SummaryByActToggle");
        Assert.Equal("SummaryByAct_Changed", (string?)toggle.Attribute("Checked"));
        Assert.Equal("SummaryByAct_Changed", (string?)toggle.Attribute("Unchecked"));
        Assert.Equal("Expander", Named("ExtraBox").Name.LocalName);
        Assert.Equal("False", (string?)Named("ExtraBox").Attribute("IsExpanded"));
        Assert.Contains(Named("ExtraGrid"), Named("ExtraBox").Descendants());
        Assert.Equal("EqualGapTilePanel", Named("SummaryTilesPanel").Name.LocalName);
        Assert.Equal("EqualGapTilePanel", Named("ExtrasTilesPanel").Name.LocalName);
        foreach (var panel in new[] { Named("SummaryTilesPanel"), Named("ExtrasTilesPanel") })
        {
            Assert.Equal("Border", panel.Parent!.Name.LocalName);
            Assert.Equal("0", (string?)panel.Attribute("Gap"));
        }
        Assert.Equal("#1D4ED8", (string?)Named("SumTotalValue").Attribute("Foreground"));
        Assert.Equal("SummaryWrap_Click", (string?)Named("SummaryWrapToggle").Attribute("Click"));
        Assert.Equal("SummaryExport_Click", (string?)Named("SummaryExportButton").Attribute("Click"));
        var code = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.xaml.cs"));
        var presentation = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.SummaryPresentation.cs"));
        Assert.Contains("var contractId = _contractId;", code);
        Assert.Contains("SummarySourceText.Text = \"Сводная: \" + title;", code);
        Assert.Contains("SqlServerActs.SummaryWithExtras(conn, contractId, token", code);
        var owned = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.OwnedKs2.cs"));
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce", owned);
        Assert.Contains("CaptureOwnedProjectionCheckpoint(conn, tx, ct", owned);
        Assert.Contains("if (checkpoint.Unchanged)", owned);
        Assert.Contains("Totals.ReadOneWithRules(conn, contract, ct, tx, rehearsalSchema: 32)", owned);
        Assert.Contains("snapshotRules: rules, snapshotForm: totals.Form, transaction: tx, rehearsalSchema: 32", owned);
        Assert.Contains("RequireEpoch(expected, checkpoint.Cursor.ProtocolEpoch)", owned);
        Assert.Contains("ReferenceEquals(displayed, _ownedProgressCursor)", owned);
        Assert.Contains("await _ownedProgressReadGate.WaitAsync(token)", owned);
        Assert.Contains("finally { _ownedProgressReadGate.Release(); }", owned);
        Assert.Contains("PublishProgress(summary, result.Extras!, result.Totals, \"\")", owned);
        Assert.Contains("_ownedProgressTimer?.Stop();", owned);
        Assert.Contains("SummaryGrid.IsMouseCaptureWithin", owned);
        Assert.DoesNotContain("SqlServerDatabase.Revision", owned);
        var export = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.Export.cs"));
        Assert.Contains("_ownedProgressCursor is not { IsPartial: false }", export);
        Assert.Contains("ReferenceEquals(cursor, _ownedProgressCursor)", export);
        Assert.Contains("KsProgressExcelVerification.SaveAndVerify", export);
        var sameColumns = code.IndexOf("_summaryColumnKeys.SequenceEqual(keys)", StringComparison.Ordinal);
        var reusedProfile = code.IndexOf("ApplySummaryColumnProfile();", sameColumns, StringComparison.Ordinal);
        var rebuild = code.IndexOf("while (SummaryGrid.Columns.Count > 4)", sameColumns, StringComparison.Ordinal);
        Assert.True(sameColumns >= 0 && reusedProfile > sameColumns && rebuild > reusedProfile);
        Assert.Contains("TableColumnMenu.SetDefaultHidden(column, !detailed)", presentation);
        Assert.Contains("detailed ? \"contract-acts-summary\"", presentation);
        Assert.Contains("\"contract-acts-summary-compact\"", presentation);
        Assert.Contains("ownHeaderMenu: true", presentation);
        Assert.Contains("ClearSummaryPresentation();", code);
        Assert.Contains("value.Text = \"—\";", presentation);
    }
}
