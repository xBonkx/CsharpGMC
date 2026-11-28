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
        Assert.True(windows.Length >= 30);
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
        Assert.True(uses.Length >= 80);
        foreach (var key in uses) Assert.Contains(key, keys);
    }
}
