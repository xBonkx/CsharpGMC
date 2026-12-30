using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class DesignClosureSourceTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace L = "clr-namespace:GmcSmeta.App";

    private static string App()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src", "GmcSmeta.App");
    }

    [Fact]
    public void AuxiliaryXamlWindowsUseNearestMonitorAndShellKeepsNativeMaximize()
    {
        var app = App();
        var windows = Directory.EnumerateFiles(app, "*.xaml", SearchOption.TopDirectoryOnly)
            .Select(path => (path, root: XDocument.Load(path).Root!))
            .Where(item => item.root.Name == W + "Window").ToArray();
        // Retired standalone Cost Summary and stage/report windows are now
        // embedded. Every remaining Window is still covered by this inventory.
        Assert.True(windows.Length >= 24);
        foreach (var (path, root) in windows)
        {
            if (Path.GetFileName(path) == "MainWindow.xaml")
                Assert.Null(root.Attribute(L + "WindowWorkArea.Fit"));
            else
                Assert.Equal("True", (string?)root.Attribute(L + "WindowWorkArea.Fit"));
            Assert.DoesNotContain("SystemParameters.WorkArea", string.Join(" ", root.Attributes().Select(a => a.Value)));
        }
        Assert.Contains("WindowWorkArea.Install()", File.ReadAllText(Path.Combine(app, "App.xaml.cs")));
        Assert.Contains("window is not MainWindow", File.ReadAllText(Path.Combine(app, "WindowWorkArea.cs")));
    }

    [Fact]
    public void SizeToContentWindowsDoNotKeepAnIgnoredFixedDimension()
    {
        var app = App();
        var violations = new List<string>();
        foreach (var path in Directory.EnumerateFiles(app, "*.xaml", SearchOption.TopDirectoryOnly))
        {
            var root = XDocument.Load(path).Root!;
            if (root.Name != W + "Window") continue;
            var mode = (string?)root.Attribute("SizeToContent") ?? "";
            if (mode.Contains("Height", StringComparison.Ordinal) && root.Attribute("Height") is not null)
                violations.Add(Path.GetFileName(path) + ": Height is ignored by SizeToContent=Height");
            if (mode.Contains("Width", StringComparison.Ordinal) && root.Attribute("Width") is not null)
                violations.Add(Path.GetFileName(path) + ": Width is ignored by SizeToContent=Width");
        }
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ModuleStyleKeysDoNotShadowSharedStyles()
    {
        var app = App();
        IEnumerable<string> Keys(string path) => XDocument.Load(path).Descendants(W + "Style")
            .Select(e => (string?)e.Attribute(X + "Key")).OfType<string>();
        var global = new[] { Path.Combine(app, "App.xaml") }
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "Theme"), "*.xaml"))
            .SelectMany(Keys).ToHashSet(StringComparer.Ordinal);
        var conflicts = Directory.EnumerateFiles(app, "*.xaml", SearchOption.TopDirectoryOnly)
            .Where(path => Path.GetFileName(path) != "App.xaml")
            .SelectMany(path => Keys(path).Where(global.Contains).Select(key => Path.GetFileName(path) + ": " + key))
            .ToArray();
        Assert.True(conflicts.Length == 0, string.Join(Environment.NewLine, conflicts));
    }

    [Fact]
    public void ModuleStylesAreReferencedAndBasedOnResolves()
    {
        var app = App();
        var files = Directory.EnumerateFiles(app, "*.xaml", SearchOption.TopDirectoryOnly).ToArray();
        IEnumerable<XElement> Styles(string path) => XDocument.Load(path).Descendants(W + "Style");
        var globalKeys = new[] { Path.Combine(app, "App.xaml") }
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "Theme"), "*.xaml"))
            .SelectMany(Styles)
            .Select(style => (string?)style.Attribute(X + "Key")).OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var moduleStyles = files
            .Where(path => Path.GetFileName(path) != "App.xaml")
            .SelectMany(path => Styles(path).Select(style => (path, style)))
            .Select(item => (File: Path.GetFileName(item.path), Key: (string?)item.style.Attribute(X + "Key")))
            .Where(item => item.Key is not null && !globalKeys.Contains(item.Key))
            .Select(item => (File: item.File, Key: item.Key!))
            .ToArray();
        Assert.NotEmpty(moduleStyles);

        // Every module style must still be consumed: by markup or by code.
        var sources = files.Concat(Directory.EnumerateFiles(app, "*.cs", SearchOption.TopDirectoryOnly))
            .Select(File.ReadAllText)
            .ToArray();
        var dead = moduleStyles
            .Where(item => sources.Sum(source => Regex.Matches(source, Regex.Escape(item.Key)).Count) < 2)
            .Select(item => item.File + ": " + item.Key)
            .ToArray();
        Assert.True(dead.Length == 0,
            "Module styles are defined but never used:" + Environment.NewLine + string.Join(Environment.NewLine, dead));

        // BasedOn must point at a real keyed style, never a silently missing resource.
        var styleKeys = files.Concat(Directory.EnumerateFiles(Path.Combine(app, "Theme"), "*.xaml"))
            .SelectMany(Styles).Select(style => (string?)style.Attribute(X + "Key"))
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        var missing = files.Concat(Directory.EnumerateFiles(Path.Combine(app, "Theme"), "*.xaml"))
            .SelectMany(path => Styles(path).Select(style => (Path: path, Style: style)))
            .SelectMany(item => ((string?)item.Style.Attribute("BasedOn") is { } basedOn
                    ? Regex.Matches(basedOn, @"\{StaticResource\s+([A-Za-z_][\w.]*)\s*\}").Cast<Match>()
                        .Select(match => match.Groups[1].Value.Trim())
                    : Enumerable.Empty<string>())
                .Where(key => !styleKeys.Contains(key))
                .Select(key => Path.GetFileName(item.Path) + ": " + key))
            .ToArray();
        Assert.True(missing.Length == 0,
            "BasedOn points at a missing style:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void CodeCreatedSpacingRolesReferToExistingThicknessResources()
    {
        var app = App();
        var metrics = XDocument.Load(Path.Combine(app, "Theme", "LayoutMetrics.xaml"));
        var keys = metrics.Descendants(W + "Thickness")
            .Select(e => (string?)e.Attribute(X + "Key")).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var uses = Directory.EnumerateFiles(app, "*.cs", SearchOption.TopDirectoryOnly)
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), "LayoutSpacing\\.Get\\(\\\"([^\\\"]+)\\\"\\)")
                .Cast<Match>().Select(m => m.Groups[1].Value)).ToArray();
        Assert.True(uses.Length >= 300);
        foreach (var key in uses) Assert.Contains(key, keys);
        string Thickness(string key) => metrics.Descendants(W + "Thickness").Single(e => (string?)e.Attribute(X + "Key") == key).Value;
        Assert.Equal("24", Thickness("LayoutEmptyWorkspaceInset"));
        Assert.Equal("7,3,7,3", Thickness("LayoutActExtraDraftLabelPadding"));
        Assert.Equal("8,0,8,0", Thickness("LayoutWorkspaceQuantityPickerGap"));
    }
    [Fact]
    public void DynamicUiUsesSemanticInsetsInsteadOfLiteralThickness()
    {
        var app = App();
        // ObjectTotalsLayout derives the individual tile margins from the shared
        // gap and visibility; LettersPdf is an independent print layout.
        var intentional = new HashSet<string>(StringComparer.Ordinal)
        {
            "ObjectTotalsLayout.cs", "LettersPdf.cs"
        };
        var literal = new Regex(@"\b(?:Margin|Padding|PagePadding)\s*=\s*new\s+(?:System\.Windows\.)?Thickness\s*\(\s*[+-]?\d+(?:\.\d+)?(?:\s*,\s*[+-]?\d+(?:\.\d+)?)*\s*\)");
        var violations = Directory.EnumerateFiles(app, "*.cs", SearchOption.TopDirectoryOnly)
            .Where(path => !intentional.Contains(Path.GetFileName(path)))
            .SelectMany(path => literal.Matches(File.ReadAllText(path)).Cast<Match>()
                .Select(match => Path.GetFileName(path) + ": " + match.Value))
            .ToArray();
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    // External 98e7ef98cb deliberately reserves two caption lines. Keep this
    // exception structural so arbitrary Hidden controls remain prohibited.
    internal static bool IsExactMaterialsPreviewReserve(string path, XElement reserve)
    {
        if (Path.GetFileName(path) != "EstimateMaterialsPanel.xaml" || reserve.Name != W + "TextBlock" ||
            reserve.Attributes().Count() != 4 || (string?)reserve.Attribute("Visibility") != "Hidden" ||
            (string?)reserve.Attribute("IsHitTestVisible") != "False" ||
            (string?)reserve.Attribute("HorizontalAlignment") != "Left" ||
            (string?)reserve.Attribute("Style") != "{StaticResource PythonTileLabel}" ||
            reserve.Elements().ToArray() is not [var firstLine, var lineBreak, var secondLine] ||
            firstLine.Name != W + "Run" || secondLine.Name != W + "Run" || lineBreak.Name != W + "LineBreak" ||
            firstLine.Attributes().Count() != 1 || secondLine.Attributes().Count() != 1 || lineBreak.HasAttributes ||
            (string?)firstLine.Attribute("Text") != "0" || (string?)secondLine.Attribute("Text") != "0" ||
            firstLine.HasElements || secondLine.HasElements || lineBreak.HasElements ||
            reserve.Parent is not { } grid || grid.Name != W + "Grid" ||
            grid.Elements().ToArray() is not [var spacer, var slot] || !ReferenceEquals(spacer, reserve) ||
            slot.Name != W + "Canvas" || slot.Attributes().Count() != 3 ||
            (string?)slot.Attribute(X + "Name") != "MatContractPreviewSlot" ||
            (string?)slot.Attribute("Background") != "Transparent" ||
            (string?)slot.Attribute("ToolTip") != "{Binding ToolTip, ElementName=MatContractPreview}" ||
            slot.Elements().ToArray() is not [var preview] || preview.Name != W + "TextBlock" ||
            preview.Attributes().Count() != 8 || preview.HasElements ||
            (string?)preview.Attribute(X + "Name") != "MatContractPreview" ||
            (string?)preview.Attribute("Visibility") != "Collapsed" ||
            (string?)preview.Attribute("Style") != "{StaticResource PythonTileLabel}" ||
            (string?)preview.Attribute("TextWrapping") != "Wrap" ||
            (string?)preview.Attribute("TextTrimming") != "CharacterEllipsis" ||
            (string?)preview.Attribute("Width") != "{Binding ActualWidth, ElementName=MatContractPreviewSlot}" ||
            (string?)preview.Attribute("Height") != "{Binding ActualHeight, ElementName=MatContractPreviewSlot}" ||
            (string?)preview.Attribute("AutomationProperties.Name") != "{Binding Text, RelativeSource={RelativeSource Self}}")
            return false;
        return grid.Parent is { } panel && panel.Name == W + "StackPanel" &&
            panel.Elements().ToArray() is [var caption, var value, var footer] && ReferenceEquals(footer, grid) &&
            caption.Name == W + "TextBlock" && value.Name == W + "TextBlock" &&
            (string?)caption.Attribute(X + "Name") == "MatTileRevCaption" &&
            (string?)value.Attribute(X + "Name") == "MatTileRevValue";
    }

    [Fact]
    public void HiddenElementsUseCollapsedInsteadOfReservingSpace()
    {
        var app = App();
        var xaml = Directory.EnumerateFiles(app, "*.xaml", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "Theme"), "*.xaml"));
        var hiddenElements = xaml
            .SelectMany(path => XDocument.Load(path).Descendants()
                .Where(e => (string?)e.Attribute("Visibility") == "Hidden")
                .Select(e => (Path: path, Element: e)))
            .ToArray();
        // The one two-line Materials footer spacer is measured, not painted:
        // the adjacent overlay must never resize the cross-tab input viewport.
        var reserve = Assert.Single(hiddenElements, item => IsExactMaterialsPreviewReserve(item.Path, item.Element));
        var hiddenInXaml = hiddenElements.Where(item => !ReferenceEquals(item.Element, reserve.Element))
            .Select(item => Path.GetFileName(item.Path) + ": " + item.Element.Name.LocalName).ToArray();
        Assert.True(hiddenInXaml.Length == 0,
            "Visibility=\"Hidden\" reserves space; use Collapsed unless the reservation is intentional:" +
            Environment.NewLine + string.Join(Environment.NewLine, hiddenInXaml));
        var permitted = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            // Reserve the first viewport during owner-pinned staged publication.
            ["ActsEditorView.Viewport.cs"] = [
                "if (wasVisible && child.Visibility == Visibility.Hidden) child.SetCurrentValue(VisibilityProperty, Visibility.Visible);",
                "if (wasVisible) child.SetCurrentValue(VisibilityProperty, Visibility.Hidden);"],
            ["EstimateView.CostSummary.cs"] = ["previewView.SummaryOpeningTiles.Visibility = Visibility.Hidden;"],
            // Fixed header frame: retain the SMR hint's measured space when
            // provisional/unknown numbers temporarily cannot be presented.
            ["EstimateView.CellMoneyPreview.cs"] = [
                "if (SmrHintText.Visibility == Visibility.Visible) SmrHintText.Visibility = Visibility.Hidden;",
                "if (SmrHintText.Visibility == Visibility.Visible) SmrHintText.Visibility = Visibility.Hidden;"],
            // Waiting text is a noninteractive overlay of the existing cell;
            // recycling hides the stale adorner before its next timer tick.
            ["EstimateView.WaitingText.cs"] = ["Visibility=Visibility.Hidden;"],
            // Refusal text occupies the already-measured title frame; hiding
            // the title must not shrink or move the active Summary viewport.
            ["EstimateSummaryPanel.xaml.cs"] = ["SummaryTitle.Visibility=Visibility.Hidden;"],
            // Hidden is measured by normal WPF layout, unlike Collapsed.
            ["EstimateView.Materials.Prewarm.cs"] = ["panel.Visibility = Visibility.Hidden;"],
            // Pending/rejected reports hide stale content and retain the opening frame.
            ["KsGroupReportWindow.xaml.cs"] = [
                "if (IsScopedReadOnly) SetInitialProjectionVisibility(Visibility.Hidden);",
                "if (staged && SetInitialProjectionVisibility(Visibility.Hidden, OwnsStaging))",
                "SetInitialProjectionVisibility(Visibility.Hidden);"],
            // Hide cards without unmeasuring the WrapPanel, preserving its original page.
            ["MainWindow.CardPositionSearch.cs"] = [
                "ObjectCardsScroll.Visibility = Visibility.Hidden;",
                "ObjectCardsScroll.Visibility = Visibility.Hidden;"]
        };
        var hiddenInCode = new List<string>();
        foreach (var path in Directory.EnumerateFiles(app, "*.cs", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(path);
            var expected = permitted.GetValueOrDefault(name) ?? [];
            var actual = File.ReadAllLines(path).Select(line => line.Trim())
                .Where(line => Regex.IsMatch(line, @"Visibility\.Hidden\b")).ToArray();
            if (!actual.SequenceEqual(expected))
                hiddenInCode.Add(name + ": " + string.Join("; ", actual));
        }
        Assert.True(hiddenInCode.Count == 0,
            "Visibility.Hidden reserves space; use Collapsed unless the reservation is intentional:" +
            Environment.NewLine + string.Join(Environment.NewLine, hiddenInCode));
        Assert.Contains("lease.Undo.Push(() => previewView.SummaryOpeningTiles.Visibility = visibility)",
            File.ReadAllText(Path.Combine(app, "EstimateView.CostSummary.cs")));
        Assert.Contains("opening.Undo.Push", File.ReadAllText(Path.Combine(app, "ActsEditorView.Viewport.cs")));
        var waiting = File.ReadAllText(Path.Combine(app, "EstimateView.WaitingText.cs"));
        Assert.Contains("private class WaitingLabel : Adorner", waiting);
        Assert.Contains("IsHitTestVisible=false;", waiting);
        Assert.Contains("return AdornedElement.RenderSize;", waiting);
        Assert.Matches(@"if\(ReferenceEquals\(item,e.NewValue\)\)return;\s*Visibility=Visibility.Hidden;\s*cell.DataContextChanged-=Recycled;",waiting);
        var money=File.ReadAllText(Path.Combine(app,"EstimateView.CellMoneyPreview.cs"));
        Assert.Contains("preserveEditor:true,preserveLayout:true,provisional:true",money);
        Assert.Contains("if(!Current())return true;",money);
        // Present only an exact current-cell refusal, clear it on displacement,
        // and restore the original title instead of collapsing its reserved frame.
        var refusal = Regex.Replace(File.ReadAllText(Path.Combine(app, "EstimateSummaryPanel.xaml.cs")), @"\s+", " ");
        Assert.Contains("internal void ShowQuantityRefusal(DataGridBeginningEditEventArgs e,string reason) { " +
            "if(!IsVisible || !ReferenceEquals(SummaryGrid.CurrentCell.Item,e.Row.Item) || " +
            "!ReferenceEquals(SummaryGrid.CurrentCell.Column,e.Column))return; " +
            "_quantityRefusalItem=e.Row.Item; _quantityRefusalColumn=e.Column; SummaryQuantityRefusal.Text=reason; " +
            "SummaryTitle.Visibility=Visibility.Hidden; SummaryQuantityRefusal.Visibility=Visibility.Visible; }", refusal);
        Assert.Contains("private void ClearQuantityRefusal() { if(_quantityRefusalItem is null)return; " +
            "_quantityRefusalItem=null; _quantityRefusalColumn=null; SummaryTitle.Visibility=Visibility.Visible; " +
            "SummaryQuantityRefusal.Visibility=Visibility.Collapsed; SummaryQuantityRefusal.Text=\"\"; }", refusal);
        Assert.Contains("if(!IsVisible)ClearQuantityRefusal();", refusal);
        Assert.Contains("if(_quantityRefusalItem is not null && (!ReferenceEquals(SummaryGrid.CurrentCell.Item,_quantityRefusalItem) || " +
            "!ReferenceEquals(SummaryGrid.CurrentCell.Column,_quantityRefusalColumn)))ClearQuantityRefusal();", refusal);
        Assert.Contains("if(ReferenceEquals(e.Row.Item,_quantityRefusalItem))ClearQuantityRefusal();", refusal);
        Assert.Contains("if(e.HorizontalChange!=0 || e.VerticalChange!=0)ClearQuantityRefusal();", refusal);
        Assert.Contains("Unloaded += (_, _) => { ClearQuantityRefusal();", refusal);
        var summaryXaml = XDocument.Load(Path.Combine(app, "EstimateSummaryPanel.xaml"));
        var title = Assert.Single(summaryXaml.Descendants(W + "TextBlock"), e => (string?)e.Attribute(X + "Name") == "SummaryTitle");
        var hint = Assert.Single(summaryXaml.Descendants(W + "TextBlock"), e => (string?)e.Attribute(X + "Name") == "SummaryQuantityRefusal");
        Assert.Same(title.Parent, hint.Parent);
        Assert.Equal(W + "Grid", title.Parent!.Name);
        Assert.Equal("0", (string?)title.Parent.Attribute("Grid.Row"));
        Assert.Equal("0", (string?)title.Attribute("Grid.Column"));
        Assert.Equal("0", (string?)hint.Attribute("Grid.Column"));
        Assert.Equal((string?)title.Attribute("Margin"), (string?)hint.Attribute("Margin"));
        Assert.Equal("Center", (string?)title.Attribute("VerticalAlignment"));
        Assert.Equal("Center", (string?)hint.Attribute("VerticalAlignment"));
        Assert.Null(title.Attribute("Visibility"));
        Assert.Equal("Collapsed", (string?)hint.Attribute("Visibility"));
        Assert.Equal("False", (string?)hint.Attribute("IsHitTestVisible"));
        Assert.Equal("Wrap", (string?)hint.Attribute("TextWrapping"));
        Assert.Equal("16", (string?)hint.Attribute("LineHeight"));
        Assert.Equal("34", (string?)hint.Attribute("MaxHeight"));
        Assert.Equal("CharacterEllipsis", (string?)hint.Attribute("TextTrimming"));
        Assert.Contains("SetInitialProjectionVisibility(Visibility.Visible", File.ReadAllText(Path.Combine(app, "KsGroupReportWindow.xaml.cs")));
        Assert.Contains("ObjectCardsScroll.Visibility = Visibility.Visible;", File.ReadAllText(Path.Combine(app, "MainWindow.CardPositionSearch.cs")));
    }

    [Fact]
    public void NegativeMarginsAndPaddingsAreAbsent()
    {
        var app = App();
        var xaml = Directory.EnumerateFiles(app, "*.xaml", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "Theme"), "*.xaml"));
        var negativeXaml = xaml
            .SelectMany(path => XDocument.Load(path).Descendants()
                .SelectMany(e => new[] { "Margin", "Padding" }
                    .Select(name => (name, value: (string?)e.Attribute(name)))
                    .Where(pair => pair.value is not null &&
                        Regex.IsMatch(pair.value, @"(?:^|[\s,])-\d"))
                    .Select(pair => Path.GetFileName(path) + ": " + e.Name.LocalName +
                        "." + pair.name + "=" + pair.value)))
            .ToArray();
        Assert.True(negativeXaml.Length == 0,
            "Negative Margin/Padding must be limited to a documented split-frame join:" +
            Environment.NewLine + string.Join(Environment.NewLine, negativeXaml));
        var negativeCode = Directory.EnumerateFiles(app, "*.cs", SearchOption.TopDirectoryOnly)
            .Where(path => Regex.IsMatch(File.ReadAllText(path),
                @"new\s+(?:System\.Windows\.)?Thickness\s*\([^)]*-\d"))
            .Select(Path.GetFileName).ToArray();
        Assert.True(negativeCode.Length == 0,
            "Negative Thickness must be limited to a documented split-frame join:" +
            Environment.NewLine + string.Join(Environment.NewLine, negativeCode));
    }

    [Fact]
    public void ControlTemplatesTakeChromePaddingFromTheControl()
    {
        var app = App();
        var violations = new List<string>();
        foreach (var path in XamlFiles(app))
        {
            foreach (var template in XDocument.Load(path).Descendants(W + "ControlTemplate"))
            {
                var own = OwnTemplateNodes(template);
                if (!own.Any(e => e.Name == W + "ContentPresenter")) continue;
                foreach (var border in own.Where(e => e.Name == W + "Border" &&
                    e.Descendants(W + "ContentPresenter").Any()))
                {
                    var padding = (string?)border.Attribute("Padding");
                    if (padding is null || padding.TrimStart().StartsWith('{'))
                        continue;
                    violations.Add(Path.GetFileName(path) + ": " + border.Name.LocalName +
                        " chrome hardcodes Padding=\"" + padding + "\"");
                }
            }
        }
        Assert.True(violations.Count == 0,
            "A template chrome that shows a ContentPresenter must take Padding from the control:" +
            Environment.NewLine + string.Join(Environment.NewLine, violations));

        // SPACE-06: the combo item used to hardcode the 10,5 inset in its template.
        var styles = XDocument.Load(Path.Combine(app, "Theme", "BaseControlStyles.xaml"))
            .Descendants(W + "Style");
        var comboItem = styles.Single(style => (string?)style.Attribute("TargetType") == "ComboBoxItem");
        Assert.Contains(comboItem.Elements(W + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "Padding" &&
            (string?)setter.Attribute("Value") == "10,5");
        var itemChrome = comboItem.Descendants(W + "Border")
            .Single(border => (string?)border.Attribute(X + "Name") == "ItemChrome");
        Assert.Equal("{TemplateBinding Padding}", (string?)itemChrome.Attribute("Padding"));
    }

    [Fact]
    public void ContentPresentersDoNotAddASecondInset()
    {
        var app = App();
        // Qt NavDelegate offsets the 17-DIP navigation icon 7 DIP from the item start;
        // this is icon alignment, not a second content inset.
        var iconOffsets = new HashSet<string>(StringComparer.Ordinal) { "MainWindow.xaml|PART_Header|7,0,0,0" };
        var violations = new List<string>();
        foreach (var path in XamlFiles(app))
        {
            foreach (var template in XDocument.Load(path).Descendants(W + "ControlTemplate"))
            {
                var own = OwnTemplateNodes(template);
                foreach (var presenter in own.Where(e => e.Name == W + "ContentPresenter"))
                {
                    var margin = (string?)presenter.Attribute("Margin");
                    if (margin is null) continue;
                    var name = (string?)presenter.Attribute(X + "Name") ?? "";
                    var key = Path.GetFileName(path) + "|" + name + "|" + margin;
                    var border = presenter.Ancestors(W + "Border")
                        .FirstOrDefault(e => own.Contains(e));
                    var borderPadding = (string?)border?.Attribute("Padding");
                    if (!margin.TrimStart().StartsWith('{') && !iconOffsets.Contains(key))
                        violations.Add(key + " uses a literal presenter margin");
                    else if (borderPadding is not null && margin.TrimStart().StartsWith('{'))
                        violations.Add(key + " doubles the border Padding=" + borderPadding);
                }
            }
        }
        Assert.True(violations.Count == 0,
            "Content presenters must own one inset, not add a second one:" +
            Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    private static IEnumerable<string> XamlFiles(string app) =>
        Directory.EnumerateFiles(app, "*.xaml", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "Theme"), "*.xaml"));

    private static XElement[] OwnTemplateNodes(XElement template) =>
        template.Descendants()
            .Where(e => e.Ancestors(W + "ControlTemplate").FirstOrDefault() == template)
            .ToArray();

    [Fact]
    public void MainWindowMaximizesNativelyIntoTheWorkArea()
    {
        var app = App();
        var root = XDocument.Load(Path.Combine(app, "MainWindow.xaml")).Root!;
        // Native maximize fills the monitor work area; fixed caps would leave a strip
        // at the taskbar edge. The shell deliberately does not opt into WindowWorkArea.Fit.
        Assert.Null(root.Attribute("MaxWidth"));
        Assert.Null(root.Attribute("MaxHeight"));
        var code = File.ReadAllText(Path.Combine(app, "MainWindow.xaml.cs"));
        Assert.Contains("WindowState = WindowState.Maximized;", code);
        Assert.Contains("SystemParameters.WorkArea.Width", code);
        Assert.Contains("SystemParameters.WorkArea.Height", code);
    }

}
