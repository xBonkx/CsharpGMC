namespace GmcSmeta.Core.Tests;

public sealed class CellRenderingResourcesSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void SharedCellAndMenuBrushesAreFrozenAndColorsArePreserved()
    {
        var ks = Source("KsRowVm.cs");
        Assert.Contains("TextBrush = FrozenBrush(0x0F, 0x17, 0x2A)", ks);
        Assert.Contains("WarnBrush = FrozenBrush(0xB4, 0x53, 0x09)", ks);
        Assert.Contains("DangerBrush = FrozenBrush(0xDC, 0x26, 0x26)", ks);
        Assert.Contains("brush.Freeze();", ks);
        var icons = Source("ContextMenuIcons.cs");
        Assert.Contains("NormalStroke = FrozenStroke(0x64, 0x74, 0x8B)", icons);
        Assert.Contains("DangerStroke = FrozenStroke(0xDC, 0x26, 0x26)", icons);
        Assert.Contains("HighlightStroke = FrozenStroke(0x1E, 0x40, 0xAF)", icons);
        Assert.Contains("DisabledStroke = FrozenStroke(0x94, 0xA3, 0xB8)", icons);
        Assert.Contains("brush.Freeze();", icons);
        Assert.Contains("Source = item", icons); // item-specific style/binding remains separate
        Assert.DoesNotContain("ColorConverter.ConvertFromString", icons);
    }

    [Fact]
    public void RepeatedActListAndTotalsBindingsReuseExactFrozenPalette()
    {
        var palette = Source("CellRenderBrushes.cs");
        Assert.Contains("Text = Frozen(0x0F, 0x17, 0x2A)", palette);
        Assert.Contains("Danger = Frozen(0xDC, 0x26, 0x26)", palette);
        Assert.Contains("Signed = Frozen(0x16, 0x65, 0x34)", palette);
        Assert.Contains("brush.Freeze();", palette);
        var acts = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("? CellRenderBrushes.Signed : CellRenderBrushes.Text", Source("AllContractActsWindow.xaml.cs"));
        Assert.Contains("quantity.ToString(\"0.###\", Ru)", acts);
        Assert.Contains("margin < 0m ? CellRenderBrushes.Danger : CellRenderBrushes.Text",
            Source("CostSummaryWindow.Totals.cs"));
        Assert.Contains("? CellRenderBrushes.Danger : CellRenderBrushes.Text",
            Source("EstimateView.CostTotals.cs"));
    }

    [Fact]
    public void HeaderTextCacheIsPerVisualAndInvalidatedByFontDpiAndDetach()
    {
        var source = Source("SummaryHeaderBands.cs");
        Assert.Contains("private readonly Dictionary<SummaryHeaderLayout.Band, FormattedText> _bandText", source);
        Assert.Contains("!Equals(_textFamily, family) || _textDpi != dpi", source);
        Assert.Contains("_bandText.Clear();", source);
        Assert.Contains("BandText(run.Group, grid.FontFamily, _dpi)", source);
        Assert.Contains("12, design.Foreground, dpi", source);
        var detach = source[source.IndexOf("private void Detach()", StringComparison.Ordinal)..
            source.IndexOf("private void LayoutChanged", StringComparison.Ordinal)];
        Assert.Contains("_bandText.Clear();", detach);
        Assert.Contains("_textTypeface = null;", detach);
    }

    [Fact]
    public void IndentCacheIsBoundedAndUnusualLevelsKeepOriginalFormula()
    {
        var code = Source("LevelIndentConverter.cs");
        Assert.Contains("Enumerable.Range(0, 16)", code);
        Assert.Contains("Math.Max(0, value is int i ? i : 0)", code);
        Assert.Contains("level < Common.Length ? Common[level] : new Thickness(level * 14, 0, 0, 0)", code);
    }
}
