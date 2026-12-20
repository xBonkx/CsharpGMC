using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class KsGroupCardLayoutSourceTests
{
    [Fact]
    public void GroupCardUsesCompactAmountsAndCollapsibleHistoryWithExistingTables()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.App", "KsGroupReportWindow.xaml");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var doc = XDocument.Load(Path.Combine(root!.FullName, path));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XElement Named(string name) => Assert.Single(doc.Descendants().Where(e => (string?)e.Attribute(x + "Name") == name));
        var menu = Assert.Single(Named("ExportButton").Descendants(w + "ContextMenu"));
        Assert.Equal(new[] { "Excel_Click", "Pdf_Click", "Vor_Click" },
            menu.Elements(w + "MenuItem").Select(e => (string?)e.Attribute("Click")));
        var history = Named("HistoryExpander");
        Assert.Equal("False", (string?)history.Attribute("IsExpanded"));
        Assert.Contains(Named("PreviousGrid"), history.Descendants());
        Assert.DoesNotContain(Named("ActGrid"), history.Descendants());
        Assert.Equal("Grid", Named("AmountsPanel").Name.LocalName);
        Assert.Equal("ScrollViewer", Named("AmountsPanel").Parent!.Name.LocalName);
        Assert.Contains(Named("StartText"), Named("AmountsPanel").Descendants());
        Assert.Contains(Named("YearText"), Named("AmountsPanel").Descendants());
        Assert.Contains(Named("PeriodText"), Named("AmountsPanel").Descendants());
        Assert.Contains(Named("VatText"), Named("AmountsPanel").Descendants());
        Assert.Contains(Named("WorkTitleText"), Named("AmountsPanel").Descendants());
        Assert.Equal("#1D4ED8", (string?)Named("GrossText").Attribute("Foreground"));
        Assert.Contains(Named("ExportButton"), Named("GroupActionsPanel").Descendants());
        Assert.Contains(Named("GroupActionsButton"), Named("GroupActionsPanel").Descendants());
        Assert.Equal("Auto", (string?)Named("HistoryRow").Attribute("Height"));
        Assert.Equal("Single", (string?)Named("ActGrid").Attribute("SelectionMode"));
        Assert.Equal("FullRow", (string?)Named("ActGrid").Attribute("SelectionUnit"));
        foreach (var name in new[] { "PeriodText", "YearText", "StartText", "GrossText", "VatText",
            "YearAmountLabel", "StartAmountLabel", "GroupActionsButton" })
            Assert.NotNull(Named(name));
        Assert.DoesNotContain(doc.Descendants(), e => (string?)e.Attribute(x + "Name") == "OpenActButton");
        Assert.Equal("ActGrid_DoubleClick", (string?)Named("ActGrid").Attribute("MouseDoubleClick"));
        Assert.Equal("ActGrid_PreviewKeyDown", (string?)Named("ActGrid").Attribute("PreviewKeyDown"));
        var code = File.ReadAllText(Path.Combine(root!.FullName, path + ".cs"));
        Assert.Contains("ItemsControl.ContainerFromElement(ActGrid, source) as DataGridRow", code);
        Assert.Contains("act.Id != clicked.Id || act.ContractId != clicked.ContractId", code);
        Assert.Contains("ActRequested?.Invoke(this, act);", code);
        Assert.DoesNotContain("OpenActButton", code);
        Assert.Contains("NetTotalText.Text=Money.Format(r.PeriodNet)", code);
        Assert.Contains("VatText.Text=Money.Format(r.PeriodVat)", code);
        Assert.Contains("package.Requisites.WorkTitle", code);
        foreach (var name in new[] { "AdvanceLabelCell", "AdvanceValueCell", "WarrantyLabelCell",
            "WarrantyValueCell", "PayableLabelCell", "PayableValueCell" })
            Assert.Equal("Collapsed", (string?)Named(name).Attribute("Visibility"));
        Assert.Contains("deductions.Payable(r.PeriodGross)", code);
        Assert.Contains("!deductions.IsEmpty", code);
        Assert.DoesNotContain(doc.Descendants(), e => (string?)e.Attribute("Content") == "К списку КС");
        Assert.DoesNotContain(doc.Descendants(), e => (string?)e.Attribute("Content") == "О формах" || (string?)e.Attribute(x + "Name") == "ExportInfoButton");
    }
}
