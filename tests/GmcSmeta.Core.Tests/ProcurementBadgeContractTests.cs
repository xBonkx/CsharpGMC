using System.Xml.Linq;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// PRC-VIS-03: one canonical source for 13 statuses and 4 delivery terms, shared
/// badge styles (5px radius, SemiBold caption, alpha-70 border), no badge when
/// the due date is absent, and the original edit templates for stage and date.
/// </summary>
public sealed class ProcurementBadgeContractTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument Pane()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return XDocument.Load(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ProcurementPane.xaml"));
    }

    private static XElement Style(XDocument pane, string key) => Assert.Single(
        pane.Descendants(W + "Style").Where(e => (string?)e.Attribute(X + "Key") == key));

    private static string? Setter(XDocument pane, string style, string property) => (string?)Assert.Single(
        Style(pane, style).Elements(W + "Setter").Where(e => (string?)e.Attribute("Property") == property))
        .Attribute("Value");

    private static XElement Column(XDocument pane, string header) => Assert.Single(
        pane.Descendants(W + "DataGridTemplateColumn").Where(e => (string?)e.Attribute("Header") == header));

    [Fact]
    public void ThirteenStatusesAndFourTermsUseOneCanonicalPalette()
    {
        Assert.Equal(13, SqlServerProcurement.StatusTable.Length);
        Assert.Equal(13, SqlServerProcurement.StatusTable.Select(s => s.Code).Distinct().Count());
        Assert.Equal(13, SqlServerProcurement.StatusTable.Select(s => s.Label).Distinct().Count());
        foreach (var status in SqlServerProcurement.StatusTable)
        {
            var look = ProcurementBadgePalette.Status(status.Code);
            Assert.Equal(status.Fg, look.Foreground);
            Assert.Equal("#46" + status.Fg[1..], look.Border);
        }
        Assert.Equal(ProcurementBadgePalette.Status("none"), ProcurementBadgePalette.Status("unknown"));
        foreach (var state in new[] { "late", "soon", "ok", "done" })
            Assert.NotEqual("#00000000", ProcurementBadgePalette.Due(state).Background);
        Assert.Equal("#00000000", ProcurementBadgePalette.Due("other").Background);
    }

    [Fact]
    public void BadgeStylesKeepPythonRadiusWeightAndAlphaBorder()
    {
        var pane = Pane();
        Assert.Equal("5", Setter(pane, "ProcurementBadge", "CornerRadius"));
        Assert.Equal("1", Setter(pane, "ProcurementBadge", "BorderThickness"));
        Assert.Equal("7,1", Setter(pane, "ProcurementBadge", "Padding"));
        Assert.Equal("2,0,2,0", Setter(pane, "ProcurementBadge", "Margin"));
        Assert.Equal("18", Setter(pane, "ProcurementBadge", "MinHeight"));
        Assert.Equal("{StaticResource UiCaptionSize}", Setter(pane, "ProcurementBadgeText", "FontSize"));
        Assert.Equal("SemiBold", Setter(pane, "ProcurementBadgeText", "FontWeight"));
        Assert.Equal("CharacterEllipsis", Setter(pane, "ProcurementBadgeText", "TextTrimming"));
    }

    [Fact]
    public void StatusAndDueCellsBindThePaletteInsteadOfLiteralColours()
    {
        var pane = Pane();
        var status = Column(pane, "Статус ▾").Descendants(W + "DataTemplate")
            .First(d => d.Elements(W + "Border").Any());
        var statusBorder = Assert.Single(status.Elements(W + "Border"));
        Assert.Equal("{StaticResource ProcurementBadge}", (string?)statusBorder.Attribute("Style"));
        Assert.Equal("{Binding StatusBadge.Background}", (string?)statusBorder.Attribute("Background"));
        Assert.Equal("{Binding StatusBadge.Border}", (string?)statusBorder.Attribute("BorderBrush"));
        Assert.Equal("{Binding StatusLabel, Converter={StaticResource NonBlankToolTip}}", (string?)statusBorder.Attribute("ToolTip"));
        var statusText = Assert.Single(statusBorder.Elements(W + "TextBlock"));
        Assert.Equal("{Binding StatusLabel}", (string?)statusText.Attribute("Text"));
        Assert.Equal("{Binding StatusBadge.Foreground}", (string?)statusText.Attribute("Foreground"));
        Assert.Equal("{StaticResource ProcurementBadgeText}", (string?)statusText.Attribute("Style"));

        var due = Column(pane, "Ожидаем").Descendants(W + "DataTemplate")
            .First(d => d.Elements(W + "Grid").Any());
        var dueGrid = Assert.Single(due.Elements(W + "Grid"));
        Assert.Equal("{Binding DueTooltip, Converter={StaticResource NonBlankToolTip}}", (string?)dueGrid.Attribute("ToolTip"));
        var dueBorder = Assert.Single(dueGrid.Descendants(W + "Border"));
        Assert.Equal("{Binding DueBadge.Background}", (string?)dueBorder.Attribute("Background"));
        Assert.Equal("{Binding DueBadge.Border}", (string?)dueBorder.Attribute("BorderBrush"));
        var dueText = Assert.Single(dueBorder.Elements(W + "TextBlock"));
        Assert.Equal("{Binding ExpectedCaption}", (string?)dueText.Attribute("Text"));
        Assert.Equal("{Binding DueBadge.Foreground}", (string?)dueText.Attribute("Foreground"));
        var trigger = Assert.Single(dueBorder.Descendants(W + "DataTrigger").Where(e =>
            (string?)e.Attribute("Binding") == "{Binding ExpectedCaption}" &&
            (string?)e.Attribute("Value") == ""));
        Assert.Contains(trigger.Elements(W + "Setter"), e =>
            (string?)e.Attribute("Property") == "Visibility" && (string?)e.Attribute("Value") == "Collapsed");

        foreach (var element in new[] { statusBorder, statusText, dueBorder, dueText })
        foreach (var attribute in new[] { "Background", "BorderBrush", "Foreground" })
        {
            var value = (string?)element.Attribute(attribute);
            if (value is null) continue;
            Assert.True(value.Contains("{Binding ", StringComparison.Ordinal) ||
                value.Contains("{StaticResource ", StringComparison.Ordinal),
                $"PRC-VIS-03: {element.Name.LocalName}.{attribute} must not hard-code a colour ({value}).");
        }
    }

    [Fact]
    public void StageAndDateEditingTemplatesRemainWired()
    {
        var pane = Pane();
        var stageEdit = Assert.Single(Column(pane, "Статус ▾").Descendants(W + "DataGridTemplateColumn.CellEditingTemplate"));
        var combo = Assert.Single(stageEdit.Descendants(W + "ComboBox"));
        Assert.Equal("{Binding StageChoice, Mode=OneWay}", (string?)combo.Attribute("SelectedValue"));
        Assert.Contains("StageOptions", (string?)combo.Attribute("ItemsSource") ?? "");
        var dueEdit = Assert.Single(Column(pane, "Ожидаем").Descendants(W + "DataGridTemplateColumn.CellEditingTemplate"));
        var text = Assert.Single(dueEdit.Descendants(W + "TextBox"));
        Assert.Equal("{Binding DueDate, Mode=OneWay}", (string?)text.Attribute("Text"));
    }
}
