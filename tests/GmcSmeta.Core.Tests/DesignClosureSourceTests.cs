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
        Assert.True(windows.Length >= 28);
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
    }
    [Fact]
    public void DynamicUiUsesSemanticInsetsInsteadOfLiteralThickness()
    {
        var app = App();
        // ObjectTotalsLayout derives the individual tile margins from the shared
        // gap and visibility; LettersPdf is an independent print layout.
        var intentional = new HashSet<string>(StringComparer.Ordinal)
        {
            "ObjectTotalsLayout.cs", "LettersPdf.cs", "KsSelectedGroupDialog.cs",
            "AllContractActsWindow.Groups.cs", "AllContractActsWindow.InitialCosts.cs",
            "EstimateView.CellRecovery.cs"
        };
        var literal = new Regex(@"\b(?:Margin|Padding|PagePadding)\s*=\s*new\s+(?:System\.Windows\.)?Thickness\s*\(\s*[+-]?\d+(?:\.\d+)?(?:\s*,\s*[+-]?\d+(?:\.\d+)?)*\s*\)");
        var violations = Directory.EnumerateFiles(app, "*.cs", SearchOption.TopDirectoryOnly)
            .Where(path => !intentional.Contains(Path.GetFileName(path)))
            .SelectMany(path => literal.Matches(File.ReadAllText(path)).Cast<Match>()
                .Select(match => Path.GetFileName(path) + ": " + match.Value))
            .ToArray();
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void HiddenElementsUseCollapsedInsteadOfReservingSpace()
    {
        var app = App();
        var xaml = Directory.EnumerateFiles(app, "*.xaml", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(Path.Combine(app, "Theme"), "*.xaml"));
        var hiddenInXaml = xaml
            .SelectMany(path => XDocument.Load(path).Descendants()
                .Where(e => (string?)e.Attribute("Visibility") == "Hidden")
                .Select(e => Path.GetFileName(path) + ": " + e.Name.LocalName))
            .ToArray();
        Assert.True(hiddenInXaml.Length == 0,
            "Visibility=\"Hidden\" reserves space; use Collapsed unless the reservation is intentional:" +
            Environment.NewLine + string.Join(Environment.NewLine, hiddenInXaml));
        var hiddenInCode = Directory.EnumerateFiles(app, "*.cs", SearchOption.TopDirectoryOnly)
            .Where(path => Regex.IsMatch(File.ReadAllText(path), @"Visibility\.Hidden\b"))
            .Select(Path.GetFileName).ToArray();
        Assert.True(hiddenInCode.Length == 0,
            "Visibility.Hidden reserves space; use Collapsed unless the reservation is intentional:" +
            Environment.NewLine + string.Join(Environment.NewLine, hiddenInCode));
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
