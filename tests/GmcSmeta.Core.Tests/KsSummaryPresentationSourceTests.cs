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
        var code = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.xaml.cs"));
        var presentation = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.SummaryPresentation.cs"));
        Assert.Contains("var contractId = _contractId;", code);
        Assert.Contains("SummarySourceText.Text = \"Сводная: \" + title;", code);
        Assert.Contains("SqlServerActs.SummaryWithExtras(conn, contractId, token", code);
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
