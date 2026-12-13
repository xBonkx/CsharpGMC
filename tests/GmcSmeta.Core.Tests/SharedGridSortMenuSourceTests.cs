namespace GmcSmeta.Core.Tests;

public sealed class SharedGridSortMenuSourceTests
{
    private static string Read(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Theory]
    [InlineData("EstimateView.TemporaryView.cs", "estimate")]
    [InlineData("EstimateView.Materials.cs", "materials")]
    [InlineData("EstimateView.CostSummary.cs", "summary")]
    public void SortMenusShareOwnerGuardAndKeepDomainAdapters(string file, string mode)
    {
        var source = Read(file);
        Assert.Contains("GridSortMenu.Show(button, sorts", source);
        Assert.Contains("_contractId == contract && _visibleEstimateMode == \"" + mode + "\"", source);
        var menu = Read("GridSortMenu.cs");
        Assert.Contains("if (CanInvoke(owner, isCurrent)) apply(key);", menu);
        Assert.Contains("owner.IsLoaded && owner.IsVisible && owner.IsEnabled && isCurrent()", menu);
        Assert.Contains("IsChecked = current == key", menu);
        Assert.Contains("Select(resetKey)", menu);
        Assert.Contains("if (frozenOrder)", menu);
    }

    [Fact]
    public void EstimateHeaderSortKeepsHierarchyAndGuardsDraftView()
    {
        var source = Read("EstimateView.Sorting.cs");
        Assert.Contains("e.Handled = true;", source);
        Assert.Contains("!grid.Columns.Contains(e.Column)", source);
        Assert.Contains("!CanChangeEstimateView()) return;", source);
        Assert.Contains("EstimateViewProjection.NextSort(_temporarySort, field)", source);
        Assert.Contains("_frozenTemporaryOrder.Clear();", source);
        Assert.Contains("_frozenGroupedOrder.Clear();", source);
        Assert.Contains("ApplyFilter();", source);
    }
}
