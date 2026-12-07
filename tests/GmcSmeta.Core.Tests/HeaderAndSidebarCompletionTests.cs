using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class HeaderAndSidebarCompletionTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }
    private static XElement Named(string file, string name) =>
        Assert.Single(XDocument.Parse(Source(file)).Descendants().Where(e => (string?)e.Attribute(X + "Name") == name));

    [Theory]
    [InlineData("ContractCostsTab")]
    [InlineData("PurchaseToggle")]
    public void CalculatorUsesSharedTemplate(string name)
        => Assert.Equal("{StaticResource IconLabelCalculator}", (string?)Named("EstimateView.xaml", name).Attribute("ContentTemplate"));

    [Theory]
    [InlineData("LockChip")]
    [InlineData("CompanyChip")]
    [InlineData("DocumentKindChip")]
    public void HeaderChipsShareSpacingAndSize(string name)
    {
        var chip = Named("EstimateView.xaml", name);
        Assert.Equal("{StaticResource LayoutHeaderChipGap}", (string?)chip.Attribute("Margin"));
        Assert.Equal("{StaticResource LayoutHeaderChipPadding}", (string?)chip.Attribute("Padding"));
        Assert.Equal("{StaticResource LayoutHeaderChipRadius}", (string?)chip.Attribute("CornerRadius"));
        Assert.Equal("{StaticResource LayoutHeaderChipMinHeight}", (string?)chip.Attribute("MinHeight"));
    }

    [Fact]
    public void SidebarActionsShareWidthEquallyAboveTheirContentWidth()
    {
        // Python acts layout: stretch 1 + 1, spacing 6; a button never gets narrower than its size hint.
        var doc = XDocument.Parse(Source("MainWindow.xaml"));
        static XElement Btn(XDocument d, string name) =>
            Assert.Single(d.Descendants().Where(e => (string?)e.Attribute(X + "Name") == name));
        var create = Btn(doc, "NewObjectButton");
        var import = Btn(doc, "SidebarImportButton");
        Assert.Same(create.Parent, import.Parent);
        Assert.Equal(XName.Get("StretchPairPanel", "clr-namespace:GmcSmeta.App"), create.Parent!.Name);
        Assert.Equal("6", (string?)create.Parent.Attribute("Gap"));
        // theme.py QPushButton padding 6px 14px.
        Assert.Equal("14,6", (string?)create.Attribute("Padding"));
        Assert.Equal("14,6", (string?)import.Attribute("Padding"));
        Assert.Equal((string?)create.Attribute("MinHeight"), (string?)import.Attribute("MinHeight"));
    }

    [Fact]
    public void StartupDoesNotForceBrandFocusOrRemoveTabNavigation()
    {
        var brand = Named("MainWindow.xaml", "SidebarBrandButton");
        Assert.Equal("True", (string?)brand.Attribute("Focusable"));
        Assert.Equal("True", (string?)brand.Attribute("IsTabStop"));
        Assert.Contains("ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, SidebarBrandButton)", Source("MainWindow.xaml.cs"));
        Assert.Contains("ButtonKeyboardFocusVisual", Source("MainWindow.xaml"));
    }

    [Fact]
    public void ApplicationWindowUsesPackagedIcon()
    {
        Assert.Equal("Assets/app.ico", (string?)XDocument.Parse(Source("MainWindow.xaml")).Root!.Attribute("Icon"));
        Assert.Contains("ApplicationIcon", Source("GmcSmeta.App.csproj"));
    }

    [Fact]
    public void CurrentScaleIsAvailableWithoutStatusStrip()
    {
        var navigation = Source("MainWindow.Navigation.cs");
        Assert.Contains("Размер шрифта ·", navigation);
        Assert.Contains("Текущий масштаб", navigation);
        Assert.Contains("Math.Clamp(scale, 0.9, 1.3)", Source("MainWindow.xaml.cs"));
        var editor = Source("EstimateView.TemporaryView.cs");
        Assert.Contains("step == 0 ? 1.0", editor);
        Assert.Contains("Key.D0 or Key.NumPad0 => 0", editor);
        Assert.Contains("AutomationProperties.SetHelpText(EstimateColumnsButton", editor);
        Assert.Contains("Ctrl+0", editor);
        // System accessibility scaling stays authoritative: WPF is PerMonitorV2 aware.
        Assert.Contains("PerMonitorV2", Source("app.manifest"));
    }
}
