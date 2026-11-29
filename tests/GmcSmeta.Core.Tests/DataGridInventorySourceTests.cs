using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class DataGridInventorySourceTests
{
    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static string App()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src", "GmcSmeta.App");
    }

    private static IEnumerable<string> Sources(string app, string pattern) =>
        Directory.EnumerateFiles(app, pattern, SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(app, file).Split(Path.DirectorySeparatorChar)
                .Any(part => part is "bin" or "obj"));

    private static string? Attr(XElement element, string property) => (string?)element.Attribute(property);

    [Fact]
    public void EveryDeclaredGridHasAnAuditedIdentityAndVirtualizationPolicy()
    {
        var app = App();
        var expected = new[]
        {
            "ActsEditorView.xaml:ActGrid",
            "AgreementCardView.xaml:SourceGrid",
            "AllContractActsWindow.xaml:ActListGrid",
            "CompareDialog.xaml:CompareGrid",
            "ContractActsWorkspace.xaml:SummaryGrid",
            "ContractActsWorkspace.xaml:ExtraGrid",
            "CostSummaryPane.xaml:MaterialsGrid",
            "CostSummaryPane.xaml:SmrWorkGrid",
            "CostSummaryPane.xaml:SmrExpenseGrid",
            "CostSummaryPane.xaml:SummaryGrid",
            "CostSummaryPane.xaml:TotalsGrid",
            "DirectorView.xaml:DirectorGrid",
            "EstimateMaterialsPanel.xaml:MaterialsGrid",
            "EstimateSummaryPanel.xaml:SummaryGrid",
            "EstimateTotalsPanel.xaml:TotalsGrid",
            "EstimateView.xaml:EstimateGrid",
            "HistoryWindow.xaml:HistoryGrid",
            "Ks3ReportWindow.xaml:PreviousGrid",
            "KsGroupReportWindow.xaml:ActGrid",
            "KsGroupReportWindow.xaml:PreviousGrid",
            "LetterEditorWindow.xaml:FilesGrid",
            "LettersWindow.xaml:LetterList",
            "MetalWarehouseWindow.xaml:StockGrid",
            "MetalWarehouseWindow.xaml:PlaceGrid",
            "MetalWarehouseWindow.xaml:MaterialObjectsGrid",
            "MetalWarehouseWindow.xaml:ObjectsGrid",
            "MetalWarehouseWindow.xaml:JournalGrid",
            "MetalWarehouseWindow.xaml:LotsGrid",
            "PassportsWindow.xaml:PassportList",
            "PassportsWindow.xaml:EquipmentGrid",
            "PassportsWindow.xaml:PointsGrid",
            "PeopleWindow.xaml:PeopleGrid",
            "PeopleWindow.xaml:CarsGrid",
            "ProcurementPane.xaml:BuyGrid",
            "ProcurementPane.xaml:MovementHistoryGrid",
            "PtoEditorWindow.xaml:WorksGrid",
            "PtoEditorWindow.xaml:FilesGrid",
            "PtoWindow.xaml:Packages",
            "RateTransferDialog.xaml:PreviewGrid",
            "ReplaceDialog.xaml:PreviewGrid",
            "ShipmentsPane.xaml:LinesGrid",
            "StageLinksDialog.xaml:LinksGrid",
            "StageSystemsMoneyDialog.xaml:SystemsGrid",
            "StagesDialog.xaml:StagesGrid",
            "TrashWindow.xaml:TrashGrid",
        };
        var shared = Assert.Single(AppResourceSource.Load(Path.Combine(app, "App.xaml")).Descendants(P + "Style")
            .Where(s => (string?)s.Attribute(X + "Key") == "DocumentTable"));
        var policy = shared.Elements(P + "Setter").ToDictionary(s => Attr(s, "Property")!, s => Attr(s, "Value"));
        Assert.Equal("True", policy["EnableRowVirtualization"]);
        Assert.Equal("True", policy["EnableColumnVirtualization"]);
        Assert.Equal("True", policy["VirtualizingPanel.IsVirtualizing"]);
        Assert.Equal("Recycling", policy["VirtualizingPanel.VirtualizationMode"]);
        Assert.Equal("True", policy["ScrollViewer.CanContentScroll"]);

        var actual = new List<string>();
        foreach (var file in Sources(app, "*.xaml"))
        {
            var name = Path.GetRelativePath(app, file).Replace('\\', '/');
            var document = XDocument.Load(file);
            foreach (var grid in document.Descendants(P + "DataGrid"))
            {
                var id = name + ":" + (string?)grid.Attribute(X + "Name");
                actual.Add(id);
                bool inherits = Attr(grid, "Style") == "{StaticResource DocumentTable}";
                if (name == "MetalWarehouseWindow.xaml")
                {
                    Assert.Contains(document.Descendants(P + "Style"), style =>
                        Attr(style, "TargetType") == "DataGrid" &&
                        Attr(style, "BasedOn") == "{StaticResource DocumentTable}");
                    inherits = true;
                }
                string? Effective(string property) => Attr(grid, property) ??
                    (inherits && policy.TryGetValue(property, out var value) ? value : null);

                Assert.Equal("True", Effective("EnableRowVirtualization"));
                Assert.Equal("Recycling", Effective("VirtualizingPanel.VirtualizationMode"));
                if (id != "EstimateTotalsPanel.xaml:TotalsGrid")
                    Assert.Equal("True", Effective("EnableColumnVirtualization"));
                else
                    Assert.Equal("Disabled", Attr(grid, "ScrollViewer.VerticalScrollBarVisibility"));
                Assert.NotEqual("False", Effective("VirtualizingPanel.IsVirtualizing"));
                Assert.NotEqual("False", Effective("ScrollViewer.CanContentScroll"));
                if (id == "DirectorView.xaml:DirectorGrid")
                {
                    Assert.Equal("True", Attr(grid, "VirtualizingPanel.IsVirtualizing"));
                    Assert.Equal("True", Attr(grid, "ScrollViewer.CanContentScroll"));
                }
            }
        }
        Assert.Equal(expected.OrderBy(x => x, StringComparer.Ordinal), actual.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void DynamicGridConstructorsAndFactoryConsumersRequireInventoryReview()
    {
        var app = App();
        var pattern = new Regex(@"\bnew\s+(?:System\.Windows\.Controls\.)?DataGrid\b|\bDataGrid\s+\w+\s*=\s*new\s*\(");
        var expected = new[]
        {
            "ActSectionAmountsDialog.cs",
            "AttachmentWindow.cs",
            "EstimateView.SpecUpdate.cs",
            "EstimateView.SpecUpdate.cs",
            "ExcelExistingUpdatePreviewWindow.cs",
            "ExcelImportPreviewWindow.cs",
            "MetalDialogs.cs",
            "MetalRegisterWindow.cs",
            "PeopleImportPreviewWindow.cs",
            "ProcurementMovementDialog.cs",
            "ProcurementRequestDialog.cs",
            "ProcurementShopOrderPreview.cs",
            "PtoCertificatesWindow.cs",
            "PtoVorWindow.cs",
            "SummaryRoundTripUi.cs",
            "WorkspaceQueryWindows.cs",
        };
        var actual = Sources(app, "*.cs").SelectMany(file =>
            pattern.Matches(File.ReadAllText(file)).Select(_ => Path.GetRelativePath(app, file).Replace('\\', '/')));
        Assert.Equal(expected.OrderBy(x => x, StringComparer.Ordinal), actual.OrderBy(x => x, StringComparer.Ordinal));
        var sources = Sources(app, "*.cs").Select(File.ReadAllText).ToArray();
        Assert.Equal(3, sources.Sum(s => Regex.Matches(s, @"\bWorkspaceWindowUi\.Table\s*\(").Count));
        Assert.Equal(2, Regex.Matches(File.ReadAllText(Path.Combine(app, "PeopleImportPreviewWindow.cs")),
            @"\bDataGrid\s+\w+\s*=\s*NewGrid\s*\(").Count);
    }
}
