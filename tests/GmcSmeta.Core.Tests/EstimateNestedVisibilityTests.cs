using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateNestedVisibilityTests
{
    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, true)]
    public void ComponentVisibilityDependsOnlyOnExplicitFoldState(
        bool area, bool expanded, bool collapse, bool expected) =>
        Assert.Equal(expected, EstimateNestedVisibility.ShowComponents(area, expanded, collapse));

    [Fact]
    public void AreaSummaryCanBeCollapsedAndExpandedDuringSearch()
    {
        // Matching a section returns its descendants in the search index,
        // but the view must still respect the parent position's fold.
        var section = new EstimateRow(RowKind.System, 0, 1, 1, false,
            "", "П7", "", 0m, 0m, 0m, null, false, "");
        var area = new EstimateRow(RowKind.Position, 1, 2, 10, false,
            "", "Воздуховоды", "м2", 10m, 100m, 1000m, null, false, "")
            { SystemId = 1, IsAreaSummary = true };
        var component = new EstimateRow(RowKind.Position, 2, 3, 11, true,
            "", "Отвод", "шт", 2m, 0m, 0m, null, false, "")
            { SystemId = 1, ParentPositionId = 10 };
        var index = new EstimateSearchIndex(new[] { section, area, component });
        var matches = index.Match("П7");
        Assert.Equal(3, matches.Count);
        Assert.False(EstimateNestedVisibility.ShowComponents(area.IsAreaSummary, false, false));
        Assert.True(EstimateNestedVisibility.ShowComponents(area.IsAreaSummary, true, false));
        Assert.False(EstimateNestedVisibility.ShowComponents(area.IsAreaSummary, false, false));
        // A direct child match still exposes its parent as a search result.
        Assert.Contains(area, index.Match("Отвод"));
        Assert.Contains(component, index.Match("Отвод"));
    }

    [Fact]
    public void BothEstimateProjectionsUseSharedPolicyAndViewCommandsDoNotWriteSql()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string path) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", path));
        var view = Read("EstimateView.TemporaryView.cs");
        Assert.Contains("_ordinaryComponentsCollapsed = true;", view);
        Assert.Contains("_ordinaryComponentsCollapsed = false;", view);
        Assert.Contains("if (!CanChangeEstimateView()) return;", view);
        Assert.Contains("SetGrouping, ResetView, CollapseNestedRows, ExpandAllRows", view);
        Assert.Contains("Как группировать", Read("GridSortMenu.cs"));
        Assert.Contains("AddCommand(\"Развернуть всё\", \"Indent\", expand)", Read("GridSortMenu.cs"));
        Assert.Contains("GridSortMenu.Show(button, sorts", view);
        var sortMenu = Read("GridSortMenu.cs");
        Assert.Contains("Как сортировать", sortMenu);
        Assert.Contains("Сортировка — один раз, как в Excel", sortMenu);
        // Persistent row colors now share this file; local view commands still never write SQL.
        var colorStart = view.IndexOf("private static long[] EstimateColorIds", StringComparison.Ordinal);
        Assert.True(colorStart > 0);
        Assert.DoesNotContain("SqlServer", view[..colorStart]);
        Assert.Contains("SqlServerCostOperations.SetCostFormatting", view[colorStart..]);
        var normal = Read("EstimateView.xaml.cs");
        var grouped = Read("EstimateView.Groups.cs");
        Assert.Contains("_expandedAreaSummaries, _ordinaryComponentsCollapsed,", normal);
        var projection = Read("EstimateRowViewIndex.cs");
        Assert.Contains("!EstimateNestedVisibility.ShowComponents(areaSummaryIds.Contains(parentId),", projection);
        Assert.Contains("expandedAreas.Contains(parentId), ordinaryComponentsCollapsed))", projection);
        Assert.Contains("_expandedAreaSummaries.Contains(only.Id), _ordinaryComponentsCollapsed))", grouped);
        Assert.Contains("_expandedAreaSummaries.Contains(member.Id), _ordinaryComponentsCollapsed))", grouped);
        Assert.Contains("if (!_expandedAreaSummaries.Add(section.Id))", normal);
        Assert.DoesNotContain("honorAreaFold", normal);
        Assert.DoesNotContain("revealNested", grouped);
        var materials = Read("EstimateView.Materials.cs");
        Assert.Contains("StyleBlue(view.MaterialsGroupingButton, _materialsMode != \"kp\")", materials);
        Assert.Contains("MaterialsGrid is { } grid && HasGridEdit(grid)", materials);
    }
}
